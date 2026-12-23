using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Apps;

public sealed record SettingsBackup(string App, DateTime MadeUtc, List<SettingsBackup.Part> Parts, List<SettingsBackup.Part> RegistryKeys)
{
    public sealed record Part(string From, string Copy);
}

/// <summary>Copies an app's settings before it is reinstalled somewhere else, and can put them back.</summary>
public sealed partial class AppMover(KnownPaths known, bool includeRegistry)
{
    static readonly HashSet<string> Rebuilt = new(StringComparer.OrdinalIgnoreCase) { "Cache", "Code Cache", "GPUCache", "CachedData", "DawnCache", "ShaderCache", "Crashpad", "logs", "CachedExtensionVSIXs" };
    const string FileName = "backup.json";

    [GeneratedRegex(@"steam://uninstall/(\d+)")] private static partial Regex Steam();
    [GeneratedRegex(@"\\(\d{6,12})_is1$")] private static partial Regex Gog();

    /// <summary>A place inside the game launcher or Windows that moves this app properly, or null for ordinary apps.</summary>
    public static (string Link, string How)? OwnMove(InstalledApp a)
    {
        if (StoreApps.Is(a)) return ("ms-settings:appsfeatures", "Windows Settings opens. Find the app, open its menu and choose Move. Not every app has it.");
        if (Steam().Match(a.UninstallCommand) is { Success: true } s) return ($"steam://gameproperties/{s.Groups[1].Value}", "Steam opens the game's properties. Choose Installed Files, then Move install folder.");
        if (a.Publisher.Contains("GOG", StringComparison.OrdinalIgnoreCase) && Gog().Match(a.Id) is { Success: true } g) return ($"goggalaxy://openGameView/{g.Groups[1].Value}", "GOG Galaxy opens the game. Use its settings menu, Manage installation.");
        if (a.Location.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase) && !a.Name.Contains("Launcher", StringComparison.OrdinalIgnoreCase)) return ("com.epicgames.launcher://library", "The Epic Games Launcher opens. In the game's menu choose Manage, then Move.");
        return null;
    }

    /// <summary>Folders that hold only this app's settings. A folder another app also uses is left out.</summary>
    public List<string> SettingsFolders(InstalledApp app, IReadOnlyList<InstalledApp> installed, IEnumerable<Trace> traces)
    {
        var walker = new SafeWalker(default); var found = new List<string>(); string[] areas = [known.Roaming, known.Local, known.LocalLow];
        foreach (var area in areas.Where(Directory.Exists))
            foreach (var f in walker.Children(area).Folders)
            {
                var name = Path.GetFileName(f);
                if (LeftoverFinder.SameApp(AppOwnership.Simplify(name), app.Name)) { if (!SafetyGuard.SharedNames.Contains(name)) found.Add(f); }
                // Many apps keep theirs one level down, inside a folder named after the maker
                else if (app.Publisher != "" && AppOwnership.Simplify(app.Publisher).StartsWith(AppOwnership.Simplify(name), StringComparison.Ordinal) && name.Length >= 3) found.AddRange(walker.Children(f).Folders.Where(c => LeftoverFinder.SameApp(AppOwnership.Simplify(Path.GetFileName(c)), app.Name)));
            }
        found.AddRange(traces.Where(t => t.Kind == TraceKind.Folder && areas.Any(a => a.Equals(Path.GetDirectoryName(t.Name), StringComparison.OrdinalIgnoreCase)) && Directory.Exists(t.Name) && !SafetyGuard.SharedNames.Contains(Path.GetFileName(t.Name))).Select(t => t.Name));
        return found.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !SafetyGuard.IsAtOrUnder(app.Location, f) && !installed.Any(a => a.Id != app.Id && a.Location != "" && SafetyGuard.IsAtOrUnder(a.Location, f))).ToList();
    }

    static List<string> RegistryKeys(InstalledApp app)
    {
        var found = new List<string>(); using var software = Registry.CurrentUser.OpenSubKey("Software");
        foreach (var n in software?.GetSubKeyNames() ?? [])
            if (LeftoverFinder.SameApp(AppOwnership.Simplify(n), app.Name)) found.Add($@"HKCU\Software\{n}");
            else if (app.Publisher != "" && n.Length >= 3 && AppOwnership.Simplify(app.Publisher).StartsWith(AppOwnership.Simplify(n), StringComparison.Ordinal)) { using var k = software!.OpenSubKey(n); found.AddRange(k?.GetSubKeyNames().Where(c => LeftoverFinder.SameApp(AppOwnership.Simplify(c), app.Name)).Select(c => $@"HKCU\Software\{n}\{c}") ?? []); }
        return found;
    }

    /// <summary>Copies everything and checks every copy. If anything cannot be read, it stops, so the app is never removed without a full backup.</summary>
    public async Task<string> BackupAsync(InstalledApp app, IReadOnlyList<string> folders, IProgress<double>? progress, CancellationToken cancel)
    {
        var safe = string.Concat(app.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        var to = Path.Combine(known.OwnData, "backups", $"{safe} {DateTime.Now:yyyy-MM-dd HHmmss}"); Directory.CreateDirectory(to);
        try
        {
            var walker = new SafeWalker(cancel); var parts = new List<SettingsBackup.Part>();
            var files = folders.SelectMany((f, i) => walker.Files(f, d => Rebuilt.Contains(Path.GetFileName(d))).Select(x => (Folder: f, Index: i, x.Path, x.Bytes))).ToList();
            long all = files.Sum(f => f.Bytes), done = 0;
            if (walker.UnreadableFolders > 0) throw new IOException($"Some of {app.Name}'s settings could not be read, so nothing was changed.");
            if (new DriveInfo(Path.GetPathRoot(to)!).AvailableFreeSpace < all + (1L << 30)) throw new IOException("There is not enough free space for a backup of the settings.");
            foreach (var f in folders.Select((p, i) => (p, i))) { parts.Add(new(f.p, f.i.ToString())); Directory.CreateDirectory(Path.Combine(to, f.i.ToString())); }
            foreach (var f in files)
            {
                var target = Path.Combine(to, f.Index.ToString(), Path.GetRelativePath(f.Folder, f.Path)); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                byte[] first, second;
                try
                {
                    using (var input = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) { first = await SHA256.HashDataAsync(input, cancel); input.Position = 0; using var output = File.Create(target); await input.CopyToAsync(output, cancel); }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new IOException($"{app.Name} is still using its settings. Close it, also by the clock, and try again. Nothing was changed."); }
                using (var check = File.OpenRead(target)) second = await SHA256.HashDataAsync(check, cancel);
                if (!first.AsSpan().SequenceEqual(second)) throw new IOException("A copy did not match, so nothing was changed.");
                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(f.Path)); done += f.Bytes; progress?.Report((double)done / Math.Max(1, all));
            }
            var keys = new List<SettingsBackup.Part>();
            foreach (var k in includeRegistry ? RegistryKeys(app) : []) { var name = $"settings-{keys.Count}.reg"; if (Reg("export", k, Path.Combine(to, name), "/y") != 0) throw new IOException("Some settings could not be copied, so nothing was changed."); keys.Add(new(k, name));
                // The old install folder must not come back with the settings
                if (app.Location.Length > 3) { var file = Path.Combine(to, name); var old = app.Location.Replace(@"\", @"\\"); File.WriteAllLines(file, File.ReadAllLines(file).Where(l => !l.Contains(old, StringComparison.OrdinalIgnoreCase)).ToList(), System.Text.Encoding.Unicode); }
            }
            File.WriteAllText(Path.Combine(to, FileName), JsonSerializer.Serialize(new SettingsBackup(app.Name, DateTime.UtcNow, parts, keys)));
            return to;
        }
        catch { Directory.Delete(to, true); throw; }
    }

    static int Reg(params string[] arguments) { using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), arguments) { CreateNoWindow = true })!; p.WaitForExit(); return p.ExitCode; }

    /// <summary>Puts settings back. What is there now goes to the Recycle Bin first, unless only missing folders are wanted.</summary>
    public void Restore(string backup, IBin bin, bool onlyMissing)
    {
        if (!SafetyGuard.IsAtOrUnder(backup, Path.Combine(known.OwnData, "backups")) || !File.Exists(Path.Combine(backup, FileName))) throw new IOException("The backup is no longer there.");
        var b = JsonSerializer.Deserialize<SettingsBackup>(File.ReadAllText(Path.Combine(backup, FileName)))!;
        string[] areas = [known.Roaming, known.Local, known.LocalLow];
        foreach (var part in b.Parts)
        {
            var here = Directory.Exists(part.From) && Directory.EnumerateFileSystemEntries(part.From).Any();
            if ((here && onlyMissing) || !areas.Any(a => SafetyGuard.IsAtOrUnder(part.From, a) && !a.Equals(part.From, StringComparison.OrdinalIgnoreCase))) continue;
            var fresh = part.From + ".prism-restoring"; if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            var source = Path.Combine(backup, part.Copy);
            foreach (var d in Directory.GetDirectories(source, "*", SearchOption.AllDirectories).Prepend(source)) Directory.CreateDirectory(Path.Combine(fresh, Path.GetRelativePath(source, d)));
            foreach (var f in Directory.GetFiles(source, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(fresh, Path.GetRelativePath(source, f)));
            if (Directory.Exists(part.From))
            {
                if (!here) Directory.Delete(part.From);
                else if (SafetyGuard.PassesThroughLink(part.From) || bin.Send([part.From]).Count == 0) { Directory.Delete(fresh, true); throw new IOException($"{b.App} is using its settings. Close it and try again."); }
            }
            Directory.Move(fresh, part.From);
        }
        if (includeRegistry) foreach (var r in b.RegistryKeys) { using var there = Registry.CurrentUser.OpenSubKey(r.From[@"HKCU\".Length..]); if (Path.GetFileName(r.Copy) == r.Copy && (there is null || !onlyMissing)) Reg("import", Path.Combine(backup, r.Copy)); }
    }
}
