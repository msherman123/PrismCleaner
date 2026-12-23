using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Tools;

public sealed record RunningApp(string Name, long Bytes, int Count, IReadOnlyList<int> Ids);
public sealed record BrowserExtension(string Browser, string Name, string Version, string Folder, bool ReadsAllSites);
public sealed record DefenderStatus(bool RealTime, DateTime? LastQuickScan, DateTime? Definitions);

public static partial class SystemTools
{
    [LibraryImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyWorkingSet(nint process);
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus { public uint Length, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalMemoryStatusEx(ref MemoryStatus s);

    public static (long Total, long Free) Memory() { var s = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() }; GlobalMemoryStatusEx(ref s); return ((long)s.Total, (long)s.Free); }

    public static List<RunningApp> RunningApps()
    {
        var session = Process.GetCurrentProcess().SessionId; var list = new List<(string Name, long Bytes, int Id)>();
        foreach (var p in Process.GetProcesses()) using (p) try { if (p.SessionId == session) list.Add((p.ProcessName, p.WorkingSet64, p.Id)); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return list.GroupBy(p => p.Name).Select(g => new RunningApp(g.Key, g.Sum(p => p.Bytes), g.Count(), g.Select(p => p.Id).ToList())).OrderByDescending(a => a.Bytes).ToList();
    }

    /// <summary>Asks the app's windows to close, as clicking X does, so it can still offer to save work. Never forces it.</summary>
    public static bool AskToClose(RunningApp app)
    {
        var asked = false;
        foreach (var id in app.Ids) try { using var p = Process.GetProcessById(id); asked |= p.CloseMainWindow(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
        return asked;
    }

    /// <summary>Asks Windows to move idle memory out. Apps take back what they need, so the gain is often temporary.</summary>
    public static long FreeMemory()
    {
        var before = Memory().Free;
        foreach (var p in Process.GetProcesses()) using (p) try { EmptyWorkingSet(p.Handle); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        Thread.Sleep(400);
        return Math.Max(0, Memory().Free - before);
    }

    public static async Task<bool> FlushDnsAsync()
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns") { CreateNoWindow = true })!;
        await p.WaitForExitAsync(); return p.ExitCode == 0;
    }

    public static async Task<DefenderStatus?> DefenderAsync(CancellationToken cancel)
    {
        const string ask = "$s=Get-MpComputerStatus; @{r=$s.RealTimeProtectionEnabled; q=$(if($s.QuickScanEndTime){$s.QuickScanEndTime.ToString('o')}); d=$(if($s.AntivirusSignatureLastUpdated){$s.AntivirusSignatureLastUpdated.ToString('o')})} | ConvertTo-Json -Compress";
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), ["-NoProfile", "-NonInteractive", "-Command", ask]) { RedirectStandardOutput = true, CreateNoWindow = true })!;
        var text = await p.StandardOutput.ReadToEndAsync(cancel); await p.WaitForExitAsync(cancel);
        try
        {
            using var j = JsonDocument.Parse(text); var r = j.RootElement;
            DateTime? D(string n) => r.GetProperty(n).ValueKind == JsonValueKind.String && DateTime.TryParse(r.GetProperty(n).GetString(), out var d) ? d : null;
            return r.GetProperty("r").ValueKind is JsonValueKind.True or JsonValueKind.False ? new(r.GetProperty("r").GetBoolean(), D("q"), D("d")) : null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException) { return null; }
    }

    public static List<BrowserExtension> Extensions(KnownPaths known)
    {
        var list = new List<BrowserExtension>();
        (string, string)[] browsers = [("Chrome", @"Google\Chrome"), ("Edge", @"Microsoft\Edge"), ("Brave", @"BraveSoftware\Brave-Browser"), ("Vivaldi", "Vivaldi")];
        foreach (var (browser, folder) in browsers)
        {
            var data = Path.Combine(known.Local, folder, "User Data");
            if (!Directory.Exists(data)) continue;
            foreach (var profile in Directory.GetDirectories(data).Where(d => Directory.Exists(Path.Combine(d, "Extensions"))))
                foreach (var ext in Directory.GetDirectories(Path.Combine(profile, "Extensions")))
                    if (Directory.GetDirectories(ext).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault() is { } version && Manifest(browser, version) is { } e) list.Add(e);
        }
        var profiles = Path.Combine(known.Roaming, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(profiles)) foreach (var p in Directory.GetDirectories(profiles)) list.AddRange(Firefox(Path.Combine(p, "extensions.json")));
        return list.DistinctBy(e => (e.Browser, e.Name)).OrderBy(e => e.Browser).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static List<BrowserExtension> Firefox(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            using var j = JsonDocument.Parse(File.ReadAllText(file));
            return j.RootElement.GetProperty("addons").EnumerateArray().Where(a => a.GetProperty("type").GetString() == "extension" && a.GetProperty("location").GetString() == "app-profile").Select(a =>
            {
                var all = a.TryGetProperty("userPermissions", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("origins", out var o) && o.EnumerateArray().Any(x => x.GetString() is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*");
                return new BrowserExtension("Firefox", a.GetProperty("defaultLocale").GetProperty("name").GetString() ?? "", a.GetProperty("version").GetString() ?? "", a.TryGetProperty("path", out var f) ? f.GetString() ?? "" : "", all);
            }).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return []; }
    }

    static BrowserExtension? Manifest(string browser, string folder)
    {
        try
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using var j = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")), options); var m = j.RootElement;
            var name = m.GetProperty("name").GetString() ?? "";
            if (name.StartsWith("__MSG_"))
            {
                var key = name[6..].TrimEnd('_'); var lang = m.TryGetProperty("default_locale", out var l) ? l.GetString()! : "en";
                using var t = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "_locales", lang, "messages.json")), options);
                name = t.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.Object } v ? v.GetProperty("message").GetString() ?? name : name;
            }
            IEnumerable<string> Strings(string p) => m.TryGetProperty(p, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!) : [];
            var sites = Strings("permissions").Concat(Strings("host_permissions"));
            if (m.TryGetProperty("content_scripts", out var c) && c.ValueKind == JsonValueKind.Array) sites = sites.Concat(c.EnumerateArray().Where(s => s.TryGetProperty("matches", out _)).SelectMany(s => s.GetProperty("matches").EnumerateArray().Select(x => x.GetString() ?? "")));
            return new(browser, name, m.TryGetProperty("version", out var ver) ? ver.GetString() ?? "" : "", folder, sites.Any(s => s is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}
