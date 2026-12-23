using Microsoft.Win32;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.Core.Apps;

public enum TraceKind { Folder, Startup, Service, Task, Shortcut }
/// <param name="Target">The program it starts, or the folder itself.</param>
public sealed record Trace(TraceKind Kind, string Name, string Target);

/// <summary>Install tracking: notes what appeared on the PC together with a new app, so a later uninstall can be checked against it.</summary>
public static class AppTraces
{
    public static List<Trace> Snapshot(KnownPaths known, Startup startup, RegistryKey machine, ITaskList tasks, DeadEntries entries, CancellationToken cancel)
    {
        var walker = new SafeWalker(cancel); var list = new List<Trace>();
        foreach (var area in LeftoverFinder.Areas(known).Where(Directory.Exists)) list.AddRange(walker.Children(area).Folders.Select(f => new Trace(TraceKind.Folder, f, f)));
        list.AddRange(startup.Read().Select(e => new Trace(TraceKind.Startup, $"{e.Place}|{e.Name}", e.Command)));
        using (var services = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            foreach (var n in services?.GetSubKeyNames() ?? [])
                try { using var k = services!.OpenSubKey(n); if (k?.GetValue("ImagePath") is string p) list.Add(new(TraceKind.Service, n, Environment.ExpandEnvironmentVariables(p))); } catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        list.AddRange(tasks.Read().Select(t => new Trace(TraceKind.Task, t.Path, t.Xml.Length > 20_000 ? "" : string.Join(' ', System.Text.RegularExpressions.Regex.Matches(t.Xml, "<Command>([^<]+)").Select(m => m.Groups[1].Value)))));
        foreach (var (file, _) in entries.Shortcuts()) { cancel.ThrowIfCancellationRequested(); list.Add(new(TraceKind.Shortcut, file, DeadEntries.ReadShortcut(file)?.Target ?? "")); }
        return list.DistinctBy(t => (t.Kind, t.Name.ToLowerInvariant())).ToList();
    }

    /// <summary>Links new things to recently installed apps. Something that could belong to two apps is linked to neither.</summary>
    public static List<(string AppId, Trace Trace)> Match(IEnumerable<Trace> fresh, IReadOnlyList<InstalledApp> recent, IReadOnlyList<InstalledApp> installed)
    {
        var list = new List<(string, Trace)>();
        foreach (var t in fresh)
        {
            var who = recent.Where(a => Belongs(t, a)).ToList();
            if (who.Count == 1 && !installed.Any(a => a.Id != who[0].Id && Belongs(t, a))) list.Add((who[0].Id, t));
        }
        return list;
    }

    static bool Belongs(Trace t, InstalledApp a)
    {
        var name = AppOwnership.Simplify(Path.GetFileNameWithoutExtension(t.Name.Split('|', '\\')[^1]));
        if (LeftoverFinder.SameApp(name, a.Name)) return true;
        if (a.Location.Count(c => c == '\\') < 2) return false;
        return t.Kind == TraceKind.Folder ? SafetyGuard.IsAtOrUnder(t.Name, a.Location) || SafetyGuard.IsAtOrUnder(a.Location, t.Name) : t.Target.Contains(a.Location + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public static string Describe(IEnumerable<Trace> traces) => string.Join(", ", traces.GroupBy(t => t.Kind).OrderBy(g => g.Key).Select(g =>
        g.Count() + " " + g.Key switch { TraceKind.Folder => "folder", TraceKind.Startup => "startup app", TraceKind.Service => "service", TraceKind.Task => "scheduled task", _ => "shortcut" } + (g.Count() == 1 ? "" : "s")));
}
