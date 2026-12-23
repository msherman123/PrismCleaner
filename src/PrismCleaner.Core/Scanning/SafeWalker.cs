using System.IO.Enumeration;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Scanning;

public readonly record struct FoundFile(string Path, long Bytes, DateTime LastTouchedUtc);

/// <summary>Lists files without ever following a junction or symbolic link, and without touching cloud-only files.</summary>
public sealed class SafeWalker(CancellationToken cancel)
{
    static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, BufferSize = 65536 };
    int _unreadable;
    public int UnreadableFolders => _unreadable;

    readonly record struct Entry(string Path, long Bytes, DateTime Touched, FileAttributes Attributes);

    IEnumerable<Entry> List(string folder)
    {
        var entries = new List<Entry>();
        try
        {
            var e = new FileSystemEnumerable<Entry>(folder, (ref FileSystemEntry x) =>
            {
                // A file copied out of an installer keeps its old "modified" date, so the later of the two dates counts
                var touched = x.LastWriteTimeUtc > x.CreationTimeUtc ? x.LastWriteTimeUtc : x.CreationTimeUtc;
                return new Entry(x.ToFullPath(), x.IsDirectory ? 0 : x.Length, touched.UtcDateTime, x.Attributes);
            }, Options);
            foreach (var x in e) entries.Add(x);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { Interlocked.Increment(ref _unreadable); }
        return entries;
    }

    public IEnumerable<FoundFile> Files(string root, Func<string, bool>? skipFolder = null)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var dir))
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var e in List(dir))
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0 || SafetyGuard.IsCloudOnly(e.Attributes)) continue;
                if ((e.Attributes & FileAttributes.Directory) == 0) yield return new FoundFile(e.Path, e.Bytes, e.Touched);
                else if (skipFolder is null || !skipFolder(e.Path)) pending.Push(e.Path);
            }
        }
    }

    /// <summary>The direct contents of one folder, links left out.</summary>
    public (List<string> Folders, List<FoundFile> Files) Children(string folder)
    {
        cancel.ThrowIfCancellationRequested();
        var dirs = new List<string>(); var files = new List<FoundFile>();
        foreach (var e in List(folder))
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0 || SafetyGuard.IsCloudOnly(e.Attributes)) continue;
            if ((e.Attributes & FileAttributes.Directory) != 0) dirs.Add(e.Path); else files.Add(new FoundFile(e.Path, e.Bytes, e.Touched));
        }
        return (dirs, files);
    }

    public (long Bytes, int Files, DateTime Newest) Measure(string root)
    {
        long b = 0; var n = 0; var newest = DateTime.MinValue;
        foreach (var f in Files(root)) { b += f.Bytes; n++; if (f.LastTouchedUtc > newest) newest = f.LastTouchedUtc; }
        return (b, n, newest);
    }
}
