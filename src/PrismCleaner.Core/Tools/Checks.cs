using Microsoft.Win32;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Tools;

/// <param name="Open">A Windows settings page or a file to show, or empty.</param>
public sealed record Check(string Title, string Note, bool Fine, string Open = "");
public sealed record AppPermission(string What, string App, string Path, bool Allowed, DateTime? LastUsed, string Settings);

/// <summary>Looks for the usual ways unwanted software takes over a browser or your connection. It only reports.</summary>
public sealed class Checks(KnownPaths known, RegistryKey user, RegistryKey machine)
{
    public List<Check> Hijacks(DeadEntries entries, IReadOnlyList<AppRow> apps, IEnumerable<StartupEntry> startup, ITaskList tasks)
    {
        var list = new List<Check>();
        using (var net = user.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings"))
        {
            var proxy = net?.GetValue("ProxyEnable") is 1 ? net.GetValue("ProxyServer") as string ?? "" : net?.GetValue("AutoConfigURL") as string ?? "";
            list.Add(proxy == "" ? new("Internet connection", "Nothing sits between you and the internet.", true) : new("Internet connection goes through a proxy", $"{proxy}. Normal at work or with some VPNs. Otherwise turn it off.", false, "ms-settings:network-proxy"));
        }
        var hosts = Path.Combine(known.Windows, @"System32\drivers\etc\hosts"); var odd = new List<string>();
        try { if (File.Exists(hosts)) odd = File.ReadLines(hosts).Select(l => l.Split('#')[0].Trim()).Where(l => l != "").Where(l => { var p = l.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries); return p.Length > 1 && !(p[0] is "127.0.0.1" or "::1" or "0.0.0.0") && !p[1].Contains("docker", StringComparison.OrdinalIgnoreCase); }).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        list.Add(odd.Count == 0 ? new("Website addresses", "No websites are redirected on this PC.", true) : new("Websites are redirected on this PC", string.Join(", ", odd.Take(3)) + ". Fine if you or your work set this up.", false, hosts));
        foreach (var (browser, path) in new[] { ("Chrome", @"SOFTWARE\Policies\Google\Chrome"), ("Edge", @"SOFTWARE\Policies\Microsoft\Edge"), ("Brave", @"SOFTWARE\Policies\BraveSoftware\Brave"), ("Firefox", @"SOFTWARE\Policies\Mozilla\Firefox") })
        {
            var forced = new List<string>();
            foreach (var hive in new[] { user, machine })
            {
                using var k = hive.OpenSubKey(path); if (k is null) continue;
                foreach (var (value, what) in new[] { ("HomepageLocation", "home page"), ("DefaultSearchProviderSearchURL", "search engine"), ("ProxyServer", "proxy") }) if (k.GetValue(value) is string { Length: > 0 } v) forced.Add($"{what} {v}");
                using var ext = k.OpenSubKey("ExtensionInstallForcelist"); if (ext is { ValueCount: > 0 }) forced.Add($"{ext.ValueCount} extension{(ext.ValueCount == 1 ? "" : "s")}");
            }
            if (forced.Count > 0) list.Add(new($"{browser} settings are forced", "Set by a policy: " + string.Join(", ", forced) + ". Normal on a work PC, but not at home.", false));
        }
        string[] browsers = ["chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "vivaldi.exe", "opera.exe"]; var changed = 0;
        foreach (var (file, _) in entries.Shortcuts())
            if (DeadEntries.ReadShortcut(file) is { } s && browsers.Contains(Path.GetFileName(s.Target).ToLowerInvariant()) && s.Arguments.Contains("http", StringComparison.OrdinalIgnoreCase) && !s.Arguments.Contains("--app", StringComparison.OrdinalIgnoreCase)) { changed++; list.Add(new($"{Path.GetFileNameWithoutExtension(file)} always opens a website", s.Arguments, false, file)); }
        if (changed == 0) list.Add(new("Browser shortcuts", "None of them open a website you did not ask for.", true));
        var opens = startup.Where(e => e.Enabled && e.Command.Contains("http", StringComparison.OrdinalIgnoreCase)).Select(e => (e.Name, e.Command)).Concat(tasks.Read().Where(t => !t.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)).SelectMany(t => System.Text.RegularExpressions.Regex.Matches(t.Xml, @"<Arguments>([^<]*https?://[^<]*)<").Select(m => (t.Path.TrimStart('\\'), m.Groups[1].Value)))).ToList();
        list.AddRange(opens.Select(o => new Check($"{o.Item1} opens a website by itself", o.Item2, false)));
        if (opens.Count == 0) list.Add(new("Automatic websites", "Nothing opens a website when you sign in or on a schedule.", true));
        var unwanted = apps.Where(a => a.Unwanted).ToList();
        list.AddRange(unwanted.Select(a => new Check(a.App.Name, a.Why + ". You can uninstall it under Applications.", false)));
        if (unwanted.Count == 0) list.Add(new("Unwanted apps", "No known toolbars or bundled extras are installed.", true));
        return list.OrderBy(c => c.Fine).ToList();
    }

    public List<AppPermission> Permissions()
    {
        const string store = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\"; var list = new List<AppPermission>();
        foreach (var (key, what, page) in new[] { ("webcam", "Camera", "webcam"), ("microphone", "Microphone", "microphone"), ("location", "Location", "location"), ("contacts", "Contacts", "contacts"), ("graphicsCaptureProgrammatic", "Screen capture", "graphicscaptureprogrammatic") })
        {
            using var k = user.OpenSubKey(store + key); if (k is null) continue;
            var all = k.GetValue("Value") as string != "Deny";
            foreach (var n in k.GetSubKeyNames().Where(n => n != "NonPackaged")) { using var a = k.OpenSubKey(n)!; Add(n.Split('_')[0].Split('.')[^1], n, a, all); }
            using var desktop = k.OpenSubKey("NonPackaged"); var may = all && desktop?.GetValue("Value") as string != "Deny";
            foreach (var n in desktop?.GetSubKeyNames() ?? []) { using var a = desktop!.OpenSubKey(n)!; var path = n.Replace('#', '\\'); Add(Path.GetFileNameWithoutExtension(path), path, a, may); }

            void Add(string app, string path, RegistryKey a, bool allowed)
            {
                long T(string v) => a.GetValue(v) is long t ? t : 0; var stop = T("LastUsedTimeStop"); var start = T("LastUsedTimeStart");
                DateTime? last = start > 0 && stop == 0 ? DateTime.UtcNow : stop > 0 ? DateTime.FromFileTimeUtc(stop) : null;
                list.Add(new(what, app, path, allowed && a.GetValue("Value") as string != "Deny", last, "ms-settings:privacy-" + page));
            }
        }
        return list.OrderByDescending(p => p.LastUsed ?? DateTime.MinValue).ToList();
    }
}
