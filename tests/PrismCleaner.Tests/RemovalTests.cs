using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Tests;

public sealed class RemovalTests : IDisposable
{
    readonly FakePc _pc = new();
    const string L = @"Users\me\AppData\Local\";
    public void Dispose() => _pc.Dispose();
    CleanupResult Scan() => new CleanupScanner(_pc.Known, CleanupRules.BuiltIn()) { IncludeRecycleBin = false, ProjectRoots = [_pc.Root], RunningPrograms = () => [], InstalledApps = () => [], NowUtc = DateTime.UtcNow }.Scan(null, default);
    bool Has(string p) => Path.Exists(Path.Combine(_pc.Root, p));

    [Fact]
    public void Cleans_what_was_found_and_nothing_else()
    {
        _pc.File(L + @"Temp\old\a.tmp", 500); _pc.File(L + @"Temp\new.tmp", ageHours: 1); _pc.File(L + @"D3DSCache\x\1.bin", 300); _pc.File(L + @"Other\keep.dat"); _pc.File(@"Users\me\Documents\keep.docx");
        File.SetAttributes(_pc.File(L + @"D3DSCache\x\readonly.bin", 200), FileAttributes.ReadOnly);
        var r = new Cleaner(_pc.Known).Clean(Scan().Items.Where(i => i.Ticked), null, default);
        Assert.Equal((1000L, 3, 0), (r.Bytes, r.Removed.Count, r.Skipped));
        Assert.False(Has(L + @"Temp\old")); Assert.False(Has(L + @"D3DSCache\x"));
        Assert.True(Has(L + "D3DSCache")); Assert.True(Has(L + "Temp")); Assert.True(Has(L + @"Temp\new.tmp")); Assert.True(Has(L + @"Other\keep.dat")); Assert.True(Has(@"Users\me\Documents\keep.docx"));
    }

    [Fact]
    public void Files_in_use_stay_and_a_temp_folder_in_use_stays_whole()
    {
        var busy = _pc.File(L + @"Temp\app\open.dat"); _pc.File(L + @"Temp\app\closed.dat"); _pc.File(L + @"Temp\free\x.dat");
        var cache = _pc.File(L + @"D3DSCache\open.bin"); _pc.File(L + @"D3DSCache\closed.bin");
        var found = Scan().Items.ToList();
        using var a = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var b = new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var r = new Cleaner(_pc.Known).Clean(found, null, default);
        Assert.Equal((2, 3), (r.Removed.Count, r.InUse));
        Assert.True(Has(L + @"Temp\app\closed.dat")); Assert.True(File.Exists(cache)); Assert.False(Has(L + @"Temp\free"));
    }

    [Fact]
    public void A_file_changed_after_the_scan_stays()
    {
        var f = _pc.File(L + @"D3DSCache\a.bin"); var found = Scan().Items.ToList();
        File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(1, new Cleaner(_pc.Known).Clean(found, null, default).InUse); Assert.True(File.Exists(f));
    }

    [Fact]
    public void A_folder_swapped_for_a_link_after_the_scan_cannot_redirect_the_deletion()
    {
        _pc.File(L + @"D3DSCache\sub\photo.jpg"); var real = _pc.File(@"Users\me\Pictures\photo.jpg");
        var found = Scan().Items.ToList();
        Directory.Delete(Path.Combine(_pc.Known.Local, @"D3DSCache\sub"), true);
        _pc.Junction(L + @"D3DSCache\sub", Path.GetDirectoryName(real)!);
        Assert.Empty(new Cleaner(_pc.Known).Clean(found, null, default).Removed);
        Assert.True(File.Exists(real));
        // Even without the safety check, the delete itself notices it landed somewhere else
        Assert.Equal(DeleteOutcome.Refused, SafeDelete.Remove(Path.Combine(_pc.Known.Local, @"D3DSCache\sub\photo.jpg"), false));
        Assert.True(File.Exists(real));
    }

    [Fact]
    public void A_made_up_item_cannot_remove_your_files()
    {
        var doc = _pc.File(@"Users\me\Documents\a.docx");
        CleanupItem Fake(RemovalPurpose p) => new() { Id = "x", Title = "x", Purpose = p, FoundUtc = DateTime.UtcNow, Files = [new(doc, 1, _pc.Root)] };
        foreach (var p in new[] { RemovalPurpose.TempOrCache, RemovalPurpose.UnfinishedDownload, RemovalPurpose.BuildOutput }) Assert.Equal(1, new Cleaner(_pc.Known).Clean([Fake(p)], null, default).Refused);
        Assert.Throws<InvalidOperationException>(() => new Cleaner(_pc.Known).Clean([Fake(RemovalPurpose.UserFileForGood)], null, default));
        Assert.True(File.Exists(doc));
    }

