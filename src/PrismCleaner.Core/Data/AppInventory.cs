using Microsoft.Win32;

namespace PrismCleaner.Core.Data;

public sealed record InstalledApp(string Id, string Name, string Publisher, string Version, string Location);

/// <summary>Reads the list Windows shows under Installed apps (desktop apps only).</summary>
public static class AppInventory
{
    public static List<InstalledApp> Read()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        (RegistryHive, RegistryView, string)[] places = [(RegistryHive.LocalMachine, RegistryView.Registry64, "M64"), (RegistryHive.LocalMachine, RegistryView.Registry32, "M32"), (RegistryHive.CurrentUser, RegistryView.Registry64, "U")];
        foreach (var (hive, view, tag) in places)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(path);
            foreach (var id in list?.GetSubKeyNames() ?? [])
            {
                using var k = list!.OpenSubKey(id);
                string S(string n) => (k?.GetValue(n) as string)?.Trim() ?? "";
                if (k is null || S("DisplayName") is not { Length: > 0 } name || k.GetValue("SystemComponent") is 1 || S("ParentKeyName") != "") continue;
                apps[$"{tag}\\{id}"] = new($"{tag}\\{id}", name, S("Publisher"), S("DisplayVersion"), S("InstallLocation").Trim('"'));
            }
        }
        return [.. apps.Values];
    }
}
