using System.Text;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Tests;

public sealed class ScannerTests : IDisposable
{
    readonly FakePc _pc = new();
    const string L = @"Users\me\AppData\Local\", R = @"Users\me\AppData\Roaming\";
    public void Dispose() => _pc.Dispose();

    CleanupResult Scan(params string[] running) => new CleanupScanner(_pc.Known, CleanupRules.BuiltIn())
        { IncludeRecycleBin = false, ProjectRoots = [_pc.Root], RunningPrograms = () => running, InstalledApps = () => [new("U\\c", "Comfy Desktop 1.3.0", "", "", ""), new("U\\t", "Tool", "", "", ""), new("U\\d", "Whole drive", "", "", _pc.Root[..3])], NowUtc = FakePc.Now }.Scan(null, default);
    static CleanupItem? Item(CleanupResult r, string id) => r.Items.FirstOrDefault(i => i.Id == id);
    static string[] Names(CleanupItem? i) => i?.Files.Select(f => Path.GetFileName(f.Path)).Order().ToArray() ?? [];

    [Fact]
    public void Temp_keeps_recent_files_and_folders_with_anything_recent_or_running()
    {
        _pc.File(L + @"Temp\old.tmp"); _pc.File(L + @"Temp\new.tmp", ageHours: 2);
        _pc.File(L + @"Temp\done\a.msi"); _pc.File(L + @"Temp\done\b.msi");
        _pc.File(L + @"Temp\busy\old.dat"); _pc.File(L + @"Temp\busy\now.dat", ageHours: 1);
        var exe = _pc.File(L + @"Temp\live\tool.exe"); _pc.File(L + @"Temp\live\data.bin");
        Assert.Equal(["a.msi", "b.msi", "old.tmp"], Names(Item(Scan(exe), "user-temp")));
    }

    [Fact]
    public void A_file_copied_in_today_counts_as_recent_even_if_its_contents_are_old()
    {
        var p = _pc.File(L + @"Temp\setup.dll"); File.SetCreationTimeUtc(p, FakePc.Now.AddMinutes(-5));
        Assert.Null(Item(Scan(), "user-temp"));
    }

    [Fact]
    public void Links_are_never_followed()
    {
        _pc.File(@"Users\me\Documents\photo.jpg"); _pc.File(L + @"Temp\old.tmp");
        _pc.Junction(L + @"Temp\link", Path.Combine(_pc.Root, @"Users\me\Documents"));
        _pc.Junction(L + "D3DSCache", Path.Combine(_pc.Root, @"Users\me\Documents"));
        var r = Scan();
        Assert.Equal(["old.tmp"], Names(Item(r, "user-temp")));
        Assert.Null(Item(r, "shaders"));
    }

    [Fact]
    public void Browser_cache_is_found_but_never_sign_ins_or_history()
    {
        const string d = L + @"Google\Chrome\User Data\Default\";
        foreach (var f in new[] { "Preferences", "Login Data", "History", @"Network\Cookies", @"Local Storage\leveldb\1.ldb" }) _pc.File(d + f);
        _pc.File(d + @"Cache\Cache_Data\data_1"); _pc.File(d + @"Code Cache\js\index");
        _pc.File(L + @"Mozilla\Firefox\Profiles\x.default\cache2\entries\AA"); _pc.File(R + @"Mozilla\Firefox\Profiles\x.default\logins.json");
        var all = Scan();
        Assert.Equal(["AA", "data_1", "index"], Names(Item(all, "browsers")));
        Assert.DoesNotContain(all.Items.SelectMany(i => i.Files), f => f.Path.Contains("Login", StringComparison.OrdinalIgnoreCase));
        // History and cookies are their own items, and never ticked
        Assert.All(all.Items.Where(i => i.Files.Any(f => f.Path.Contains("Cookies") || f.Path.Contains("History"))), i => Assert.False(i.Ticked));
    }

