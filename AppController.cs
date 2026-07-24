using System.Collections.ObjectModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MicType.Services;
using MicType.UI;
using Forms = System.Windows.Forms;

namespace MicType;

public sealed class AppController : IDisposable
{
    private readonly AppStorage _storage = new();
    private readonly AppSettings _settings;
    private readonly ObservableCollection<HistoryEntry> _history;
    private readonly KeyboardHook _keyboard = new();
    private readonly AudioRecorder _recorder = new();
    private readonly WhisperService _whisper;
    private readonly OllamaService _ollama = new();
    private readonly TextInsertionService _inserter = new();
    private readonly PillWindow _pill = new();
    private DashboardWindow? _dashboard;
    private readonly Forms.NotifyIcon _tray = new();
    private Icon? _trayIcon;
    private IntPtr _trayIconHandle;
    private readonly DispatcherTimer _partialTimer = new() { Interval = TimeSpan.FromMilliseconds(1400) };
    private TargetContext? _target;
    private bool _processing;
    private bool _disposed;

    // Long dictations are transcribed incrementally: finished stretches of audio are cut at
    // pauses, transcribed once in the background, and appended to _committed. Only the short
    // tail still being spoken is ever retranscribed, so a 30-minute dictation stays cheap
    // while still producing a single history entry at the end.
    private const int ChunkMinSeconds = 20;
    private const int ChunkMaxSeconds = 45;
    private readonly System.Text.StringBuilder _committed = new();
    private readonly object _textSync = new();
    private Task _chunkChain = Task.CompletedTask;
    private long _dictationGeneration;
    private int _partialUpdateRunning;

    public AppController()
    {
        _settings = _storage.LoadSettings();
        _history = new ObservableCollection<HistoryEntry>(_storage.LoadHistory().OrderByDescending(x => x.CreatedAt));
        _whisper = new WhisperService(_storage, _settings.WhisperModel);
    }

    public void Log(string message) => _storage.Log(message);

    public void Start(bool openDashboard = false)
    {
        BuildTrayMenu();
        _trayIcon = CreateTrayIcon();
        _tray.Icon = _trayIcon;
        _tray.Text = "MicType — local smart dictation";
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => Application.Current.Dispatcher.BeginInvoke(OpenDashboard);

        _keyboard.Enabled = _settings.Enabled;
        _keyboard.WinHPressed += () => Application.Current.Dispatcher.BeginInvoke(ToggleDictation);
        _keyboard.EscapePressed += () => Application.Current.Dispatcher.BeginInvoke(() => _ = StopDictationAsync());
        _keyboard.Install();
        _recorder.SilenceMilliseconds = _settings.SilenceMilliseconds;
        _recorder.AutoFinishEnabled = _settings.AutoFinishEnabled;
        NormalizeLegacyMicrophoneSetting();
        ConfigureRecorderDevice();
        _recorder.LevelChanged += level => Application.Current.Dispatcher.BeginInvoke(() => _pill.SetLevel(level));
        _recorder.SilenceReached += () => Application.Current.Dispatcher.BeginInvoke(() => _ = StopDictationAsync());
        _whisper.StatusChanged += status =>
        {
            _storage.Log(status);
            _ = Application.Current.Dispatcher.BeginInvoke(() =>
            {
                _pill.SetState(status, "First setup can take a moment", "#8B6FE8");
                _dashboard?.SetReady(status == "Whisper ready");
            });
        };
        _partialTimer.Tick += async (_, _) =>
        {
            try { await UpdatePartialAsync(); }
            catch (Exception ex) { _storage.Log("Partial update failed: " + ex); }
        };
        _pill.HideRequested += () =>
        {
            // X while recording means "cancel", not "keep recording invisibly".
            if (_recorder.IsRecording) CancelDictation();
            else _pill.Hide();
        };
        _pill.CopyRequested += text => _inserter.CopyAsync(text);
        Application.Current.MainWindow = _pill;

        StartupService.SetEnabled(_settings.StartWithWindows);
        _ = _storage.SaveSettingsAsync(_settings);
        _ = Task.Run(async () =>
        {
            try
            {
                await _whisper.EnsureReadyAsync();
                if (_settings.UseOllama && _settings.Mode != RewriteMode.Literal && _settings.KeepOllamaWarm)
                {
                    _storage.Log("Warming Ollama model…");
                    await _ollama.WarmAsync(_settings.OllamaModel);
                    _storage.Log("Ollama warm");
                }
            }
            catch (Exception ex)
            {
                _storage.Log("Whisper setup failed: " + ex);
                _ = Application.Current.Dispatcher.BeginInvoke(() => _pill.SetError("Whisper setup failed: " + ex.Message));
            }
        });
        if (openDashboard) OpenDashboard();
    }

