using System.Runtime.InteropServices;

namespace PrismCleaner.Core.Safety;

public static partial class LongPath
{
    [LibraryImport("kernel32.dll", EntryPoint = "GetLongPathNameW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetLongPathName(string shortPath, [Out] char[] buffer, uint size);

    /// <summary>Turns old 8.3 names (PROGRA~1) into the real name. Returns the input if the path does not exist.</summary>
    public static string Expand(string path)
    {
        if (!path.Contains('~')) return path;
        var buffer = new char[32768];
        var n = GetLongPathName(path, buffer, (uint)buffer.Length);
        return n > 0 && n < buffer.Length ? new string(buffer, 0, (int)n) : path;
    }
}
