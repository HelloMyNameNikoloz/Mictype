using MicType;
using MicType.Services;

if (args.Length != 1 || !File.Exists(args[0]))
    throw new ArgumentException("Pass a 16-bit WAV file as the only argument.");

var storage = new AppStorage();
using var whisper = new WhisperService(storage, WhisperModel.SmallEnglish);
await whisper.EnsureReadyAsync();
var transcript = await whisper.TranscribeAsync(await File.ReadAllBytesAsync(args[0]), "en");
if (string.IsNullOrWhiteSpace(transcript)) throw new InvalidOperationException("Whisper returned an empty transcript.");
Console.WriteLine("Whisper: " + transcript);

using var ollama = new OllamaService();
var polished = await ollama.RewriteAsync("so this is like the test and dont change what i mean", RewriteMode.Polish, "gpt-oss:20b");
if (string.IsNullOrWhiteSpace(polished)) throw new InvalidOperationException("Ollama returned an empty response.");
Console.WriteLine("Ollama: " + polished);
