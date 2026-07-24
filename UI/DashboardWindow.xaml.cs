using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using MicType.Services;

namespace MicType.UI;

public partial class DashboardWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ObservableCollection<HistoryEntry> _history;
    private readonly ICollectionView _historyView;
    private readonly string _dataPath;
    private readonly string _modelsPath;
    private readonly DispatcherTimer _applyTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
    private bool _allowClose;
    private bool _loadingSettings;
    private bool _microphoneSelectionChanged;

    public event Action? ApplyRequested;
    public event Action<HistoryEntry>? CopyRequested;
    public event Action<HistoryEntry>? DeleteRequested;
    public event Action? ClearRequested;

    public DashboardWindow(AppSettings settings, ObservableCollection<HistoryEntry> history, string dataPath, string modelsPath)
    {
        _settings = settings;
        _history = history;
        _dataPath = dataPath;
        _modelsPath = modelsPath;
        _loadingSettings = true;
        InitializeComponent();

        ModeCombo.ItemsSource = Enum.GetValues<RewriteMode>();
        ModelCombo.ItemsSource = new[]
        {
            new ModelChoice(WhisperModel.Small, "Small — fastest, multilingual"),
            new ModelChoice(WhisperModel.Medium, "Medium — better, multilingual"),
            new ModelChoice(WhisperModel.LargeTurbo, "Large Turbo — great, quick"),
            new ModelChoice(WhisperModel.Large, "Large v3 — maximum accuracy")
        };
        RefreshMicrophones();
        LoadSettings();
        _applyTimer.Tick += (_, _) =>
        {
            _applyTimer.Stop();
            CaptureSettings();
            ApplyRequested?.Invoke();
        };
        EnabledCheck.Click += (_, _) => ScheduleApply();
        StartupCheck.Click += (_, _) => ScheduleApply();
        WarmCheck.Click += (_, _) => ScheduleApply();
        ModeCombo.SelectionChanged += (_, _) => ScheduleApply();
        ModelCombo.SelectionChanged += (_, _) => ScheduleApply();
        MicrophoneCombo.SelectionChanged += (_, _) =>
        {
            if (_loadingSettings) return;
            _microphoneSelectionChanged = true;
            ScheduleApply();
        };
        _loadingSettings = false;

        HistoryGrid.ItemsSource = _history;
        _historyView = CollectionViewSource.GetDefaultView(HistoryGrid.ItemsSource);
        DataPathText.Text = _dataPath;
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        VersionText.Text = $"MicType {version}";
        SidebarVersion.Text = $"Version {version}";
        Closing += OnClosing;
        SourceInitialized += (_, _) => ApplyWindowAppearance();
    }

    public void ShowDashboard(bool history = false)
    {
        RefreshMicrophones();
        LoadSettings();
        SelectSection(history ? "History" : "General");
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        if (!history) _ = Dispatcher.BeginInvoke(GeneralScroll.ScrollToTop, DispatcherPriority.Loaded);
    }

    public void SetReady(bool ready)
    {
        StatusText.Text = ready ? "Ready" : "Loading Whisper";
        StatusDot.Fill = new System.Windows.Media.SolidColorBrush(ready ? System.Windows.Media.Color.FromRgb(72, 213, 151) : System.Windows.Media.Color.FromRgb(240, 169, 74));
    }

    public void AllowClose() => _allowClose = true;

    private void LoadSettings()
    {
        _loadingSettings = true;
        EnabledCheck.IsChecked = _settings.Enabled;
        StartupCheck.IsChecked = _settings.StartWithWindows;
        ModeCombo.SelectedItem = _settings.Mode;
        ModelCombo.SelectedValue = _settings.WhisperModel;
        OllamaCheck.IsChecked = _settings.UseOllama;
        WarmCheck.IsChecked = _settings.KeepOllamaWarm;
        WarmCheck.IsEnabled = _settings.UseOllama;
        AutoFinishCheck.IsChecked = _settings.AutoFinishEnabled;
        SilenceSlider.Value = _settings.SilenceMilliseconds;
        SilenceSlider.IsEnabled = _settings.AutoFinishEnabled;
        MicrophoneCombo.SelectedValue = AudioRecorder.ResolveDeviceNumber(
            _settings.MicrophoneDeviceNumber,
            _settings.MicrophoneDeviceName);
        if (MicrophoneCombo.SelectedIndex < 0) MicrophoneCombo.SelectedValue = -1;
        _microphoneSelectionChanged = false;
        _loadingSettings = false;
    }

    private void CaptureSettings()
    {
        _settings.Enabled = EnabledCheck.IsChecked == true;
        _settings.StartWithWindows = StartupCheck.IsChecked == true;
        _settings.Mode = ModeCombo.SelectedItem is RewriteMode mode ? mode : RewriteMode.Literal;
        _settings.WhisperModel = ModelCombo.SelectedValue is WhisperModel model ? model : WhisperModel.Large;
        _settings.UseOllama = OllamaCheck.IsChecked == true;
        _settings.KeepOllamaWarm = WarmCheck.IsChecked == true;
        _settings.AutoFinishEnabled = AutoFinishCheck.IsChecked == true;
        _settings.SilenceMilliseconds = (int)SilenceSlider.Value;
        if (_microphoneSelectionChanged && MicrophoneCombo.SelectedItem is MicrophoneChoice microphone)
        {
            _settings.MicrophoneDeviceNumber = microphone.Number;
            _settings.MicrophoneDeviceName = microphone.IsSystemDefault ? "" : microphone.Name;
            _microphoneSelectionChanged = false;
        }
        WarmCheck.IsEnabled = _settings.UseOllama;
        SilenceSlider.IsEnabled = _settings.AutoFinishEnabled;
    }

    private void ScheduleApply()
    {
        if (_loadingSettings) return;
        CaptureSettings();
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private void RefreshMicrophones()
    {
        var wasLoading = _loadingSettings;
        _loadingSettings = true;
        var microphones = new List<MicrophoneChoice>
        {
            new(-1, "Windows default microphone (recommended)", true)
        };
        microphones.AddRange(AudioRecorder.GetInputDevices()
            .Select(device => new MicrophoneChoice(device.Number, device.Name, false)));
        MicrophoneCombo.ItemsSource = microphones;
        _loadingSettings = wasLoading;
    }

    private void SilenceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SilenceLabel is not null) SilenceLabel.Text = $"{(int)e.NewValue} ms";
        ScheduleApply();
    }

    private void AutoFinishCheck_Click(object sender, RoutedEventArgs e)
    {
        SilenceSlider.IsEnabled = AutoFinishCheck.IsChecked == true;
        ScheduleApply();
    }

    private void OllamaCheck_Click(object sender, RoutedEventArgs e)
    {
        WarmCheck.IsEnabled = OllamaCheck.IsChecked == true;
        ScheduleApply();
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        SelectSection(sender == HistoryNav ? "History" : sender == HelpNav ? "Help" : "General");
    }

    private void SelectSection(string section)
    {
        GeneralPanel.Visibility = section == "General" ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Visibility = section == "History" ? Visibility.Visible : Visibility.Collapsed;
        HelpPanel.Visibility = section == "Help" ? Visibility.Visible : Visibility.Collapsed;
        GeneralNav.IsChecked = section == "General";
        HistoryNav.IsChecked = section == "History";
        HelpNav.IsChecked = section == "Help";
    }

    private void HistorySearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_historyView is null) return;
        var query = HistorySearch.Text.Trim();
        _historyView.Filter = item => item is HistoryEntry entry && (query.Length == 0 ||
            entry.FinalText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.TargetApplication.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void CopyHistory_Click(object sender, RoutedEventArgs e) { if (HistoryGrid.SelectedItem is HistoryEntry entry) CopyRequested?.Invoke(entry); }
    private void DeleteHistory_Click(object sender, RoutedEventArgs e) { if (HistoryGrid.SelectedItem is HistoryEntry entry) DeleteRequested?.Invoke(entry); }
    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count > 0 && System.Windows.MessageBox.Show(this, "Delete all dictation history?", "MicType", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            ClearRequested?.Invoke();
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => OpenFolder(_dataPath);
    private void OpenModels_Click(object sender, RoutedEventArgs e) => OpenFolder(_modelsPath);
    private static void OpenFolder(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void WindowClose_Click(object sender, RoutedEventArgs e) => Close();
    private void OnClosing(object? sender, CancelEventArgs e) { if (!_allowClose) { e.Cancel = true; Hide(); } }

    private void ApplyWindowAppearance()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var dark = 1;
        var round = 2;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private sealed record MicrophoneChoice(int Number, string Name, bool IsSystemDefault)
    {
        public override string ToString() => Name;
    }

    private sealed record ModelChoice(WhisperModel Value, string Label)
    {
        public override string ToString() => Label;
    }
}
