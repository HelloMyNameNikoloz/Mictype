using System.Diagnostics;
using NAudio.Wave;

namespace MicType.Services;

public sealed record AudioInputDevice(int Number, string Name);

public sealed class AudioRecorder : IDisposable
{
    private const int BytesPerSecond = 32000; // 16 kHz, 16-bit mono
    private const float SpeechRmsThreshold = 0.012f;

    private readonly object _sync = new();
    private readonly List<byte> _pcm = []; // audio not yet handed out as a chunk
    private int _quietBoundary; // byte offset in _pcm of the latest pause — a safe place to cut a chunk
    private WaveInEvent? _input;
    private System.Timers.Timer? _silenceTimer;
    private DateTimeOffset _started;
    private long _lastSpeechTimestamp;
    private int _heardSpeech;
    private int _stopping;
    private int _silenceMilliseconds = 900;
    private int _autoFinishEnabled;

    public bool IsRecording => _input is not null && Volatile.Read(ref _stopping) == 0;
    public TimeSpan Duration => DateTimeOffset.Now - _started;
    public TimeSpan UncommittedDuration { get { lock (_sync) return TimeSpan.FromSeconds((double)_pcm.Count / BytesPerSecond); } }
    public int SilenceMilliseconds
    {
        get => Volatile.Read(ref _silenceMilliseconds);
        set => Volatile.Write(ref _silenceMilliseconds, Math.Clamp(value, 500, 3000));
    }
    public bool AutoFinishEnabled
    {
        get => Volatile.Read(ref _autoFinishEnabled) != 0;
        set => Volatile.Write(ref _autoFinishEnabled, value ? 1 : 0);
    }
    public int DeviceNumber { get; set; } = -1;
    public int ActiveDeviceNumber { get; private set; } = -1;
    public event Action<float>? LevelChanged;
    public event Action? SilenceReached;

    public static IReadOnlyList<AudioInputDevice> GetInputDevices()
    {
        var devices = new List<AudioInputDevice>();
        int count;
        try { count = WaveIn.DeviceCount; }
        catch { return devices; }

        for (var number = 0; number < count; number++)
        {
            try
            {
                devices.Add(new AudioInputDevice(number, WaveIn.GetCapabilities(number).ProductName));
            }
            catch
            {
                // A device can disappear between DeviceCount and GetCapabilities
                // (USB, Bluetooth, docking). Ignore that stale slot.
            }
        }
        return devices;
    }

    public static int ResolveDeviceNumber(int savedNumber, string? savedName)
    {
        var devices = GetInputDevices();
        if (!string.IsNullOrWhiteSpace(savedName))
        {
            // Prefer the previous slot when duplicate product names exist, then
            // fall back to the matching name at its new Windows-assigned index.
            var sameSlot = devices.FirstOrDefault(device =>
                device.Number == savedNumber &&
                string.Equals(device.Name, savedName, StringComparison.OrdinalIgnoreCase));
            if (sameSlot is not null) return sameSlot.Number;

            var moved = devices.FirstOrDefault(device =>
                string.Equals(device.Name, savedName, StringComparison.OrdinalIgnoreCase));
            if (moved is not null) return moved.Number;

            // The preferred device is currently disconnected. Do not trust its
            // old slot: Windows may already have assigned that index to a
            // completely different microphone.
            return -1;
        }

        return savedNumber == -1 || devices.Any(device => device.Number == savedNumber)
            ? savedNumber
            : -1;
    }

    public static string DescribeDevice(int number)
    {
        if (number == -1) return "Windows default microphone";
        return GetInputDevices().FirstOrDefault(device => device.Number == number)?.Name
            ?? $"microphone {number}";
    }

