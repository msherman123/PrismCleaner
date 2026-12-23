using System.IO;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Files;

namespace PrismCleaner.App;

public sealed record ScanResult(CleanupResult Junk, DriveScanResult Drives, AppFacts Facts, List<AppRow> Apps, List<Leftover> Left, List<DeadEntry> Dead, List<ReviewFile> Large, List<ReviewFile> Models, List<ReviewFile> Downloads, List<ReviewFile> Shots, List<ReviewFile> Cloud, DateTime WhenUtc);

/// <summary>One full scan. The window and the automatic scans both use this. It only looks.</summary>
public static class ScanRun
{
    public static long LargeFrom(AppDatabase db) => long.Parse(db.Setting("large-mb", "500")) << 20;
    public static int UnusedDays(AppDatabase db) => int.Parse(db.Setting("unused-months", "6")) * 30;

    /// <summary>Reads the installed apps and records what came, what went, and what came along with it.</summary>
    public static AppFacts Apps(Machine pc, AppDatabase db, DateTime now, CancellationToken cancel)
    {
        var facts = pc.Facts(db.RemovedApps()); db.SaveApps(facts.Installed, now, facts.StoreKnown);
        var fresh = db.SavePlaces(pc.Places(cancel));
        if (fresh.Count > 0) { var recent = db.NewSince(now.AddDays(-30)); db.AddTraces(AppTraces.Match(fresh, facts.Installed.Where(a => recent.Contains(a.Id)).ToList(), facts.Installed)); }
        return facts with { Removed = db.RemovedApps(), Traces = db.Traces() };
    }

    public static ScanResult Do(Machine pc, AppDatabase db, IProgress<ScanProgress> progress, CancellationToken cancel)
    {
        IProgress<ScanProgress> Part(double start, double size) => new Between(progress, start, size);
        var known = pc.Known; var now = DateTime.UtcNow; var months = UnusedDays(db); var from = LargeFrom(db);
        // Windows needs a few seconds to list Store apps, so that runs beside the file scan
        var apps = Task.Run(() => Apps(pc, db, now, cancel), cancel);
        try
        {
            var junk = new CleanupScanner(known, CleanupRules.BuiltIn()) { ProjectRoots = pc.Drives, RunningPrograms = pc.Running, InstalledApps = pc.Installed, ReadBin = () => RecycleBin.Describe(pc.Bin.Entries()), NowUtc = now }.Scan(Part(0, .35), cancel);
            var drives = new DriveScan(cancel).Run(pc.Drives, Part(.35, .45));
            Part(.8, .1).Report(new("Your apps", 0, 0)); var facts = apps.GetAwaiter().GetResult();
            Part(.85, .1).Report(new("Leftovers from old apps", 0, 0)); var left = new LeftoverFinder(known, facts, now, cancel).Find(); var dead = pc.Entries().Find(cancel);
            Part(.93, .07).Report(new("Your files", 0, 0));
            var review = new FileReview(known, new FileOwner(known, new AppOwnership(facts.Installed)), now);
            var result = new ScanResult(junk, drives, facts, AppReview.Review(facts, now, months), left, dead, review.Large(drives.Files, from), review.AiModels(drives.Files), review.OldDownloads(cancel), review.Screenshots(review.UserPictures(cancel)), review.CloudFiles(cancel), now);
            db.SaveScan(junk, drives.Landmarks());
            foreach (var t in db.Tracked()) db.Track(t.Path, t.Label, t.Mode, File.Exists(t.Path) ? new FileInfo(t.Path).Length : drives.Landmarks(0).FirstOrDefault(l => l.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase)).Bytes, now);
            return result;
        }
        finally { try { apps.Wait(CancellationToken.None); } catch (AggregateException) { } }
    }

    sealed class Between(IProgress<ScanProgress> to, double start, double size) : IProgress<ScanProgress> { public void Report(ScanProgress p) => to.Report(p with { Doing = "Looking at: " + p.Doing, Fraction = start + size * p.Fraction }); }
}
