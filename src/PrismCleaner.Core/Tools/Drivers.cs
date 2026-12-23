using System.Runtime.InteropServices;
using System.Text.Json;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Tools;

public sealed record DriverUpdate(string Id, string Title, string Maker, long Bytes);
public sealed record DriverPackage(string Inf, string File, string Class, string Maker, string Version, DateTime Date, long Bytes);
public sealed record OldDriver(string Inf, string Name, string Maker, string Version, string Newer, long Bytes);
public sealed record SystemLeftovers(List<OldDriver> Drivers, long OldWindows);

/// <summary>Driver updates come only from Windows Update. Old versions are only ones Windows holds a newer copy of and no device uses.</summary>
public static class Drivers
{
    const string Waiting = "IsInstalled=0 and IsHidden=0 and Type='Driver'";
    static dynamic Session() => Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", true)!)!;

    public static List<DriverUpdate> FindUpdates()
    {
        try
        {
            var list = new List<DriverUpdate>();
            foreach (var u in Session().CreateUpdateSearcher().Search(Waiting).Updates) list.Add(new((string)u.Identity.UpdateID, (string)u.Title, (string)(u.DriverManufacturer ?? ""), (long)(decimal)u.MaxDownloadSize));
            return list;
        }
        catch (COMException e) { throw new IOException("Windows Update did not answer. Check your internet connection and try again. " + $"(0x{e.HResult:X8})"); }
    }

    /// <summary>For the helper. Looks the updates up again and installs only the ones chosen.</summary>
    public static string InstallUpdates(IReadOnlySet<string> ids, Action<double, string> report)
    {
        try
        {
            var session = Session(); dynamic wanted = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl", true)!)!; var n = 0;
            foreach (var u in session.CreateUpdateSearcher().Search(Waiting).Updates) if (ids.Contains((string)u.Identity.UpdateID)) { if (!(bool)u.EulaAccepted) u.AcceptEula(); wanted.Add(u); n++; }
            if (n == 0) return "Those updates are not offered any more.";
            report(.1, "Downloading drivers"); var d = session.CreateUpdateDownloader(); d.Updates = wanted; d.Download();
            report(.5, "Installing drivers"); var i = session.CreateUpdateInstaller(); i.Updates = wanted; var r = i.Install();
            return ((int)r.ResultCode is 2 ? "Drivers installed." : "Windows could not install every driver. See Windows Update for details.") + ((bool)r.RebootRequired ? " Restart your PC to finish." : "");
        }
        catch (COMException e) { throw new IOException($"Windows Update could not install the drivers. (0x{e.HResult:X8})"); }
    }

    public static List<OldDriver> Superseded(IReadOnlyList<DriverPackage> all, IReadOnlySet<string> inUse) =>
        all.Where(p => !p.Class.StartsWith("Printer", StringComparison.OrdinalIgnoreCase)).GroupBy(p => (p.File.ToLowerInvariant(), p.Class.ToLowerInvariant(), p.Maker.ToLowerInvariant())).SelectMany(g =>
        {
            Version V(DriverPackage p) => System.Version.TryParse(p.Version, out var v) ? v : new();
            var top = g.OrderByDescending(p => p.Date).ThenByDescending(V).First();
            return g.Where(p => p != top && (p.Date, V(p)).CompareTo((top.Date, V(top))) < 0 && !inUse.Contains(p.Inf)).Select(p => new OldDriver(p.Inf, p.File, p.Maker, p.Version, top.Version, p.Bytes));
        }).OrderByDescending(d => d.Bytes).ToList();

    /// <summary>Needs administrator rights.</summary>
    public static List<OldDriver> FindOld()
    {
        const string ask = "try { $d=@(Get-WindowsDriver -Online -ErrorAction Stop | ForEach-Object { @{i=$_.Driver; o=$_.OriginalFileName; c=$_.ClassName; p=$_.ProviderName; v=$_.Version; d=$_.Date.ToString('o')} }); $u=@(Get-CimInstance Win32_PnPSignedDriver -ErrorAction Stop | Where-Object InfName | ForEach-Object InfName | Select-Object -Unique) } catch { exit 1 }; ConvertTo-Json -Compress -Depth 4 -InputObject @{d=$d; u=$u}";
        var (code, text) = Ps.RunAsync(ask, default).GetAwaiter().GetResult();
        if (code != 0) throw new IOException("Windows could not list its drivers.");
        using var j = JsonDocument.Parse(text); var used = j.RootElement.GetProperty("u").EnumerateArray().Select(u => u.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // No list of devices means we cannot tell what is in use
        if (used.Count == 0) return [];
        var walker = new SafeWalker(default);
        var all = j.RootElement.GetProperty("d").EnumerateArray().Select(d =>
        {
            string S(string n) => d.GetProperty(n).GetString() ?? ""; var folder = Path.GetDirectoryName(S("o")) ?? "";
            return new DriverPackage(S("i"), Path.GetFileName(S("o")), S("c"), S("p"), S("v"), DateTime.TryParse(S("d"), out var when) ? when : default, folder != "" && Directory.Exists(folder) ? walker.Measure(folder).Bytes : 0);
        }).ToList();
        return Superseded(all, used);
    }

    public static string OldWindows => Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Windows.old");
}
