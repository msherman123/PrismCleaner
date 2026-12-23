using System.Security.Principal;
using System.Text;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Cleanup;

public sealed record BinEntry(string OriginalPath, string StoredPath, long Bytes, DateTime DeletedUtc);

/// <summary>Reads what is in your Recycle Bin from the small index files Windows keeps beside each item.</summary>
public static class RecycleBin
{
    public static IEnumerable<BinEntry> Entries(IEnumerable<string> drives)
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        foreach (var drive in drives)
        {
            string[] index;
            try { index = Directory.GetFiles(Path.Combine(drive, "$Recycle.Bin", sid), "$I*"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in index)
            {
                BinEntry? entry = null;
                try { entry = Parse(File.ReadAllBytes(f), f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
                // An index file can outlive the item it describes
                if (entry is not null && Path.Exists(entry.StoredPath)) yield return entry;
            }
        }
    }

    public static BinEntry? Parse(byte[] data, string indexPath)
    {
        if (data.Length < 28) return null;
        var version = BitConverter.ToInt64(data, 0);
        var bytes = BitConverter.ToInt64(data, 8);
        var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(data, 16));
        string path;
        if (version == 2)
        {
            var chars = BitConverter.ToInt32(data, 24);
            if (chars <= 0 || 28 + (long)chars * 2 > data.Length) return null;
            path = Encoding.Unicode.GetString(data, 28, chars * 2);
        }
        else if (version == 1) path = Encoding.Unicode.GetString(data, 24, Math.Min(520, data.Length - 24));
        else return null;
        var name = Path.GetFileName(indexPath);
        return new(path.Split('\0')[0], Path.Combine(Path.GetDirectoryName(indexPath)!, "$R" + name[2..]), bytes, deleted);
    }

    public static CleanupItem Read(IEnumerable<string> drives)
    {
        var entries = Entries(drives).ToList();
        var bytes = entries.Sum(e => e.Bytes);
        return new CleanupItem
        {
            Id = "recycle-bin", Title = "Recycle Bin", Note = $"{entries.Count:N0} deleted items. Emptying it means they can no longer be restored", Kind = CleanupKind.Warn, Purpose = RemovalPurpose.UserFile,
            Warning = "Files you deleted, including anything this app moved there, can no longer be restored.", Tag = bytes > 10_000_000_000 ? "Large" : "",
            Files = entries.Select(e => new CleanupFile(e.OriginalPath + $"  (deleted {e.DeletedUtc.ToLocalTime():d MMM yyyy})", e.Bytes, "")).ToList(), FileCount = entries.Count, Bytes = bytes,
        };
    }
}
