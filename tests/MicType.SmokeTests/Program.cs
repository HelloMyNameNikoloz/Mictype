using MicType;
using MicType.Services;
using Whisper.net.Ggml;

if (args.Length == 1 && args[0] == "--logic")
{
    var defaults = new AppSettings();
    Require(defaults.Mode == RewriteMode.Literal, "Literal must remain the default rewrite mode.");
    Require(defaults.WhisperModel == WhisperModel.Large, "Large v3 must remain the default recognition model.");

    var repaired = AppStorage.NormalizeSettings(new AppSettings
    {
        Mode = (RewriteMode)999,
        WhisperModel = (WhisperModel)999,
        Language = " ",
        OllamaModel = null!,
        MicrophoneDeviceName = null!,
        SilenceMilliseconds = int.MaxValue,
        HistoryLimit = -1
    });
    Require(repaired.Mode == RewriteMode.Literal, "Invalid rewrite settings must repair to Literal.");
    Require(repaired.WhisperModel == WhisperModel.Large, "Invalid recognition settings must repair to Large v3.");
    Require(repaired.Language == "auto" && repaired.OllamaModel == "gpt-oss:20b",
        "Blank model/language settings must repair to safe defaults.");
    Require(repaired.SilenceMilliseconds == 3000 && repaired.HistoryLimit == 1,
        "Persisted numeric settings must be clamped before use.");
    Require(AppStorage.NormalizeSettings(new AppSettings { Language = "en" }).Language == "auto",
        "The legacy forced-English setting must migrate to automatic detection.");

    var large = WhisperService.GetModelSpec(WhisperModel.Large);
    Require(large.Type == GgmlType.LargeV3, "Highest recognition mode must map to Whisper large-v3.");
    Require(large.File == "ggml-large-v3.bin", "Large v3 must use the correct model file.");
    var small = WhisperService.GetModelSpec(WhisperModel.Small);
    Require(small.Type == GgmlType.Small && small.File == "ggml-small.bin",
        "Small recognition mode must use the multilingual model.");
    Require(WhisperService.IsAutomaticLanguage(defaults.Language),
        "Automatic spoken-language detection must be enabled by default.");

    const string literalInput = "Keep [TODO] exactly; do not rewrite this.";
    using (var literalOllama = new OllamaService())
    {
        var literalOutput = await literalOllama.RewriteAsync(literalInput, RewriteMode.Literal, "model-does-not-need-to-exist");
        Require(literalOutput == literalInput, "Literal mode must bypass Ollama and preserve text byte-for-byte.");
    }

    var cleaned = WhisperService.CleanTranscript(" Keep [TODO] this [BLANK_AUDIO] exact. ");
    Require(cleaned == "Keep [TODO] this exact.", "Literal cleanup must preserve legitimate bracketed text.");
    Require(AudioRecorder.ResolveDeviceNumber(int.MaxValue, "missing-test-device") == -1,
        "A stale microphone selection must resolve to the Windows default.");

    Console.WriteLine("Logic checks passed: automatic language detection, Literal fidelity, multilingual models, transcript cleanup, microphone fallback.");
    return;
}

if (args.Length is 2 or 3 && args[0] == "--large")
{
    if (!File.Exists(args[1])) throw new FileNotFoundException("Large v3 test WAV was not found.", args[1]);
    var largeStorage = new AppStorage();
    using var largeWhisper = new WhisperService(largeStorage, WhisperModel.Large);
    await largeWhisper.EnsureReadyAsync();
    var largeTranscript = await largeWhisper.TranscribeAsync(
        await File.ReadAllBytesAsync(args[1]), "auto", bestQuality: true);
    Require(!string.IsNullOrWhiteSpace(largeTranscript), "Large v3 returned an empty transcript.");
    var verifiedTranscript = largeTranscript!;
    if (args.Length == 3)
        Require(verifiedTranscript.Contains(args[2], StringComparison.OrdinalIgnoreCase),
            $"Large v3 transcript did not contain expected {args[2]} language marker.");
    Console.WriteLine("Large v3 auto-language beam-search transcript: " + verifiedTranscript);
    return;
}

if (args.Length != 1 || !File.Exists(args[0]))
    throw new ArgumentException("Pass --logic, --large <wav>, or a 16-bit WAV file.");

var storage = new AppStorage();
using var whisper = new WhisperService(storage, WhisperModel.Small);
await whisper.EnsureReadyAsync();
var transcript = await whisper.TranscribeAsync(await File.ReadAllBytesAsync(args[0]), "auto");
if (string.IsNullOrWhiteSpace(transcript)) throw new InvalidOperationException("Whisper returned an empty transcript.");
Console.WriteLine("Whisper: " + transcript);

using var ollama = new OllamaService();
var polished = await ollama.RewriteAsync("so this is like the test and dont change what i mean", RewriteMode.Polish, "gpt-oss:20b");
if (string.IsNullOrWhiteSpace(polished)) throw new InvalidOperationException("Ollama returned an empty response.");
Console.WriteLine("Ollama: " + polished);

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
