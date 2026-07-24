using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;
using Whisper.net.Ggml;

namespace MicType.Services;

public sealed class WhisperService : IDisposable
{
    // Remove only known non-speech annotations. A broad bracket regex would
    // corrupt legitimate literal dictation such as "[TODO]" or "[section 2]".
    private static readonly Regex NoiseTokens = new(
        @"\[(?:BLANK_AUDIO|MUSIC|APPLAUSE|LAUGHTER|SILENCE|NOISE)\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    private readonly AppStorage _storage;
    private readonly SemaphoreSlim _inference = new(1, 1);
    private readonly SemaphoreSlim _initialization = new(1, 1);
    private WhisperFactory? _factory;
    private WhisperModel _loadedModel;
    private volatile WhisperModel _model;

    public bool IsReady => _factory is not null;
    public bool IsInferenceBusy => _inference.CurrentCount == 0;
    public event Action<string>? StatusChanged;

    public WhisperService(AppStorage storage, WhisperModel model)
    {
        _storage = storage;
        _model = model;
    }

    /// <summary>Takes effect on the next transcription (or EnsureReadyAsync call).</summary>
    public void SetModel(WhisperModel model) => _model = model;

    internal static (GgmlType Type, string File, string Label) GetModelSpec(WhisperModel model) => model switch
    {
        WhisperModel.Small => (GgmlType.Small, "ggml-small.bin", "small multilingual (~490 MB)"),
        WhisperModel.Medium => (GgmlType.Medium, "ggml-medium.bin", "medium multilingual (~1.5 GB)"),
        WhisperModel.LargeTurbo => (GgmlType.LargeV3Turbo, "ggml-large-v3-turbo.bin", "large-v3-turbo (~1.6 GB)"),
        _ => (GgmlType.LargeV3, "ggml-large-v3.bin", "large-v3 (~3 GB)")
    };

    public async Task EnsureReadyAsync()
    {
        if (_factory is not null && _loadedModel == _model) return;
        await _initialization.WaitAsync();
        try
        {
            var desired = _model;
            if (_factory is not null && _loadedModel == desired) return;
            var spec = GetModelSpec(desired);
            var path = Path.Combine(_storage.Models, spec.File);
            if (!File.Exists(path))
            {
                StatusChanged?.Invoke($"Downloading Whisper {spec.Label}…");
                var temp = path + ".download";
                await using var model = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(spec.Type);
                await using (var output = File.Create(temp)) await model.CopyToAsync(output);
                File.Move(temp, path, true);
            }
            StatusChanged?.Invoke("Loading Whisper on the GPU…");
            var factory = WhisperFactory.FromPath(path);
            // Swap under the inference lock so an in-flight transcription finishes on the old model.
            await _inference.WaitAsync();
            try
            {
                _factory?.Dispose();
                _factory = factory;
                _loadedModel = desired;
            }
            finally { _inference.Release(); }
            StatusChanged?.Invoke("Whisper ready");
        }
        finally { _initialization.Release(); }
    }

    public async Task<string?> TranscribeAsync(byte[] wav, string language, bool skipIfBusy = false, string? prompt = null, bool bestQuality = false)
    {
        await EnsureReadyAsync();
        if (skipIfBusy)
        {
            if (!await _inference.WaitAsync(0)) return null;
        }
        else await _inference.WaitAsync();

        try
        {
            var builder = _factory!.CreateBuilder();
            builder = IsAutomaticLanguage(language)
                ? builder.WithLanguageDetection()
                : builder.WithLanguage(language);
            if (!string.IsNullOrWhiteSpace(prompt)) builder = builder.WithPrompt(prompt);
            // Beam search explores several decoding paths and picks the most likely one —
            // noticeably more accurate than greedy, so use it for text that gets inserted.
            if (bestQuality) builder = builder.WithBeamSearchSamplingStrategy();
            using var processor = builder.Build();
            await using var audio = new MemoryStream(wav, writable: false);
            var text = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(audio)) text.Append(segment.Text);
            return CleanTranscript(text.ToString());
        }
        finally { _inference.Release(); }
    }

    internal static string CleanTranscript(string text)
    {
        var cleaned = NoiseTokens.Replace(text, " ");
        return Whitespace.Replace(cleaned, " ").Trim();
    }

    internal static bool IsAutomaticLanguage(string? language) =>
        string.IsNullOrWhiteSpace(language) ||
        string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        _factory?.Dispose();
        _inference.Dispose();
        _initialization.Dispose();
    }
}
