using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrismCleaner.Core.Scanning;

public static partial class HardLinks
{
    // Windows stores the dates as pairs of 32-bit values, so there is no padding before them
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Info { public uint Attributes; public long Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out Info info);

    /// <summary>True if the same data is also in use under another name, so removing this one frees nothing.</summary>
    public static bool IsShared(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(h, out var i) && i.Links > 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
