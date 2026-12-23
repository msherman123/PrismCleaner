using System.Text.Json;
using System.Text.RegularExpressions;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Scanning;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.Core.Apps;

/// <summary>Microsoft Store apps. Windows keeps these in a separate list, and removes them itself.</summary>
public static partial class StoreApps
{
    public const string Prefix = "Store\\", Command = "store:";
    [GeneratedRegex(@"^[\w.-]+_[\w.]+_\w*_[\w.~-]*_[a-z0-9]{13}$")] private static partial Regex PackageName();

    // Only apps with a Start menu entry: the rest are parts of Windows or of other apps
    const string List = "$n=@{}; Get-StartApps | Where-Object AppID -like '*!*' | ForEach-Object { $f=$_.AppID.Split('!')[0]; if(-not $n[$f]){ $n[$f]=$_.Name } }; " +
        "$a=@(Get-AppxPackage -PackageTypeFilter Main | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' -and $n[$_.PackageFamilyName] } | ForEach-Object { @{f=$_.PackageFamilyName; p=$_.PackageFullName; n=$n[$_.PackageFamilyName]; v=[string]$_.Version; l=[string]$_.InstallLocation; m=$_.Name.Split('.')[0]} }); ConvertTo-Json -Compress -InputObject $a";

    /// <summary>Null if Windows gave no answer, so that a failed look is never mistaken for "all uninstalled".</summary>
    public static List<InstalledApp>? Read(CancellationToken cancel)
    {
        var (code, text) = Ps.RunAsync(List, cancel).GetAwaiter().GetResult();
        return code == 0 ? Parse(text, l => { try { return new SafeWalker(cancel).Measure(l).Bytes; } catch (IOException) { return 0; } }) : null;
    }

    public static List<InstalledApp>? Parse(string json, Func<string, long> measure)
    {
        try
        {
            using var j = JsonDocument.Parse(json);
            return j.RootElement.EnumerateArray().Select(a => { string S(string n) => a.GetProperty(n).GetString() ?? ""; return new InstalledApp(Prefix + S("f"), S("n"), S("m"), S("v"), S("l")) { UninstallCommand = Command + S("p"), Bytes = S("l") == "" ? 0 : measure(S("l")) }; }).ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    public static bool Is(InstalledApp a) => a.Id.StartsWith(Prefix, StringComparison.Ordinal);
    public static string Family(InstalledApp a) => Is(a) ? a.Id[Prefix.Length..] : "";

    public static async Task RemoveAsync(InstalledApp app, CancellationToken cancel)
    {
        var package = app.UninstallCommand.StartsWith(Command, StringComparison.Ordinal) ? app.UninstallCommand[Command.Length..] : "";
        if (!PackageName().IsMatch(package)) throw new IOException("Windows does not recognize this app. Try Windows Settings, Apps.");
        var (code, _) = await Ps.RunAsync("try { Remove-AppxPackage -Package $env:PRISM_PACKAGE -ErrorAction Stop } catch { exit 1 }", cancel, ("PRISM_PACKAGE", package));
        if (code != 0) throw new IOException("Windows could not remove this app. Try Windows Settings, Apps.");
    }
}
