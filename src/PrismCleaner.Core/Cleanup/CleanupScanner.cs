using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Cleanup;

/// <summary>Finds what Cleanup can offer. Reads only: there is no code here that changes or removes a file.</summary>
public sealed class CleanupScanner(KnownPaths known, CleanupRules rules)
{
    readonly SafetyGuard _guard = new(known);

    /// <summary>Folders searched for software projects. Null means every fixed drive.</summary>
    public IReadOnlyList<string>? ProjectRoots { get; init; }
    /// <summary>The helper sets this to look only at what needs administrator access.</summary>
    public bool AdminItems { get; init; }
    public bool IncludeRecycleBin { get; init; } = true;
    public Func<CleanupItem> ReadBin { get; init; } = () => RecycleBin.Describe(RecycleBin.Entries(FixedDrives()));
    public Func<IReadOnlyCollection<string>> RunningPrograms { get; init; } = FindRunningPrograms;
    public Func<IReadOnlyList<InstalledApp>> InstalledApps { get; init; } = AppInventory.Read;
    public DateTime NowUtc { get; init; } = DateTime.UtcNow;

    public Task<CleanupResult> ScanAsync(IProgress<ScanProgress>? progress, CancellationToken cancel) => Task.Run(() => Scan(progress, cancel), cancel);

