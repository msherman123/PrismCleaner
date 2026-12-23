using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace PrismCleaner.Core.Safety;

/// <summary>Why something would be removed. Each purpose is only valid in certain places.</summary>
public enum RemovalPurpose { TempOrCache, UnfinishedDownload, BuildOutput, PreviousWindows, UserFile }

public enum RemovalMode { Permanent, RecycleBin }

public readonly record struct SafetyVerdict(bool Allowed, string Reason)
{
    public static readonly SafetyVerdict Ok = new(true, "");
    public static SafetyVerdict No(string reason) => new(false, reason);
}

/// <summary>
/// The hard-coded protected list. Every removal must pass <see cref="CheckNow"/> at the moment it happens;
/// scans use <see cref="CheckPath"/> so protected files are never offered in the first place.
/// Anything not clearly allowed is refused.
/// </summary>
public sealed partial class SafetyGuard
{
    readonly KnownPaths _k;
    readonly string[] _anchors, _lockedTrees, _allowedInside, _cacheAreas, _userAreas;

    /// <summary>Names that hold passwords, history or settings. Never removed, wherever they are outside Temp.</summary>
    static readonly HashSet<string> PrivateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Login Data", "Login Data For Account", "Login Data-journal", "Cookies", "Cookies-journal", "Web Data", "History", "Bookmarks", "Local State",
        "Preferences", "Secure Preferences", "Local Storage", "Session Storage", "IndexedDB", "Sessions", "Extensions",
        "key3.db", "key4.db", "cert9.db", "logins.json", "cookies.sqlite", "places.sqlite", "formhistory.sqlite", "prefs.js", "sessionstore-backups",
    };

    /// <summary>Never removed anywhere, Temp included.</summary>
    static readonly string[] AlwaysPrivate =
        ["*.kdbx", "*.pst", "*.ost", "*.pfx", "*.p12", "*.ppk", "wallet.dat", "id_rsa*", "id_ed25519*", "id_ecdsa*", "NTUSER.DAT*", "UsrClass.dat*", ".ssh", ".gnupg", ".git"];

    static readonly string[] SystemNames =
        ["pagefile.sys", "hiberfil.sys", "swapfile.sys", "System Volume Information", "$Recycle.Bin", "Recovery", "Boot", "EFI", "bootmgr", "$WinREAgent", "Config.Msi"];

    public static readonly string[] UnfinishedPatterns = ["*.crdownload", "*.part", "*.partial", "*.incomplete"];

    public static readonly string[] BuildFolders = ["node_modules", ".next", ".nuxt", ".turbo", ".parcel-cache", "target", "bin", "obj", ".venv", "venv", "env"];

    public SafetyGuard(KnownPaths known)
    {
        _k = known;
        string W(string p) => Path.Combine(known.Windows, p);
        string wer = Path.Combine(known.ProgramData, @"Microsoft\Windows\WER");

        // These folders, and any folder that contains one of them, can never be removed themselves
        _anchors = Clean([known.Windows, .. known.ProgramFiles, known.ProgramData, known.UsersRoot, known.Profile, known.Local, known.LocalLow, known.Roaming,
            known.Temp, W("Temp"), W("Logs"), W(@"SoftwareDistribution\Download"), .. known.UserFolders, .. known.CloudRoots, known.OwnData]);

        // Nothing inside these can be removed, apart from the exceptions in _allowedInside
        string[] secrets = ["Credentials", "Protect", "Vault", "Crypto", "SystemCertificates"];
        _lockedTrees = Clean([known.Windows, .. known.ProgramFiles, known.ProgramData, known.OwnData,
            .. secrets.Select(s => Path.Combine(known.Roaming, "Microsoft", s)), .. secrets.Select(s => Path.Combine(known.Local, "Microsoft", s)),
            .. new[] { ".aws", ".azure", ".kube", ".docker", ".config" }.Select(s => Path.Combine(known.Profile, s))]);
        _allowedInside = Clean([W("Temp"), W("Minidump"), W("LiveKernelReports"), W("MEMORY.DMP"), W(@"Logs\CBS"), W(@"SoftwareDistribution\Download"),
            Path.Combine(wer, "ReportArchive"), Path.Combine(wer, "ReportQueue")]);

        _cacheAreas = Clean([known.Local, known.LocalLow, known.Roaming, known.Temp, .. _allowedInside,
            .. new[] { @".nuget\packages", @".gradle\caches", @".cargo\registry", @".npm\_cacache", @".cache" }.Select(s => Path.Combine(known.Profile, s))]);
        _userAreas = Clean([.. known.UserFolders, .. known.CloudRoots]);
    }

    static string[] Clean(IEnumerable<string> p) => p.Where(x => !string.IsNullOrWhiteSpace(x)).Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>True if <paramref name="path"/> is <paramref name="root"/> or lies inside it.</summary>
    public static bool IsAtOrUnder(string path, string root)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        return path.Length == root.Length || path[root.Length] == '\\' || root.EndsWith('\\');
    }

    static bool Under(string path, string root) => IsAtOrUnder(path, root) && path.Length > Path.TrimEndingDirectorySeparator(root).Length;

    [GeneratedRegex(@"~\d")] private static partial Regex ShortName();

    /// <summary>Rules that depend only on the path. Fast enough to run on every file in a scan.</summary>
    /// <param name="approvedRoot">The cleanup location the file was found in. The path must be inside it.</param>
    public SafetyVerdict CheckPath(string path, string approvedRoot, RemovalPurpose purpose, RemovalMode mode)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return SafetyVerdict.No("Not a full path on a local drive");
        if (path.AsSpan(2).IndexOfAny("/:*?\"<>|") >= 0) return SafetyVerdict.No("The path has characters that are not allowed");
        if (path.EndsWith('\\')) return SafetyVerdict.No("The path is not in its simplest form");
        var parts = path.Split('\\');
        for (var i = 1; i < parts.Length; i++)
            if (parts[i].Length == 0 || parts[i][^1] is '.' or ' ') return SafetyVerdict.No("The path is not in its simplest form");
        if (path.Contains('~') && ShortName().IsMatch(path) && !LongPath.Expand(path).Equals(path, StringComparison.OrdinalIgnoreCase))
            return SafetyVerdict.No("The path uses a shortened name");

        var wholeFolder = purpose is RemovalPurpose.BuildOutput or RemovalPurpose.PreviousWindows or RemovalPurpose.UserFile;
        if (!(wholeFolder ? IsAtOrUnder(path, approvedRoot) : Under(path, approvedRoot))) return SafetyVerdict.No("Outside the folder that was scanned");

        foreach (var a in _anchors) if (IsAtOrUnder(a, path)) return SafetyVerdict.No("A folder Windows or your account depends on");
        for (var i = 1; i < parts.Length; i++)
        {
            foreach (var p in AlwaysPrivate) if (FileSystemName.MatchesSimpleExpression(p, parts[i])) return SafetyVerdict.No("May hold passwords, keys, mail or project history");
            if (i == 1) foreach (var s in SystemNames) if (s.Equals(parts[i], StringComparison.OrdinalIgnoreCase)) return SafetyVerdict.No("Belongs to Windows");
        }

        var excepted = _allowedInside.Any(a => IsAtOrUnder(path, a));
        if (!excepted) foreach (var t in _lockedTrees) if (IsAtOrUnder(path, t)) return SafetyVerdict.No("Protected: Windows, installed apps, or saved sign-ins");
        if (Under(path, _k.UsersRoot) && !Under(path, _k.Profile)) return SafetyVerdict.No("Belongs to another account on this PC");

        var inTemp = Under(path, _k.Temp);
        var inUserArea = _userAreas.Any(u => IsAtOrUnder(path, u));
        switch (purpose)
        {
            case RemovalPurpose.TempOrCache:
                if (!_cacheAreas.Any(a => Under(path, a) || (excepted && IsAtOrUnder(path, a)))) return SafetyVerdict.No("Not in a known temp or cache area");
                if (inUserArea && !inTemp) return SafetyVerdict.No("In a folder for your own files");
                if (!inTemp && !excepted && parts.Any(PrivateNames.Contains)) return SafetyVerdict.No("May hold sign-ins, history or settings");
                break;
            case RemovalPurpose.UnfinishedDownload:
                if (!Under(path, _k.Downloads)) return SafetyVerdict.No("Not in Downloads");
                if (!UnfinishedPatterns.Any(p => FileSystemName.MatchesSimpleExpression(p, parts[^1]))) return SafetyVerdict.No("Not an unfinished download");
                break;
            case RemovalPurpose.BuildOutput:
                if (!BuildFolders.Contains(Path.GetFileName(approvedRoot), StringComparer.OrdinalIgnoreCase)) return SafetyVerdict.No("Not a build folder");
                if (Under(path, _k.Local) || Under(path, _k.LocalLow) || Under(path, _k.Roaming)) return SafetyVerdict.No("Belongs to an installed app");
                break;
            case RemovalPurpose.PreviousWindows:
                if (!IsAtOrUnder(path, Path.Combine(_k.SystemDrive, "Windows.old"))) return SafetyVerdict.No("Not a previous Windows installation");
                break;
            case RemovalPurpose.UserFile:
                if (mode == RemovalMode.Permanent) return SafetyVerdict.No("Your own files go to the Recycle Bin");
                break;
            default: return SafetyVerdict.No("Unknown reason for removal");
        }
        return SafetyVerdict.Ok;
    }

    /// <summary>All rules, including a look at the disk. Must be called immediately before anything is removed.</summary>
    public SafetyVerdict CheckNow(string path, string approvedRoot, RemovalPurpose purpose, RemovalMode mode)
    {
        var v = CheckPath(path, approvedRoot, purpose, mode);
        if (!v.Allowed) return v;
        try
        {
            if (PassesThroughLink(path)) return SafetyVerdict.No("Reached through a link to another folder");
            var a = File.GetAttributes(path);
            if (IsCloudOnly(a)) return SafetyVerdict.No("Stored only in the cloud");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SafetyVerdict.No("Could not be checked: " + e.Message); }
        return SafetyVerdict.Ok;
    }

    /// <summary>True if the path itself, or any folder above it, is a junction or symbolic link.</summary>
    public static bool PassesThroughLink(string path)
    {
        for (var p = path; p is not null && Path.GetPathRoot(p) != p; p = Path.GetDirectoryName(p))
        {
            var a = File.GetAttributes(p);
            if ((a & FileAttributes.ReparsePoint) == 0) continue;
            FileSystemInfo info = (a & FileAttributes.Directory) != 0 ? new DirectoryInfo(p) : new FileInfo(p);
            if (info.LinkTarget is not null) return true;
        }
        return false;
    }

    /// <summary>Offline, recall-on-open or recall-on-data-access: reading or removing it could touch the cloud copy.</summary>
    public static bool IsCloudOnly(FileAttributes a) => ((int)a & (0x1000 | 0x40000 | 0x400000)) != 0;
}
