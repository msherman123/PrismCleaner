using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.Core.Apps;

public enum EntryKind { Shortcut, Startup, Service, Task, Uninstall }
/// <param name="Id">What the helper is given. It looks everything up again itself and acts only on an exact match.</param>
public sealed record DeadEntry(EntryKind Kind, string Id, string Name, string Target, bool NeedsAdmin) { public string Key => $"{Kind}|{Id}"; }

/// <summary>
/// Things that still point to a program that is gone: shortcuts, startup apps, services, tasks and entries in the app list.
/// Each one is copied to a safe place in the registry before it is removed, so it can be put back. Copies of anything
/// that belongs to the whole PC are kept where only administrators can change them.
/// </summary>
public sealed partial class DeadEntries(KnownPaths known, RegistryKey user, RegistryKey machine, ITaskList tasks)
{
    const string Vault = @"SOFTWARE\Prism Cleaner\Removed", Services = @"SYSTEM\CurrentControlSet\Services", Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Run32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Apps = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", Apps32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    static readonly EnumerationOptions All = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

    public static DeadEntries FromSystem(KnownPaths known) => new(known, Registry.CurrentUser, Registry.LocalMachine, new WindowsTasks());

    [GeneratedRegex(@"<Command>\s*""?([^<""]+?)""?\s*</Command>")] private static partial Regex TaskCommand();

    (string Folder, bool Admin)[] Menus =>
    [
        (Path.Combine(known.Roaming, @"Microsoft\Windows\Start Menu"), false), (Path.Combine(known.Roaming, @"Microsoft\Internet Explorer\Quick Launch"), false), (Path.Combine(known.Profile, "Desktop"), false),
        (Path.Combine(known.ProgramData, @"Microsoft\Windows\Start Menu"), true), (Path.Combine(known.UsersRoot, @"Public\Desktop"), true),
    ];

