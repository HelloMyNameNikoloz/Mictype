using NAudio.Wave;

namespace MicType.Services;

public sealed class AudioRecorder : IDisposable
{
    private readonly object _sync = new();
    private readonly List<byte> _pcm = [];
    private WaveInEvent? _input;
    private System.Timers.Timer? _silenceTimer;
    private DateTimeOffset _started;
    private DateTimeOffset _lastSpeech;
    private bool _heardSpeech;
    private int _stopping;

    public bool IsRecording => _input is not null && Volatile.Read(ref _stopping) == 0;
    public TimeSpan Duration => DateTimeOffset.Now - _started;
    public int SilenceMilliseconds { get; set; } = 900;
    public bool AutoFinishEnabled { get; set; }
    public int DeviceNumber { get; set; } = 0;
    public event Action<float>? LevelChanged;
    public event Action? SilenceReached;

    public void Start()
    {
        if (_input is not null) return;
        _pcm.Clear();
        _heardSpeech = false;
        _stopping = 0;
        _started = _lastSpeech = DateTimeOffset.Now;
        _input = new WaveInEvent { DeviceNumber = DeviceNumber, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 80, NumberOfBuffers = 3 };
        _input.DataAvailable += OnData;
        _input.StartRecording();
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
        lock (_sync)
        {
            for (var i = 0; i < e.BytesRecorded; i++) _pcm.Add(e.Buffer[i]);
        }

        double sum = 0;
        var samples = e.BytesRecorded / 2;
        for (var i = 0; i + 1 < e.BytesRecorded; i += 2)
        {
            var value = BitConverter.ToInt16(e.Buffer, i) / 32768f;
            sum += value * value;
        }
        var rms = samples == 0 ? 0 : (float)Math.Sqrt(sum / samples);
        if (rms > 0.012f) { _heardSpeech = true; _lastSpeech = DateTimeOffset.Now; }
        LevelChanged?.Invoke(Math.Clamp(rms * 9, 0, 1));
    }

    public byte[] SnapshotWav()
    {
        byte[] pcm;
        lock (_sync) pcm = [.. _pcm];
        using var memory = new MemoryStream();
        using (var writer = new WaveFileWriter(memory, new WaveFormat(16000, 16, 1))) writer.Write(pcm, 0, pcm.Length);
        return memory.ToArray();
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

    public void Dispose() => Stop();
}
