using System.Diagnostics;
using System.Text.RegularExpressions;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Apps;

public sealed record AppRow(InstalledApp App, DateTime? LastOpened, string Why, bool Unwanted = false);

public enum LeftoverStrength { Strong, Possible, MayHoldYourFiles }
public sealed record Leftover(string Path, long Bytes, int Files, LeftoverStrength Strength, IReadOnlyList<string> Reasons, DateTime TouchedUtc);

public static partial class AppReview
{
    static string Plain(string n) => AppOwnership.Simplify(Version().Replace(n, ""));
    [GeneratedRegex(@"\s+v?\d+(\.\d+)*.*$|\s*\(.*\)")] private static partial Regex Version();

    public static List<AppRow> Review(AppFacts facts, DateTime nowUtc, int unusedDays)
    {
        var twice = facts.Installed.GroupBy(a => Plain(a.Name)).Where(g => g.Key.Length > 2 && g.Select(a => a.Location.ToLowerInvariant()).Where(l => l != "").Distinct().Count() > 1).SelectMany(g => g).ToHashSet();
        return facts.Installed.Select(a =>
        {
            DateTime? last = null; var family = StoreApps.Family(a).ToLowerInvariant();
            foreach (var (name, when) in facts.LastOpened)
                if (((family != "" && name.StartsWith(family + "!", StringComparison.Ordinal)) || (a.Location.Length > 3 && SafetyGuard.IsAtOrUnder(name, a.Location)) || (!name.Contains('\\') && AppOwnership.Simplify(name) == Plain(a.Name))) && (last is null || when > last)) last = when;
            var why = twice.Contains(a) ? "Installed in two places" : last is { } l && (nowUtc - l).TotalDays > unusedDays ? $"Not opened for {(nowUtc - l).TotalDays / 30.4:0} months" : "";
            var extra = Extra(a); return new AppRow(a, last, extra != "" ? extra : why, extra != "" && !extra.StartsWith("Trial", StringComparison.Ordinal));
        }).OrderByDescending(r => r.App.Bytes).ToList();
    }

    // Short on purpose: only names that security companies widely list as bundled extras
    static readonly string[] Bundled = ["Web Companion", "Wave Browser", "OneLaunch", "WebDiscover", "Segurazo", "SAntivirus", "ByteFence", "Search Protect", "Conduit", "Babylon", "SlimCleaner", "DriverUpdate", "WebNavigator", "OneSafe"];
    /// <summary>Toolbars, bundled extras and trials.</summary>
    public static string Extra(InstalledApp a) =>
        Regex.IsMatch(a.Name, @"\btoolbar\b", RegexOptions.IgnoreCase) ? "Browser toolbar" : Bundled.Any(b => Regex.IsMatch(a.Name, $@"\b{Regex.Escape(b)}\b", RegexOptions.IgnoreCase)) ? "Often comes along with other installs" :
        Regex.IsMatch(a.Name, @"\btrial\b", RegexOptions.IgnoreCase) ? "Trial version" : a.Publisher.Contains("WildTangent", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(a.Name, @"^(McAfee (LiveSafe|Total Protection|Personal Security)|Norton (360|Security))", RegexOptions.IgnoreCase) ? "Trial that often comes with new PCs, unless you pay for it" : "";

    /// <summary>Splits a registered uninstall command into the program and its arguments.</summary>
    public static (string Program, string Arguments)? ParseCommand(string command, Func<string, bool> exists)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command == "") return null;
        if (command[0] == '"') { var end = command.IndexOf('"', 1); return end < 2 ? null : (command[1..end], command[(end + 1)..].Trim()); }
        if (command.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase)) { var space = command.IndexOf(' '); return space < 0 ? null : (Path.Combine(Environment.SystemDirectory, "msiexec.exe"), command[(space + 1)..].Trim()); }
        // An unquoted path with spaces: take the shortest piece that is a real program
        for (var i = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); i > 0; i = command.IndexOf(".exe", i + 1, StringComparison.OrdinalIgnoreCase))
            if ((i + 4 == command.Length || command[i + 4] == ' ') && exists(command[..(i + 4)])) return (command[..(i + 4)], command[(i + 4)..].Trim());
        return null;
    }

    /// <summary>Runs the app's own uninstaller and waits for it. Only a path registered with Windows is ever started.</summary>
    public static async Task RunUninstallerAsync(InstalledApp app, CancellationToken cancel)
    {
        if (ParseCommand(app.UninstallCommand, File.Exists) is not { } c || !Path.IsPathFullyQualified(c.Program) || !File.Exists(c.Program)) throw new IOException("This app has no working uninstaller. Try Windows Settings, Apps.");
        using var p = Process.Start(new ProcessStartInfo(c.Program, c.Arguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(c.Program)! });
        if (p is not null) await p.WaitForExitAsync(cancel);
        // Many uninstallers copy themselves elsewhere and finish in a second process
        await Task.Delay(1500, cancel);
    }
}

/// <summary>
/// Finds folders that uninstalled apps left behind. A folder is only suggested when nothing installed, running or
/// scheduled points to it, and each suggestion carries its reasons. Nothing here is ever ticked for the user.
/// </summary>
public sealed class LeftoverFinder(KnownPaths known, AppFacts facts, DateTime nowUtc, CancellationToken cancel)
{
    static readonly string[] OwnFileTypes = [".docx", ".xlsx", ".pptx", ".pdf", ".psd", ".sav", ".save", ".jpg", ".png", ".mp4", ".mp3", ".wav", ".blend", ".sln", ".als", ".flp", ".ess", ".fos"];
    static readonly HashSet<string> TooCommon = ["the", "and", "for", "app", "inc", "llc", "ltd", "gmbh", "corp", "corporation", "software", "technologies", "technology", "studio", "studios", "company", "limited", "games", "entertainment", "systems", "desktop", "launcher", "client", "update", "updater", "tools", "setup", "version", "edition", "windows", "microsoft", "x64", "x86", "bit", "co", "labs", "group", "team", "project", "foundation", "international", "digital", "media", "interactive", "free", "pro"];

