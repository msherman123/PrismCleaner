using Microsoft.Win32;

namespace PrismCleaner.Core.Data;

public sealed record InstalledApp(string Id, string Name, string Publisher, string Version, string Location)
{
    public string UninstallCommand { get; init; } = "";
    public long Bytes { get; init; }
    public DateTime? InstalledOn { get; init; }
}

/// <summary>Reads the list Windows shows under Installed apps (desktop apps only).</summary>
public static class AppInventory
{
    const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> Read()
    {
        var apps = new List<InstalledApp>();
        (RegistryHive, RegistryView, string)[] places = [(RegistryHive.LocalMachine, RegistryView.Registry64, "M64"), (RegistryHive.LocalMachine, RegistryView.Registry32, "M32"), (RegistryHive.CurrentUser, RegistryView.Registry64, "U")];
        foreach (var (hive, view, tag) in places)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view); using var list = root.OpenSubKey(Uninstall);
            if (list is not null) apps.AddRange(ReadFrom(list, tag));
        }
        // Some installers register the same app twice
        return apps.GroupBy(a => (a.Name.ToLowerInvariant(), a.Version, a.Location.ToLowerInvariant(), a.UninstallCommand.ToLowerInvariant())).Select(g => g.First()).ToList();
    }

    public static IEnumerable<InstalledApp> ReadFrom(RegistryKey list, string tag)
    {
        foreach (var id in list.GetSubKeyNames())
        {
            using var k = list.OpenSubKey(id);
            string S(string n) => (k?.GetValue(n) as string)?.Trim() ?? "";
            if (k is null || S("DisplayName") is not { Length: > 0 } name || k.GetValue("SystemComponent") is 1 || S("ParentKeyName") != "" || S("ReleaseType") is "Hotfix" or "Security Update" or "Update") continue;
            var command = S("UninstallString");
            // Windows Installer apps often register "change" (/I) as their uninstall command
            if (k.GetValue("WindowsInstaller") is 1 && Guid.TryParse(id, out _)) command = $"MsiExec.exe /X{id}";
            yield return new($"{tag}\\{id}", name, S("Publisher"), S("DisplayVersion"), S("InstallLocation").Trim('"').TrimEnd('\\'))
            {
                UninstallCommand = command, Bytes = k.GetValue("EstimatedSize") is int kb ? (long)(uint)kb << 10 : 0,
                InstalledOn = DateTime.TryParseExact(S("InstallDate"), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null,
            };
        }
    }
}
