using System.Threading;
using System.Windows;

namespace MicType;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;
    private EventWaitHandle? _openDashboardEvent;
    private CancellationTokenSource? _signalCancellation;
    private AppController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _singleInstance = new Mutex(true, "MicType.Local.SingleInstance", out var first);
        if (!first)
        {
            if (!e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase))
            {
                try { EventWaitHandle.OpenExisting("MicType.Local.OpenDashboard").Set(); }
                catch { }
            }
            Shutdown();
            return;
        }

        // A crash takes the Win+H hook down with it, so log unexpected errors and keep running.
        DispatcherUnhandledException += (_, args) =>
        {
            _controller?.Log("Unhandled dispatcher exception: " + args.Exception);
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _controller?.Log("Unobserved task exception: " + args.Exception);
            args.SetObserved();
        };

        _controller = new AppController();
        _controller.Start(!e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase));
        _openDashboardEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "MicType.Local.OpenDashboard");
        _signalCancellation = new CancellationTokenSource();
        _ = Task.Run(() => WatchOpenSignal(_signalCancellation.Token));
    }

    private void WatchOpenSignal(CancellationToken cancellationToken)
    {
        if (_openDashboardEvent is null) return;
        var handles = new WaitHandle[] { _openDashboardEvent, cancellationToken.WaitHandle };
        while (!cancellationToken.IsCancellationRequested)
        {
            if (WaitHandle.WaitAny(handles) != 0) break;
            _ = Dispatcher.BeginInvoke(() => _controller?.OpenDashboard());
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose();
        _signalCancellation?.Cancel();
        _signalCancellation?.Dispose();
        _openDashboardEvent?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
