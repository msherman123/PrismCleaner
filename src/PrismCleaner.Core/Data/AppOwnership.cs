using System.Text.RegularExpressions;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Data;

/// <summary>Answers "does this folder belong to an app that is installed now?"</summary>
public sealed partial class AppOwnership
{
    readonly HashSet<string> _names;
    readonly List<string> _folders;

    [GeneratedRegex(@"\s+v?\d+(\.\d+)*.*$|\s*\(.*\)")] private static partial Regex VersionPart();

    public AppOwnership(IEnumerable<InstalledApp> apps)
    {
        var list = apps.ToList();
        _names = list.Select(a => Simplify(VersionPart().Replace(a.Name, ""))).Where(n => n.Length >= 4).ToHashSet();
        // Some installers record a drive or a shared folder as their location, which says nothing about ownership
        _folders = list.Select(a => a.Location.TrimEnd('\\')).Where(l => l.Count(c => c == '\\') >= 2 && Path.IsPathFullyQualified(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string Simplify(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    public bool Owns(string path) => path.Split('\\').Skip(1).Any(p => _names.Contains(Simplify(p))) || _folders.Any(f => SafetyGuard.IsAtOrUnder(path, f));
}
