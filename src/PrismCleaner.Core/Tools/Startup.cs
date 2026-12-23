using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;
using PrismCleaner.Core.Apps;

namespace PrismCleaner.Core.Tools;

public enum StartupPlace { User, Machine, Machine32, UserFolder, MachineFolder }
public sealed record StartupEntry(string Name, string Command, StartupPlace Place, bool Enabled, bool? Signed)
{
    public bool NeedsAdmin => Place is StartupPlace.Machine or StartupPlace.Machine32 or StartupPlace.MachineFolder;
}

/// <summary>Turns startup apps on and off the same way Task Manager does, so nothing is deleted and either can undo it.</summary>
public sealed class Startup(RegistryKey user, RegistryKey machine, string userFolder, string machineFolder)
{
    const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Run32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static Startup FromSystem() => new(Registry.CurrentUser, Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));

    static string List(StartupPlace p) => Approved + (p switch { StartupPlace.Machine32 => "Run32", StartupPlace.UserFolder or StartupPlace.MachineFolder => "StartupFolder", _ => "Run" });
    RegistryKey Hive(StartupPlace p) => p is StartupPlace.User or StartupPlace.UserFolder ? user : machine;

    public List<StartupEntry> Read()
    {
        var list = new List<StartupEntry>();
        foreach (var (hive, path, place) in new[] { (user, Run, StartupPlace.User), (machine, Run, StartupPlace.Machine), (machine, Run32, StartupPlace.Machine32) })
        {
            using var k = hive.OpenSubKey(path);
            foreach (var n in k?.GetValueNames() ?? []) if (n != "" && k!.GetValue(n) is string c && c != "") list.Add(new(n, c, place, IsOn(place, n), IsSigned(c)));
        }
        foreach (var (folder, place) in new[] { (userFolder, StartupPlace.UserFolder), (machineFolder, StartupPlace.MachineFolder) })
            if (Directory.Exists(folder)) foreach (var f in Directory.GetFiles(folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase))) list.Add(new(Path.GetFileName(f), f, place, IsOn(place, Path.GetFileName(f)), null));
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // No record means on. Otherwise an odd first byte means off.
    bool IsOn(StartupPlace p, string name) { using var k = Hive(p).OpenSubKey(List(p)); return k?.GetValue(name) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0; }

    public void Set(StartupPlace place, string name, bool on)
    {
        if (!Read().Any(e => e.Place == place && e.Name == name)) throw new IOException("That startup app is no longer there.");
        using var k = Hive(place).CreateSubKey(List(place));
        k.SetValue(name, on ? [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0] : (byte[])[3, 0, 0, 0, .. BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc())], RegistryValueKind.Binary);
    }

    static bool? IsSigned(string command)
    {
        if (AppReview.ParseCommand(command, File.Exists) is not { } c || !File.Exists(c.Program)) return null;
        // Windows' own programs are signed through a separate catalogue
        if (c.Program.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return null;
#pragma warning disable SYSLIB0057 // The replacement does not read the signer of a program file
        try { using var x = X509Certificate.CreateFromSignedFile(c.Program); return true; } catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException) { return false; }
#pragma warning restore SYSLIB0057
    }
}