    public CleanupResult Scan(IProgress<ScanProgress>? progress, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew(); var started = DateTime.UtcNow;
        var walker = new SafeWalker(cancel);
        var running = RunningPrograms();
        long found = 0; var done = 0;
        var jobs = new List<(string Group, int Order, string Title, Func<IReadOnlyList<CleanupItem>> Run)>();
        foreach (var g in rules.Groups)
        {
            var order = 0;
            if (g.Finder == "projects" && !AdminItems) jobs.Add((g.Id, order++, "Software projects", () => new ProjectFinder(known, _guard, walker, new AppOwnership(InstalledApps()), NowUtc, cancel).Find(ProjectRoots ?? FixedDrives())));
            if (g.Finder == "recycle-bin" && IncludeRecycleBin && !AdminItems) jobs.Add((g.Id, order++, "Recycle Bin", () => ReadBin() is { FileCount: > 0 } b ? [b] : []));
            foreach (var i in g.Items.Where(i => i.Admin == AdminItems)) jobs.Add((g.Id, order++, i.Title, () => [ScanItem(i, walker, running)]));
        }

        var results = new ConcurrentDictionary<(string, int), IReadOnlyList<CleanupItem>>();
        Parallel.ForEach(Partitioner.Create(jobs, EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, j =>
        {
            progress?.Report(new(j.Title, Interlocked.Read(ref found), (double)Volatile.Read(ref done) / jobs.Count));
            var items = j.Run();
            results[(j.Group, j.Order)] = items;
            var total = Interlocked.Add(ref found, items.Sum(i => i.Bytes));
            progress?.Report(new(j.Title, total, (double)Interlocked.Increment(ref done) / jobs.Count));
        });

        // One file is only ever counted once, under the first item that claims it
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<CleanupGroup>();
        foreach (var g in rules.Groups)
        {
            var items = new List<CleanupItem>();
            foreach (var item in results.Where(r => r.Key.Item1 == g.Id).OrderBy(r => r.Key.Item2).SelectMany(r => r.Value))
            {
                // (the bin can hold several deleted files that had the same name)
                var files = item.Files.Where(f => seen.Add(f.Path) || item.Id == "recycle-bin").ToList();
                if (files.Count == 0) continue;
                files.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
                items.Add(item with { Files = files, FileCount = files.Count == item.Files.Count ? item.FileCount : files.Count, Bytes = files.Sum(f => f.Bytes) });
            }
            if (items.Count > 0) groups.Add(new(g.Id, g.Title, g.Note, items));
        }
        return new(groups, started, clock.Elapsed, walker.UnreadableFolders);
    }

    CleanupItem ScanItem(ItemRule rule, SafeWalker walker, IReadOnlyCollection<string> running)
    {
        var files = new List<CleanupFile>(); var held = 0;
        foreach (var loc in rule.Locations)
        {
            var cutoff = loc.MinAgeHours > 0 ? NowUtc.AddHours(-loc.MinAgeHours) : DateTime.MaxValue;
            foreach (var root in Expand(loc.Path))
            {
                if (loc.NeedsBeside.Length > 0 && !loc.NeedsBeside.Any(n => Path.Exists(Path.Combine(Path.GetDirectoryName(root)!, n)))) continue;
                try { if (SafetyGuard.PassesThroughLink(root)) continue; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

                long Frees(FoundFile f) => loc.SharesFiles && f.Bytes >= 65536 && HardLinks.IsShared(f.Path) ? 0 : f.Bytes;

                bool Wanted(FoundFile f) => (loc.Match.Length == 0 || loc.Match.Any(m => FileSystemName.MatchesSimpleExpression(m, Path.GetFileName(f.Path))))
                    && f.LastTouchedUtc < cutoff && _guard.CheckPath(f.Path, root, rule.Purpose, RemovalMode.Permanent).Allowed;

                if (loc.WholeEntries)
                {
                    var (dirs, top) = walker.Children(root);
                    foreach (var f in top) if (Wanted(f)) files.Add(new(f.Path, f.Bytes, root)); else held++;
                    foreach (var d in dirs)
                    {
                        // A folder something is still using often mixes old and new files, so it is all or nothing
                        if (running.Any(p => SafetyGuard.IsAtOrUnder(p, d))) { held++; continue; }
                        var inside = walker.Files(d).ToList();
                        if (inside.Count > 0 && inside.All(Wanted)) files.AddRange(inside.Select(f => new CleanupFile(f.Path, f.Bytes, root))); else held += inside.Count;
                    }
                }
                else
                {
                    var all = loc.TopOnly ? walker.Children(root).Files : walker.Files(root, d => loc.SkipFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase));
                    foreach (var f in all) if (Wanted(f)) files.Add(new(f.Path, Frees(f), root)); else if (!loc.TopOnly) held++;
                }
            }
        }
        return new CleanupItem
        {
            Id = rule.Id, Title = rule.Title, Note = rule.Note, Ticked = rule.Ticked, Kind = rule.Kind, Purpose = rule.Purpose, Warning = rule.Warning, Admin = rule.Admin, FoundUtc = NowUtc, WholeEntries = rule.Locations.Any(l => l.WholeEntries),
            Files = files, FileCount = files.Count, Bytes = files.Sum(f => f.Bytes), Held = held,
        };
    }

    /// <summary>Fills in %NAMES% and wildcards. Folders that do not exist are left out.</summary>
    public IEnumerable<string> Expand(string pattern)
    {
        var p = pattern.Replace("%TEMP%", known.Temp).Replace("%WINDIR%", known.Windows).Replace("%PROGRAMDATA%", known.ProgramData).Replace("%LOCALAPPDATA%", known.Local)
            .Replace("%LOCALLOW%", known.LocalLow).Replace("%APPDATA%", known.Roaming).Replace("%USERPROFILE%", known.Profile).Replace("%DOWNLOADS%", known.Downloads)
            .Replace("%SYSTEMDRIVE%", known.SystemDrive.TrimEnd('\\'));
        if (p.Contains('%')) throw new InvalidDataException($"Unknown name in cleanup location: {pattern}");
        var parts = p.Split('\\');
        IEnumerable<string> paths = [parts[0] + "\\"];
        foreach (var part in parts.Skip(1))
            paths = part.Contains('*') ? paths.SelectMany(b => Subfolders(b, part)) : paths.Select(b => Path.Combine(b, part));
        return paths.Where(Directory.Exists).ToList();
    }

    static IEnumerable<string> Subfolders(string folder, string pattern)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder, pattern) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static List<string> FixedDrives() => DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList();

    public static HashSet<string> FindRunningPrograms()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
            using (p)
                try { if (p.MainModule?.FileName is { } f) found.Add(f); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return found;
    }
}
