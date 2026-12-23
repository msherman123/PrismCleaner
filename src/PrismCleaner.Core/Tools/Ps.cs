using System.Diagnostics;
using System.Text;

namespace PrismCleaner.Core.Tools;

/// <summary>Runs one of our own fixed PowerShell scripts. Values are passed as variables, never pasted into the script.</summary>
public static class Ps
{
    public static async Task<(int Code, string Output)> RunAsync(string script, CancellationToken cancel, params (string Name, string Value)[] values)
    {
        var system = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0");
        var info = new ProcessStartInfo(Path.Combine(system, "powershell.exe"), ["-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + script])
        { RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        // Only Windows' own modules, so nothing a user account can write to is loaded while running as administrator
        info.Environment["PSModulePath"] = Path.Combine(system, "Modules");
        foreach (var (n, v) in values) info.Environment[n] = v;
        using var p = Process.Start(info)!;
        try { var text = await p.StandardOutput.ReadToEndAsync(cancel); await p.WaitForExitAsync(cancel); return (p.ExitCode, text.Trim()); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } throw; }
    }
}
