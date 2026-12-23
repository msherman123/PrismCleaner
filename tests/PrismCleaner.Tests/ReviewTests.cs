using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Files;
using PrismCleaner.Core.Scanning;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.Tests;

public sealed class ReviewTests : IDisposable
{
    readonly FakePc _pc = new();
    const string L = @"Users\me\AppData\Local\", R = @"Users\me\AppData\Roaming\", D = @"Users\me\Downloads\";
    public void Dispose() => _pc.Dispose();
    static InstalledApp App(string name, string publisher = "", string location = "") => new("U\\" + name, name, publisher, "1", location);
    FileOwner Owner(params InstalledApp[] apps) => new(_pc.Known, new AppOwnership(apps));
    FileReview Review(params InstalledApp[] apps) => new(_pc.Known, Owner(apps), FakePc.Now);

    [Fact]
    public void Drive_scan_adds_up_and_does_not_follow_links()
    {
        _pc.File(@"A\B\C\one.bin", 2_000_000); _pc.File(@"A\two.bin", 1_500_000); _pc.File("three.bin", 10); _pc.Junction(@"A\link", Path.Combine(_pc.Root, "Users"));
        var r = new DriveScan(default).Run([_pc.Root]); var root = Assert.Single(r.Drives);
        Assert.Equal((3_500_010L, 3), (root.Bytes, root.FileCount));
        var a = root.Folders[0]; Assert.Equal(("A", 3_500_000L), (a.Name, a.Bytes)); Assert.Equal(Path.Combine(_pc.Root, @"A\B\C"), a.Folders[0].Folders[0].Path);
        Assert.Equal(2, r.Files.Count);
    }

    [Fact]
    public void Large_files_are_sorted_with_reasons_and_app_files_are_locked()
    {
        FoundFile F(string p, double days = 200) => new(Path.Combine(_pc.Root, p), 500 << 20, FakePc.Now.AddDays(-days));
        _pc.File(@"Data\pack\x.txt");
        var r = Review(App("Photo Tool 3")).Large([F(D + "setup.exe"), F(D + "new.exe", 3), F(@"Data\disc.iso"), F(@"Data\pack.zip"), F(@"Data\tool-1.2.zip"), F(@"Data\tool-1.10.zip"), F(@"Data\movie.mp4"), F(@"Games\steamapps\common\g\data.pak"), F(@"PhotoTool\lib.dat"), F(L + @"X\cache.db"), F(@"Data\m.gguf")], 100 << 20).ToDictionary(x => Path.GetFileName(x.Path));
        Assert.Equal(["disc.iso", "pack.zip", "setup.exe", "tool-1.2.zip"], r.Values.Where(x => x.Verdict == Verdict.ProbablyNotNeeded).Select(x => Path.GetFileName(x.Path)).Order());
        Assert.Equal(["movie.mp4", "new.exe", "tool-1.10.zip"], r.Values.Where(x => x.Verdict == Verdict.YourCall).Select(x => Path.GetFileName(x.Path)).Order());
        Assert.Equal(["cache.db", "data.pak", "lib.dat"], r.Values.Where(x => x.Verdict == Verdict.Locked).Select(x => Path.GetFileName(x.Path)).Order());
        Assert.False(r.ContainsKey("m.gguf"));
        Assert.Contains("extra memory", Owner().Lock(@"C:\pagefile.sys"));
    }

    [Fact]
    public void Ai_models_in_several_formats_are_pointed_out_but_split_models_are_not()
    {
        FoundFile F(string p) => new(Path.Combine(_pc.Root, p), 900 << 20, FakePc.Now.AddDays(-9));
        var r = Review().AiModels([F(@"M\model.safetensors"), F(@"M\model.fp16.safetensors"), F(@"M\big-00001-of-00002.safetensors"), F(@"M\big-00002-of-00002.safetensors"), F(@"N\solo.gguf")]);
        Assert.Equal(2, r.Count(x => x.Tag == "Several formats")); Assert.Equal(2, r.Count(x => x.Tag == "Split model")); Assert.Equal("", r.Single(x => x.Path.EndsWith("solo.gguf")).Tag);
    }

    [Fact]
    public void Duplicates_need_identical_contents_and_always_keep_one()
    {
        var a = _pc.File(@"Users\me\Documents\a.bin", 2_000_000, 500); var b = _pc.File(D + "b.bin", 2_000_000, 900); var c = _pc.File(@"Users\me\Documents\c.bin", 2_000_000); var x = File.ReadAllBytes(c); x[1_000_000] = 1; File.WriteAllBytes(c, x);
        _pc.File(@"Program Files\App\same.bin", 2_000_000);
        var files = new DriveScan(default).Run([_pc.Root]).Files; var finder = new DuplicateFinder(_pc.Known, Owner(), default);
        var s = Assert.Single(finder.Find(files, null));
        Assert.Equal((a, b), (s.Keep.Path, Assert.Single(s.Others).Path));
        Assert.True(finder.StillSame(s.Keep, s.Others[0])); x[0] = 9; File.WriteAllBytes(b, x); Assert.False(finder.StillSame(s.Keep, s.Others[0]));
    }

