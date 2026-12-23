using Microsoft.Win32;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.Tests;

public sealed class MoreTests : IDisposable
{
    readonly FakePc _pc = new(); readonly string _name = @"Software\PrismCleanerTest-" + Guid.NewGuid().ToString("N"); readonly RegistryKey _user, _machine;
    const string R = @"Users\me\AppData\Roaming\", L = @"Users\me\AppData\Local\", Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Apps = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\", Svc = @"SYSTEM\CurrentControlSet\Services\";
    public MoreTests() { _user = Registry.CurrentUser.CreateSubKey(_name); _machine = _user.CreateSubKey("machine"); }
    public void Dispose() { _machine.Dispose(); _user.Dispose(); Registry.CurrentUser.DeleteSubKeyTree(_name); _pc.Dispose(); }

    string P(string p) => Path.Combine(_pc.Root, p);
    FolderTasks Tasks => new(Directory.CreateDirectory(P(@"Windows\System32\Tasks")).FullName);
    DeadEntries Dead => new(_pc.Known, _user, _machine, Tasks);
    static InstalledApp App(string id, string name, string publisher = "", string location = "") => new(id, name, publisher, "1.0", location);
    void Set(RegistryKey hive, string key, params (string, object)[] values) { using var k = hive.CreateSubKey(key); foreach (var (n, v) in values) k.SetValue(n, v); }
    void Shortcut(string file, string target) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!; var l = s.CreateShortcut(file); l.TargetPath = target; l.Save(); }

    [Fact]
    public void Broken_entries_are_found_removed_and_put_back_exactly()
    {
        var good = _pc.File(@"Program Files\Good\good.exe"); var gone = P(@"Program Files\Gone\gone.exe"); var menu = P(R + @"Microsoft\Windows\Start Menu\Programs"); var all = P(@"ProgramData\Microsoft\Windows\Start Menu");
        Shortcut(menu + @"\Good.lnk", good); Shortcut(menu + @"\Gone.lnk", gone); Shortcut(all + @"\Gone too.lnk", gone); Shortcut(menu + @"\Unplugged.lnk", @"B:\apps\x.exe");
        Set(_user, Run, ("Good", $"\"{good}\""), ("Gone", $"\"{gone}\" -min")); Set(_machine, Run, ("GoneAll", $"\"{gone}\""));
        Set(_machine, Svc + "Good", ("Type", 16), ("ImagePath", $"\"{good}\"")); Set(_machine, Svc + "Gone", ("Type", 16), ("ImagePath", $"\"{gone}\" /s"), ("Start", 2)); Set(_machine, Svc + @"Gone\Parameters", ("Port", 7)); Set(_machine, Svc + "Driver", ("Type", 1), ("ImagePath", $"\"{gone}\""));
        Set(_user, Apps + "Gone", ("DisplayName", "Gone App"), ("UninstallString", $"\"{gone}\"")); Set(_user, Apps + "Kept", ("DisplayName", "Kept"), ("UninstallString", $"\"{gone}\""), ("InstallLocation", Path.GetDirectoryName(good)!)); Set(_machine, Apps + "Msi", ("DisplayName", "Msi"), ("UninstallString", "MsiExec.exe /X{1}"));
        Tasks.Create(@"\Gone task", $"<Task><Command>\"{gone}\"</Command></Task>"); Tasks.Create(@"\Mixed", $"<Task><Command>{gone}</Command><Command>{good}</Command></Task>");
        var found = Dead.Find(); string[] Names(bool admin) => found.Where(e => e.NeedsAdmin == admin).Select(e => $"{e.Kind} {e.Name}").Order().ToArray();
        Assert.Equal(["Shortcut Gone", "Startup Gone", "Uninstall Gone App"], Names(false)); Assert.Equal(["Service Gone", "Shortcut Gone too", "Startup GoneAll", "Task Gone task"], Names(true));

        // Asking the wrong side, or for something that is not broken, does nothing
        Assert.Empty(Dead.Remove(found.Where(e => e.NeedsAdmin).Select(e => e.Key).ToHashSet(), false)); Assert.Empty(Dead.Remove(new HashSet<string> { "Service|Good", @"Shortcut|" + menu + @"\Good.lnk" }, true));
        var user = Dead.Remove(found.Select(e => e.Key).ToHashSet(), false); var admin = Dead.Remove(found.Select(e => e.Key).ToHashSet(), true);
        Assert.Equal(3, user.Count); Assert.Equal(4, admin.Count); Assert.Empty(Dead.Find()); Assert.True(File.Exists(menu + @"\Good.lnk"));
        foreach (var (hive, saved) in new[] { (false, user), (true, admin) }) foreach (var v in saved.Values) Dead.Restore(v.Split('|')[1], hive);
        Assert.Equal(found.Select(e => e.Key).Order(), Dead.Find().Select(e => e.Key).Order());
        using var back = _machine.OpenSubKey(Svc + @"Gone\Parameters"); Assert.Equal(7, back!.GetValue("Port")); using var run = _user.OpenSubKey(Run); Assert.Equal($"\"{gone}\" -min", run!.GetValue("Gone"));
        Assert.Throws<IOException>(() => Dead.Restore(Guid.NewGuid().ToString("N"), true)); Assert.Throws<ArgumentException>(() => Dead.Restore(@"..\x", true));
    }

    [Fact]
    public void Install_tracking_links_new_things_to_the_right_app_and_finds_them_after_uninstall()
    {
        using var db = new AppDatabase(P("t.db")); var now = FakePc.Now; var old = App("U\\old", "Old Tool", "Initech", P(@"Program Files\Old Tool")); var pixel = App("U\\pixel", "Pixel Forge", "Acme", P(@"Program Files\Pixel Forge")); var note = App("U\\note", "Note Barn", "Acme", P(@"Program Files\Note Barn"));
        List<Trace> before = [new(TraceKind.Folder, P(R + "Old Tool"), "")]; Assert.Empty(db.SavePlaces(before)); db.SaveApps([old], now.AddDays(-9)); db.SaveApps([old, pixel, note], now.AddDays(-1));
        Assert.Equal(["U\\note", "U\\pixel"], db.NewSince(now.AddDays(-30)).Order());
        var fresh = db.SavePlaces([.. before, new(TraceKind.Folder, P(@"Program Files\Pixel Forge"), ""), new(TraceKind.Service, "pfsvc", P(@"Program Files\Pixel Forge\svc.exe")), new(TraceKind.Folder, P(R + "Pixel Forge"), ""), new(TraceKind.Folder, P(R + "Acme"), ""), new(TraceKind.Startup, "User|Note Barn", "x")]);
        var match = AppTraces.Match(fresh, [pixel, note], [old, pixel, note]); db.AddTraces(match);
        Assert.Equal(3, match.Count(m => m.AppId == "U\\pixel")); Assert.Single(match, m => m.AppId == "U\\note"); Assert.DoesNotContain(match, m => m.Trace.Name.EndsWith("Acme"));
        Assert.Equal("2 folders, 1 service", AppTraces.Describe(db.Traces()["U\\pixel"]));

        // A tracked folder whose name says nothing is still recognized once its app is gone, but not while another app has it too
        _pc.File(R + @"Qzx\data.bin", 50); db.AddTraces([("U\\pixel", new(TraceKind.Folder, P(R + "Qzx"), ""))]); db.SaveApps([old, note], now);
        var facts = new AppFacts { Installed = [old, note], Removed = db.RemovedApps(), Traces = db.Traces() };
        var left = Assert.Single(new LeftoverFinder(_pc.Known, facts, now, default).Find(), l => l.Path.EndsWith("Qzx")); Assert.Equal(LeftoverStrength.Strong, left.Strength); Assert.Contains("Pixel Forge was uninstalled", left.Reasons);
        db.AddTraces([("U\\note", new(TraceKind.Folder, P(R + "Qzx"), ""))]); Assert.DoesNotContain(new LeftoverFinder(_pc.Known, facts with { Traces = db.Traces() }, now, default).Find(), l => l.Path.EndsWith("Qzx"));
    }

    [Fact]
    public void Store_apps_do_not_look_new_or_removed_by_mistake()
    {
        var store = StoreApps.Parse("""[{"f":"Acme.Fun_8wekyb3d8bbwe","p":"Acme.Fun_1.2.3.0_x64__8wekyb3d8bbwe","n":"Fun","v":"1.2.3.0","l":"C:\\x","m":"Acme"}]""", _ => 5)!; Assert.Equal(("Fun", 5, "Acme.Fun_8wekyb3d8bbwe"), (store[0].Name, store[0].Bytes, StoreApps.Family(store[0]))); Assert.Null(StoreApps.Parse("oops", _ => 0));
        using var db = new AppDatabase(P("s.db")); var a = App("U\\a", "A"); var now = FakePc.Now;
        db.SaveApps([a], now.AddDays(-5)); db.SaveApps([a, store[0]], now.AddDays(-4)); Assert.Empty(db.AppChanges());
        db.SaveApps([a], now.AddDays(-3), storeKnown: false); Assert.Empty(db.AppChanges()); db.SaveApps([a], now); Assert.Equal("Fun", Assert.Single(db.AppChanges()).Name);
        var opened = new AppFacts { Installed = store, LastOpened = new Dictionary<string, DateTime> { ["acme.fun_8wekyb3d8bbwe!app"] = now.AddDays(-400) } }; Assert.StartsWith("Not opened", AppReview.Review(opened, now, 180)[0].Why);
    }

    [Fact]
    public void Only_replaced_and_unused_drivers_count_as_old()
    {
        DriverPackage D(string inf, string file, string v, int day, string c = "MEDIA", string maker = "Acme") => new(inf, file, c, maker, v, new(2025, 1, day), 10);
        var old = Drivers.Superseded([D("oem1.inf", "a.inf", "1.0", 1), D("oem2.inf", "A.inf", "2.0", 2), D("oem3.inf", "a.inf", "1.5", 1), D("oem4.inf", "a.inf", "0.9", 1, maker: "Other"), D("oem5.inf", "p.inf", "1", 1, "Printer"), D("oem6.inf", "p.inf", "2", 2, "Printer"), D("oem7.inf", "solo.inf", "1", 1)], new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OEM3.inf" });
        Assert.Equal("oem1.inf", Assert.Single(old).Inf); Assert.Equal("2.0", old[0].Newer);
    }

    [Theory]
    [InlineData(@"Google\Chrome\User Data\Default\History", true), InlineData(@"Microsoft\Edge\User Data\Profile 2\Network\Cookies", true), InlineData(@"Google\Chrome\User Data\Default\Login Data", false), InlineData(@"Google\Chrome\User Data\Default\Bookmarks", false), InlineData(@"Google\Chrome\User Data\Local State", false), InlineData(@"SomeApp\History", false)]
    public void Browser_cleaning_touches_only_history_and_cookies(string path, bool allowed)
    {
        var p = _pc.File(L + path); var guard = new SafetyGuard(_pc.Known);
        Assert.Equal(allowed, guard.CheckNow(p, Path.GetDirectoryName(p)!, RemovalPurpose.BrowserTrace, RemovalMode.Permanent).Allowed); Assert.False(guard.CheckNow(p, Path.GetDirectoryName(p)!, RemovalPurpose.TempOrCache, RemovalMode.Permanent).Allowed && p.EndsWith("History"));
    }

    [Fact]
    public void Browser_traces_are_offered_unticked_and_leave_passwords_and_bookmarks()
    {
        string[] keep = [_pc.File(L + @"Google\Chrome\User Data\Default\Login Data"), _pc.File(L + @"Google\Chrome\User Data\Default\Bookmarks"), _pc.File(R + @"Mozilla\Firefox\Profiles\a.default\places.sqlite"), _pc.File(R + @"Mozilla\Firefox\Profiles\a.default\key4.db")];
        string[] go = [_pc.File(L + @"Google\Chrome\User Data\Default\History"), _pc.File(L + @"Google\Chrome\User Data\Profile 1\Network\Cookies"), _pc.File(R + @"Mozilla\Firefox\Profiles\a.default\cookies.sqlite")];
        var items = new CleanupScanner(_pc.Known, CleanupRules.BuiltIn()) { IncludeRecycleBin = false, ProjectRoots = [_pc.Root], RunningPrograms = () => [], InstalledApps = () => [], NowUtc = FakePc.Now }.Scan(null, default).Items.Where(i => i.Id.StartsWith("browser-")).Where(i => i.Purpose == RemovalPurpose.BrowserTrace).ToList();
        Assert.Equal(2, items.Count); Assert.All(items, i => { Assert.False(i.Ticked); Assert.NotEqual("", i.Warning); });
        new Cleaner(_pc.Known).Clean(items, null, default); Assert.All(keep, f => Assert.True(File.Exists(f))); Assert.All(go, f => Assert.False(File.Exists(f)));
    }

    [Fact]
    public async Task App_settings_survive_a_reinstall()
    {
        var app = App("U\\p", "Pixel Forge 3.1", "Acme Inc", P(@"Program Files\Pixel Forge")); var other = App("U\\o", "Other", "Acme Inc"); var mover = new AppMover(_pc.Known, false); var bin = new FolderBin(P("bin"), 1 << 30);
        var a = _pc.File(R + @"Pixel Forge\settings.json", 40); _pc.File(R + @"Pixel Forge\Cache\big.bin", 900); var b = _pc.File(L + @"Acme\Pixel Forge\deep\layout.ini", 30); _pc.File(L + @"Acme\Other\x.ini"); _pc.File(L + @"Microsoft\y.ini");
        var folders = mover.SettingsFolders(app, [app, other], []); Assert.Equal([P(L + @"Acme\Pixel Forge"), P(R + "Pixel Forge")], folders.Order());
        using (new FileStream(a, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) await Assert.ThrowsAsync<IOException>(() => mover.BackupAsync(app, folders, null, default));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_pc.Known.OwnData, "backups")));
        var saved = await mover.BackupAsync(app, folders, null, default); Directory.Delete(P(R + "Pixel Forge"), true); File.WriteAllText(b, "new");
        mover.Restore(saved, bin, onlyMissing: true); Assert.Equal(40, new FileInfo(a).Length); Assert.Equal("new", File.ReadAllText(b)); Assert.False(Directory.Exists(P(R + @"Pixel Forge\Cache")));
        mover.Restore(saved, bin, onlyMissing: false); Assert.Equal(30, new FileInfo(b).Length); Assert.Equal(2, bin.Entries().Count); Assert.Throws<IOException>(() => mover.Restore(_pc.Root, bin, false));
        Assert.Equal("steam://gameproperties/620", AppMover.OwnMove(app with { UninstallCommand = "\"C:\\steam.exe\" steam://uninstall/620" })!.Value.Link); Assert.Null(AppMover.OwnMove(app));
    }

    [Fact]
    public void Services_from_apps_can_change_how_they_start_and_nothing_else_can()
    {
        var exe = _pc.File(@"Program Files\Good\good.exe"); var win = _pc.File(@"Windows\System32\x.exe"); var log = new List<string>(); var s = new Services(_pc.Known, _machine, (n, h) => log.Add(n + " " + h));
        Set(_machine, Svc + "Good", ("Type", 16), ("ImagePath", $"\"{exe}\""), ("Start", 2), ("DelayedAutostart", 1)); Set(_machine, Svc + "Win", ("Type", 16), ("ImagePath", win), ("Start", 2)); Set(_machine, Svc + "Guard", ("Type", 16), ("ImagePath", $"\"{exe}\""), ("Start", 2), ("LaunchProtected", 3));
        Assert.Equal("Good", Assert.Single(s.Read()).Name); s.Set("Good", false); s.Set("Good", true); Assert.Equal(["Good demand", "Good delayed-auto"], log); Assert.Throws<ArgumentException>(() => s.Set("Win", false));
        Assert.Throws<ArgumentException>(() => AdminJobs.Execute(AdminJobs.ServiceManual, "Guard", (_, _) => { }, _pc.Known, () => null!, () => Dead, () => s));
    }

    [Fact]
    public void Takeovers_and_permissions_are_reported()
    {
        const string net = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings"; var checks = new Checks(_pc.Known, _user, _machine); List<Check> Look(params AppRow[] apps) => checks.Hijacks(Dead, apps, [], Tasks);
        Assert.All(Look(), c => Assert.True(c.Fine));
        Set(_user, net, ("ProxyEnable", 1), ("ProxyServer", "1.2.3.4:80")); Set(_machine, @"SOFTWARE\Policies\Google\Chrome", ("HomepageLocation", "http://x.test")); Directory.CreateDirectory(P(@"Windows\System32\drivers\etc")); File.WriteAllText(P(@"Windows\System32\drivers\etc\hosts"), "127.0.0.1 localhost\n# 9.9.9.9 no\n5.5.5.5 bank.test");
        var bar = AppReview.Review(new AppFacts { Installed = [App("a", "Fast Toolbar"), App("b", "Wave Browser"), App("c", "Notepad"), App("d", "Paint Trial")] }, FakePc.Now, 180); Assert.Equal(2, bar.Count(r => r.Unwanted)); Assert.Equal("Trial version", bar.Single(r => r.App.Id == "d").Why);
        Assert.Equal(5, Look([.. bar]).Count(c => !c.Fine));
        Set(_user, @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged\C:#a#talk.exe", ("Value", "Deny")); var p = Assert.Single(checks.Permissions()); Assert.Equal(("talk", @"C:\a\talk.exe", false), (p.App, p.Path, p.Allowed));
    }

    [Fact]
    public void Winget_names_an_app_only_when_it_is_certain()
    {
        const string t = "Name               Id               Version\n-------------------------------------------\nPhoto Tool         Acme.PhotoTool   1.0\nVery Long App Nam\u2026 Acme.Long        2.0\nTwin               A.Twin           1\nTwin               B.Twin           1\n";
        Assert.Equal("Acme.PhotoTool", Winget.IdFrom(t, "photo tool")); Assert.Equal("Acme.Long", Winget.IdFrom(t, "Very Long App Name Here")); Assert.Null(Winget.IdFrom(t, "Twin")); Assert.Null(Winget.IdFrom(t, "Photo"));
        Assert.Equal(2, Winget.Parse("Name                 Id              Version   Available\r\n----------------------------------------------------------\r\nCore Temp 1.18.1     ALCPU.CoreTemp  1.18.1    1.21.0\r\nuv                   astral-sh.uv    0.11.12   0.14.0\r\n2 upgrades available.\r\n1 package(s) have version numbers that cannot be determined. Use --include-unknown to see all results.\r\n").Count);
    }
}
