using System.Security.Cryptography;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Removal;

public sealed record BinPlan(IReadOnlyList<(string Path, long Bytes)> ToBin, IReadOnlyList<(string Path, long Bytes)> TooBig, IReadOnlyList<(string Path, string Why)> Refused, bool PushesOutOlder);

/// <summary>Removes and moves files that belong to the person using the PC.</summary>
public sealed class OwnFiles(KnownPaths known, IBin bin)
{
    readonly SafetyGuard _guard = new(known);

    /// <summary>Works out beforehand what fits in the Recycle Bin, so nothing is deleted for good by surprise.</summary>
    public BinPlan Plan(IEnumerable<(string Path, long Bytes)> items, RemovalPurpose purpose)
    {
        var fits = new List<(string, long)>(); var big = new List<(string, long)>(); var no = new List<(string, string)>();
        foreach (var (p, b) in items)
        {
            var v = _guard.CheckNow(p, Path.GetPathRoot(p) ?? "", purpose, RemovalMode.RecycleBin);
            if (!v.Allowed) no.Add((p, v.Reason)); else if (b > bin.Limit(p)) big.Add((p, b)); else fits.Add((p, b));
        }
        var used = bin.Entries().GroupBy(e => Path.GetPathRoot(e.OriginalPath) ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(e => e.Bytes), StringComparer.OrdinalIgnoreCase);
        var pushes = fits.GroupBy(f => Path.GetPathRoot(f.Item1)!, StringComparer.OrdinalIgnoreCase).Any(g => used.GetValueOrDefault(g.Key) > 0 && used[g.Key] + g.Sum(f => f.Item2) > bin.Limit(g.First().Item1));
        return new(fits, big, no, pushes);
    }

    public CleanReport ToBin(IReadOnlyList<(string Path, long Bytes)> items, RemovalPurpose purpose)
    {
        var report = new CleanReport();
        var ok = items.Where(i => { var fine = _guard.CheckNow(i.Path, Path.GetPathRoot(i.Path)!, purpose, RemovalMode.RecycleBin).Allowed && i.Bytes <= bin.Limit(i.Path); if (!fine) report.Refused++; return fine; }).ToList();
        if (ok.Count == 0) return report;
        var moved = bin.Send(ok.Select(i => i.Path).ToList()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var i in ok) if (moved.Contains(i.Path)) report.Removed.Add(i); else report.InUse++;
        return report;
    }

    /// <summary>For single files the bin cannot hold, after a separate warning.</summary>
    public CleanReport ForGood(IReadOnlyList<(string Path, long Bytes)> files)
    {
        var report = new CleanReport();
        foreach (var f in files)
            if (!File.Exists(f.Path) || !_guard.CheckNow(f.Path, Path.GetPathRoot(f.Path)!, RemovalPurpose.UserFileForGood, RemovalMode.Permanent).Allowed) report.Refused++;
            else if (SafeDelete.Remove(f.Path, false) == DeleteOutcome.Deleted) report.Removed.Add(f); else report.InUse++;
        return report;
    }

    /// <summary>Copies a file, compares the copy byte for byte by checksum, and only then removes the original.</summary>
    public async Task<string> MoveAsync(string from, string toFolder, IProgress<double>? progress, CancellationToken cancel)
    {
        var v = _guard.CheckNow(from, Path.GetPathRoot(from)!, RemovalPurpose.UserFileForGood, RemovalMode.Permanent);
        if (!v.Allowed) throw new IOException(v.Reason);
        var source = new FileInfo(from); var to = Path.Combine(toFolder, source.Name);
        if (Path.Exists(to)) throw new IOException("A file with that name is already in the new place.");
        Directory.CreateDirectory(toFolder);
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(toFolder))!).AvailableFreeSpace < source.Length + (1L << 30)) throw new IOException("There is not enough free space on that drive.");
        var written = source.LastWriteTimeUtc; var part = to + ".prism-moving";
        try
        {
            byte[] first, second;
            // Nobody else may write to the original while it is being copied
            using (var lockRead = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
                using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[1 << 20]; long done = 0; int n;
                    while ((n = await lockRead.ReadAsync(buffer, cancel)) > 0) { hash.AppendData(buffer, 0, n); await output.WriteAsync(buffer.AsMemory(0, n), cancel); done += n; progress?.Report(done * .7 / Math.Max(1, source.Length)); }
                    output.Flush(true); first = hash.GetHashAndReset();
                }
                using (var check = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan)) second = await SHA256.HashDataAsync(check, cancel);
                if (!first.AsSpan().SequenceEqual(second)) throw new IOException("The copy did not match the original, so the original was kept.");
                File.SetLastWriteTimeUtc(part, written); File.Move(part, to);
            }
            if (SafeDelete.Remove(from, false) != DeleteOutcome.Deleted) { File.Delete(to); throw new IOException("The original is in use, so it was not moved."); }
            progress?.Report(1);
            return to;
        }
        finally { if (File.Exists(part)) File.Delete(part); }
    }
}