    [Fact]
    public void Similar_photos_match_resized_copies_only()
    {
        string Picture(string name, int w, int seed)
        {
            var h = w * 3 / 4; var px = new byte[w * h]; var rnd = new Random(seed); var tiles = new byte[12, 9]; for (var i = 0; i < 12; i++) for (var j = 0; j < 9; j++) tiles[i, j] = (byte)rnd.Next(256);
            for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) px[y * w + x] = tiles[x * 12 / w, y * 9 / h];
            var p = _pc.File(@"Users\me\Pictures\" + name); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, px, w))); using var s = File.Create(p); e.Save(s); return p;
        }
        var big = Picture("trip.png", 800, 1); var small = Picture("trip-small.png", 400, 1); Picture("other.png", 800, 2); _pc.File(@"Users\me\Pictures\broken.jpg");
        var s = Assert.Single(new SimilarPhotos(default).Find(Review().UserPictures(default), null));
        Assert.Equal((big, small), (s.Keep.Path, Assert.Single(s.Others).Path));
    }

    [Fact]
    public void Leftovers_leave_everything_alone_that_anything_still_uses()
    {
        foreach (var p in new[] { R + @"OldChat\data.db", R + @"NewChat\data.db", L + @"AcmeCloud\x", L + @"SvcApp\svc.exe", @"Program Files\Linked\l.exe", R + @"Microsoft\x", L + @"Packages\p\x", L + @"StoreThing\x", R + @"Mystery\x", R + @"GoneGame\saves\1.sav" }) _pc.File(p, ageHours: 9000);
        _pc.File(R + @"Fresh\x", ageHours: 100); _pc.File(R + @"GoneToday\x", ageHours: 1);
        var facts = new AppFacts
        {
            Installed = [App("New Chat 5.1"), App("Drive Sync", "Acme Inc.")], Removed = [App("Old Chat 2.0"), App("Gone Game"), App("Gone Today")], StorePackages = ["Contoso.StoreThing"],
            UsedPaths = [Path.Combine(_pc.Known.Local, @"SvcApp\svc.exe") + " -run", Path.Combine(_pc.Known.ProgramFiles[0], @"Linked\l.exe")],
        };
        var r = new LeftoverFinder(_pc.Known, facts, FakePc.Now, default).Find().ToDictionary(l => Path.GetFileName(l.Path), l => l.Strength);
        Assert.Equal(new Dictionary<string, LeftoverStrength> { ["OldChat"] = LeftoverStrength.Strong, ["GoneToday"] = LeftoverStrength.Strong, ["Mystery"] = LeftoverStrength.Possible, ["GoneGame"] = LeftoverStrength.MayHoldYourFiles }.OrderBy(x => x.Key), r.OrderBy(x => x.Key));
    }

    [Fact]
    public void App_list_shows_what_is_unused_or_installed_twice()
    {
        var facts = new AppFacts
        {
            Installed = [App("Editor 1.0", "", @"C:\E1"), App("Editor 2.0", "", @"C:\E2"), App("Paint", "", @"C:\Paint"), App("Chat", "", @"C:\Chat"), App("Never")],
            LastOpened = new Dictionary<string, DateTime> { [@"c:\paint\paint.exe"] = FakePc.Now.AddDays(-400), ["chat"] = FakePc.Now.AddDays(-2) },
        };
        var r = AppReview.Review(facts, FakePc.Now, 180).ToDictionary(x => x.App.Name, x => x.Why);
        Assert.Equal(["Installed in two places", "Installed in two places", "Not opened for 13 months", "", ""], new[] { "Editor 1.0", "Editor 2.0", "Paint", "Chat", "Never" }.Select(n => r[n]));
    }

    [Theory]
    [InlineData("\"C:\\App One\\un.exe\" /S", "C:\\App One\\un.exe", "/S")]
    [InlineData("C:\\App One\\un.exe /S", "C:\\App One\\un.exe", "/S")]
    [InlineData("C:\\App One\\un.exe", "C:\\App One\\un.exe", "")]
    public void Reads_uninstall_commands(string command, string program, string arguments) => Assert.Equal((program, arguments), AppReview.ParseCommand(command, p => p == @"C:\App One\un.exe"));

    [Fact]
    public void Reads_msi_and_rejects_broken_commands()
    {
        Assert.Equal("/X{1}", AppReview.ParseCommand("MsiExec.exe /X{1}", _ => false)!.Value.Arguments);
        Assert.Null(AppReview.ParseCommand("", _ => true)); Assert.Null(AppReview.ParseCommand("C:\\gone\\un.exe", _ => false));
    }