    public void OpenDashboard(bool history = false)
    {
        if (_dashboard is null)
        {
            _dashboard = new DashboardWindow(_settings, _history, _storage.Root, _storage.Models);
            _dashboard.ApplyRequested += () => _ = ApplyDashboardSettingsAsync();
            _dashboard.CopyRequested += entry => _inserter.Copy(entry.FinalText);
            _dashboard.DeleteRequested += entry =>
            {
                _history.Remove(entry);
                _ = _storage.SaveHistoryAsync(_history);
            };
            _dashboard.ClearRequested += () =>
            {
                _history.Clear();
                _ = _storage.SaveHistoryAsync(_history);
            };
        }
        _dashboard.SetReady(_whisper.IsReady);
        _dashboard.ShowDashboard(history);
    }

    private async Task ApplyDashboardSettingsAsync()
    {
        _keyboard.Enabled = _settings.Enabled;
        _recorder.SilenceMilliseconds = _settings.SilenceMilliseconds;
        _recorder.AutoFinishEnabled = _settings.AutoFinishEnabled;
        ConfigureRecorderDevice();
        StartupService.SetEnabled(_settings.StartWithWindows);
        _whisper.SetModel(_settings.WhisperModel);
        _ = Task.Run(async () =>
        {
            try { await _whisper.EnsureReadyAsync(); }
            catch (Exception ex)
            {
                _storage.Log("Whisper model load failed: " + ex);
                _ = Application.Current.Dispatcher.BeginInvoke(() => _pill.SetError("Whisper model load failed: " + ex.Message));
            }
        });
        await _storage.SaveSettingsAsync(_settings);
        if (!_settings.UseOllama || _settings.Mode == RewriteMode.Literal)
            await _ollama.UnloadAsync(_settings.OllamaModel);
        else if (_settings.KeepOllamaWarm)
            await _ollama.WarmAsync(_settings.OllamaModel);
        BuildTrayMenu();
    }

    private void ToggleDictation()
    {
        _storage.Log("Win+H intercepted");
        if (!_settings.Enabled) return;
        if (_recorder.IsRecording)
        {
            _ = StopDictationAsync(); // Win+H toggles: second press finishes the dictation
            return;
        }
        if (_processing)
        {
            // Still transcribing or inserting the previous dictation — surface that
            // instead of eating the key press.
            _pill.Show();
            _pill.PositionAtBottom();
            return;
        }
        StartDictation();
    }

    private void StartDictation()
    {
        Interlocked.Increment(ref _dictationGeneration);
        _target = _inserter.CaptureTarget();
        lock (_textSync) _committed.Clear();
        _chunkChain = Task.CompletedTask;
        _pill.SetTargetWindow(_target.WindowHandle);
        _pill.BeginListening(_target.IsEditable, _settings.AutoFinishEnabled);
        try
        {
            // Resolve on every recording. Windows can reorder WaveIn indices or
            // change the default device while MicType keeps running.
            ConfigureRecorderDevice();
            _recorder.Start();
            _keyboard.CaptureEscape = true;
            var fallback = _recorder.ActiveDeviceNumber != _recorder.DeviceNumber
                ? $"; fallbackFrom={AudioRecorder.DescribeDevice(_recorder.DeviceNumber)}"
                : "";
            _storage.Log($"Recording started; microphone={AudioRecorder.DescribeDevice(_recorder.ActiveDeviceNumber)}{fallback}; target={_target.ApplicationName}; editable={_target.IsEditable}");
            _partialTimer.Start();
        }
        catch (Exception ex)
        {
            _keyboard.CaptureEscape = false;
            _partialTimer.Stop();
            _storage.Log("Microphone start failed: " + ex);
            _pill.SetError("Microphone could not start: " + ex.Message);
        }
    }