    public static string[] Areas(KnownPaths known) => [known.Local, known.LocalLow, known.Roaming, Path.Combine(known.Local, "Programs"), .. known.ProgramFiles, known.ProgramData];

    static IEnumerable<string> Words(string s) => Regex.Split(Regex.Replace(s, "([a-z])([A-Z])", "$1 $2"), "[^A-Za-z0-9]+").Select(w => w.ToLowerInvariant()).Where(w => w.Length >= 3 && !w.All(char.IsDigit) && !TooCommon.Contains(w));

    public List<Leftover> Find(InstalledApp? justRemoved = null)
    {
        var guard = new SafetyGuard(known); var walker = new SafeWalker(cancel); var found = new List<Leftover>();
        var names = facts.Installed.SelectMany(a => new[] { a.Name, a.Publisher }).Concat(facts.StorePackages).Where(n => n != "").ToList();
        var plain = names.Select(AppOwnership.Simplify).Where(n => n.Length >= 3).ToHashSet();
        var words = names.SelectMany(Words).Concat(facts.UsedPaths.SelectMany(p => p.Split('\\').Skip(1)).SelectMany(Words)).ToHashSet();
        var removed = justRemoved is null ? facts.Removed : facts.Removed.Append(justRemoved).ToList();
        bool Traced(InstalledApp a, string folder) => facts.Traces.TryGetValue(a.Id, out var t) && t.Any(x => x.Kind == TraceKind.Folder && x.Name.Equals(folder, StringComparison.OrdinalIgnoreCase));

        foreach (var area in Areas(known).Where(Directory.Exists))
            foreach (var folder in walker.Children(area).Folders)
            {
                cancel.ThrowIfCancellationRequested();
                var name = Path.GetFileName(folder);
                if (name.StartsWith('.') || Guid.TryParse(name, out _) || !guard.CheckPath(folder, area, RemovalPurpose.Leftover, RemovalMode.RecycleBin).Allowed) continue;
                // Evidence that the folder is still wanted. Any one of these is enough to leave it alone.
                if (facts.Installed.Any(a => a.Location.Length > 3 && (SafetyGuard.IsAtOrUnder(a.Location, folder) || SafetyGuard.IsAtOrUnder(folder, a.Location)))) continue;
                if (facts.UsedPaths.Any(p => p.Contains(folder + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                var simple = AppOwnership.Simplify(name);
                var past = removed.FirstOrDefault(r => (r.Location.Length > 3 && SafetyGuard.IsAtOrUnder(r.Location, folder) && !r.Location.Equals(area, StringComparison.OrdinalIgnoreCase)) || SameApp(simple, r.Name) || Traced(r, folder));
                if (facts.Installed.Any(a => Traced(a, folder))) continue;
                if (facts.Installed.Any(a => SameApp(simple, a.Name)) || plain.Contains(simple)) continue;
                // A shared word such as a publisher name keeps the folder, unless we saw this exact app being removed
                if (past is null && (simple.Length < 3 || Words(name).Any(words.Contains) || plain.Any(n => n.Length >= 5 && simple.Length >= 5 && (n.Contains(simple) || simple.Contains(n))))) continue;

                long bytes = 0; var files = 0; var own = false; var newest = DateTime.MinValue; var programs = 0;
                foreach (var f in walker.Files(folder))
                {
                    bytes += f.Bytes; files++; if (f.LastTouchedUtc > newest) newest = f.LastTouchedUtc;
                    var ext = Path.GetExtension(f.Path).ToLowerInvariant();
                    if (ext == ".exe") programs++;
                    own |= (OwnFileTypes.Contains(ext) && past is null) || ext is ".sav" or ".save" or ".docx" or ".psd" || f.Path.Contains(@"\saves\", StringComparison.OrdinalIgnoreCase) || f.Path.Contains(@"\savegames\", StringComparison.OrdinalIgnoreCase) || f.Path.Contains(@"\projects\", StringComparison.OrdinalIgnoreCase);
                }
                if (files == 0) newest = Directory.GetLastWriteTimeUtc(folder);
                var quiet = (nowUtc - newest).TotalDays;
                if (past is null && quiet < 180) continue;
                var reasons = new List<string>();
                if (past is not null) reasons.Add($"{past.Name} was uninstalled");
                reasons.Add("No installed app, startup entry, service, task or shortcut uses it");
                reasons.Add(quiet < 2 ? "Last changed in the last two days" : quiet < 60 ? $"Not changed for {quiet:0} days" : $"Not changed for {quiet / 30.4:0} months");
                if (programs > 0 && past is null) reasons.Add("It still contains a program, so check that you do not start it by hand");
                if (own) reasons.Add("It contains saves or documents that may be yours");
                found.Add(new(folder, bytes, files, own ? LeftoverStrength.MayHoldYourFiles : past is not null ? LeftoverStrength.Strong : LeftoverStrength.Possible, reasons, newest));
            }
        return found.OrderBy(l => l.Strength).ThenByDescending(l => l.Bytes).ToList();
    }

    internal static bool SameApp(string folder, string app)
    {
        var a = AppOwnership.Simplify(Regex.Replace(app, @"\s+v?\d+(\.\d+)*.*$|\s*\(.*\)", ""));
        return a.Length >= 3 && folder.Length >= 3 && (a == folder || AppOwnership.Simplify(app) == folder);
    }
}
