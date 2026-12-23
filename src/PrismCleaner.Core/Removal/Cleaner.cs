using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Removal;

public sealed class CleanReport
{
    public List<(string Path, long Bytes)> Removed { get; init; } = [];
    public int InUse { get; set; }
    public int Refused { get; set; }
    public long Bytes => Removed.Sum(r => r.Bytes);
    public int Skipped => InUse + Refused;
    public void Add(CleanReport other) { Removed.AddRange(other.Removed); InUse += other.InUse; Refused += other.Refused; }
}

/// <summary>Deletes junk for good. Each file is checked against the safety rules again right before it goes.</summary>
public sealed class Cleaner(KnownPaths known)
{
    readonly SafetyGuard _guard = new(known);

    public CleanReport Clean(IEnumerable<CleanupItem> items, IProgress<ScanProgress>? progress, CancellationToken cancel)
    {
        var list = items.ToList(); var report = new CleanReport();
        long all = Math.Max(1, list.Sum(i => (long)i.Files.Count)), done = 0, bytes = 0;
        foreach (var item in list)
        {
            if (item.Purpose is not (RemovalPurpose.TempOrCache or RemovalPurpose.UnfinishedDownload or RemovalPurpose.BuildOutput or RemovalPurpose.BrowserTrace)) throw new InvalidOperationException("Cleanup only removes junk, not your own files.");
            foreach (var entry in item.WholeEntries ? item.Files.GroupBy(f => Entry(item, f), StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()) : item.Files.Select(f => new List<CleanupFile> { f }))
            {
                // Stopping keeps the record of what already went
                if (cancel.IsCancellationRequested) break;
                if (entry.Count > 1 && entry.Any(f => SafeDelete.IsInUse(f.Path) || Changed(f, item))) { report.InUse += entry.Count; done += entry.Count; continue; }
                foreach (var f in entry)
                {
                    if (++done % 50 == 0) progress?.Report(new(item.Title, bytes, (double)done / all));
                    if (!File.Exists(f.Path)) continue;
                    if (Changed(f, item)) { report.InUse++; continue; }
                    if (!_guard.CheckNow(f.Path, f.Root, item.Purpose, RemovalMode.Permanent).Allowed) { report.Refused++; continue; }
                    switch (SafeDelete.Remove(f.Path, false))
                    {
                        case DeleteOutcome.Deleted: report.Removed.Add((f.Path, f.Bytes)); bytes += f.Bytes; break;
                        case DeleteOutcome.InUse: report.InUse++; break;
                        case DeleteOutcome.Refused: report.Refused++; break;
                    }
                }
            }
            RemoveEmptyFolders(item, report);
            if (cancel.IsCancellationRequested) break;
        }
        return report;
    }

    static string Entry(CleanupItem item, CleanupFile f)
    {
        if (item.Purpose == RemovalPurpose.BuildOutput) return f.Root;
        var end = f.Path.IndexOf('\\', f.Root.Length + 1);
        return end < 0 ? f.Path : f.Path[..end];
    }

    /// <summary>Written to since the scan, so something is using it after all.</summary>
    static bool Changed(CleanupFile f, CleanupItem item) => File.Exists(f.Path) && File.GetLastWriteTimeUtc(f.Path) > item.FoundUtc;

    void RemoveEmptyFolders(CleanupItem item, CleanReport report)
    {
        var folders = new HashSet<(string Path, string Root)>();
        var gone = report.Removed.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in item.Files.Where(f => gone.Contains(f.Path)))
            for (var d = Path.GetDirectoryName(f.Path); d is not null && SafetyGuard.IsAtOrUnder(d, f.Root); d = Path.GetDirectoryName(d))
                if ((d.Length > f.Root.Length || item.Purpose == RemovalPurpose.BuildOutput) && !folders.Add((d, f.Root))) break;
        foreach (var (d, root) in folders.OrderByDescending(x => x.Path.Length))
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any() && _guard.CheckNow(d, root, item.Purpose, RemovalMode.Permanent).Allowed) SafeDelete.Remove(d, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
