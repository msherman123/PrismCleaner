using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace PrismCleaner.App;

public partial class App : Application
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);

    EventWaitHandle? _show; RegisteredWaitHandle? _waiting; Background? _background; MainWindow? _window; Machine _pc = null!;

    public App() => DispatcherUnhandledException += (_, e) =>
    {
        MessageBox.Show("Something went wrong, and Prism Cleaner has to close. History shows anything it had already removed.\n\n" + e.Exception.Message, "Prism Cleaner", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Shutdown(1);
    };

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown; _pc = Machine.Current();
        // One copy at a time: a second start only brings the first one forward
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_pc.Known.OwnData.ToLowerInvariant())))[..16];
        _show = new(false, EventResetMode.AutoReset, @"Local\PrismCleaner-" + id, out var first); var quiet = e.Args.Contains("--background");
        if (!first) { if (!quiet) { AllowSetForegroundWindow(-1); _show.Set(); } Shutdown(); return; }
        _waiting = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(Open), null, -1, false);
        _background = new(_pc, Open, Shutdown, () => _window?.IsBusy == true);
        if (quiet && !_background.IsWanted) { _pc.StartWithWindows(false); Shutdown(); return; }
        _background.Refresh();
        if (!quiet) Open();
    }

    void Open()
    {
        if (_window is null)
        {
            _window = new(_pc, _background!);
            _window.Closed += (_, _) => { _window = null; if (!_background!.IsWanted) Shutdown(); };
            _window.Show();
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    protected override void OnExit(ExitEventArgs e) { _waiting?.Unregister(null); _background?.Dispose(); _show?.Dispose(); base.OnExit(e); }
}
