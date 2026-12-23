using System.Collections.Concurrent;
using System.Numerics;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Files;

/// <param name="Keep">The copy that always stays.</param>
public sealed record FileSet(FoundFile Keep, IReadOnlyList<FoundFile> Others, string KeepWhy);

public sealed class DuplicateFinder(KnownPaths known, FileOwner owner, CancellationToken cancel)
{
    /// <summary>Files that are the same byte for byte. Sizes first, then both ends, then a full checksum.</summary>
    public List<FileSet> Find(IEnumerable<FoundFile> files, IProgress<ScanProgress>? progress)
    {
        var bySize = files.Where(f => f.Bytes >= DriveScan.Tracked).GroupBy(f => f.Bytes).Where(g => g.Skip(1).Any()).Select(g => g.Where(f => owner.Lock(f.Path) == "" && !f.Path.Contains(@"\$Recycle.Bin\")).ToList()).Where(g => g.Count > 1).ToList();
        var sets = new ConcurrentBag<FileSet>(); var done = 0; long found = 0;
        Parallel.ForEach(bySize, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancel }, group =>
        {
            foreach (var near in group.GroupBy(f => Hash(f, true)).Where(g => g.Key != "" && g.Skip(1).Any()))
                foreach (var same in near.GroupBy(f => Hash(f, false)).Where(g => g.Key != "" && g.Skip(1).Any()))
                {
                    // Two names for the same data on disk are not duplicates: removing one frees nothing
                    var real = same.Where(f => !HardLinks.IsShared(f.Path)).ToList();
                    if (real.Count < 2) continue;
                    var keep = real.OrderBy(f => SafetyGuard.IsAtOrUnder(f.Path, known.Downloads)).ThenBy(f => f.LastTouchedUtc).ThenBy(f => f.Path.Length).First();
                    sets.Add(new(keep, real.Where(f => f.Path != keep.Path).ToList(), "Oldest copy outside Downloads"));
                    Interlocked.Add(ref found, keep.Bytes * (real.Count - 1));
                }
            progress?.Report(new("Comparing files", Interlocked.Read(ref found), (double)Interlocked.Increment(ref done) / bySize.Count));
        });
        return sets.OrderByDescending(s => s.Keep.Bytes * s.Others.Count).ToList();
    }

    string Hash(FoundFile f, bool ends)
    {
        try
        {
            using var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            if (s.Length != f.Bytes) return "";
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var b = new byte[ends ? 65536 : 1 << 20]; int n;
            if (ends) { n = s.ReadAtLeast(b, b.Length, false); h.AppendData(b, 0, n); s.Seek(-Math.Min(b.Length, s.Length), SeekOrigin.End); n = s.ReadAtLeast(b, b.Length, false); h.AppendData(b, 0, n); }
            else while ((n = s.Read(b)) > 0) { cancel.ThrowIfCancellationRequested(); h.AppendData(b, 0, n); }
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>Checked again right before removing: the copy being kept must still be there and still be identical.</summary>
    public bool StillSame(FoundFile keep, FoundFile other) => Hash(keep, false) is { Length: > 0 } h && h == Hash(other, false);
}

/// <summary>Photos that look nearly the same, such as bursts and resized copies.</summary>
public sealed class SimilarPhotos(CancellationToken cancel)
{
    sealed record Seen(FoundFile File, ulong Print, int Pixels, double Shape);

    public List<FileSet> Find(IReadOnlyList<FoundFile> pictures, IProgress<ScanProgress>? progress)
    {
        var bag = new ConcurrentBag<Seen>(); var done = 0;
        Parallel.ForEach(pictures, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, p =>
        {
            if (Look(p) is { } s) bag.Add(s);
            var n = Interlocked.Increment(ref done); if (n % 25 == 0) progress?.Report(new("Looking at photos", 0, (double)n / pictures.Count));
        });
        var all = bag.OrderByDescending(s => s.Pixels).ThenByDescending(s => s.File.Bytes).ToList(); var used = new bool[all.Count]; var sets = new List<FileSet>();
        for (var i = 0; i < all.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (used[i]) continue;
            var near = new List<FoundFile>();
            // Everything is compared with the best picture itself, so a chain of small differences cannot join unlike photos
            for (var j = i + 1; j < all.Count; j++)
                if (!used[j] && BitOperations.PopCount(all[i].Print ^ all[j].Print) <= 4 && Math.Abs(all[i].Shape - all[j].Shape) < .03) { used[j] = true; near.Add(all[j].File); }
            if (near.Count > 0) sets.Add(new(all[i].File, near, "Highest resolution"));
        }
        return sets.OrderByDescending(s => s.Others.Sum(o => o.Bytes)).ToList();
    }

    static Seen? Look(FoundFile f)
    {
        try
        {
            using var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int w = frame.PixelWidth, h = frame.PixelHeight;
            if (w < 64 || h < 64) return null;
            s.Position = 0;
            var small = new BitmapImage(); small.BeginInit(); small.CacheOption = BitmapCacheOption.OnLoad; small.CreateOptions = BitmapCreateOptions.IgnoreColorProfile; small.DecodePixelWidth = 9; small.DecodePixelHeight = 8; small.StreamSource = s; small.EndInit();
            var gray = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0); var px = new byte[72]; gray.CopyPixels(px, 9, 0);
            ulong print = 0; for (var y = 0; y < 8; y++) for (var x = 0; x < 8; x++) if (px[y * 9 + x] > px[y * 9 + x + 1]) print |= 1UL << (y * 8 + x);
            // Blank or flat pictures all look alike to this test, so they are left out
            if (px.Max() - px.Min() < 24 || BitOperations.PopCount(print) is < 6 or > 58) return null;
            return new(f, print, w * h, (double)w / h);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException or InvalidOperationException) { return null; }
    }
}