    private void ConfigureRecorderDevice()
    {
        _recorder.DeviceNumber = AudioRecorder.ResolveDeviceNumber(
            _settings.MicrophoneDeviceNumber,
            _settings.MicrophoneDeviceName);
    }

    private void NormalizeLegacyMicrophoneSetting()
    {
        // Older settings stored only a volatile WaveIn index. Preserve it when
        // it still exists, otherwise migrate the broken selection to Windows'
        // default mapper. New explicit choices also persist their product name.
        if (!string.IsNullOrWhiteSpace(_settings.MicrophoneDeviceName)) return;
        var devices = AudioRecorder.GetInputDevices();
        var legacy = devices.FirstOrDefault(device => device.Number == _settings.MicrophoneDeviceNumber);
        if (legacy is not null)
            _settings.MicrophoneDeviceName = legacy.Name;
        else
            _settings.MicrophoneDeviceNumber = -1;
    }

    private void CancelDictation()
    {
        if (!_recorder.IsRecording) return;
        // Any chunk already in flight belongs to the cancelled session and must
        // never append into a dictation started immediately afterwards.
        Interlocked.Increment(ref _dictationGeneration);
        _partialTimer.Stop();
        _recorder.Stop();
        _keyboard.CaptureEscape = false;
        _storage.Log("Recording cancelled");
        _pill.Hide();
    }

    private async Task UpdatePartialAsync()
    {
        if (Interlocked.Exchange(ref _partialUpdateRunning, 1) != 0) return;
        try
        {
            if (!_recorder.IsRecording || _recorder.Duration.TotalSeconds < 1) return;
            var generation = Volatile.Read(ref _dictationGeneration);
            var chunk = _recorder.TryTakeChunkWav(ChunkMinSeconds, ChunkMaxSeconds);
            if (chunk is not null) QueueChunk(chunk, generation);
            if (_recorder.UncommittedDuration.TotalSeconds < 1)
            {
                _pill.SetLiveText(CommittedText());
                return;
            }

            // Large v3 previews can take longer than the timer interval. Do not
            // allocate another WAV or queue redundant work while Whisper is busy.
            if (_whisper.IsInferenceBusy) return;

            var wav = _recorder.SnapshotWav();
            var partial = await Task.Run(() => _whisper.TranscribeAsync(wav, _settings.Language, true, PromptTail()));
            if (!_recorder.IsRecording || generation != Volatile.Read(ref _dictationGeneration)) return;
            if (!string.IsNullOrWhiteSpace(partial)) _pill.SetLiveText(Combine(CommittedText(), partial));
        }
        catch (Exception ex) { _storage.Log("Live preview failed: " + ex); }
        finally { Volatile.Write(ref _partialUpdateRunning, 0); }
    }

    private void QueueChunk(byte[] wav, long generation)
    {
        var previous = _chunkChain;
        _chunkChain = Task.Run(async () =>
        {
            try { await previous; }
            catch (Exception ex) { _storage.Log("Previous chunk failed: " + ex); }
            if (generation != Volatile.Read(ref _dictationGeneration)) return;
            try
            {
                var text = await _whisper.TranscribeAsync(wav, _settings.Language, false, PromptTail(), bestQuality: true);
                if (generation == Volatile.Read(ref _dictationGeneration) && !string.IsNullOrWhiteSpace(text))
                    lock (_textSync)
                    {
                        if (generation != Volatile.Read(ref _dictationGeneration)) return;
                        if (_committed.Length > 0) _committed.Append(' ');
                        _committed.Append(text.Trim());
                    }
            }
            catch (Exception ex) { _storage.Log("Chunk transcription failed: " + ex); }
        });
    }

    private string CommittedText() { lock (_textSync) return _committed.ToString(); }

    private string? PromptTail()
    {
        var text = CommittedText();
        return text.Length == 0 ? null : text.Length <= 200 ? text : text[^200..];
    }

    private static string Combine(string committed, string tail) =>
        string.IsNullOrWhiteSpace(committed) ? tail.Trim()
        : string.IsNullOrWhiteSpace(tail) ? committed
        : committed + " " + tail.Trim();