    [Fact]
    public void Project_build_folder_goes_whole_and_the_source_stays()
    {
        _pc.File(@"Code\T\Cargo.toml"); _pc.File(@"Code\T\src\main.rs"); _pc.File(@"Code\T\target\debug\t.exe", 2_000_000);
        new Cleaner(_pc.Known).Clean(Scan().Items, null, default);
        Assert.False(Has(@"Code\T\target")); Assert.True(Has(@"Code\T\src\main.rs"));
    }

    [Fact]
    public void Own_files_go_to_the_bin_and_come_back()
    {
        var bin = new FolderBin(Path.Combine(_pc.Root, "bin"), 1000); var own = new OwnFiles(_pc.Known, bin);
        var small = _pc.File(@"Users\me\Documents\small.zip", 400); var big = _pc.File(@"Users\me\Documents\big.zip", 5000); var sys = _pc.File(@"Windows\a.dll");
        var plan = own.Plan([(small, 400), (big, 5000), (sys, 1)], RemovalPurpose.UserFile);
        Assert.Equal((small, big, sys), (Assert.Single(plan.ToBin).Path, Assert.Single(plan.TooBig).Path, Assert.Single(plan.Refused).Path));
        Assert.Equal((1, 1), (own.ToBin([(small, 400), (big, 5000)], RemovalPurpose.UserFile) is var r ? r.Removed.Count : 0, r.Refused));
        Assert.False(File.Exists(small)); Assert.True(File.Exists(big));
        Assert.True(own.Plan([(big, 900)], RemovalPurpose.UserFile).PushesOutOlder);
        var entry = Assert.Single(bin.Entries());
        File.WriteAllText(small, "new file"); Assert.NotNull(BinRestore.Restore(entry)); Assert.Equal("new file", File.ReadAllText(small)); File.Delete(small);
        Assert.Null(BinRestore.Restore(entry)); Assert.Equal(400, new FileInfo(small).Length); Assert.Empty(bin.Entries());
        Assert.Single(own.ForGood([(big, 5000)]).Removed); Assert.Equal(1, own.ForGood([(sys, 1)]).Refused); Assert.True(File.Exists(sys));
    }

    [Fact]
    public async Task Moving_checks_the_copy_and_never_overwrites()
    {
        var own = new OwnFiles(_pc.Known, new FolderBin(Path.Combine(_pc.Root, "bin"), 1000)); var f = _pc.File(@"Users\me\Videos\v.mp4", 3_000_000); var to = Path.Combine(_pc.Root, @"E\Moved");
        var bytes = File.ReadAllBytes(f); var date = File.GetLastWriteTimeUtc(f);
        Assert.Equal(Path.Combine(to, "v.mp4"), await own.MoveAsync(f, to, null, default));
        Assert.False(File.Exists(f)); Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(to, "v.mp4"))); Assert.Equal(date, File.GetLastWriteTimeUtc(Path.Combine(to, "v.mp4")));
        var again = _pc.File(@"Users\me\Videos\v.mp4", 10);
        await Assert.ThrowsAsync<IOException>(() => own.MoveAsync(again, to, null, default)); Assert.True(File.Exists(again));
        var other = _pc.File(@"Users\me\Videos\w.mp4", 10);
        using (new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) await Assert.ThrowsAsync<IOException>(() => own.MoveAsync(other, to, null, default));
        Assert.True(File.Exists(other)); Assert.Single(Directory.GetFiles(to));
        await Assert.ThrowsAsync<IOException>(() => own.MoveAsync(_pc.File(@"Program Files\App\a.dat"), to, null, default));
    }

    /// <summary>Puts one tiny file of its own in the real Recycle Bin and takes it out again. Only runs when asked to.</summary>
    [Fact]
    public void The_real_recycle_bin_round_trip()
    {
        if (Environment.GetEnvironmentVariable("PRISM_REAL_BIN") != "1") return;
        var f = _pc.File(@"Users\me\Documents\prism-bin-test.txt", 321); var bin = new WindowsBin();
        Assert.True(bin.Limit(f) > 0);
        Assert.Equal([f], bin.Send([f])); Assert.False(File.Exists(f));
        var e = Assert.Single(bin.Entries(), x => x.OriginalPath.Equals(f, StringComparison.OrdinalIgnoreCase)); Assert.Equal(321, e.Bytes);
        Assert.Null(BinRestore.Restore(e)); Assert.Equal(321, new FileInfo(f).Length); Assert.DoesNotContain(bin.Entries(), x => x.OriginalPath.Equals(f, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Goes through the real helper program and its pipe, without administrator rights and with requests it must refuse.</summary>
    [Theory, InlineData("startup-off", "User|nothing"), InlineData("startup-off", ""), InlineData("delete-everything", "")]
    public async Task The_helper_program_answers_and_refuses(string job, string argument)
    {
        var e = await Assert.ThrowsAsync<IOException>(() => PrismCleaner.Core.Tools.AdminJobs.RunAsync(job, argument, null, elevate: false));
        Assert.DoesNotContain("administrator helper", e.Message);
    }
}
