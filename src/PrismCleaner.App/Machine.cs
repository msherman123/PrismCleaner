using System.IO;
using System.Text.Json;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Tools;
using Drivers2 = PrismCleaner.Core.Tools.Drivers;

namespace PrismCleaner.App;

/// <summary>Everything the window needs from the PC, in one place, so a made-up PC can stand in for the real one.</summary>
public class Machine
{
    public KnownPaths Known { get; protected init; } = KnownPaths.FromSystem();
    public IBin Bin { get; protected init; } = new WindowsBin();
    public virtual IReadOnlyList<string> Drives => CleanupScanner.FixedDrives();
    public virtual AppFacts Facts(IReadOnlyList<InstalledApp> removed) => AppFacts.FromSystem(Known, removed);
    public virtual IReadOnlyList<InstalledApp> Installed() => AppInventory.Read();
    public virtual IReadOnlyCollection<string> Running() => CleanupScanner.FindRunningPrograms();
    public virtual Startup Startup { get; } = Startup.FromSystem();
    public virtual Task Uninstall(InstalledApp app, CancellationToken cancel) => StoreApps.Is(app) ? StoreApps.RemoveAsync(app, cancel) : AppReview.RunUninstallerAsync(app, cancel);
    public virtual ITaskList Tasks { get; } = new WindowsTasks();
    protected virtual Microsoft.Win32.RegistryKey User => Microsoft.Win32.Registry.CurrentUser;
    protected virtual Microsoft.Win32.RegistryKey Whole => Microsoft.Win32.Registry.LocalMachine;
    public DeadEntries Entries() => new(Known, User, Whole, Tasks);
    public List<Trace> Places(CancellationToken cancel) => AppTraces.Snapshot(Known, Startup, Whole, Tasks, Entries(), cancel);
    public virtual Services Services() => new(Known, Whole);
    public Checks Checks() => new(Known, User, Whole);
    public virtual AppMover Mover() => new(Known, true);
    public virtual bool NeedsOtherDrive => true;
    public virtual Task<string?> WingetId(string name, CancellationToken cancel) => Winget.IdForAsync(name, cancel);
    public virtual Task<bool> CanInstall(string id, CancellationToken cancel) => Winget.CanInstallAsync(id, cancel);
    public virtual Task<bool> Install(string id, string folder, CancellationToken cancel) => Winget.InstallAsync(id, folder, cancel);
    public virtual List<DriverUpdate> DriverUpdates() => Drivers2.FindUpdates();
    public virtual string? PickFolder(string title) { var pick = new Microsoft.Win32.OpenFolderDialog { Title = title }; return pick.ShowDialog() == true ? pick.FolderName : null; }

    // ---- For the icon by the clock ----
    public virtual TimeSpan FirstCheck => TimeSpan.FromMinutes(5);
    public virtual TimeSpan CheckEvery => TimeSpan.FromMinutes(30);
    public virtual bool PluggedIn => System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus != System.Windows.Forms.PowerLineStatus.Offline;
    public virtual bool ScanIsDue(DateTime last, DateTime now, int days) => (now - last).TotalDays >= days;
    /// <summary>Lets tests collect messages instead of showing them.</summary>
    public virtual bool TookNotice(string title, string text) => false;
    public virtual void StartWithWindows(bool on)
    {
        using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
        if (on) run.SetValue("Prism Cleaner", $"\"{Environment.ProcessPath}\" --background"); else run.DeleteValue("Prism Cleaner", false);
    }
    public virtual List<(string Name, long Free, long Total)> Space()
    {
        var list = new List<(string, long, long)>();
        foreach (var d in Drives.Select(x => Path.GetPathRoot(x)!).Distinct(StringComparer.OrdinalIgnoreCase)) try { var i = new DriveInfo(d); list.Add((d.TrimEnd('\\'), i.AvailableFreeSpace, i.TotalSize)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return list;
    }
    public virtual Task<List<AppUpdate>> Updates(CancellationToken cancel) => Winget.UpdatesAsync(cancel);
    public virtual Task<(bool Ok, string Output)> Update(string id, CancellationToken cancel) => Winget.UpdateAsync(id, cancel);
    public virtual Task<DefenderStatus?> Defender(CancellationToken cancel) => SystemTools.DefenderAsync(cancel);
    public virtual Task<string?> Admin(string job, string argument, IProgress<ScanProgress> progress) => AdminJobs.RunAsync(job, argument, progress);
    public virtual List<RunningApp> RunningApps() => SystemTools.RunningApps();

    public static Machine Current()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("PRISM_FAKE_ROOT") is { Length: > 0 } root) return new FakeMachine(Path.GetFullPath(root));
#endif
        return new Machine();
    }
}