    private async Task StopDictationAsync()
    {
        if (_processing || !_recorder.IsRecording) return;
        _processing = true;
        _keyboard.CaptureEscape = false;
        _partialTimer.Stop();
        var wav = _recorder.Stop();
        // The field focused when speaking finishes is authoritative. This also
        // preserves its UI Automation element while transcription is running.
        var deliveryTarget = _inserter.CaptureTarget();
        _pill.SetTargetWindow(deliveryTarget.WindowHandle);
        _storage.Log("Recording stopped; finishing transcription");
        try
        {
            _pill.SetState("Transcribing", "Turning speech into text…", "#8B6FE8");
            await _chunkChain; // every background chunk is committed, in order
            var raw = CommittedText();
            if (wav.LongLength - 44 >= 32000 / 3) // tail holds at least ~⅓ second of audio
            {
                var tail = await Task.Run(() => _whisper.TranscribeAsync(wav, _settings.Language, false, PromptTail(), bestQuality: true));
                raw = Combine(raw, tail ?? "");
            }
            if (string.IsNullOrWhiteSpace(raw))
            {
                _pill.SetError("I couldn't hear enough speech to transcribe.");
                return;
            }
            _pill.SetLiveText(raw);
            var final = raw;
            if (_settings.UseOllama && _settings.Mode != RewriteMode.Literal)
            {
                _pill.SetState(_settings.Mode == RewriteMode.Polish ? "Polishing" : "Refining", "Preserving what you meant…", "#F0A94A");
                final = await _ollama.RewriteAsync(raw, _settings.Mode, _settings.OllamaModel, _settings.KeepOllamaWarm);
            }

            var delivery = await _inserter.DeliverAsync(deliveryTarget, final);
            var entry = new HistoryEntry
            {
                RawText = raw, FinalText = final, Mode = _settings.Mode, Inserted = delivery.Inserted,
                TargetApplication = deliveryTarget.ApplicationName
            };
            _history.Insert(0, entry);
            while (_history.Count > _settings.HistoryLimit) _history.RemoveAt(_history.Count - 1);
            await _storage.SaveHistoryAsync(_history);
            _storage.Log($"Text delivery; inserted={delivery.Inserted}; pasteVerified={delivery.PasteVerified}; clipboardFallback={delivery.CopiedToClipboard}; target={deliveryTarget.ApplicationName}; editable={deliveryTarget.IsEditable}");
            _pill.ShowResult(final, delivery.Inserted, delivery.CopiedToClipboard, delivery.PasteVerified);
            if (delivery.Inserted) { await Task.Delay(1500); _pill.Hide(); }
        }
        catch (Exception ex) { _storage.Log("Dictation failed: " + ex); _pill.SetError(ex.Message); }
        finally { _processing = false; }
    }

    private void BuildTrayMenu()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(new Forms.ToolStripMenuItem("Open MicType", null, (_, _) => Application.Current.Dispatcher.BeginInvoke(() => OpenDashboard())) { Font = new Font("Segoe UI", 9f, System.Drawing.FontStyle.Bold) });
        menu.Items.Add(new Forms.ToolStripMenuItem("Open history", null, (_, _) => Application.Current.Dispatcher.BeginInvoke(() => OpenDashboard(true))));
        menu.Items.Add(new Forms.ToolStripSeparator());
        var enabled = new Forms.ToolStripMenuItem("Enabled") { Checked = _settings.Enabled, CheckOnClick = false };
        enabled.Click += async (_, _) =>
        {
            _settings.Enabled = !_settings.Enabled;
            _keyboard.Enabled = _settings.Enabled;
            enabled.Checked = _settings.Enabled;
            await _storage.SaveSettingsAsync(_settings);
        };
        menu.Items.Add(enabled);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var useOllama = new Forms.ToolStripMenuItem("Use Ollama refinement") { Checked = _settings.UseOllama };
        menu.Items.Add(useOllama);

