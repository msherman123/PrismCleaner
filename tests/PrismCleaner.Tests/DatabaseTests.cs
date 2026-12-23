using PrismCleaner.Core;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;

namespace PrismCleaner.Tests;

public sealed class DatabaseTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("prism-db-").FullName;
    string DbFile => Path.Combine(_dir, "sub", "prism.db");
    public void Dispose() => Directory.Delete(_dir, true);
    static readonly DateTime Day = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    static CleanupResult Result(params (string Id, bool Ticked, long Bytes)[] items) =>
        new([new("g", "G", "", items.Select(i => new CleanupItem { Id = i.Id, Title = i.Id.ToUpperInvariant(), Ticked = i.Ticked, Bytes = i.Bytes, FileCount = 1 }).ToList())], Day, TimeSpan.FromSeconds(3), 2);

    [Fact]
    public void Scans_survive_a_restart_and_show_what_changed()
    {
        long a, b;
        using (var db = new AppDatabase(DbFile)) { a = db.SaveScan(Result(("temp", true, 100), ("dev", false, 50))); }
        using (var db = new AppDatabase(DbFile))
        {
            b = db.SaveScan(Result(("temp", true, 700), ("bin", false, 20), ("dev", false, 50)));
            Assert.Equal([b, a], db.Scans().Select(s => s.Id));
            Assert.Equal(new ScanRecord(b, Day, 3, 700, 70, 2), db.Scans()[0]);
            Assert.Equal([("TEMP", 600L), ("BIN", 20L)], db.Changes(a, b));
        }
    }

    [Fact]
    public void Notices_apps_that_arrive_leave_and_come_back()
    {
        using var db = new AppDatabase(DbFile);
        InstalledApp chat = new("U\\chat", "Chat", "Acme", "1", @"C:\Chat"), game = new("U\\game", "Game", "Fun", "1", "");
        db.SaveApps([chat], Day);
        Assert.Empty(db.AppChanges());
        db.SaveApps([chat with { Version = "2" }, game], Day.AddDays(1));
        Assert.Equal([new AppChange("Game", "Fun", Day.AddDays(1), false)], db.AppChanges());
        db.SaveApps([game], Day.AddDays(2));
        Assert.Equal(new AppChange("Chat", "Acme", Day.AddDays(2), true), db.AppChanges()[0]);
        db.SaveApps([], Day.AddDays(3));
        Assert.Equal(2, db.AppChanges().Count);
        db.SaveApps([chat, game], Day.AddDays(4));
        Assert.Equal(new AppChange("Chat", "Acme", Day.AddDays(4), false), db.AppChanges()[0]);
    }

    [Fact]
    public void Tracks_items_and_keeps_the_first_size()
    {
        using var db = new AppDatabase(DbFile);
        db.Track(@"D:\Big", "Big", TrackMode.Track, 10, Day); db.Track(@"d:\big", "Big", TrackMode.AlwaysKeep, 30, Day.AddDays(1));
        Assert.Equal(new TrackedItem(@"D:\Big", "Big", TrackMode.AlwaysKeep, Day, 10, 30), Assert.Single(db.Tracked()));
        db.Untrack(@"D:\BIG"); Assert.Empty(db.Tracked());
    }

    [Fact]
    public void Records_removals()
    {
        using var db = new AppDatabase(DbFile);
        var id = db.AddRemoval(Day, "Cleanup", [(@"C:\a", 5), (@"C:\b", 7)], 2, false);
        Assert.Equal(new Removal(id, Day, "Cleanup", 12, 2, 2, false), Assert.Single(db.Removals()));
    }

    [Fact]
    public void This_pc_has_installed_apps() => Assert.NotEmpty(AppInventory.Read());

    [Theory]
    [InlineData(0, "0 bytes")] [InlineData(2048, "2 KB")] [InlineData(1610612736, "1.5 GB")] [InlineData(107374182400, "100 GB")] [InlineData(-2097152, "-2 MB")]
    public void Sizes_read_naturally(long bytes, string text) => Assert.Equal(text, Sizes.Format(bytes));
}
