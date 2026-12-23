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
    public static List<AppUpdate> Parse(string text)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        var rule = lines.FindIndex(l => l.Length > 20 && l.All(c => c == '-'));
        if (rule < 1) return [];
        var starts = Regex.Matches(lines[rule - 1], @"\S+").Select(m => m.Index).ToList();
        if (starts.Count < 4) return [];
        var list = new List<AppUpdate>();
        foreach (var l in lines.Skip(rule + 1))
        {
            if (l.Length <= starts[3] || starts.Take(4).Skip(1).Any(s => l[s - 1] != ' ')) break;
            string Cell(int i) => (i + 1 < starts.Count && l.Length > starts[i + 1] ? l[starts[i]..starts[i + 1]] : l[starts[i]..]).Trim();
            if (SafeId().IsMatch(Cell(1)) && Cell(3) != "") list.Add(new(Cell(0), Cell(1), Cell(2), Cell(3)));
        }
        return list;
    }
}
