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
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new AppSettings()
                : new AppSettings();
        }
        catch { return new AppSettings(); }
    }

    public IReadOnlyList<HistoryEntry> LoadHistory()
    {
        try
        {
            return File.Exists(HistoryPath)
                ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(HistoryPath), JsonOptions) ?? []
                : [];
        }
        catch { return []; }
    }

    public async Task SaveSettingsAsync(AppSettings settings)
    {
        await _gate.WaitAsync();
        try { await File.WriteAllTextAsync(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions)); }
        finally { _gate.Release(); }
    }

    public async Task SaveHistoryAsync(IEnumerable<HistoryEntry> entries)
    {
        await _gate.WaitAsync();
        try { await File.WriteAllTextAsync(HistoryPath, JsonSerializer.Serialize(entries, JsonOptions)); }
        finally { _gate.Release(); }
    }

    public void Log(string message)
    {
        try { File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch { }
    }
}
