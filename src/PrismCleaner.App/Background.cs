using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using PrismCleaner.Core;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using Forms = System.Windows.Forms;

namespace PrismCleaner.App;

/// <summary>
/// The icon by the clock, automatic scans and alerts. Everything here is off until it is turned on in Settings.
/// It only looks and tells: nothing is ever cleaned from here.
/// </summary>
public sealed class Background : IDisposable
{
    readonly Machine _pc; readonly Action _open; readonly Action _quit; readonly Func<bool> _windowBusy;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    Forms.NotifyIcon? _icon; CancellationTokenSource? _scan;

    /// <summary>The newest automatic scan, so the window can show it straight away.</summary>
    public ScanResult? Last { get; private set; }

    public Background(Machine pc, Action open, Action quit, Func<bool> windowBusy)
    {
        _pc = pc; _open = open; _quit = quit; _windowBusy = windowBusy;
        _timer.Tick += async (_, _) => { _timer.Interval = pc.CheckEvery; await CheckAsync(); };
    }

    AppDatabase Db() => new(Path.Combine(_pc.Known.OwnData, "prism.db"));
    static bool On(AppDatabase db, string name) => db.Setting(name, "off") == "on";
    public static bool Wanted(AppDatabase db) => On(db, "auto-scans") || On(db, "alert-space");
    public bool IsWanted { get { using var db = Db(); return Wanted(db); } }
    public static int Days(AppDatabase db) => db.Setting("auto-every", "week") switch { "day" => 1, "month" => 30, _ => 7 };

    /// <summary>Follows the settings: shows or hides the icon and starts or stops the checks.</summary>
    public void Refresh()
    {
        var wanted = IsWanted; _pc.StartWithWindows(wanted);
        if (!wanted) { _timer.Stop(); Stop(); _icon?.Dispose(); _icon = null; return; }
        if (_icon is null)
        {
            var menu = new Forms.ContextMenuStrip(); menu.Items.Add("Open Prism Cleaner", null, (_, _) => _open()); menu.Items.Add("Quit until the next sign-in", null, (_, _) => _quit());
            using var art = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/prism-cleaner.ico")).Stream;
            _icon = new() { Icon = new System.Drawing.Icon(art, Forms.SystemInformation.SmallIconSize), Text = "Prism Cleaner", ContextMenuStrip = menu, Visible = true };
            _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _open(); }; _icon.BalloonTipClicked += (_, _) => _open();
        }
        if (!_timer.IsEnabled) { _timer.Interval = _pc.FirstCheck; _timer.Start(); }
    }

    void Tell(string title, string text) { if (!_pc.TookNotice(title, text)) _icon?.ShowBalloonTip(10_000, title, text, Forms.ToolTipIcon.None); }
    public void Stop() => _scan?.Cancel();

    async Task CheckAsync()
    {
        if (_scan is not null) return;
        try
        {
            using var db = Db(); var now = DateTime.UtcNow;
            if (On(db, "alert-space"))
                foreach (var (name, free, total) in _pc.Space().Where(d => d.Free < d.Total / 10))
                {
                    // Once a week per drive is a reminder. More often would be nagging.
                    var key = "told-space-" + name; if (DateTime.TryParse(db.Setting(key, ""), null, System.Globalization.DateTimeStyles.RoundtripKind, out var told) && (now - told).TotalDays < 7) continue;
                    db.SetSetting(key, now.ToString("o")); Tell($"{name} is low on space", $"{Sizes.Format(free)} left. Open Prism Cleaner to see what can go."); return;
                }
            if (!On(db, "auto-scans") || _windowBusy() || !_pc.PluggedIn || (db.Scans(1).FirstOrDefault() is { } last && !_pc.ScanIsDue(last.StartedUtc, now, Days(db)))) return;
            using var cancel = _scan = new(); using var me = Process.GetCurrentProcess(); var normal = me.PriorityClass;
            try
            {
                me.PriorityClass = ProcessPriorityClass.BelowNormal;
                var r = await Task.Run(() => ScanRun.Do(_pc, db, new Progress<ScanProgress>(), cancel.Token), cancel.Token); Last = r;
                var scans = db.Scans(2); var grew = db.Setting("alert-growth", "on") == "on" && scans.Count == 2 ? db.Growth(scans[1].Id, scans[0].Id, 1L << 30) : [];
                if (grew.Count > 0) Tell($"{Path.GetFileName(grew[0].Path)} grew by {Sizes.Format(grew[0].Change)}", $"{grew[0].Path} since the scan before. Open Prism Cleaner to see more.");
                else if (r.Junk.SafeBytes >= 1L << 30) Tell("Automatic scan finished", $"{Sizes.Format(r.Junk.SafeBytes)} looks safe to clean. Nothing was removed.");
            }
            finally { me.PriorityClass = normal; _scan = null; }
        }
        // A background check that fails is tried again later, without bothering anyone
        catch (Exception e) when (e is not OutOfMemoryException) { Debug.WriteLine(e); }
    }

    public void Dispose() { _timer.Stop(); Stop(); _icon?.Dispose(); }
}