    public void Start()
    {
        if (_input is not null) return;
        lock (_sync) { _pcm.Clear(); _quietBoundary = 0; }
        Volatile.Write(ref _heardSpeech, 0);
        _stopping = 0;
        ActiveDeviceNumber = -1;
        _started = DateTimeOffset.Now;
        Interlocked.Exchange(ref _lastSpeechTimestamp, Stopwatch.GetTimestamp());
        var devices = GetInputDevices();
        var candidates = new List<int>();
        if (DeviceNumber == -1 || devices.Any(device => device.Number == DeviceNumber))
            candidates.Add(DeviceNumber);
        if (!candidates.Contains(-1)) candidates.Add(-1);
        candidates.AddRange(devices.Select(device => device.Number).Where(number => !candidates.Contains(number)));

        Exception? lastError = null;
        foreach (var candidate in candidates)
        {
            var input = new WaveInEvent
            {
                DeviceNumber = candidate,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 80,
                NumberOfBuffers = 3
            };
            input.DataAvailable += OnData;
            try
            {
                input.StartRecording();
                _input = input;
                ActiveDeviceNumber = candidate;
                lastError = null;
                break;
            }
            catch (Exception ex)
            {
                lastError = ex;
                input.DataAvailable -= OnData;
                try { input.Dispose(); }
                catch { }
            }
        }

        if (_input is null)
            throw new InvalidOperationException(
                devices.Count == 0
                    ? "No microphone is currently available. Check Windows microphone access and reconnect the device."
                    : "Windows could not open any available microphone. Close apps using exclusive microphone access and try again.",
                lastError);

        _silenceTimer = new System.Timers.Timer(100) { AutoReset = true };
        _silenceTimer.Elapsed += (_, _) =>
        {
            var silentMilliseconds = Stopwatch.GetElapsedTime(
                Interlocked.Read(ref _lastSpeechTimestamp)).TotalMilliseconds;
            if (AutoFinishEnabled && Volatile.Read(ref _heardSpeech) != 0 &&
                Duration.TotalMilliseconds > 900 && silentMilliseconds >= SilenceMilliseconds)
                SilenceReached?.Invoke();
        };
        _silenceTimer.Start();
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        double sum = 0;
        var samples = e.BytesRecorded / 2;
        for (var i = 0; i + 1 < e.BytesRecorded; i += 2)
        {
            var value = BitConverter.ToInt16(e.Buffer, i) / 32768f;
            sum += value * value;
        }
        var rms = samples == 0 ? 0 : (float)Math.Sqrt(sum / samples);

        lock (_sync)
        {
            for (var i = 0; i < e.BytesRecorded; i++) _pcm.Add(e.Buffer[i]);
            if (rms <= SpeechRmsThreshold) _quietBoundary = _pcm.Count;
        }

        if (rms > SpeechRmsThreshold)
        {
            Volatile.Write(ref _heardSpeech, 1);
            Interlocked.Exchange(ref _lastSpeechTimestamp, Stopwatch.GetTimestamp());
        }
        LevelChanged?.Invoke(Math.Clamp(rms * 9, 0, 1));
    }

    /// <summary>
    /// Hands out the oldest pending audio as a finished chunk once enough has accumulated,
    /// preferring to cut at a pause so words are not split. Returns null while the chunk is
    /// still growing. Taken audio is removed, so later snapshots only cover the tail.
    /// </summary>
    public byte[]? TryTakeChunkWav(int minSeconds, int maxSeconds)
    {
        lock (_sync)
        {
            var cut = _pcm.Count >= maxSeconds * BytesPerSecond ? _pcm.Count
                : _quietBoundary >= minSeconds * BytesPerSecond ? _quietBoundary
                : 0;
            if (cut == 0) return null;
            var wav = ToWav(_pcm.GetRange(0, cut));
            _pcm.RemoveRange(0, cut);
            _quietBoundary = Math.Max(0, _quietBoundary - cut);
            return wav;
        }
    }

    public byte[] SnapshotWav()
    {
        lock (_sync) return ToWav(_pcm);
    }

    public byte[] Stop()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return SnapshotWav();
        _silenceTimer?.Stop();
        _silenceTimer?.Dispose();
        _silenceTimer = null;
        if (_input is not null)
        {
            var input = _input;
            _input = null;
            try { input.StopRecording(); }
            catch
            {
                // Unplugging a USB/Bluetooth microphone while recording must
                // still release the recorder and allow the next Win+H to start.
            }
            finally
            {
                input.DataAvailable -= OnData;
                try { input.Dispose(); }
                catch { }
            }
        }
        return SnapshotWav();
    }

    private static byte[] ToWav(List<byte> pcm)
    {
        var bytes = pcm.ToArray();
        using var memory = new MemoryStream();
        using (var writer = new WaveFileWriter(memory, new WaveFormat(16000, 16, 1))) writer.Write(bytes, 0, bytes.Length);
        return memory.ToArray();
    }

    public void Dispose() => Stop();
}
