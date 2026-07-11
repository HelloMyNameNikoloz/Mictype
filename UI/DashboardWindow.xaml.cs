using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using NAudio.Wave;

namespace MicType.UI;

public partial class DashboardWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ObservableCollection<HistoryEntry> _history;
    private readonly ICollectionView _historyView;
    private readonly string _dataPath;
    private readonly string _modelsPath;
    private bool _allowClose;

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
        InitializeComponent();

        ModeCombo.ItemsSource = Enum.GetValues<RewriteMode>();
        var microphones = Enumerable.Range(0, WaveIn.DeviceCount)
            .Select(i => new MicrophoneChoice(i, WaveIn.GetCapabilities(i).ProductName)).ToList();
        MicrophoneCombo.ItemsSource = microphones;
        LoadSettings();

        HistoryGrid.ItemsSource = _history;
        _historyView = CollectionViewSource.GetDefaultView(HistoryGrid.ItemsSource);
        DataPathText.Text = _dataPath;
        VersionText.Text = $"MicType {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"}";
        Closing += OnClosing;
    }

    public void ShowDashboard(bool history = false)
    {
        LoadSettings();
        if (history) MainTabs.SelectedItem = HistoryTab;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void SetReady(bool ready)
    {
        StatusText.Text = ready ? "Ready" : "Loading Whisper";
        StatusDot.Fill = new System.Windows.Media.SolidColorBrush(ready ? System.Windows.Media.Color.FromRgb(72, 213, 151) : System.Windows.Media.Color.FromRgb(240, 169, 74));
    }

    public void AllowClose() => _allowClose = true;

    private void LoadSettings()
    {
        EnabledCheck.IsChecked = _settings.Enabled;
        StartupCheck.IsChecked = _settings.StartWithWindows;
        ModeCombo.SelectedItem = _settings.Mode;
        OllamaCheck.IsChecked = _settings.UseOllama;
        WarmCheck.IsChecked = _settings.KeepOllamaWarm;
        WarmCheck.IsEnabled = _settings.UseOllama;
        SilenceSlider.Value = _settings.SilenceMilliseconds;
        MicrophoneCombo.SelectedValue = _settings.MicrophoneDeviceNumber;
        if (MicrophoneCombo.SelectedIndex < 0 && MicrophoneCombo.Items.Count > 0) MicrophoneCombo.SelectedIndex = 0;
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.Enabled = EnabledCheck.IsChecked == true;
        _settings.StartWithWindows = StartupCheck.IsChecked == true;
        _settings.Mode = ModeCombo.SelectedItem is RewriteMode mode ? mode : RewriteMode.Literal;
        _settings.UseOllama = OllamaCheck.IsChecked == true;
        _settings.KeepOllamaWarm = WarmCheck.IsChecked == true;
        _settings.SilenceMilliseconds = (int)SilenceSlider.Value;
        _settings.MicrophoneDeviceNumber = MicrophoneCombo.SelectedValue is int device ? device : 0;
        WarmCheck.IsEnabled = _settings.UseOllama;
        ApplyRequested?.Invoke();
        StatusText.Text = "Settings saved";
    }

    private void SilenceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SilenceLabel is not null) SilenceLabel.Text = $"Finish after {(int)e.NewValue} ms of silence";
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
    private void OnClosing(object? sender, CancelEventArgs e) { if (!_allowClose) { e.Cancel = true; Hide(); } }

    private sealed record MicrophoneChoice(int Number, string Name);
}
