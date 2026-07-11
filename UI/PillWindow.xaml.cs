using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Point = System.Windows.Point;

namespace MicType.UI;

public partial class PillWindow : Window
{
    private string _currentText = "";
    private string _speech = ""; // live transcript tail; when present it wins over status text
    private IntPtr _targetWindow;
    public event Action<string>? CopyRequested;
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
            Left = topLeft.X + (bottomRight.X - topLeft.X - ActualWidth) / 2;
            Top = bottomRight.Y - ActualHeight - 26;
        }
        catch
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Bottom - ActualHeight - 26;
        }
    }

    public void BeginListening(bool hasTarget, bool autoFinish)
    {
        _speech = "";
        _currentText = "";
        CopyButton.Visibility = Visibility.Collapsed;
        SetState("Listening…", !hasTarget
            ? "No text field focused — result stays in history"
            : autoFinish ? "Win+H or Esc to finish · pauses may finish automatically" : "Win+H or Esc to finish", "#4A8CFF");
        Show();
        PositionAtBottom();
    }

    public void SetLiveText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        // The capsule is one line: show the most recent words.
        _speech = text.Length <= 46 ? text : "…" + text[^46..];
        LiveText.Text = _speech;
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
        if (string.IsNullOrEmpty(_speech)) LiveText.Text = title;
    }

    public void ShowResult(string final, bool inserted)
    {
        _currentText = final;
        if (inserted)
        {
            _speech = "";
            CopyButton.Visibility = Visibility.Collapsed;
            SetState("Inserted", "", "#3BC985");
        }
        else
        {
            SetLiveText(final);
            CopyButton.Visibility = Visibility.Visible;
            SetState("Not inserted", "No editable text field was focused — copy it instead", "#F0A94A");
        }
        Show();
        PositionAtBottom();
    }

    public void SetError(string message)
    {
        _speech = "";
        LiveText.Text = message;
        Shell.ToolTip = message;
        StateDot.Fill = Brush("#E65B68");
        CopyButton.Visibility = string.IsNullOrEmpty(_currentText) ? Visibility.Collapsed : Visibility.Visible;
        Show();
        PositionAtBottom();
    }

    private static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
    private void CopyButton_Click(object sender, RoutedEventArgs e) { if (!string.IsNullOrEmpty(_currentText)) CopyRequested?.Invoke(_currentText); }
}
