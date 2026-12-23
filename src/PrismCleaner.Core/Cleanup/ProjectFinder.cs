using PrismCleaner.Core.Data;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Cleanup;

/// <summary>Finds build output, but only inside a folder that is clearly a software project. Never ticked.</summary>
public sealed class ProjectFinder(KnownPaths known, SafetyGuard guard, SafeWalker walker, AppOwnership apps, DateTime nowUtc, CancellationToken cancel)
{
    static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "System Volume Information", "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "Recovery", "$WinREAgent", "WindowsApps", "XboxGames", "SteamLibrary", "steamapps", ".git", ".svn" };
    static readonly string[] NodeLocks = ["package-lock.json", "yarn.lock", "pnpm-lock.yaml", "bun.lock", "bun.lockb", "npm-shrinkwrap.json"];
    static readonly string[] PythonLists = ["requirements.txt", "pyproject.toml", "Pipfile", "setup.py", "environment.yml", "uv.lock", "poetry.lock"];

    sealed record Hit(string Project, string Folder, string Type, bool CanRebuild);

    public IReadOnlyList<CleanupItem> Find(IReadOnlyList<string> roots)
    {
        var hits = new List<Hit>();
        var pending = new Stack<string>(roots);
        while (pending.TryPop(out var dir))
        {
            cancel.ThrowIfCancellationRequested();
            var (dirs, files) = walker.Children(dir);
            var names = files.Select(f => Path.GetFileName(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
            {
                var name = Path.GetFileName(d);
                if (SkipNames.Contains(name) || Blocked(d)) continue;
                // Apps keep their own data in dot folders in your profile (.lmstudio, .vscode)
                if (name.StartsWith('.') && dir.Equals(known.Profile, StringComparison.OrdinalIgnoreCase)) continue;
                if (Match(dir, d, name, names) is { } hit)
                {
                    // Installed apps ship Python and Node folders of their own. They never ship Rust or .NET build output.
                    if (hit.Type is "Rust" or ".NET" || !apps.Owns(hit.Project)) hits.Add(hit);
                }
                // Never look inside node_modules or a Python environment, recognized or not
                else if (!name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) && !File.Exists(Path.Combine(d, "pyvenv.cfg"))) pending.Push(d);
            }
        }
        return hits.GroupBy(h => h.Project, StringComparer.OrdinalIgnoreCase).Select(Describe).Where(i => i.Bytes >= 1_000_000).OrderByDescending(i => i.Bytes).ToList();
    }

    bool Blocked(string d) => known.ProgramFiles.Append(known.Windows).Append(known.ProgramData).Append(known.Local).Append(known.LocalLow).Append(known.Roaming).Append(known.OwnData)
        .Concat(known.CloudRoots).Any(b => SafetyGuard.IsAtOrUnder(d, b));

    static Hit? Match(string parent, string folder, string name, HashSet<string> beside)
    {
        bool Has(params string[] any) => any.Any(beside.Contains);
        switch (name.ToLowerInvariant())
        {
            case "node_modules" or ".next" or ".nuxt" or ".turbo" or ".parcel-cache":
                // An installed app can carry package.json and node_modules too. A lock file or Git shows it is somebody's project.
                return Has("package.json") && (Has(NodeLocks) || InGit(parent)) ? new(parent, folder, "Website or Node", true) : null;
            case "target":
                return Has("Cargo.toml") ? new(parent, folder, "Rust", true) : null;
            case "obj" or "bin":
                return beside.Any(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase))
                    ? new(parent, folder, ".NET", true) : null;
            case ".venv" or "venv" or "env":
                return File.Exists(Path.Combine(folder, "pyvenv.cfg")) ? new(parent, folder, "Python", Has(PythonLists)) : null;
            default: return null;
        }
    }

    static bool InGit(string folder)
    {
        for (var p = folder; p is not null; p = Path.GetDirectoryName(p)) if (Path.Exists(Path.Combine(p, ".git"))) return true;
        return false;
    }

    CleanupItem Describe(IGrouping<string, Hit> project)
    {
        var files = new List<CleanupFile>(); var held = 0;
        foreach (var h in project)
            foreach (var f in walker.Files(h.Folder))
                if (guard.CheckPath(f.Path, h.Folder, RemovalPurpose.BuildOutput, RemovalMode.Permanent).Allowed) files.Add(new(f.Path, f.Bytes, h.Folder)); else held++;
        var last = LastWorkedOn(project.Key, project.Select(h => h.Folder));
        var recent = last > nowUtc.AddDays(-60);
        var rebuild = project.All(h => h.CanRebuild);
        var types = string.Join(", ", project.Select(h => h.Type).Distinct());
        var python = project.Any(h => h.Type == "Python");
        return new CleanupItem
        {
            Id = "project:" + project.Key, Title = Path.GetFileName(project.Key) is { Length: > 0 } n ? n : project.Key, Kind = rebuild ? CleanupKind.Rebuild : CleanupKind.Warn, Purpose = RemovalPurpose.BuildOutput,
            Note = $"{project.Key}. {types}, last worked on {Ago(last)}" + (python && rebuild ? ". Anything that runs from this folder stops until it is set up again" : ""),
            Warning = rebuild ? "" : "There is no list of the packages it needs, so it cannot be rebuilt automatically.",
            Tag = !rebuild ? "Check first" : recent ? "In use lately" : "Idle", TagIsGood = rebuild && !recent,
            FoundUtc = nowUtc, WholeEntries = true, Files = files, FileCount = files.Count, Bytes = files.Sum(f => f.Bytes), Held = held,
        };
    }

    /// <summary>The newest date on the project's own files, leaving out anything a build produces.</summary>
    DateTime LastWorkedOn(string project, IEnumerable<string> buildFolders)
    {
        var skip = buildFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newest = DateTime.MinValue; var looked = 0;
        foreach (var f in walker.Files(project, d => skip.Contains(d) || Path.GetFileName(d) is "node_modules" or ".git" or "__pycache__" or "target" or ".venv" or "venv"))
        {
            if (f.LastTouchedUtc > newest) newest = f.LastTouchedUtc;
            if (++looked >= 20_000) break;
        }
        return newest == DateTime.MinValue ? Directory.GetLastWriteTimeUtc(project) : newest;
    }

    string Ago(DateTime utc)
    {
        var days = (nowUtc - utc).TotalDays;
        return days < 1.5 ? "in the last day" : days < 60 ? $"{days:0} days ago" : days < 700 ? $"{days / 30.4:0} months ago" : $"{days / 365:0} years ago";
    }
}