    [Fact]
    public void An_app_folder_called_Cache_needs_proof_that_it_is_a_browser_style_cache()
    {
        _pc.File(R + @"ChatApp\Local State"); _pc.File(R + @"ChatApp\Cache\f_01");
        _pc.File(R + @"PhotoEditor\Cache\unsaved-work.psd");
        Assert.Equal(["f_01"], Names(Item(Scan(), "apps")));
    }

    [Fact]
    public void Unfinished_downloads_only_after_a_week_and_never_finished_ones()
    {
        _pc.File(@"Users\me\Downloads\movie.mp4.crdownload"); _pc.File(@"Users\me\Downloads\now.zip.part", ageHours: 30); _pc.File(@"Users\me\Downloads\holiday.zip");
        Assert.Equal(["movie.mp4.crdownload"], Names(Item(Scan(), "unfinished")));
    }

    [Fact]
    public void Windows_folder_only_gives_up_its_known_junk()
    {
        _pc.File(@"Windows\MEMORY.DMP"); _pc.File(@"Windows\explorer.exe"); _pc.File(@"Windows\System32\a.dmp"); _pc.File(@"Windows\Temp\x.log"); _pc.File(@"Windows\SoftwareDistribution\DataStore\DataStore.edb");
        Assert.Empty(Scan().Items);
        Assert.Equal(["MEMORY.DMP", "x.log"], new CleanupScanner(_pc.Known, CleanupRules.BuiltIn()) { AdminItems = true, RunningPrograms = () => [], NowUtc = FakePc.Now }.Scan(null, default).Items.SelectMany(i => i.Files).Select(f => Path.GetFileName(f.Path)).Order());
    }

    [Fact]
    public void Project_build_files_need_a_real_project_and_are_never_ticked()
    {
        _pc.File(@"Code\Site\package.json", ageHours: 3000); _pc.File(@"Code\Site\package-lock.json", ageHours: 3000); _pc.File(@"Code\Site\node_modules\big.js", 2_000_000);
        _pc.File(@"Code\Tool\Cargo.toml"); _pc.File(@"Code\Tool\src\main.rs", ageHours: 5); _pc.File(@"Code\Tool\target\debug\tool.exe", 2_000_000);
        _pc.File(@"Code\Py\.venv\pyvenv.cfg"); _pc.File(@"Code\Py\.venv\Lib\x.dll", 2_000_000);
        // An installed app that carries node_modules, a photo folder called target, and a normal "bin" folder
        _pc.File(@"Apps\Editor\package.json"); _pc.File(@"Apps\Editor\node_modules\core.js", 2_000_000);
        _pc.File(@"Photos\target\a.jpg", 2_000_000); _pc.File(@"Games\Racer\bin\racer.exe", 2_000_000); _pc.File(L + @"Programs\X\package.json"); _pc.File(L + @"Programs\X\package-lock.json"); _pc.File(L + @"Programs\X\node_modules\x.js", 2_000_000);
        var found = Scan().Groups.Single(g => g.Id == "projects").Items;
        Assert.Equal(["Py", "Site", "Tool"], found.Select(i => i.Title).Order());
        Assert.All(found, i => Assert.False(i.Ticked));
        Assert.Equal(CleanupKind.Warn, found.Single(i => i.Title == "Py").Kind);
        Assert.Equal("In use lately", found.Single(i => i.Title == "Tool").Tag);
        Assert.Equal("Idle", found.Single(i => i.Title == "Site").Tag);
    }

    [Fact]
    public void Parts_of_an_installed_app_are_not_offered_as_projects()
    {
        _pc.File(@"Comfy-Desktop\Installs\UI\requirements.txt"); _pc.File(@"Comfy-Desktop\Installs\UI\.venv\pyvenv.cfg"); _pc.File(@"Comfy-Desktop\Installs\UI\.venv\x.dll", 2_000_000);
        _pc.File(@"Users\me\.studio\plug\package.json"); _pc.File(@"Users\me\.studio\plug\yarn.lock"); _pc.File(@"Users\me\.studio\plug\node_modules\x.js", 2_000_000);
        Assert.Empty(Scan().Items);
    }