#if DEBUG
/// <summary>A made-up PC inside one folder. Left out of the released app.</summary>
public sealed class FakeMachine : Machine
{
    readonly string _root; readonly Microsoft.Win32.RegistryKey _hive;
    protected override Microsoft.Win32.RegistryKey User => _hive;
    protected override Microsoft.Win32.RegistryKey Whole => _hive.CreateSubKey("machine");
    public override ITaskList Tasks => new FolderTasks(Path.Combine(_root, @"Windows\System32\Tasks"));
    public override Services Services() => new(Known, Whole, (name, how) => { using var k = Whole.CreateSubKey(@"SYSTEM\CurrentControlSet\Services\" + name); k.SetValue("Start", how == "demand" ? 3 : 2); });
    public override AppMover Mover() => new(Known, false);
    public override bool NeedsOtherDrive => false;
    public override Task<string?> WingetId(string name, CancellationToken cancel) => Task.FromResult(name == "Photo Tool" ? "Acme.PhotoTool" : null);
    public override Task<bool> CanInstall(string id, CancellationToken cancel) => Task.FromResult(true);
    public override Task<bool> Install(string id, string folder, CancellationToken cancel) { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "photo.exe"), ""); File.AppendAllLines(Path.Combine(_root, "apps.txt"), [$"Photo Tool|Acme|{Path.GetRelativePath(_root, folder)}|30720000"]); return Task.FromResult(true); }
    public override List<DriverUpdate> DriverUpdates() => [new("11111111-1111-1111-1111-111111111111", "Acme Sound 5.1", "Acme", 40 << 20)];
    public override string? PickFolder(string title) => Path.Combine(_root, "D");
    public override TimeSpan FirstCheck => TimeSpan.FromSeconds(2);
    public override TimeSpan CheckEvery => TimeSpan.FromSeconds(3);
    public override bool PluggedIn => true;
    public override bool ScanIsDue(DateTime last, DateTime now, int days) { var ask = Path.Combine(_root, "scan-now.txt"); if (!File.Exists(ask)) return false; File.Delete(ask); return true; }
    public override bool TookNotice(string title, string text) { File.AppendAllLines(Path.Combine(_root, "notices.txt"), [title + "|" + text]); return true; }
    public override void StartWithWindows(bool on) => File.WriteAllText(Path.Combine(_root, "starts-with-windows.txt"), on ? "on" : "off");
    public override List<(string Name, long Free, long Total)> Space() => [("X:", 5L << 30, 100L << 30)];
    static KnownPaths Paths(string r)
    {
        string P(string p) => Path.Combine(r, p);
        return new()
        {
            OnlyInside = r, Windows = P("Windows"), ProgramFiles = [P("Program Files"), P("Program Files (x86)")], ProgramData = P("ProgramData"), UsersRoot = P("Users"), Profile = P(@"Users\me"), Local = P(@"Users\me\AppData\Local"),
            LocalLow = P(@"Users\me\AppData\LocalLow"), Roaming = P(@"Users\me\AppData\Roaming"), Temp = P(@"Users\me\AppData\Local\Temp"), Downloads = P(@"Users\me\Downloads"),
            UserFolders = [P(@"Users\me\Desktop"), P(@"Users\me\Documents"), P(@"Users\me\Downloads"), P(@"Users\me\Pictures"), P(@"Users\me\Videos")], CloudRoots = [P(@"Users\me\OneDrive")], OwnData = P(@"Users\me\AppData\Local\PrismCleaner"),
        };
    }
    public FakeMachine(string root)
    {
        _root = root; Known = Paths(root); Bin = new FolderBin(Path.Combine(root, "bin"), 50 << 20);
        // One per process, so a second start does not disturb the first. The window check removes them.
        var hive = _hive = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\PrismCleanerFake\" + Environment.ProcessId);
        using (var run = hive.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run")) run.SetValue("Chat", @"C:\none\chat.exe");
        // A startup app, a service and a task whose programs are gone, and a service that works
        using (var run = hive.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run")) run.SetValue("Gone Helper", $"\"{root}\\Program Files\\Gone\\helper.exe\" -min");
        void Service(string n, string exe) { using var s = hive.CreateSubKey(@"machine\SYSTEM\CurrentControlSet\Services\" + n); s.SetValue("Type", 16); s.SetValue("Start", 2); s.SetValue("DisplayName", n + " service"); s.SetValue("ImagePath", $"\"{exe}\""); }
        Service("GoneSync", root + @"\Program Files\Gone\sync.exe"); Service("PhotoSync", root + @"\Program Files\Photo Tool\photo.exe");
        using (var cam = hive.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged\C:#none#chat.exe")) { cam.SetValue("Value", "Allow"); cam.SetValue("LastUsedTimeStop", DateTime.UtcNow.AddDays(-3).ToFileTimeUtc(), Microsoft.Win32.RegistryValueKind.QWord); }
        Startup = new(hive, hive.CreateSubKey("machine"), root + @"\none", root + @"\none");
    }
    public override IReadOnlyList<string> Drives => [_root];
    public override Startup Startup { get; }
    public override IReadOnlyList<InstalledApp> Installed() => File.ReadAllLines(Path.Combine(_root, "apps.txt")).Select(l => l.Split('|')).Select(p => new InstalledApp((p.Length > 4 ? StoreApps.Prefix : "U\\") + p[0], p[0], p[1], "1.0", p[2] == "" ? "" : Path.Combine(_root, p[2])) { Bytes = long.Parse(p[3]), UninstallCommand = "x" }).ToList();
    AppFacts Slowly(AppFacts f) { for (var i = 0; i < 100 && File.Exists(Path.Combine(_root, "hold-scan.txt")); i++) Thread.Sleep(100); return f; }
    public override AppFacts Facts(IReadOnlyList<InstalledApp> removed) => Slowly(new() { Installed = Installed(), StoreKnown = true, Removed = removed, LastOpened = new Dictionary<string, DateTime> { ["old player"] = DateTime.UtcNow.AddDays(-500) } });
    public override IReadOnlyCollection<string> Running() => [];
    public override Task Uninstall(InstalledApp app, CancellationToken cancel) { var f = Path.Combine(_root, "apps.txt"); File.WriteAllLines(f, File.ReadAllLines(f).Where(l => !l.StartsWith(app.Name + "|"))); return Task.CompletedTask; }
    public override Task<List<AppUpdate>> Updates(CancellationToken cancel) => Task.FromResult(new List<AppUpdate> { new("Photo Tool", "Acme.PhotoTool", "1.0", "1.2") });
    public override Task<(bool, string)> Update(string id, CancellationToken cancel) => Task.FromResult((true, ""));
    public override Task<DefenderStatus?> Defender(CancellationToken cancel) => Task.FromResult<DefenderStatus?>(new(true, DateTime.Now.AddDays(-2), DateTime.Now.AddHours(-5)));
    public override Task<string?> Admin(string job, string argument, IProgress<ScanProgress> progress) => job is AdminJobs.ScanWindows or AdminJobs.CleanWindows or AdminJobs.RemoveEntries or AdminJobs.RestoreEntry or AdminJobs.ServiceAuto or AdminJobs.ServiceManual ? Task.Run<string?>(() => AdminJobs.Execute(job, argument, (f, t) => progress.Report(new(t, 0, f)), Known, () => Startup, Entries, Services))
        : job == AdminJobs.ScanSystem ? Task.FromResult<string?>(JsonSerializer.Serialize(new SystemLeftovers([new("oem12.inf", "sound.inf", "Acme", "4.0", "5.0", 60 << 20)], 18L << 30), AdminJobs.Json))
        : job == AdminJobs.RemoveDrivers ? Task.FromResult<string?>(JsonSerializer.Serialize(new List<OldDriver> { new(argument, "", "", "", "", 0) }, AdminJobs.Json)) : job == AdminJobs.RemoveOldWindows ? Task.FromResult<string?>("") : Task.FromResult<string?>("Done (test).");
    public override List<RunningApp> RunningApps() => [new("chat", 900 << 20, 3, [])];
}
#endif