    /// <summary>True only when the program is certainly gone. An unplugged drive or a folder we may not look into does not count.</summary>
    public bool SureMissing(string path)
    {
        if (path.Length < 4 || !Path.IsPathFullyQualified(path) || path[1] != ':' || path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) || SafetyGuard.IsAtOrUnder(path, known.Windows) || Path.Exists(path)) return false;
        try
        {
            var drive = new DriveInfo(path[..3]); if (!drive.IsReady || drive.DriveType != DriveType.Fixed) return false;
            for (var up = Path.GetDirectoryName(path); up is not null; up = Path.GetDirectoryName(up))
                if (Directory.Exists(up)) { using var e = Directory.EnumerateFileSystemEntries(up).GetEnumerator(); e.MoveNext(); return true; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return false;
    }

    string? MissingProgram(string command) => AppReview.ParseCommand(command, File.Exists) is { } c && SureMissing(c.Program) ? c.Program : null;

    public static (string Target, string Arguments)? ReadShortcut(string file)
    {
        try { dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!; var s = shell.CreateShortcut(file); return ((string)s.TargetPath, (string)s.Arguments); }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public IEnumerable<(string File, bool Admin)> Shortcuts() => Menus.Where(m => Directory.Exists(m.Folder)).SelectMany(m => Directory.EnumerateFiles(m.Folder, "*.lnk", All).Select(f => (f, m.Admin)));

    public List<DeadEntry> Find(CancellationToken cancel = default)
    {
        var found = new List<DeadEntry>();
        foreach (var (file, admin) in Shortcuts())
        {
            cancel.ThrowIfCancellationRequested();
            if (ReadShortcut(file) is { } s && SureMissing(s.Target)) found.Add(new(EntryKind.Shortcut, file, Path.GetFileNameWithoutExtension(file), s.Target, admin));
        }
        foreach (var (hive, path, place) in new[] { (user, Run, "User"), (machine, Run, "Machine"), (machine, Run32, "Machine32") })
        {
            using var k = hive.OpenSubKey(path);
            foreach (var n in k?.GetValueNames() ?? []) if (n != "" && k!.GetValue(n) is string c && MissingProgram(c) is { } p) found.Add(new(EntryKind.Startup, $"{place}|{n}", n, p, place != "User"));
        }
        using (var list = machine.OpenSubKey(Services))
            foreach (var n in list?.GetSubKeyNames() ?? [])
                try
                {
                    using var k = list!.OpenSubKey(n);
                    // Only ordinary programs. Drivers and services inside Windows' shared host are never considered.
                    if (k?.GetValue("Type") is int type && (type & 0x30) != 0 && (type & 0xC0) == 0 && k.GetValue("ImagePath") is string image && MissingProgram(image) is { } p) found.Add(new(EntryKind.Service, n, Label(k.GetValue("DisplayName") as string, n), p, true));
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        foreach (var (path, xml) in tasks.Read())
        {
            var programs = TaskCommand().Matches(xml).Select(m => Environment.ExpandEnvironmentVariables(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value))).ToList();
            if (programs.Count > 0 && programs.All(SureMissing)) found.Add(new(EntryKind.Task, path, path.Split('\\')[^1], programs[0], true));
        }
        foreach (var (hive, path, place) in new[] { (user, Apps, "U"), (machine, Apps, "M64"), (machine, Apps32, "M32") })
        {
            using var k = hive.OpenSubKey(path); if (k is null) continue;
            foreach (var a in AppInventory.ReadFrom(k, place)) if (MissingProgram(a.UninstallCommand) is { } p && (a.Location == "" || SureMissing(a.Location))) found.Add(new(EntryKind.Uninstall, a.Id, a.Name, p, place != "U"));
        }
        return found;
    }

    static string Label(string? shown, string otherwise) => string.IsNullOrWhiteSpace(shown) || shown[0] == '@' ? otherwise : shown;

    /// <summary>Removes entries that are still dead right now. Returns where each copy is kept, by entry key.</summary>
    public Dictionary<string, string> Remove(IReadOnlySet<string> keys, bool asAdmin)
    {
        var done = new Dictionary<string, string>();
        foreach (var e in Find().Where(e => keys.Contains(e.Key) && e.NeedsAdmin == asAdmin))
        {
            var hive = asAdmin ? machine : user; var id = Guid.NewGuid().ToString("N");
            using var copy = hive.CreateSubKey($@"{Vault}\{id}");
            copy.SetValue("Kind", e.Kind.ToString()); copy.SetValue("Id", e.Id); copy.SetValue("Name", e.Name);
            switch (e.Kind)
            {
                case EntryKind.Shortcut:
                    if (SafetyGuard.PassesThroughLink(e.Id)) continue;
                    copy.SetValue("Bytes", File.ReadAllBytes(e.Id), RegistryValueKind.Binary);
                    if (SafeDelete.Remove(e.Id, false) != DeleteOutcome.Deleted) { hive.DeleteSubKeyTree($@"{Vault}\{id}"); continue; }
                    break;
                case EntryKind.Startup:
                    var (runKey, name) = RunValue(e.Id);
                    using (var k = hive.OpenSubKey(runKey, true)!) { copy.SetValue("Command", k.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)!, k.GetValueKind(name)); k.DeleteValue(name); }
                    break;
                case EntryKind.Task: copy.SetValue("Xml", tasks.Read().First(t => t.Path == e.Id).Xml); tasks.Delete(e.Id); break;
                default:
                    var (parent, key) = KeyOf(e);
                    using (var from = hive.OpenSubKey($@"{parent}\{key}")!) using (var to = copy.CreateSubKey("Key")) Copy(from, to);
                    using (var p = hive.OpenSubKey(parent, true)!) p.DeleteSubKeyTree(key);
                    break;
            }
            done[e.Key] = (asAdmin ? "M|" : "U|") + id;
        }
        return done;
    }

    static (string Key, string Name) RunValue(string id) { var s = id.Split('|', 2); return (s[0] == "Machine32" ? Run32 : Run, s[1]); }
    static (string Parent, string Key) KeyOf(DeadEntry e) => e.Kind == EntryKind.Service ? (Services, e.Id) : (e.Id.StartsWith("M32", StringComparison.Ordinal) ? Apps32 : Apps, e.Id[(e.Id.IndexOf('\\') + 1)..]);

    static void Copy(RegistryKey from, RegistryKey to)
    {
        foreach (var n in from.GetValueNames()) to.SetValue(n, from.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!, from.GetValueKind(n) is RegistryValueKind.Unknown or RegistryValueKind.None ? RegistryValueKind.Binary : from.GetValueKind(n));
        foreach (var n in from.GetSubKeyNames()) { using var a = from.OpenSubKey(n)!; using var b = to.CreateSubKey(n); Copy(a, b); }
    }

    /// <summary>Puts one entry back from its copy.</summary>
    public void Restore(string id, bool asAdmin)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Unknown entry.");
        var hive = asAdmin ? machine : user;
        using (var copy = hive.OpenSubKey($@"{Vault}\{id}") ?? throw new IOException("The saved copy is no longer there."))
        {
            var e = new DeadEntry(Enum.Parse<EntryKind>((string)copy.GetValue("Kind")!), (string)copy.GetValue("Id")!, "", "", asAdmin);
            switch (e.Kind)
            {
                case EntryKind.Shortcut:
                    if (!e.Id.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !Menus.Any(m => m.Admin == asAdmin && SafetyGuard.IsAtOrUnder(e.Id, m.Folder)) || File.Exists(e.Id)) throw new IOException("Something with the same name is there now.");
                    Directory.CreateDirectory(Path.GetDirectoryName(e.Id)!); if (SafetyGuard.PassesThroughLink(Path.GetDirectoryName(e.Id)!)) throw new IOException("That folder is a link now."); File.WriteAllBytes(e.Id, (byte[])copy.GetValue("Bytes")!); break;
                case EntryKind.Startup: var (runKey, name) = RunValue(e.Id); using (var k = hive.CreateSubKey(runKey)) k.SetValue(name, copy.GetValue("Command", "", RegistryValueOptions.DoNotExpandEnvironmentNames)!, copy.GetValueKind("Command")); break;
                case EntryKind.Task: tasks.Create(e.Id, (string)copy.GetValue("Xml")!); break;
                default:
                    var (parent, key) = KeyOf(e);
                    using (var there = hive.OpenSubKey($@"{parent}\{key}")) if (there is not null) throw new IOException("Something with the same name is there now.");
                    using (var from = copy.OpenSubKey("Key")!) using (var to = hive.CreateSubKey($@"{parent}\{key}")) Copy(from, to);
                    break;
            }
        }
        hive.DeleteSubKeyTree($@"{Vault}\{id}");
    }
}