    [Fact]
    public void Shared_cache_files_do_not_count_as_space_you_get_back()
    {
        var a = _pc.File(L + @"uv\cache\a.dll", 100_000); _pc.File(L + @"uv\cache\b.dll", 100_000);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{Path.Combine(_pc.Root, "in-use.dll")}\" \"{a}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        var i = Item(Scan(), "developer")!;
        Assert.Equal((2, 100_000L), (i.FileCount, i.Bytes));
    }

    [Fact]
    public void Scanning_changes_nothing()
    {
        for (var i = 0; i < 20; i++) { _pc.File(L + $@"Temp\f{i}.tmp"); _pc.File(L + $@"D3DSCache\{i}\x.bin"); _pc.File(L + $@"app-updater\{i}.exe"); }
        string Snapshot() => string.Join("\n", Directory.EnumerateFiles(_pc.Root, "*", SearchOption.AllDirectories).Order().Select(f => $"{f}|{new FileInfo(f).Length}|{File.GetLastWriteTimeUtc(f).Ticks}"));
        var before = Snapshot();
        Assert.Equal(60, Scan().Items.Sum(i => i.FileCount));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void Every_file_offered_passes_the_full_safety_check()
    {
        _pc.File(L + @"Temp\a.tmp"); _pc.File(L + @"D3DSCache\b"); _pc.File(@"Users\me\Downloads\c.part"); _pc.File(L + @"npm-cache\_cacache\d");
        var guard = new SafetyGuard(_pc.Known);
        var r = Scan();
        Assert.Equal(4, r.Items.Sum(i => i.FileCount));
        foreach (var i in r.Items) foreach (var f in i.Files) Assert.Equal("", guard.CheckNow(f.Path, f.Root, i.Purpose, RemovalMode.Permanent).Reason);
    }

    [Fact]
    public void Cancelling_stops_the_scan() =>
        Assert.ThrowsAny<OperationCanceledException>(() => new CleanupScanner(_pc.Known, CleanupRules.BuiltIn()) { IncludeRecycleBin = false, ProjectRoots = [] }.Scan(null, new CancellationToken(true)));

    [Fact]
    public void Built_in_rules_never_tick_anything_with_a_downside()
    {
        var items = CleanupRules.BuiltIn().Groups.SelectMany(g => g.Items).ToList();
        Assert.All(items.Where(i => i.Kind == CleanupKind.Warn), i => { Assert.False(i.Ticked); Assert.NotEqual("", i.Warning); });
        Assert.Equal(items.Count, items.Select(i => i.Id).Distinct().Count());
        Assert.Throws<InvalidDataException>(() => CleanupRules.Parse("""{"groups":[{"id":"a","title":"a","items":[{"id":"b","title":"b","ticked":true,"kind":"warn"}]}]}"""));
    }

    [Fact]
    public void Reads_recycle_bin_index_files()
    {
        const string original = @"C:\Users\me\Documents\Old project.zip";
        var when = new DateTime(2026, 11, 3, 8, 0, 0, DateTimeKind.Utc);
        byte[] data = [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes(12345L), .. BitConverter.GetBytes(when.ToFileTimeUtc()), .. BitConverter.GetBytes(original.Length + 1), .. Encoding.Unicode.GetBytes(original + "\0")];
        var e = RecycleBin.Parse(data, @"C:\$Recycle.Bin\S-1\$IABC123.zip")!;
        Assert.Equal((original, @"C:\$Recycle.Bin\S-1\$RABC123.zip", 12345L, when), (e.OriginalPath, e.StoredPath, e.Bytes, e.DeletedUtc));
        Assert.Null(RecycleBin.Parse(data[..40], "x\\$I1")); Assert.Null(RecycleBin.Parse([1, 2], "x\\$I1"));
    }
}
