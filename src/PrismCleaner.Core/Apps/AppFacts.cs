using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Apps;

/// <summary>Everything known about which apps exist and which folders are in use. Collected once per scan.</summary>
public sealed partial record AppFacts
{
    public required IReadOnlyList<InstalledApp> Installed { get; init; }
    /// <summary>Apps this program saw installed earlier that are gone now.</summary>
    public IReadOnlyList<InstalledApp> Removed { get; init; } = [];
    /// <summary>What install tracking saw each app add, by app id.</summary>
    public IReadOnlyDictionary<string, List<Trace>> Traces { get; init; } = new Dictionary<string, List<Trace>>();
    /// <summary>False if Windows did not say which Store apps are installed.</summary>
    public bool StoreKnown { get; init; }
    public IReadOnlyList<string> StorePackages { get; init; } = [];
    /// <summary>Paths mentioned by running programs, services, shortcuts, scheduled tasks and startup entries.</summary>
    public IReadOnlyList<string> UsedPaths { get; init; } = [];
    /// <summary>When each program was last opened, by lower-case path or shortcut name.</summary>
    public IReadOnlyDictionary<string, DateTime> LastOpened { get; init; } = new Dictionary<string, DateTime>();

    public static AppFacts FromSystem(KnownPaths known, IReadOnlyList<InstalledApp> removed) => FromSystem(known, removed, StoreApps.Read(default));
    static AppFacts FromSystem(KnownPaths known, IReadOnlyList<InstalledApp> removed, List<InstalledApp>? store) => new()
    {
        Installed = [.. AppInventory.Read(), .. store ?? []], StoreKnown = store is not null, Removed = removed, StorePackages = ReadStorePackages(), UsedPaths = ReadUsedPaths(known), LastOpened = ReadLastOpened(known),
    };

    static List<string> ReadStorePackages()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        return k?.GetSubKeyNames().Select(n => n.Split('_')[0]).Distinct().ToList() ?? [];
    }

    static List<string> ReadUsedPaths(KnownPaths known)
    {
        var used = new List<string>(CleanupScanner.FindRunningPrograms());
        using (var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            foreach (var s in services?.GetSubKeyNames() ?? [])
                try { using var k = services!.OpenSubKey(s); if (k?.GetValue("ImagePath") is string p) used.Add(p); } catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
            { using var k = hive.OpenSubKey(path); foreach (var n in k?.GetValueNames() ?? []) if (k!.GetValue(n) is string v) used.Add(v); }
        string[] menus = [Path.Combine(known.Roaming, @"Microsoft\Windows\Start Menu"), Path.Combine(known.ProgramData, @"Microsoft\Windows\Start Menu"), Path.Combine(known.Roaming, @"Microsoft\Internet Explorer\Quick Launch"), Path.Combine(known.Profile, "Desktop"), Path.Combine(known.UsersRoot, @"Public\Desktop")];
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var m in menus.Where(Directory.Exists))
            foreach (var l in Directory.EnumerateFiles(m, "*.lnk", all)) try { used.AddRange(PathsIn(File.ReadAllBytes(l))); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var (_, xml) in new Tools.WindowsTasks().Read()) used.AddRange(CommandPathImpl().Matches(xml).Select(m => m.Groups[1].Value));
        return used.Select(u => Environment.ExpandEnvironmentVariables(u).Trim('"').Replace(@"\??\", "")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    [GeneratedRegex(@"<Command>""?([^<""]+)")] private static partial Regex CommandPathImpl();
    [GeneratedRegex(@"[A-Za-z]:\\[^\x00-\x1f""<>|?*]{3,250}")] private static partial Regex AnyPathImpl();

    /// <summary>A shortcut stores its target as text, in one of two encodings.</summary>
    public static IEnumerable<string> PathsIn(byte[] shortcut) =>
        new[] { Encoding.Latin1.GetString(shortcut), Encoding.Unicode.GetString(shortcut), Encoding.Unicode.GetString(shortcut, Math.Min(1, shortcut.Length), Math.Max(0, shortcut.Length - 1)) }
            .SelectMany(t => AnyPathImpl().Matches(t)).Select(m => m.Value).Distinct();

    static Dictionary<string, DateTime> ReadLastOpened(KnownPaths known)
    {
        var found = new Dictionary<string, DateTime>();
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
        foreach (var id in root?.GetSubKeyNames() ?? [])
        {
            using var count = root!.OpenSubKey(id + @"\Count");
            foreach (var n in count?.GetValueNames() ?? [])
                if (count!.GetValue(n) is byte[] { Length: >= 68 } data && BitConverter.ToInt64(data, 60) is > 0 and var ticks)
                {
                    var name = Unscramble(n).Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", known.ProgramFiles[0]).Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", known.ProgramFiles[^1]);
                    if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name);
                    name = name.ToLowerInvariant(); var when = DateTime.FromFileTimeUtc(ticks);
                    if (!found.TryGetValue(name, out var old) || old < when) found[name] = when;
                }
        }
        return found;
    }

    /// <summary>Windows stores these names with every letter shifted by 13.</summary>
    public static string Unscramble(string s) => string.Concat(s.Select(c => c is >= 'a' and <= 'z' ? (char)((c - 'a' + 13) % 26 + 'a') : c is >= 'A' and <= 'Z' ? (char)((c - 'A' + 13) % 26 + 'A') : c));
}
