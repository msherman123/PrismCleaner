using System.Text.RegularExpressions;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Files;

public enum Verdict { ProbablyNotNeeded, YourCall, Locked }

public sealed record ReviewFile(string Path, long Bytes, DateTime TouchedUtc, Verdict Verdict, string Why, string Tag = "");

/// <summary>Sorts files into "probably not needed" and "your call", always with a reason.</summary>
public sealed partial class FileReview(KnownPaths known, FileOwner owner, DateTime nowUtc)
{
    static readonly string[] Setup = [".exe", ".msi", ".msix", ".msixbundle", ".appx"], Archives = [".zip", ".7z", ".rar", ".tar", ".gz", ".xz"], Discs = [".iso", ".img"], Models = [".gguf", ".safetensors", ".ckpt", ".pth", ".pt", ".onnx", ".ggml"];
    static readonly string[] Virtual = [".vhd", ".vhdx", ".vmdk", ".vdi"];
    static string Ext(string p) => System.IO.Path.GetExtension(p).ToLowerInvariant();
    public static bool IsModel(string p) => Models.Contains(Ext(p));

    [GeneratedRegex(@"\d+(?:[._]\d+)+")] private static partial Regex VersionNumber();

    string Age(DateTime t)
    {
        var d = (nowUtc - t).TotalDays;
        return d < 2 ? "Changed in the last two days" : d < 60 ? $"Not changed for {d:0} days" : d < 700 ? $"Not changed for {d / 30.4:0} months" : $"Not changed for {d / 365:0} years";
    }

