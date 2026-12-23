using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrismCleaner.Core.Removal;

public enum DeleteOutcome { Deleted, InUse, Refused, Gone }

/// <summary>
/// Deletes one file or one empty folder through an open handle. Windows reports where that handle really points, so a
/// link swapped in after the safety check cannot send the deletion somewhere else.
/// </summary>
public static partial class SafeDelete
{
    const uint Delete = 0x10000, ReadAttributes = 0x80, WriteAttributes = 0x100, Synchronize = 0x100000;
    const uint OpenExisting = 3, OpenLink = 0x00200000, Backup = 0x02000000;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathName(SafeFileHandle file, char* path, uint size, uint flags);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetFileInformationByHandle(SafeFileHandle file, int type, void* info, uint size);

    /// <summary>Opens for deletion, refusing if anything else has it open or if the handle lands on a different path.</summary>
    static SafeFileHandle? Open(string path, bool folder, out DeleteOutcome outcome)
    {
        // Sharing nothing means this fails while any program has the file open, which is what "in use" should mean
        var h = CreateFile(@"\\?\" + path, Delete | ReadAttributes | WriteAttributes | Synchronize, folder ? 7u : 0u, 0, OpenExisting, OpenLink | (folder ? Backup : 0), 0);
        if (h.IsInvalid)
        {
            var e = Marshal.GetLastPInvokeError(); h.Dispose();
            outcome = e is 2 or 3 ? DeleteOutcome.Gone : e is 32 or 33 or 1224 ? DeleteOutcome.InUse : DeleteOutcome.Refused;
            return null;
        }
        if (string.Equals(RealPath(h), path, StringComparison.OrdinalIgnoreCase)) { outcome = DeleteOutcome.Deleted; return h; }
        h.Dispose(); outcome = DeleteOutcome.Refused; return null;
    }

    static unsafe string RealPath(SafeFileHandle h)
    {
        var buffer = new char[32768];
        fixed (char* p = buffer)
        {
            var n = GetFinalPathName(h, p, (uint)buffer.Length, 0);
            var s = n == 0 || n >= buffer.Length ? "" : new string(p, 0, (int)n);
            return s.StartsWith(@"\\?\") ? s[4..] : s;
        }
    }

    public static bool IsInUse(string file)
    {
        using var h = Open(file, false, out var o);
        return o is DeleteOutcome.InUse or DeleteOutcome.Refused;
    }

    public static unsafe DeleteOutcome Remove(string path, bool folder)
    {
        using var h = Open(path, folder, out var outcome);
        if (h is null) return outcome;
        // Delete now, even if read-only (POSIX semantics | ignore read-only); older drives fall back to the plain form
        uint flags = 0x1 | 0x2 | 0x10;
        if (SetFileInformationByHandle(h, 21, &flags, 4)) return DeleteOutcome.Deleted;
        byte yes = 1;
        return SetFileInformationByHandle(h, 4, &yes, 1) ? DeleteOutcome.Deleted : Marshal.GetLastPInvokeError() is 32 or 5 ? DeleteOutcome.InUse : DeleteOutcome.Refused;
    }
}
