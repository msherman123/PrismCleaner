using System.Diagnostics;
using Microsoft.Win32;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Tools;

public sealed record ServiceEntry(string Name, string Title, string Company, string Program, bool Automatic);

/// <summary>Background services that came with apps. Windows' own services, drivers and security software are never listed.</summary>
public sealed class Services(KnownPaths known, RegistryKey machine, Action<string, string>? configure = null)
{
    public static Services FromSystem(KnownPaths known) => new(known, Registry.LocalMachine);

    public List<ServiceEntry> Read()
    {
        var found = new List<ServiceEntry>(); using var list = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var n in list?.GetSubKeyNames() ?? [])
            try
            {
                using var k = list!.OpenSubKey(n);
                if (k?.GetValue("Type") is not int type || (type & 0x30) == 0 || (type & 0xC0) != 0 || k.GetValue("Start") is not int start || start is not (2 or 3) || k.GetValue("LaunchProtected") is not null) continue;
                if (k.GetValue("ImagePath") is not string image || AppReview.ParseCommand(image, File.Exists) is not { } c || !File.Exists(c.Program) || SafetyGuard.IsAtOrUnder(c.Program, known.Windows)) continue;
                var company = FileVersionInfo.GetVersionInfo(c.Program).CompanyName?.Trim() ?? "";
                if (company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                var title = k.GetValue("DisplayName") as string; found.Add(new(n, string.IsNullOrWhiteSpace(title) || title[0] == '@' ? n : title, company, c.Program, start == 2));
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return found.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Changes only when it starts. A running service keeps running until the next restart.</summary>
    public void Set(string name, bool automatic)
    {
        if (!Read().Any(s => s.Name == name)) throw new ArgumentException("Unknown service.");
        using var k = machine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}")!;
        var how = !automatic ? "demand" : k.GetValue("DelayedAutostart") is 1 ? "delayed-auto" : "auto";
        if (configure is not null) { configure(name, how); return; }
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), ["config", name, "start=", how]) { CreateNoWindow = true })!;
        p.WaitForExit(); if (p.ExitCode != 0) throw new IOException("Windows did not allow changing this service.");
    }
}
