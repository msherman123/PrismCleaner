using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Files;

public sealed class FolderNode(string name, FolderNode? parent)
{
    public string Name => name;
    public FolderNode? Parent => parent;
    public long Bytes { get; set; }
    public int FileCount { get; set; }
    public List<FolderNode> Folders { get; } = [];
    public List<FoundFile> BigFiles { get; } = [];
    public string Path => parent is null ? name : System.IO.Path.Combine(parent.Path, name);
}

public sealed record DriveScanResult(IReadOnlyList<FolderNode> Drives, IReadOnlyList<FoundFile> Files, int UnreadableFolders)
{
    /// <summary>Folders worth remembering, so the next scan can say what grew.</summary>
    public IEnumerable<(string Path, long Bytes)> Landmarks(long least = 1L << 30)
    {
        var pending = new Stack<(FolderNode Node, int Depth)>(Drives.Select(d => (d, 0)));
        while (pending.TryPop(out var x))
        {
            if (x.Depth > 0 && x.Node.Bytes >= least) yield return (x.Node.Path, x.Node.Bytes);
            if (x.Depth < 6) foreach (var f in x.Node.Folders.Where(f => f.Bytes >= least)) pending.Push((f, x.Depth + 1));
        }
    }
}

/// <summary>Walks whole drives once. The Storage Map, large files, duplicates and AI models all use the result.</summary>
public sealed class DriveScan(CancellationToken cancel)
{
    public const long Tracked = 1 << 20, ShownInMap = 20 << 20;

    public DriveScanResult Run(IReadOnlyList<string> roots, IProgress<ScanProgress>? progress = null)
    {
        var walker = new SafeWalker(cancel); var files = new List<FoundFile>(); var drives = new List<FolderNode>();
        long seen = 0; var done = 0; var jobs = new List<(FolderNode Node, string Path)>();
        foreach (var root in roots)
        {
            var drive = new FolderNode(root, null); drives.Add(drive);
            // Two levels down gives enough separate pieces to keep several threads busy
            foreach (var d in Take(drive, root)) foreach (var s in Take(d.Node, d.Path)) jobs.Add(s);
        }
        IEnumerable<(FolderNode Node, string Path)> Take(FolderNode node, string path)
        {
            var (dirs, inside) = walker.Children(path);
            Add(node, inside, files);
            var list = dirs.Select(d => (new FolderNode(Path.GetFileName(d), node), d)).ToList();
            node.Folders.AddRange(list.Select(x => x.Item1));
            return list;
        }
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancel }, job =>
        {
            var mine = new List<FoundFile>();
            Fill(job.Node, job.Path, mine, walker);
            lock (files) files.AddRange(mine);
            var bytes = Interlocked.Add(ref seen, job.Node.Bytes); var n = Interlocked.Increment(ref done);
            if (n % 20 == 0) progress?.Report(new(job.Path, bytes, (double)n / jobs.Count));
        });
        foreach (var d in drives) foreach (var f in d.Folders) { Roll(f); }
        foreach (var d in drives) Roll(d);
        return new(drives, files, walker.UnreadableFolders);

        // The first two levels were filled before their contents were known
        static void Roll(FolderNode n) { foreach (var f in n.Folders) { n.Bytes += f.Bytes; n.FileCount += f.FileCount; } n.Folders.Sort((a, b) => b.Bytes.CompareTo(a.Bytes)); }
    }

    static void Add(FolderNode node, List<FoundFile> inside, List<FoundFile> all)
    {
        foreach (var f in inside)
        {
            node.Bytes += f.Bytes; node.FileCount++;
            if (f.Bytes >= Tracked) all.Add(f);
            if (f.Bytes >= ShownInMap) node.BigFiles.Add(f);
        }
    }

    static void Fill(FolderNode node, string path, List<FoundFile> all, SafeWalker walker)
    {
        var (dirs, inside) = walker.Children(path);
        Add(node, inside, all);
        foreach (var d in dirs)
        {
            var child = new FolderNode(Path.GetFileName(d), node);
            Fill(child, d, all, walker);
            node.Bytes += child.Bytes; node.FileCount += child.FileCount;
            node.Folders.Add(child);
        }
        node.Folders.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        node.BigFiles.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
    }
}

/// <summary>Decides who a file belongs to, so app and Windows files are never offered one by one.</summary>
public sealed class FileOwner(KnownPaths known, AppOwnership apps)
{
    readonly SafetyGuard _guard = new(known);
    static readonly HashSet<string> GameStores = new(StringComparer.OrdinalIgnoreCase) { "steamapps", "XboxGames", "Epic Games", "GOG Games", "Riot Games", "Battle.net", "WindowsApps", "ModifiableWindowsApps", "Ubisoft Game Launcher", "EA Games" };
    static readonly HashSet<string> Workspaces = new(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", ".venv", "venv", "site-packages", "target", "obj", ".svn" };

    /// <summary>Empty if it is your own file, otherwise a short reason it is locked.</summary>
    public string Lock(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        if (name is "pagefile.sys" or "swapfile.sys") return "Windows uses this as extra memory";
        if (name == "hiberfil.sys") return "Windows uses this for sleep and fast startup";
        var parts = path.Split('\\');
        if (parts.Any(GameStores.Contains)) return "Part of a game. Uninstall it from its launcher";
        if (parts.Any(Workspaces.Contains)) return "Part of a software project";
        if (apps.Owns(path)) return "Part of an installed app";
        var v = _guard.CheckPath(path, Path.GetPathRoot(path) ?? "", RemovalPurpose.UserFile, RemovalMode.RecycleBin);
        return v.Allowed ? "" : v.Reason;
    }
}
