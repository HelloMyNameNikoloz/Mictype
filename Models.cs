using System.Windows.Automation;

namespace MicType;

public enum RewriteMode
{
    Literal,
    Clean,
    Polish,
    Smart
}

public enum WhisperModel
{
    SmallEnglish,
    MediumEnglish,
    LargeTurbo,
    Large
}

public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public RewriteMode Mode { get; set; } = RewriteMode.Literal;
    public string OllamaModel { get; set; } = "gpt-oss:20b";
    public bool UseOllama { get; set; } = false;
    public bool KeepOllamaWarm { get; set; } = true;
    public string Language { get; set; } = "en";
    public WhisperModel WhisperModel { get; set; } = WhisperModel.Large;
    // -1 uses the Windows wave mapper, so changes to the default input device are
    // picked up automatically. The name keeps explicit selections stable even
    // when Windows reorders the legacy WaveIn device indices.
    public int MicrophoneDeviceNumber { get; set; } = -1;
    public string MicrophoneDeviceName { get; set; } = "";
    public bool AutoFinishEnabled { get; set; } = false;
    public int SilenceMilliseconds { get; set; } = 900;
    public int HistoryLimit { get; set; } = 100;
}

public sealed class HistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string RawText { get; set; } = "";
    public string FinalText { get; set; } = "";
    public RewriteMode Mode { get; set; }
    public bool Inserted { get; set; }
    public string TargetApplication { get; set; } = "";

    public string DisplayText => FinalText.Length <= 90 ? FinalText : FinalText[..87] + "…";
}

public sealed record TargetContext(
    IntPtr WindowHandle,
    bool IsEditable,
    string ApplicationName,
    AutomationElement? FocusedElement = null);