    public List<ReviewFile> Large(IReadOnlyList<FoundFile> files, long least)
    {
        var big = files.Where(f => f.Bytes >= least && !IsModel(f.Path) && !f.Path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) && !f.Path.Contains(@"\System Volume Information\", StringComparison.OrdinalIgnoreCase)).ToList();
        var newest = big.Select(f => (f, m: VersionNumber().Match(Name(f.Path)))).Where(x => x.m.Success && Version.TryParse(x.m.Value.Replace('_', '.'), out _))
            .GroupBy(x => System.IO.Path.GetDirectoryName(x.f.Path) + "|" + VersionNumber().Replace(Name(x.f.Path), "#", 1), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(x => Version.Parse(x.m.Value.Replace('_', '.')))!, StringComparer.OrdinalIgnoreCase);
        return big.Select(f =>
        {
            if (owner.Lock(f.Path) is { Length: > 0 } why) return new ReviewFile(f.Path, f.Bytes, f.LastTouchedUtc, Verdict.Locked, why);
            var e = Ext(f.Path); var age = (nowUtc - f.LastTouchedUtc).TotalDays; var inDownloads = SafetyGuard.IsAtOrUnder(f.Path, known.Downloads);
            string? junk = null;
            if (Setup.Contains(e) && inDownloads && age > 30) junk = "Setup file from more than a month ago. You can download it again";
            else if (Discs.Contains(e) && age > 90) junk = "Old disc image. These are usually needed only once";
            else if (Archives.Contains(e) && Directory.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(f.Path)!, System.IO.Path.GetFileNameWithoutExtension(f.Path)))) junk = "Already unpacked in the folder next to it";
            else if (VersionNumber().Match(Name(f.Path)) is { Success: true } m && Version.TryParse(m.Value.Replace('_', '.'), out var version)
                && newest.TryGetValue(System.IO.Path.GetDirectoryName(f.Path) + "|" + VersionNumber().Replace(Name(f.Path), "#", 1), out var top) && top > version) junk = $"Version {top} is in the same folder";
            return junk is not null ? new ReviewFile(f.Path, f.Bytes, f.LastTouchedUtc, Verdict.ProbablyNotNeeded, junk + ". " + Age(f.LastTouchedUtc))
                : new ReviewFile(f.Path, f.Bytes, f.LastTouchedUtc, Verdict.YourCall, Age(f.LastTouchedUtc), Virtual.Contains(e) ? "Virtual PC disk" : "");
        }).OrderByDescending(f => f.Bytes).ToList();
        static string Name(string p) => System.IO.Path.GetFileName(p);
    }

    public List<ReviewFile> AiModels(IReadOnlyList<FoundFile> files)
    {
        var models = files.Where(f => f.Bytes >= 200 << 20 && IsModel(f.Path) && !f.Path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)).ToList();
        string Stem(string p) => VariantPart().Replace(System.IO.Path.GetFileNameWithoutExtension(p), "").ToLowerInvariant();
        var families = models.GroupBy(f => System.IO.Path.GetDirectoryName(f.Path) + "|" + Stem(f.Path), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        return models.Select(f =>
        {
            var why = owner.Lock(f.Path); var family = families[System.IO.Path.GetDirectoryName(f.Path) + "|" + Stem(f.Path)];
            // A model split into numbered parts needs every part, so the parts are not alternatives to each other
            var other = family.Where(x => x.Path != f.Path && !SplitPart().IsMatch(x.Path)).ToList();
            if (SplitPart().IsMatch(f.Path)) return new ReviewFile(f.Path, f.Bytes, f.LastTouchedUtc, why == "" ? Verdict.YourCall : Verdict.Locked, why == "" ? "One part of a split model. The model needs all of its parts" : why, "Split model");
            return new ReviewFile(f.Path, f.Bytes, f.LastTouchedUtc, why != "" ? Verdict.Locked : Verdict.YourCall,
                why != "" ? why : other.Count > 0 ? "The same folder also has " + string.Join(", ", other.Take(3).Select(x => System.IO.Path.GetFileName(x.Path))) + ". Check which one your app loads" : Age(f.LastTouchedUtc), why == "" && other.Count > 0 ? "Several formats" : "");
        }).OrderByDescending(f => f.Bytes).ToList();
    }
    [GeneratedRegex(@"([._-](fp16|fp32|bf16|f16|f32|int8|int4|q\d\w*(_k(_[sml])?)?|ema|non_ema|openvino|onnx))+$", RegexOptions.IgnoreCase)] private static partial Regex VariantPart();
    [GeneratedRegex(@"\d{5}-of-\d{5}", RegexOptions.IgnoreCase)] private static partial Regex SplitPart();

    public List<ReviewFile> OldDownloads(CancellationToken cancel, int days = 90)
    {
        var walker = new SafeWalker(cancel); var (dirs, files) = walker.Children(known.Downloads); var list = new List<ReviewFile>();
        foreach (var f in files) Add(f.Path, f.Bytes, f.LastTouchedUtc, false);
        foreach (var d in dirs) { var (b, n, newest) = walker.Measure(d); if (n > 0) Add(d, b, newest, true); }
        return list.OrderByDescending(f => f.Bytes).ToList();
        void Add(string p, long bytes, DateTime touched, bool folder)
        {
            if ((nowUtc - touched).TotalDays < days || System.IO.Path.GetFileName(p).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || owner.Lock(p) != "") return;
            var setup = !folder && Setup.Contains(Ext(p));
            list.Add(new(p, bytes, touched, setup ? Verdict.ProbablyNotNeeded : Verdict.YourCall, (setup ? "Setup file. " : folder ? "Folder. " : "") + Age(touched)));
        }
    }

    static readonly string[] Pictures = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".heic", ".tif", ".tiff"];
    public List<FoundFile> UserPictures(CancellationToken cancel)
    {
        var walker = new SafeWalker(cancel); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var list = new List<FoundFile>();
        foreach (var root in known.UserFolders.Concat(known.CloudRoots).Where(Directory.Exists))
            foreach (var f in walker.Files(root)) if (Pictures.Contains(Ext(f.Path)) && seen.Add(f.Path) && owner.Lock(f.Path) == "") list.Add(f);
        return list;
    }
    public static bool IsScreenshot(string path) => path.Contains(@"\Screenshots\", StringComparison.OrdinalIgnoreCase) || ScreenshotName().IsMatch(System.IO.Path.GetFileName(path));
    [GeneratedRegex(@"^(screenshot|screen shot|snip|capture)[\s_-]", RegexOptions.IgnoreCase)] private static partial Regex ScreenshotName();

    public List<ReviewFile> Screenshots(IEnumerable<FoundFile> pictures) => pictures.Where(p => IsScreenshot(p.Path))
        .Select(p => new ReviewFile(p.Path, p.Bytes, p.LastTouchedUtc, (nowUtc - p.LastTouchedUtc).TotalDays > 180 ? Verdict.ProbablyNotNeeded : Verdict.YourCall, Age(p.LastTouchedUtc))).OrderBy(p => p.TouchedUtc).ToList();

    /// <summary>Synced files that take up space here although a copy is in the cloud.</summary>
    public List<ReviewFile> CloudFiles(CancellationToken cancel, long least = 10 << 20)
    {
        var walker = new SafeWalker(cancel); var list = new List<ReviewFile>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in known.CloudRoots.Where(r => System.IO.Path.GetFileName(r).StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) && Directory.Exists(r)))
            foreach (var f in walker.Files(root)) if (f.Bytes >= least && seen.Add(f.Path) && (nowUtc - f.LastTouchedUtc).TotalDays > 30) list.Add(new(f.Path, f.Bytes, f.LastTouchedUtc, Verdict.YourCall, Age(f.LastTouchedUtc)));
        return list.OrderByDescending(f => f.Bytes).ToList();
    }
}
