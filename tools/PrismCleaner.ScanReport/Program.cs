// Runs the same scan as the app and prints it. Reads only. Used to check results without the window.
using PrismCleaner.Core;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Safety;

var known = KnownPaths.FromSystem();
var guard = new SafetyGuard(known);
var r = new CleanupScanner(known, CleanupRules.BuiltIn()).Scan(null, default);
Console.WriteLine($"Took {r.Took.TotalSeconds:0.0} s, {r.UnreadableFolders} folders could not be read. Safe {Sizes.Format(r.SafeBytes)}, review {Sizes.Format(r.ReviewBytes)}");
var refused = 0; var gone = 0;
foreach (var g in r.Groups)
{
    Console.WriteLine($"\n== {g.Title}");
    foreach (var i in g.Items)
    {
        Console.WriteLine($"[{(i.Ticked ? 'x' : ' ')}] {Sizes.Format(i.Bytes),9}  {i.Title}  ({i.FileCount:N0} files, {i.Held:N0} held back) {i.Note} {i.Tag}");
        foreach (var f in i.Files.Take(args.Length > 0 ? int.Parse(args[0]) : 3)) Console.WriteLine($"        {Sizes.Format(f.Bytes),9}  {f.Path}");
        if (i.Id != "recycle-bin")
            foreach (var f in i.Files.Where((_, n) => n % 25 == 0))
                if (guard.CheckNow(f.Path, f.Root, i.Purpose, RemovalMode.Permanent) is { Allowed: false } v) { if (!File.Exists(f.Path)) gone++; else { refused++; Console.WriteLine($"        REFUSED {v.Reason}: {f.Path}"); } }
    }
}
Console.WriteLine($"\nRe-checked every 25th file against the disk: {refused} refused, {gone} no longer there.");
