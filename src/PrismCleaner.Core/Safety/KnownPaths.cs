using Microsoft.Win32;

namespace PrismCleaner.Core.Safety;

/// <summary>The folders the safety rules are built from. Tests supply their own.</summary>
public sealed record KnownPaths
{
    public required string Windows { get; init; }
    public required IReadOnlyList<string> ProgramFiles { get; init; }
    public required string ProgramData { get; init; }
    public required string UsersRoot { get; init; }
    public required string Profile { get; init; }
    public required string Local { get; init; }
    public required string LocalLow { get; init; }
    public required string Roaming { get; init; }
    public required string Temp { get; init; }
    public required string Downloads { get; init; }
    /// <summary>Desktop, Documents, Pictures and so on, including Downloads.</summary>
    public required IReadOnlyList<string> UserFolders { get; init; }
    public required IReadOnlyList<string> CloudRoots { get; init; }
    /// <summary>Prism Cleaner's own history and tracking data.</summary>
    public required string OwnData { get; init; }

    /// <summary>Set for tests: nothing outside this folder can ever be removed.</summary>
    public string? OnlyInside { get; init; }

    public string SystemDrive => OnlyInside ?? Path.GetPathRoot(Windows)!;

    public static KnownPaths FromSystem()
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);
        var profile = F(Environment.SpecialFolder.UserProfile);
        var downloads = ShellFolder("{374DE290-123F-4565-9164-39C4925E467B}") ?? Path.Combine(profile, "Downloads");
        var local = F(Environment.SpecialFolder.LocalApplicationData);
        return new KnownPaths
        {
            Windows = F(Environment.SpecialFolder.Windows),
            ProgramFiles = Distinct([F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86)]),
            ProgramData = F(Environment.SpecialFolder.CommonApplicationData),
            UsersRoot = Path.GetDirectoryName(profile)!,
            Profile = profile,
            Local = local,
            LocalLow = Path.Combine(profile, "AppData", "LocalLow"),
            Roaming = F(Environment.SpecialFolder.ApplicationData),
            Temp = LongPath.Expand(Path.TrimEndingDirectorySeparator(Path.GetTempPath())),
            Downloads = downloads,
            UserFolders = Distinct([
                F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.MyDocuments), F(Environment.SpecialFolder.MyPictures),
                F(Environment.SpecialFolder.MyVideos), F(Environment.SpecialFolder.MyMusic), F(Environment.SpecialFolder.Favorites), downloads,
                Path.Combine(profile, "Desktop"), Path.Combine(profile, "Documents"), Path.Combine(profile, "Pictures"),
                Path.Combine(profile, "Videos"), Path.Combine(profile, "Music"), Path.Combine(profile, "Saved Games")]),
            CloudRoots = FindCloudRoots(profile),
            OwnData = Environment.GetEnvironmentVariable("PRISM_DATA_DIR") is { Length: > 0 } d ? Path.GetFullPath(d) : Path.Combine(local, "PrismCleaner"),
        };
    }

    static string? ShellFolder(string id)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
        return key?.GetValue(id) as string is { Length: > 0 } v ? Environment.ExpandEnvironmentVariables(v) : null;
    }

    static List<string> FindCloudRoots(string profile)
    {
        var found = new List<string>();
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } p) found.Add(p);
        foreach (var name in new[] { "OneDrive", "Dropbox", "Google Drive", "iCloudDrive", "Box" })
            if (Directory.Exists(Path.Combine(profile, name))) found.Add(Path.Combine(profile, name));
        // Every sync app that shows cloud files in Explorer registers its folder here
        using var sync = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
        foreach (var id in sync?.GetSubKeyNames() ?? [])
        {
            using var roots = sync!.OpenSubKey(id + @"\UserSyncRoots");
            foreach (var v in roots?.GetValueNames() ?? [])
                if (roots!.GetValue(v) is string { Length: > 3 } p) found.Add(p);
        }
        return Distinct(found);
    }

    static List<string> Distinct(IEnumerable<string> paths) =>
        paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
