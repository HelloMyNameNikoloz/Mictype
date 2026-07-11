using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MicType.UI;

public partial class PillWindow : Window
{
    private string _currentText = "";
    public event Action<HistoryEntry>? HistorySelected;
    public event Action<string>? CopyRequested;
    public event Action? HideRequested;

    public PillWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionAtBottom();
    }

    public void PositionAtBottom()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 28;
    }

    public void SetHistory(IEnumerable<HistoryEntry> history)
    {
        HistoryCombo.ItemsSource = history.Take(12).ToList();
        HistoryCombo.Text = history.Any() ? "Recent dictations…" : "No dictation history yet";
    }

    public void BeginListening(RewriteMode mode, bool hasTarget, bool autoFinish)
    {
        ModeText.Text = mode.ToString().ToUpperInvariant();
        StateTitle.Text = "Listening";
        StateSubtitle.Text = !hasTarget
            ? "No text field focused — result will stay in history"
            : autoFinish ? "Esc to finish · pauses may finish automatically" : "Esc to finish · take as long as you need";
        StateDot.Background = Brush("#4A8CFF");
        LiveText.Text = "Start speaking…";
        ResultPanel.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        _currentText = "";
        Show();
        PositionAtBottom();
    }

    public void SetLiveText(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) LiveText.Text = text;
    }

    public void SetLevel(float level)
    {
        var bars = new[] { Bar1, Bar2, Bar3, Bar4, Bar5, Bar6 };
        var factors = new[] { .55, .8, 1.0, .7, .48, .88 };
        for (var i = 0; i < bars.Length; i++) bars[i].Height = 5 + 23 * Math.Clamp(level * factors[i], 0, 1);
    }

    public void SetState(string title, string subtitle, string color)
    {
        StateTitle.Text = title;
        StateSubtitle.Text = subtitle;
        StateDot.Background = Brush(color);
    }

    public void ShowResult(string raw, string final, bool inserted)
    {
        _currentText = final;
        LiveText.Text = inserted ? "Inserted into the active field" : "Saved — choose it from history or copy it";
        RawText.Text = raw;
        FinalText.Text = final;
        ResultPanel.Visibility = Visibility.Visible;
        CopyButton.Visibility = Visibility.Visible;
        SetState(inserted ? "Done" : "Not inserted", inserted ? "Text pasted successfully" : "No editable text field was selected", inserted ? "#3BC985" : "#F0A94A");
        PositionAtBottom();
    }

    public void SetError(string message)
    {
        LiveText.Text = message;
        SetState("MicType needs attention", "Open the tray menu for controls", "#E65B68");
        CopyButton.Visibility = string.IsNullOrEmpty(_currentText) ? Visibility.Collapsed : Visibility.Visible;
        Show();
        PositionAtBottom();
    }

    private static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private void CopyButton_Click(object sender, RoutedEventArgs e) { if (!string.IsNullOrEmpty(_currentText)) CopyRequested?.Invoke(_currentText); }
    private void HistoryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryCombo.SelectedItem is HistoryEntry entry)
        {
            HistorySelected?.Invoke(entry);
            HistoryCombo.SelectedIndex = -1;
        }
    }
}
