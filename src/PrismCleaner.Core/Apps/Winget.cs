using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PrismCleaner.Core.Apps;

public sealed record AppUpdate(string Name, string Id, string Current, string Available);

/// <summary>App updates through winget, the updater that comes with Windows.</summary>
public static partial class Winget
{
    [GeneratedRegex(@"^[A-Za-z0-9][\w.+-]*$")] private static partial Regex SafeId();

    public static async Task<List<AppUpdate>> UpdatesAsync(CancellationToken cancel) => Parse((await RunAsync(["upgrade", "--source", "winget", "--disable-interactivity", "--accept-source-agreements"], cancel)).Output);

    public static async Task<(bool Ok, string Output)> UpdateAsync(string id, CancellationToken cancel)
    {
        if (!SafeId().IsMatch(id)) return (false, "Unexpected app name.");
        var r = await RunAsync(["upgrade", "--id", id, "--exact", "--source", "winget", "--silent", "--disable-interactivity", "--accept-source-agreements", "--accept-package-agreements"], cancel);
        return (r.Code == 0, r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 3) ?? "");
    }

    /// <summary>The winget name for an installed app, or null if winget does not know it for certain.</summary>
    public static async Task<string?> IdForAsync(string name, CancellationToken cancel) => IdFrom((await RunAsync(["list", "--source", "winget", "--disable-interactivity", "--accept-source-agreements"], cancel)).Output, name);

    public static string? IdFrom(string table, string name)
    {
        // winget shortens long names and ends them with a single "..." character
        var hits = Table(table, 3).Where(r => r[0].Equals(name, StringComparison.OrdinalIgnoreCase) || (r[0].EndsWith('\u2026') && r[0].Length > 12 && name.StartsWith(r[0][..^1], StringComparison.OrdinalIgnoreCase))).Select(r => r[1]).Distinct().ToList();
        return hits.Count == 1 && SafeId().IsMatch(hits[0]) ? hits[0] : null;
    }

    public static async Task<bool> CanInstallAsync(string id, CancellationToken cancel) => SafeId().IsMatch(id) && (await RunAsync(["show", "--id", id, "--exact", "--source", "winget", "--disable-interactivity", "--accept-source-agreements"], cancel)).Code == 0;

    public static async Task<bool> InstallAsync(string id, string folder, CancellationToken cancel) => SafeId().IsMatch(id) && Path.IsPathFullyQualified(folder) &&
        (await RunAsync(["install", "--id", id, "--exact", "--source", "winget", "--location", folder, "--silent", "--disable-interactivity", "--accept-source-agreements", "--accept-package-agreements"], cancel)).Code == 0;

    static async Task<(int Code, string Output)> RunAsync(string[] arguments, CancellationToken cancel)
    {
        var info = new ProcessStartInfo("winget.exe", arguments) { RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        Process p;
        try { p = Process.Start(info)!; } catch (System.ComponentModel.Win32Exception) { throw new IOException("winget is not installed. It comes with App Installer in the Microsoft Store."); }
        using (p)
        {
            try { var text = await p.StandardOutput.ReadToEndAsync(cancel); await p.WaitForExitAsync(cancel); return (p.ExitCode, text); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } throw; }
        }
    }

    /// <summary>Reads the table by column position, because the headings are translated on non-English Windows.</summary>
    public static List<AppUpdate> Parse(string text) => Table(text, 4).Where(r => SafeId().IsMatch(r[1]) && r[3] != "").Select(r => new AppUpdate(r[0], r[1], r[2], r[3])).ToList();

    static List<string[]> Table(string text, int columns)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        var rule = lines.FindIndex(l => l.Length > 20 && l.All(c => c == '-'));
        if (rule < 1) return [];
        var starts = Regex.Matches(lines[rule - 1], @"\S+").Select(m => m.Index).ToList();
        if (starts.Count < columns) return [];
        // Rows that do not line up are notes, or names in a wide script, and are left out
        return lines.Skip(rule + 1).Where(l => l.Length > starts[columns - 1] && !starts.Take(columns).Skip(1).Any(s => l[s - 1] != ' '))
            .Select(l => starts.Select((s, i) => l.Length <= s ? "" : (i + 1 < starts.Count && l.Length > starts[i + 1] ? l[s..starts[i + 1]] : l[s..]).Trim()).ToArray()).ToList();
    }
}
