using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Point = System.Windows.Point;

namespace MicType.UI;

public partial class PillWindow : Window
{
    private string _currentText = "";
    private IntPtr _targetWindow;
    public event Func<string, Task<bool>>? CopyRequested;
    public event Action? HideRequested;

    public PillWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionAtBottom();
        SizeChanged += (_, _) => { if (IsVisible) PositionAtBottom(); };
    }

    public void SetTargetWindow(IntPtr handle) => _targetWindow = handle;

    public void PositionAtBottom()
    {
        try
        {
            // Follow the monitor holding the target text field (or the cursor when there is none).
            var screen = _targetWindow != IntPtr.Zero
                ? Forms.Screen.FromHandle(_targetWindow)
                : Forms.Screen.FromPoint(Forms.Cursor.Position);
            var area = screen.WorkingArea;
            var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
            var topLeft = transform?.Transform(new Point(area.Left, area.Top)) ?? new Point(area.Left, area.Top);
            var bottomRight = transform?.Transform(new Point(area.Right, area.Bottom)) ?? new Point(area.Right, area.Bottom);
            // Grow for as long as the active monitor allows. Scrolling is only
            // introduced when the transcript would otherwise leave the screen.
            TranscriptScroll.MaxHeight = Math.Max(160, bottomRight.Y - topLeft.Y - 130);
            Left = topLeft.X + (bottomRight.X - topLeft.X - ActualWidth) / 2;
            Top = bottomRight.Y - ActualHeight - 26;
        }
        catch
        {
            var area = SystemParameters.WorkArea;
            TranscriptScroll.MaxHeight = Math.Max(160, area.Height - 130);
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Bottom - ActualHeight - 26;
        }
    }

    public void BeginListening(bool hasTarget, bool autoFinish)
    {
        _currentText = "";
        LiveText.Text = "";
        TranscriptScroll.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        SetState("Listening…", !hasTarget
            ? "Select a text field before finishing — otherwise the result is copied"
            : autoFinish ? "Win+H or Esc to finish · pauses may finish automatically" : "Win+H or Esc to finish", "#4A8CFF");
        Show();
        PositionAtBottom();
    }

    public void SetLiveText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        LiveText.Text = text;
        TranscriptScroll.Visibility = Visibility.Visible;
        _ = Dispatcher.BeginInvoke(() => TranscriptScroll.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void SetLevel(float level)
    {
        var bars = new[] { Bar1, Bar2, Bar3, Bar4 };
        var factors = new[] { .55, .9, 1.0, .7 };
        for (var i = 0; i < bars.Length; i++) bars[i].Height = 3 + 11 * Math.Clamp(level * factors[i], 0, 1);
    }

    public void SetState(string title, string subtitle, string color)
    {
        StateDot.Fill = Brush(color);
        Shell.ToolTip = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle;
        StatusText.Text = title;
    }

    public void ShowResult(string final, bool inserted, bool copiedToClipboard, bool pasteVerified)
    {
        _currentText = final;
        SetLiveText(final);
        if (inserted)
        {
            CopyButton.Visibility = Visibility.Collapsed;
            SetState(pasteVerified ? "Inserted" : "Pasted · clipboard ready",
                pasteVerified ? "" : "Paste was sent; the text also remains in your clipboard",
                "#3BC985");
        }
        else if (copiedToClipboard)
        {
            CopyButton.Visibility = Visibility.Collapsed;
            SetState("Copied — press Ctrl+V", "No editable field was detected; the text is ready to paste", "#F0A94A");
        }
        else
        {
            CopyButton.Visibility = Visibility.Visible;
            SetState("Copy needed", "Automatic clipboard access failed — click Copy", "#E65B68");
        }
        Show();
        PositionAtBottom();
    }

    public void SetError(string message)
    {
        StatusText.Text = "Error";
        LiveText.Text = message;
        TranscriptScroll.Visibility = Visibility.Visible;
        Shell.ToolTip = message;
        StateDot.Fill = Brush("#E65B68");
        CopyButton.Visibility = string.IsNullOrEmpty(_currentText) ? Visibility.Collapsed : Visibility.Visible;
        Show();
        PositionAtBottom();
    }

    private static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentText) || CopyRequested is null) return;
        CopyButton.IsEnabled = false;
        try
        {
            var copied = await CopyRequested(_currentText);
            CopyButton.Visibility = copied ? Visibility.Collapsed : Visibility.Visible;
            SetState(copied ? "Copied — press Ctrl+V" : "Copy failed — try again",
                copied ? "The text is ready to paste" : "Another app is blocking clipboard access",
                copied ? "#3BC985" : "#E65B68");
        }
        finally { CopyButton.IsEnabled = true; }
    }
}