    [Fact]
    public void Reads_the_winget_table()
    {
        const string t = "\r   - \r                \rName            Id              Version  Available Source\r\n--------------------------------------------------------\r\nPhoto Tool      Acme.PhotoTool  1.0.0    1.2.0     winget\r\nChat            Chat.Chat       2.1      3.0       winget\r\n2 upgrades available.\r\n";
        Assert.Equal([new("Photo Tool", "Acme.PhotoTool", "1.0.0", "1.2.0"), new("Chat", "Chat.Chat", "2.1", "3.0")], Winget.Parse(t));
        Assert.Empty(Winget.Parse("No installed package found.")); Assert.Empty(Winget.Parse(""));
    }

    [Fact]
    public void Shortcuts_and_scrambled_names_can_be_read()
    {
        byte[] lnk = [1, 2, .. System.Text.Encoding.Latin1.GetBytes(@"C:\App\a.exe"), 0, 5, .. System.Text.Encoding.Unicode.GetBytes(@"D:\Über\b.exe"), 0, 0];
        Assert.Contains(@"C:\App\a.exe", AppFacts.PathsIn(lnk)); Assert.Contains(AppFacts.PathsIn(lnk), p => p.StartsWith(@"D:\Über\b.exe"));
        Assert.Equal("Chrome.lnk", AppFacts.Unscramble("Puebzr.yax"));
    }

    [Fact]
    public void Startup_apps_switch_off_and_on_without_losing_them()
    {
        var name = @"Software\PrismCleanerTest-" + Guid.NewGuid().ToString("N");
        using var user = Registry.CurrentUser.CreateSubKey(name + @"\user"); using var machine = Registry.CurrentUser.CreateSubKey(name + @"\machine");
        try
        {
            using (var k = user.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run")) k.SetValue("Chat", @"C:\none\chat.exe");
            var s = new Startup(user, machine, _pc.Root + @"\none", _pc.Root + @"\none");
            Assert.True(Assert.Single(s.Read()).Enabled);
            s.Set(StartupPlace.User, "Chat", false); Assert.False(Assert.Single(s.Read()).Enabled);
            s.Set(StartupPlace.User, "Chat", true); Assert.True(Assert.Single(s.Read()).Enabled);
            Assert.Throws<IOException>(() => s.Set(StartupPlace.User, "Other", false));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name); }
    }

    [Fact]
    public void The_admin_helper_only_does_jobs_on_its_list()
    {
        _pc.File(@"Windows\Temp\old\a.log", 700); _pc.File(@"Windows\System32\a.dll"); var doc = _pc.File(@"Users\me\Documents\a.txt");
        string Do(string job, string arg = "") => AdminJobs.Execute(job, arg, (_, _) => { }, _pc.Known, () => throw new InvalidOperationException());
        Assert.Equal(700, System.Text.Json.JsonSerializer.Deserialize<List<PrismCleaner.Core.Cleanup.CleanupItem>>(Do(AdminJobs.ScanWindows), AdminJobs.Json)!.Single().Files.Single().Bytes);
        Assert.Contains("\"Removed\":[]", Do(AdminJobs.CleanWindows, doc)); Assert.True(File.Exists(doc));
        var cleaned = System.Text.Json.JsonSerializer.Deserialize<PrismCleaner.Core.Removal.CleanReport>(Do(AdminJobs.CleanWindows, "windows-temp"), AdminJobs.Json)!; Assert.Equal(700, cleaned.Bytes); Assert.False(Directory.Exists(Path.Combine(_pc.Root, @"Windows\Temp\old"))); Assert.True(File.Exists(Path.Combine(_pc.Root, @"Windows\System32\a.dll")));
        Assert.Throws<ArgumentException>(() => Do("delete", doc)); Assert.Throws<ArgumentException>(() => Do(AdminJobs.StartupOff, "User|x")); Assert.Throws<ArgumentException>(() => Do(AdminJobs.StartupOff, doc));
    }

    [Fact]
    public void Growth_names_the_folder_that_caused_it()
    {
        using var db = new AppDatabase(Path.Combine(_pc.Root, "db", "p.db"));
        PrismCleaner.Core.Cleanup.CleanupResult none = new([], FakePc.Now, TimeSpan.Zero, 0); const long G = 1L << 30;
        var a = db.SaveScan(none, [(@"C:\Users", 10 * G), (@"C:\Users\me", 9 * G), (@"C:\Users\me\Videos", 2 * G), (@"D:\Games", 5 * G)]);
        var b = db.SaveScan(none, [(@"C:\Users", 14 * G), (@"C:\Users\me", 13 * G), (@"C:\Users\me\Videos", 6 * G), (@"D:\Games", 5 * G)]);
        Assert.Equal([(@"C:\Users\me\Videos", 4 * G)], db.Growth(a, b));
    }
}
