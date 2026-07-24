using System.Text.Json;

namespace MicType.Services;

public sealed class AppStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MicType");
    public string Models => Path.Combine(Root, "models");
    private string SettingsPath => Path.Combine(Root, "settings.json");
    private string HistoryPath => Path.Combine(Root, "history.json");
    public string LogPath => Path.Combine(Root, "MicType.log");

    public AppStorage()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Models);
    }

    public AppSettings LoadSettings()
    {
        try
        {
            var settings = File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new AppSettings()
                : new AppSettings();
            return NormalizeSettings(settings);
        }
        catch { return new AppSettings(); }
    }

    public IReadOnlyList<HistoryEntry> LoadHistory()
    {
        try
        {
            var entries = File.Exists(HistoryPath)
                ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(HistoryPath), JsonOptions) ?? []
                : [];
            foreach (var entry in entries)
            {
                entry.RawText ??= "";
                entry.FinalText ??= "";
                entry.TargetApplication ??= "Unknown app";
                if (!Enum.IsDefined(entry.Mode)) entry.Mode = RewriteMode.Literal;
            }
            return entries;
        }
        catch { return []; }
    }

    public async Task SaveSettingsAsync(AppSettings settings)
    {
        await _gate.WaitAsync();
        try { await WriteJsonAtomicallyAsync(SettingsPath, settings); }
        finally { _gate.Release(); }
    }

    public async Task SaveHistoryAsync(IEnumerable<HistoryEntry> entries)
    {
        await _gate.WaitAsync();
        try { await WriteJsonAtomicallyAsync(HistoryPath, entries); }
        finally { _gate.Release(); }
    }

    private static async Task WriteJsonAtomicallyAsync<T>(string path, T value)
    {
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(value, JsonOptions));
        File.Move(temp, path, true);
    }

    internal static AppSettings NormalizeSettings(AppSettings settings)
    {
        settings.Mode = Enum.IsDefined(settings.Mode) ? settings.Mode : RewriteMode.Literal;
        settings.WhisperModel = Enum.IsDefined(settings.WhisperModel) ? settings.WhisperModel : WhisperModel.Large;
        // "en" was the old hidden default, not an explicit user choice (there is
        // no language selector). Migrate it to automatic spoken-language detection.
        settings.Language = string.IsNullOrWhiteSpace(settings.Language) ||
            string.Equals(settings.Language.Trim(), "en", StringComparison.OrdinalIgnoreCase)
            ? "auto"
            : settings.Language.Trim().ToLowerInvariant();
        settings.OllamaModel = string.IsNullOrWhiteSpace(settings.OllamaModel) ? "gpt-oss:20b" : settings.OllamaModel.Trim();
        settings.MicrophoneDeviceName ??= "";
        settings.SilenceMilliseconds = Math.Clamp(settings.SilenceMilliseconds, 500, 3000);
        settings.HistoryLimit = Math.Clamp(settings.HistoryLimit, 1, 1000);
        return settings;
    }

    public void Log(string message)
    {
        try { File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch { }
    }
}