        var modes = new Forms.ToolStripMenuItem("Rewrite mode");
        foreach (var mode in Enum.GetValues<RewriteMode>())
        {
            var item = new Forms.ToolStripMenuItem(ModeLabel(mode)) { Tag = mode, Checked = mode == _settings.Mode };
            item.Click += async (_, _) =>
            {
                _settings.Mode = (RewriteMode)item.Tag!;
                foreach (Forms.ToolStripMenuItem sibling in modes.DropDownItems.OfType<Forms.ToolStripMenuItem>()) sibling.Checked = ReferenceEquals(sibling, item);
                await _storage.SaveSettingsAsync(_settings);
                if (_settings.Mode == RewriteMode.Literal) await _ollama.UnloadAsync(_settings.OllamaModel);
                else if (_settings.UseOllama && _settings.KeepOllamaWarm) await _ollama.WarmAsync(_settings.OllamaModel);
            };
            modes.DropDownItems.Add(item);
        }
        menu.Items.Add(modes);

        var startup = new Forms.ToolStripMenuItem("Start with Windows") { Checked = _settings.StartWithWindows };
        startup.Click += async (_, _) =>
        {
            _settings.StartWithWindows = !_settings.StartWithWindows;
            startup.Checked = _settings.StartWithWindows;
            StartupService.SetEnabled(_settings.StartWithWindows);
            await _storage.SaveSettingsAsync(_settings);
        };
        menu.Items.Add(startup);

        var keepWarm = new Forms.ToolStripMenuItem("Keep Ollama warm (faster)") { Checked = _settings.KeepOllamaWarm };
        keepWarm.Enabled = _settings.UseOllama;
        keepWarm.Click += async (_, _) =>
        {
            _settings.KeepOllamaWarm = !_settings.KeepOllamaWarm;
            keepWarm.Checked = _settings.KeepOllamaWarm;
            await _storage.SaveSettingsAsync(_settings);
            if (_settings.KeepOllamaWarm) await _ollama.WarmAsync(_settings.OllamaModel);
            else await _ollama.UnloadAsync(_settings.OllamaModel);
        };
        menu.Items.Add(keepWarm);

        useOllama.Click += async (_, _) =>
        {
            _settings.UseOllama = !_settings.UseOllama;
            useOllama.Checked = _settings.UseOllama;
            keepWarm.Enabled = _settings.UseOllama;
            await _storage.SaveSettingsAsync(_settings);
            if (!_settings.UseOllama || _settings.Mode == RewriteMode.Literal)
                await _ollama.UnloadAsync(_settings.OllamaModel);
            else if (_settings.KeepOllamaWarm)
                await _ollama.WarmAsync(_settings.OllamaModel);
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit MicType", null, (_, _) => Application.Current.Dispatcher.BeginInvoke(() => Application.Current.Shutdown())));
        var previous = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = menu;
        previous?.Dispose();
    }

    private static string ModeLabel(RewriteMode mode) => mode switch
    {
        RewriteMode.Literal => "Literal — transcription only",
        RewriteMode.Clean => "Clean — corrections only",
        RewriteMode.Polish => "Polish — natural, same meaning",
        RewriteMode.Smart => "Smart — stronger rewrite",
        _ => mode.ToString()
    };

    private Icon CreateTrayIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(System.Drawing.Color.Transparent);
            using var blue = new SolidBrush(System.Drawing.Color.FromArgb(64, 132, 255));
            using var dark = new SolidBrush(System.Drawing.Color.FromArgb(22, 29, 42));
            using var white = new Pen(System.Drawing.Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            graphics.FillEllipse(dark, 1, 1, 30, 30);
            graphics.FillEllipse(blue, 4, 4, 24, 24);
            graphics.DrawArc(white, 11, 7, 10, 13, 0, 180);
            graphics.DrawLine(white, 11, 13, 11, 15);
            graphics.DrawLine(white, 21, 13, 21, 15);
            graphics.DrawArc(white, 9, 11, 14, 11, 0, 180);
            graphics.DrawLine(white, 16, 22, 16, 25);
            graphics.DrawLine(white, 12, 25, 20, 25);
        }
        _trayIconHandle = bitmap.GetHicon();
        return Icon.FromHandle(_trayIconHandle);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _partialTimer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        if (_dashboard is not null)
        {
            _dashboard.AllowClose();
            _dashboard.Close();
        }
        _trayIcon?.Dispose();
        if (_trayIconHandle != IntPtr.Zero) NativeMethods.DestroyIcon(_trayIconHandle);
        _keyboard.Dispose();
        _recorder.Dispose();
        _whisper.Dispose();
        _ollama.Dispose();
    }
}
