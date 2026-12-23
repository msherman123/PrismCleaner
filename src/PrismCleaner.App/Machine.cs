using System.IO;
using System.Text.Json;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Tools;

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
    public virtual Task Uninstall(InstalledApp app, CancellationToken cancel) => AppReview.RunUninstallerAsync(app, cancel);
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
    readonly string _root;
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
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\PrismCleanerFake", false);
        var hive = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\PrismCleanerFake");
        using (var run = hive.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run")) run.SetValue("Chat", @"C:\none\chat.exe");
        Startup = new(hive, hive.CreateSubKey("machine"), root + @"\none", root + @"\none");
    }
    public override IReadOnlyList<string> Drives => [_root];
    public override Startup Startup { get; }
    public override IReadOnlyList<InstalledApp> Installed() => File.ReadAllLines(Path.Combine(_root, "apps.txt")).Select(l => l.Split('|')).Select(p => new InstalledApp("U\\" + p[0], p[0], p[1], "1.0", p[2] == "" ? "" : Path.Combine(_root, p[2])) { Bytes = long.Parse(p[3]), UninstallCommand = "x" }).ToList();
    public override AppFacts Facts(IReadOnlyList<InstalledApp> removed) => new() { Installed = Installed(), Removed = removed, LastOpened = new Dictionary<string, DateTime> { ["old player"] = DateTime.UtcNow.AddDays(-500) } };
    public override IReadOnlyCollection<string> Running() => [];
    public override Task Uninstall(InstalledApp app, CancellationToken cancel) { var f = Path.Combine(_root, "apps.txt"); File.WriteAllLines(f, File.ReadAllLines(f).Where(l => !l.StartsWith(app.Name + "|"))); return Task.CompletedTask; }
    public override Task<List<AppUpdate>> Updates(CancellationToken cancel) => Task.FromResult(new List<AppUpdate> { new("Photo Tool", "Acme.PhotoTool", "1.0", "1.2") });
    public override Task<(bool, string)> Update(string id, CancellationToken cancel) => Task.FromResult((true, ""));
    public override Task<DefenderStatus?> Defender(CancellationToken cancel) => Task.FromResult<DefenderStatus?>(new(true, DateTime.Now.AddDays(-2), DateTime.Now.AddHours(-5)));
    public override Task<string?> Admin(string job, string argument, IProgress<ScanProgress> progress) => job is AdminJobs.ScanWindows or AdminJobs.CleanWindows ? Task.Run<string?>(() => AdminJobs.Execute(job, argument, (f, t) => progress.Report(new(t, 0, f)), Known, () => Startup)) : Task.FromResult<string?>("Done (test).");
    public override List<RunningApp> RunningApps() => [new("chat", 900 << 20, 3, [])];
}
#endif
