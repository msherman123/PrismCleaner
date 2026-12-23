using System.Runtime.InteropServices;
using Microsoft.Win32;
using PrismCleaner.Core.Cleanup;

namespace PrismCleaner.Core.Removal;

public interface IBin
{
    IReadOnlyList<BinEntry> Entries();
    /// <summary>Largest total the bin on this file's drive can hold, or 0 if that drive has no bin.</summary>
    long Limit(string path);
    /// <summary>Moves items to the bin and returns those that arrived there.</summary>
    IReadOnlyList<string> Send(IReadOnlyList<string> paths);
    void Empty();
}

public static class BinRestore
{
    /// <summary>Puts one item back where it was. Never replaces something that is there now.</summary>
    public static string? Restore(BinEntry e)
    {
        if (Path.Exists(e.OriginalPath)) return "Something with the same name is there now.";
        if (!Path.Exists(e.StoredPath)) return "It is no longer in the Recycle Bin.";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(e.OriginalPath)!);
            if (Directory.Exists(e.StoredPath)) Directory.Move(e.StoredPath, e.OriginalPath); else File.Move(e.StoredPath, e.OriginalPath);
            var index = Path.Combine(Path.GetDirectoryName(e.StoredPath)!, "$I" + Path.GetFileName(e.StoredPath)[2..]);
            if (File.Exists(index)) File.Delete(index);
            return null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return x.Message; }
    }
}

public sealed partial class WindowsBin : IBin
{
    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBin(nint window, string? root, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint context, in Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPoint(string mount, char[] name, uint size);

    public IReadOnlyList<BinEntry> Entries() => RecycleBin.Entries(CleanupScanner.FixedDrives()).ToList();
    public void Empty() { _ = SHEmptyRecycleBin(0, null, 7); }

    public long Limit(string path)
    {
        var root = Path.GetPathRoot(path)!;
        try
        {
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed) return 0;
            var name = new char[64];
            if (GetVolumeNameForVolumeMountPoint(root, name, 64))
            {
                var volume = new string(name); var id = volume[volume.IndexOf('{')..(volume.IndexOf('}') + 1)];
                using var k = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + id);
                if (k?.GetValue("NukeOnDelete") is 1) return 0;
                if (k?.GetValue("MaxCapacity") is int mb) return (long)(uint)mb << 20;
            }
            return drive.TotalSize / 20;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return 0; }
    }

    public IReadOnlyList<string> Send(IReadOnlyList<string> paths)
    {
        Exception? error = null;
        // The shell needs its own single-threaded apartment
        var t = new Thread(() =>
        {
            try
            {
                var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
                // Allow undo, no confirmation, recycle, ask for administrator access if needed, and warn rather than silently delete for good
                op.SetOperationFlags(0x0040 | 0x0010 | 0x4000 | 0x00080000 | 0x00040000);
                foreach (var p in paths) { SHCreateItemFromParsingName(p, 0, typeof(IShellItem).GUID, out var item); op.DeleteItem(item, 0); }
                op.PerformOperations();
            }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or OperationCanceledException) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        var moved = paths.Where(p => !Path.Exists(p)).ToList();
        return moved.Count == 0 && error is not null and not OperationCanceledException ? throw new IOException("Windows could not move the items to the Recycle Bin. " + error.Message) : moved;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IShellItem { }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(nint sink, out uint cookie); void Unadvise(uint cookie); void SetOperationFlags(uint flags); void SetProgressMessage(nint message); void SetProgressDialog(nint dialog);
        void SetProperties(nint p); void SetOwnerWindow(nint w); void ApplyPropertiesToItem(IShellItem i); void ApplyPropertiesToItems(nint i); void RenameItem(IShellItem i, nint name, nint sink);
        void RenameItems(nint i, nint name); void MoveItem(IShellItem i, IShellItem to, nint name, nint sink); void MoveItems(nint i, IShellItem to); void CopyItem(IShellItem i, IShellItem to, nint name, nint sink);
        void CopyItems(nint i, IShellItem to); void DeleteItem(IShellItem i, nint sink); void DeleteItems(nint i); void NewItem(IShellItem to, uint attributes, nint name, nint template, nint sink);
        void PerformOperations(); void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}

/// <summary>A stand-in bin made of ordinary folders, for testing without touching the real one.</summary>
public sealed class FolderBin(string folder, long limit) : IBin
{
    string Index => Path.Combine(folder, "index.txt");
    public IReadOnlyList<BinEntry> Entries() => !File.Exists(Index) ? [] : File.ReadAllLines(Index).Select(l => l.Split('|')).Select(p => new BinEntry(p[0], p[1], long.Parse(p[2]), new DateTime(long.Parse(p[3]), DateTimeKind.Utc))).Where(e => Path.Exists(e.StoredPath)).ToList();
    public long Limit(string path) => limit;
    public void Empty() { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    public IReadOnlyList<string> Send(IReadOnlyList<string> paths)
    {
        Directory.CreateDirectory(folder);
        foreach (var p in paths)
        {
            var to = Path.Combine(folder, "$R" + Guid.NewGuid().ToString("N") + Path.GetExtension(p));
            var bytes = File.Exists(p) ? new FileInfo(p).Length : new DirectoryInfo(p).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            if (File.Exists(p)) File.Move(p, to); else Directory.Move(p, to);
            File.AppendAllLines(Index, [$"{p}|{to}|{bytes}|{DateTime.UtcNow.Ticks}"]);
        }
        return paths;
    }
}
