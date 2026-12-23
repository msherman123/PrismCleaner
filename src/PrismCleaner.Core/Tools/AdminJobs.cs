using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Core.Tools;

/// <summary>
/// The only things that ever run as administrator. The helper takes a job name from this list, never a file path or a command,
/// and works out for itself what that job may touch.
/// </summary>
public static class AdminJobs
{
    public const string ScanWindows = "scan-windows", CleanWindows = "clean-windows", StartupOn = "startup-on", StartupOff = "startup-off", RestorePoint = "restore-point", RepairWindows = "repair-windows", TidyComponents = "tidy-components", DefenderQuick = "defender-quick";
    public static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    static readonly string[] Names = [ScanWindows, CleanWindows, StartupOn, StartupOff, RestorePoint, RepairWindows, TidyComponents, DefenderQuick];

    public static string Execute(string job, string argument, Action<double, string> report, KnownPaths known, Func<Startup> startup)
    {
        if (!Names.Contains(job)) throw new ArgumentException("Unknown job.");
        var rules = CleanupRules.BuiltIn();
        CleanupResult Scan() => new CleanupScanner(known, rules) { AdminItems = true, NowUtc = DateTime.UtcNow }.Scan(new Direct<ScanProgress>(p => report(p.Fraction, p.Doing)), default);
        switch (job)
        {
            case ScanWindows: return JsonSerializer.Serialize(Scan().Items.ToList(), Json);
            case CleanWindows:
                var ids = argument.Split(',').ToHashSet();
                return JsonSerializer.Serialize(new Cleaner(known).Clean(Scan().Items.Where(i => ids.Contains(i.Id)), new Direct<ScanProgress>(p => report(p.Fraction, p.Doing)), default), Json);
            case StartupOn or StartupOff:
                var split = argument.Split('|', 2);
                if (split.Length != 2 || !Enum.TryParse<StartupPlace>(split[0], out var place) || place is StartupPlace.User or StartupPlace.UserFolder) throw new ArgumentException("Unknown startup app.");
                startup().Set(place, split[1], job == StartupOn); return "";
            case RestorePoint:
                return Tool(@"WindowsPowerShell\v1.0\powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "$before=(Get-ComputerRestorePoint | Select-Object -Last 1).SequenceNumber; Checkpoint-Computer -Description 'Prism Cleaner' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop -WarningAction SilentlyContinue; if((Get-ComputerRestorePoint | Select-Object -Last 1).SequenceNumber -eq $before){exit 3}"], report) switch
                { 0 => "Restore point made.", 3 => "Windows already made a restore point in the last 24 hours, so it did not make another.", _ => "Windows could not make a restore point. System protection may be turned off." };
            case RepairWindows:
                var dism = Tool("dism.exe", ["/Online", "/Cleanup-Image", "/RestoreHealth"], report); var sfc = Tool("sfc.exe", ["/scannow"], report);
                return dism == 0 && sfc == 0 ? "Windows files checked. No problems are left." : "The check finished but Windows reported a problem. Restart your PC and run it once more.";
            case TidyComponents: return Tool("dism.exe", ["/Online", "/Cleanup-Image", "/StartComponentCleanup"], report) == 0 ? "Old Windows update files cleared." : "Windows could not finish clearing old update files. Restart your PC and try again.";
            case DefenderQuick:
                var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
                return !File.Exists(exe) ? "Microsoft Defender is not available on this PC." : Tool(exe, ["-Scan", "-ScanType", "1"], report) == 0 ? "Quick scan finished. No threats are left." : "Defender found something or could not finish. Open Windows Security to see details.";
        }
        throw new ArgumentException("Unknown job.");
    }

    sealed class Direct<T>(Action<T> act) : IProgress<T> { public void Report(T value) => act(value); }

    static int Tool(string program, string[] arguments, Action<double, string> report)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program), arguments) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        var line = new StringBuilder(); int c;
        while ((c = p.StandardOutput.Read()) >= 0)
        {
            if (c is not ('\r' or '\n')) { if (c != 0) line.Append((char)c); continue; }
            if (System.Text.RegularExpressions.Regex.Match(line.ToString(), @"(\d{1,3})(?:\.\d+)?\s?%") is { Success: true } m) report(Math.Min(100, int.Parse(m.Groups[1].Value)) / 100.0, "");
            line.Clear();
        }
        p.WaitForExit(); return p.ExitCode;
    }

    // ---- Talking to the helper ----

    public static int HelperMain(string[] args)
    {
        if (args.Length != 3) return 2;
        using var pipe = new NamedPipeClientStream(".", args[0], PipeDirection.Out);
        pipe.Connect(10_000);
        using var w = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        try
        {
            var last = Environment.TickCount64;
            var result = Execute(args[1], Encoding.UTF8.GetString(Convert.FromBase64String(args[2])), (f, t) => { if (Environment.TickCount64 - last < 150) return; last = Environment.TickCount64; lock (w) w.WriteLine($"P{f:0.000}|{t}"); }, KnownPaths.FromSystem(), Startup.FromSystem);
            lock (w) w.WriteLine("R" + result); return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException) { w.WriteLine("E" + e.Message.ReplaceLineEndings(" ")); return 1; }
    }

    /// <summary>Starts the helper (Windows asks for permission first) and returns its answer. Null if permission was refused.</summary>
    public static async Task<string?> RunAsync(string job, string argument, IProgress<ScanProgress>? progress, bool elevate = true)
    {
        var name = "PrismCleaner-" + Guid.NewGuid().ToString("N");
        var rights = new PipeSecurity();
        rights.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        rights.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, rights);
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "PrismCleaner.Elevated.exe"), $"{name} {job} \"{Convert.ToBase64String(Encoding.UTF8.GetBytes(argument))}\"") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (elevate) info.Verb = "runas";
        Process helper;
        try { helper = Process.Start(info)!; } catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return null; }
        using (helper)
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await pipe.WaitForConnectionAsync(wait.Token); } catch (OperationCanceledException) { throw new IOException("The administrator helper did not start."); }
            using var r = new StreamReader(pipe, Encoding.UTF8);
            while (await r.ReadLineAsync() is { } line)
                switch (line.FirstOrDefault())
                {
                    case 'P': var s = line.IndexOf('|'); progress?.Report(new(line[(s + 1)..], 0, double.TryParse(line[1..s], System.Globalization.CultureInfo.CurrentCulture, out var f) ? f : 0)); break;
                    case 'R': return line[1..];
                    case 'E': throw new IOException(line[1..]);
                }
            throw new IOException("The administrator helper stopped before it finished.");
        }
    }
}
