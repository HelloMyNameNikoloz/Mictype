using NAudio.Wave;

namespace MicType.Services;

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
    private DateTimeOffset _lastSpeech;
    private bool _heardSpeech;
    private int _stopping;

    public bool IsRecording => _input is not null && Volatile.Read(ref _stopping) == 0;
    public TimeSpan Duration => DateTimeOffset.Now - _started;
    public TimeSpan UncommittedDuration { get { lock (_sync) return TimeSpan.FromSeconds((double)_pcm.Count / BytesPerSecond); } }
    public int SilenceMilliseconds { get; set; } = 900;
    public bool AutoFinishEnabled { get; set; }
    public int DeviceNumber { get; set; } = 0;
    public event Action<float>? LevelChanged;
    public event Action? SilenceReached;

    public void Start()
    {
        if (_input is not null) return;
        lock (_sync) { _pcm.Clear(); _quietBoundary = 0; }
        _heardSpeech = false;
        _stopping = 0;
        _started = _lastSpeech = DateTimeOffset.Now;
        try
        {
            _input = new WaveInEvent { DeviceNumber = DeviceNumber, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 80, NumberOfBuffers = 3 };
            _input.DataAvailable += OnData;
            _input.StartRecording();
        }
        catch
        {
            // A failed start must not leave the recorder looking like it is recording.
            _input?.Dispose();
            _input = null;
            throw;
        }
        _silenceTimer = new System.Timers.Timer(100) { AutoReset = true };
        _silenceTimer.Elapsed += (_, _) =>
        {
            if (AutoFinishEnabled && _heardSpeech && Duration.TotalMilliseconds > 900 && (DateTimeOffset.Now - _lastSpeech).TotalMilliseconds >= SilenceMilliseconds)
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

        if (rms > SpeechRmsThreshold) { _heardSpeech = true; _lastSpeech = DateTimeOffset.Now; }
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
            _input.StopRecording();
            _input.DataAvailable -= OnData;
            _input.Dispose();
            _input = null;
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
