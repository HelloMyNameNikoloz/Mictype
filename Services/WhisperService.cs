using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;
using Whisper.net.Ggml;

namespace MicType.Services;

public sealed class WhisperService : IDisposable
{
    // Whisper annotates non-speech as bracketed tokens such as [BLANK_AUDIO] or [MUSIC].
    private static readonly Regex NoiseTokens = new(@"\[[A-Za-z0-9 _\-]{1,30}\]", RegexOptions.Compiled);
    private static readonly Regex ExtraSpaces = new(@"\s{2,}", RegexOptions.Compiled);

    private readonly string _modelPath;
    private readonly SemaphoreSlim _inference = new(1, 1);
    private readonly SemaphoreSlim _initialization = new(1, 1);
    private WhisperFactory? _factory;

    public bool IsReady => _factory is not null;
    public event Action<string>? StatusChanged;

    public WhisperService(AppStorage storage) => _modelPath = Path.Combine(storage.Models, "ggml-small.en.bin");

    public async Task EnsureReadyAsync()
    {
        if (_factory is not null) return;
        await _initialization.WaitAsync();
        try
        {
            if (_factory is not null) return;
            if (!File.Exists(_modelPath))
            {
                StatusChanged?.Invoke("Downloading Whisper small.en…");
                var temp = _modelPath + ".download";
                await using var model = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.SmallEn);
                await using (var output = File.Create(temp)) await model.CopyToAsync(output);
                File.Move(temp, _modelPath, true);
            }
            StatusChanged?.Invoke("Loading Whisper on the GPU…");
            _factory = WhisperFactory.FromPath(_modelPath);
            StatusChanged?.Invoke("Whisper ready");
        }
        finally { _initialization.Release(); }
    }

    public async Task<string?> TranscribeAsync(byte[] wav, string language, bool skipIfBusy = false, string? prompt = null)
    {
        await EnsureReadyAsync();
        if (skipIfBusy)
        {
            if (!await _inference.WaitAsync(0)) return null;
        }
        else await _inference.WaitAsync();

        try
        {
            var builder = _factory!.CreateBuilder().WithLanguage(language);
            if (!string.IsNullOrWhiteSpace(prompt)) builder = builder.WithPrompt(prompt);
            using var processor = builder.Build();
            await using var audio = new MemoryStream(wav, writable: false);
            var text = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(audio)) text.Append(segment.Text);
            var cleaned = NoiseTokens.Replace(text.ToString(), " ");
            return ExtraSpaces.Replace(cleaned, " ").Trim();
        }
        finally { _inference.Release(); }
    }

    public void Dispose()
    {
        _factory?.Dispose();
        _inference.Dispose();
        _initialization.Dispose();
    }
}
