using System.IO;
using System.Text.Json;
using PrismCleaner.Core;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Files;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.App;

public sealed partial class ViewModel
{
    Page _clean = null!, _unused = null!, _allApps = null!, _leftovers = null!, _updates = null!, _large = null!, _duplicates = null!, _photos = null!, _screenshots = null!, _downloads = null!, _models = null!, _cloud = null!,
        _map = null!, _security = null!, _extensions = null!, _startup = null!, _memory = null!, _maintenance = null!, _removed = null!, _tracked = null!, _appChanges = null!, _scans = null!, _settings = null!;
    DriveScanResult? _drives; AppFacts? _facts; FileOwner _owner = null!; int _unreadable;
    static readonly string BinNote = "Goes to the Recycle Bin, so you can restore it from History.";

    void BuildPages()
    {
        _clean = new("Cleanup", "Junk that Windows and your apps leave behind. Anything with a downside starts unticked.")
        {
            EmptyText = "No junk found.", PrimaryLabel = "Clean", Primary = CleanAsync, FooterNote = "Deleted for good, so the space is freed straight away.", NoticeText = () => _clean.Groups.SelectMany(g => g.Rows).FirstOrDefault(r => r.Data is CleanupItem { Id: "recycle-bin", Bytes: > 30L << 30 }) is { } b ? $"Your Recycle Bin is holding {b.Size}." : "",
            Buttons = [new("Check Windows files too", CheckWindowsAsync)],
        };
        _unused = new("Not needed?", "Apps you have not opened for a long time, or that are installed twice.") { EmptyText = "Nothing stands out. Look at All apps to choose for yourself." };
        _allApps = new("All apps", "Everything installed, largest first. Windows does not record a last use for every app.") { Buttons = [new("Move or change apps in Windows Settings", () => OpenLink("ms-settings:appsfeatures"))] };
        _leftovers = new("Leftovers", "Folders that uninstalled apps seem to have left behind. Read the reasons before you tick one.") { EmptyText = "No leftovers found.", PrimaryLabel = "Move to Recycle Bin", Primary = r => ToBinAsync(_leftovers, r, RemovalPurpose.Leftover), FooterNote = BinNote };
        _updates = new("Updates", "New versions of your apps, through winget, the updater built into Windows.") { EmptyText = "Everything winget knows about is up to date.", Find = new("Check for updates", FindUpdatesAsync), PrimaryLabel = "Update", Primary = UpdateAsync, FooterNote = "Save your work in these apps first. Some may close or ask for permission." };
        Page Mine(string name, string intro, string empty, Act? find = null) { Page p = null!; return p = new(name, intro) { EmptyText = empty, Find = find, PrimaryLabel = "Remove", Primary = r => ToBinAsync(p, r, RemovalPurpose.UserFile), FooterNote = BinNote }; }
        _large = Mine("Large files", "Your biggest files, with a reason where one may not be needed.", "No large files of your own.");
        _duplicates = Mine("Duplicates", "Files that are exactly the same. One copy always stays.", "No duplicates found.", new("Find duplicates", FindDuplicatesAsync));
        _photos = Mine("Similar photos", "Photos that look nearly the same. The sharpest one always stays.", "No similar photos found.", new("Find similar photos", FindPhotosAsync));
        _screenshots = Mine("Screenshots", "Oldest first.", "No screenshots found.");
        _downloads = Mine("Downloads", "Things in Downloads you have not touched for three months.", "Nothing old in Downloads.");
        _models = Mine("AI models", "Large model files. An app that uses one stops working until you download it again.", "No AI models found.");
        _cloud = new("Cloud", "OneDrive files that also take up space on this PC. They stay in OneDrive and download again when you open them.") { EmptyText = "No OneDrive files to free up.", PrimaryLabel = "Make online-only", Primary = OnlineOnlyAsync, FooterNote = "You need to be online to open these files afterwards." };
        _map = Mine("Storage Map", "Click a block or a folder to go inside.", "This folder is empty.");
        BuildToolPages();
    }

    long LargeFrom => long.Parse(_db.Setting("large-mb", "500")) << 20;
    int UnusedMonths => int.Parse(_db.Setting("unused-months", "6"));
    bool Kept(string path) => _keep.Any(k => SafetyGuard.IsAtOrUnder(path, k));
    HashSet<string> _keep = [];

    public async Task ScanAsync()
    {
        var known = _pc.Known; CleanupResult? junk = null; DriveScanResult? drives = null; AppFacts? facts = null; var now = DateTime.UtcNow;
        List<AppRow> apps = []; List<Leftover> left = []; List<ReviewFile> large = [], models = [], downloads = [], shots = [], cloud = [];
        LoadKeep(); var from = LargeFrom; var months = UnusedMonths;
        var ok = await BusyAsync("Getting ready", (progress, cancel) => Task.Run(() =>
        {
            IProgress<ScanProgress> Part(double start, double size) => new Between(progress, start, size);
            junk = new CleanupScanner(known, CleanupRules.BuiltIn()) { ProjectRoots = _pc.Drives, RunningPrograms = _pc.Running, InstalledApps = _pc.Installed, ReadBin = () => RecycleBin.Describe(_pc.Bin.Entries()), NowUtc = now }.Scan(Part(0, .35), cancel);
            drives = new DriveScan(cancel).Run(_pc.Drives, Part(.35, .45));
            Part(.8, .1).Report(new("Your apps", 0, 0));
            facts = _pc.Facts(_db.RemovedApps()); _db.SaveApps(facts.Installed, now); facts = facts with { Removed = _db.RemovedApps() };
            apps = AppReview.Review(facts, now, months * 30);
            Part(.85, .1).Report(new("Leftovers from old apps", 0, 0)); left = new LeftoverFinder(known, facts, now, cancel).Find();
            Part(.93, .07).Report(new("Your files", 0, 0));
            var review = new FileReview(known, new FileOwner(known, new AppOwnership(facts.Installed)), now);
            large = review.Large(drives.Files, from); models = review.AiModels(drives.Files); downloads = review.OldDownloads(cancel); shots = review.Screenshots(review.UserPictures(cancel)); cloud = review.CloudFiles(cancel);
            _db.SaveScan(junk, drives.Landmarks());
            foreach (var t in _db.Tracked()) _db.Track(t.Path, t.Label, t.Mode, File.Exists(t.Path) ? new FileInfo(t.Path).Length : drives.Landmarks(0).FirstOrDefault(l => l.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase)).Bytes, now);
        }, cancel));
        if (!ok) return;
        _drives = drives; _facts = facts; _owner = new(known, new AppOwnership(facts!.Installed)); _unreadable = junk!.UnreadableFolders + drives!.UnreadableFolders; _scanned = true;
        _clean.Fill(junk.Groups.Select(g => (g.Title, g.Note, g.Items.Select(JunkRow))).ToArray());
        ShowApps(apps); ShowLeftovers(left);
        _large.Fill(("Probably not needed", "Nothing is ticked for you.", Rows(large, Verdict.ProbablyNotNeeded)), ("Your call", "", Rows(large, Verdict.YourCall)), ("Used by Windows, apps and projects", "Shown so the numbers add up. These cannot be ticked.", Rows(large, Verdict.Locked).Take(40)));
        _models.Fill(("Your model files", "", Rows(models, Verdict.YourCall)), ("Managed by an app", "Remove these inside the app that downloaded them.", Rows(models, Verdict.Locked)));
        _downloads.Fill(("Setup files", "You can download these again.", Rows(downloads, Verdict.ProbablyNotNeeded)), ("Everything else", "", Rows(downloads, Verdict.YourCall)));
        _screenshots.Fill(("Older than six months", "", Rows(shots, Verdict.ProbablyNotNeeded)), ("Newer", "", Rows(shots, Verdict.YourCall)));
        _cloud.Fill(("Not opened or changed for a month", "", cloud.Select(f => new Row { Title = Path.GetFileName(f.Path), Note = f.Path, Detail = f.Why, Bytes = f.Bytes, Path = f.Path, CanTick = true })));
        _duplicates.Ready = _photos.Ready = false; _duplicates.Groups.Clear(); _photos.Groups.Clear();
        OpenNode(drives.Drives.Count == 1 ? drives.Drives[0] : null);
        LoadHistory(); ChangedAll();
    }

    sealed class Between(IProgress<ScanProgress> to, double start, double size) : IProgress<ScanProgress> { public void Report(ScanProgress p) => to.Report(p with { Doing = "Looking at: " + p.Doing, Fraction = start + size * p.Fraction }); }

    Page[] FilePages => [_large, _duplicates, _photos, _screenshots, _downloads, _models, _leftovers, _map];

    // ---- Smart Scan summary ----
    public IReadOnlyList<Line> DriveLines => _scanned ? Space().Select(d => new Line(d.Name, $"{Sizes.Format(d.Free)} free of {Sizes.Format(d.Total)}")).ToList() : [];
    public string LowSpace => string.Join(" ", (_scanned ? Space() : []).Where(d => d.Free < d.Total / 10).Select(d => $"{d.Name} is low on space, with {Sizes.Format(d.Free)} left."));
    public bool IsLowSpace => LowSpace != "";
    List<(string Name, long Free, long Total)> Space()
    {
        var list = new List<(string, long, long)>();
        foreach (var d in _pc.Drives.Select(x => Path.GetPathRoot(x)!).Distinct(StringComparer.OrdinalIgnoreCase)) try { var i = new DriveInfo(d); list.Add((d.TrimEnd('\\'), i.AvailableFreeSpace, i.TotalSize)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return list;
    }
    long TickedJunk => _clean.Groups.SelectMany(g => g.Rows).Where(r => r.Data is CleanupItem { Ticked: true }).Sum(r => r.Bytes);
    public string SafeTitle => TickedJunk > 0 ? $"{Sizes.Format(TickedJunk)} looks safe to clean" : "All junk is cleaned";
    public string UnreadableText => _unreadable > 0 ? $"Not looked at, because administrator access is needed: {N(_unreadable, "folder")}." : "";
    static long Sum(Page p) => p.Groups.SelectMany(g => g.Rows).Where(r => r.CanTick).Sum(r => r.Bytes);
    static int Count(Page p) => p.Groups.Sum(g => g.Rows.Count);
    public IReadOnlyList<Row> Tiles => !_scanned ? [] :
    [
        new() { Title = "Cleanup", Note = "Temp files, caches and updater files", SizeText = Sizes.Format(TickedJunk), Data = Art.Get("cleanup"), Main = new("Review", () => Go("cleanup")) },
        new() { Title = "Apps you may not need", Note = "Not opened for a long time, or installed twice", SizeText = Count(_unused) is var a and > 0 ? $"{a}" : "None", Data = Art.Get("apps"), Main = new("Review", () => Go("apps", _unused)) },
        new() { Title = "Leftovers", Note = "Folders from apps that are gone", SizeText = Count(_leftovers) > 0 ? Sizes.Format(Sum(_leftovers)) : "None", Data = Art.Get("apps"), Main = new("Review", () => Go("apps", _leftovers)) },
        new() { Title = "Large files", Note = $"Files over {Sizes.Format(LargeFrom)} that are yours", SizeText = Sum(_large) > 0 ? Sizes.Format(Sum(_large)) : "None", Data = Art.Get("files"), Main = new("Review", () => Go("files", _large)) },
        new() { Title = "Old downloads", Note = "Not touched for three months", SizeText = Sum(_downloads) > 0 ? Sizes.Format(Sum(_downloads)) : "None", Data = Art.Get("files"), Main = new("Review", () => Go("files", _downloads)) },
    ];
    public string ChangeTitle { get; private set; } = ""; public IReadOnlyList<Line> ChangeLines { get; private set; } = [];

    // ---- Rows ----
    Row JunkRow(CleanupItem i)
    {
        var files = i.Id == "recycle-bin" ? N(i.FileCount, "item") : N(i.FileCount, "file"); Row row = null!;
        return row = new()
        {
            Title = i.Title, Note = i.Note, Detail = files + (i.Held > 0 && i.Purpose == RemovalPurpose.TempOrCache ? $", {i.Held:N0} left alone because they are recent or in use" : ""), Tag = i.Admin ? "Administrator" : i.Tag, TagIsGood = i.TagIsGood, Warning = i.Warning, Bytes = i.Bytes,
            SizeText = i.Bytes == 0 ? "0 bytes" : "", CanTick = true, Start = i.Ticked, Data = i, Main = new("Show files", () => ShowFiles(i.Title, i.Files.Select(f => (f.Path, f.Bytes)))),
        };
    }

    IEnumerable<Row> Rows(IEnumerable<ReviewFile> files, Verdict v) => files.Where(f => f.Verdict == v && !Kept(f.Path)).Select(f => FileRowFor(f.Path, f.Bytes, f.Why, f.Tag, v != Verdict.Locked));

    Row FileRowFor(string path, long bytes, string why, string tag = "", bool can = true, object? data = null) => new()
    {
        Title = Path.GetFileName(path), Note = path, Detail = why, Tag = tag, Bytes = bytes, Path = path, CanTick = can, Data = data, Main = new("Show in folder", () => OpenFolder(path)),
        More = !can ? [] : [.. File.Exists(path) ? [new Act("Move to another folder or drive", () => MoveAsync(path, bytes))] : Array.Empty<Act>(), new("Track its size", () => KeepAsync(path, bytes, TrackMode.Track)), new("Always keep", () => KeepAsync(path, bytes, TrackMode.AlwaysKeep))],
    };

    void ShowApps(List<AppRow> apps)
    {
        Row R(AppRow a) => new()
        {
            Title = a.App.Name, Note = string.Join(", ", new[] { a.App.Publisher, a.App.Version == "" ? "" : "version " + a.App.Version }.Where(s => s != "")), Detail = a.LastOpened is { } l ? $"Last opened {l.ToLocalTime():d MMMM yyyy}" : "No record of when it was last opened", Tag = a.Why, Bytes = a.App.Bytes, Path = a.App.Location, Data = a.App,
            Main = a.App.UninstallCommand != "" ? new("Uninstall", () => UninstallAsync(a.App)) : null, More = Directory.Exists(a.App.Location) ? [new("Show in folder", () => OpenFolder(a.App.Location))] : [],
        };
        _unused.Fill(("", "", apps.Where(a => a.Why != "").Select(R))); _allApps.Fill(("", "", apps.Select(R)));
    }

    void ShowLeftovers(IEnumerable<Leftover> found)
    {
        var all = found.Where(l => !Kept(l.Path)).ToList();
        IEnumerable<Row> R(LeftoverStrength s) => all.Where(l => l.Strength == s).Select(l => new Row
        {
            Title = Path.GetFileName(l.Path), Note = l.Path, Detail = string.Join(". ", l.Reasons) + ".", Bytes = l.Bytes, SizeText = l.Bytes == 0 ? "Empty" : "", Path = l.Path, CanTick = true, Data = l, Main = new("Show in folder", () => OpenFolder(l.Path)), More = [new("Always keep", () => KeepAsync(l.Path, l.Bytes, TrackMode.AlwaysKeep))],
        });
        _leftovers.Fill(("Strong match", "This PC had the app, and it is gone now.", R(LeftoverStrength.Strong)), ("Possible", "Nothing seems to use these. Check the name first.", R(LeftoverStrength.Possible)), ("May hold your own files", "Saves, projects or documents. Look inside before removing.", R(LeftoverStrength.MayHoldYourFiles)));
    }

    // ---- Cleaning ----
    static DialogPart Part(string heading, IEnumerable<Row> rows, string note = "") { var l = rows.ToList(); return new(heading, l.Take(12).Select(r => new Line(r.Title, r.Size, r.Path)).Concat(l.Count > 12 ? [new Line($"and {l.Count - 12:N0} more", Sizes.Format(l.Skip(12).Sum(r => r.Bytes)))] : []).ToList(), note); }

    async Task CleanAsync(IReadOnlyList<Row> rows)
    {
        var items = rows.Select(r => (Row: r, Item: (CleanupItem)r.Data!)).ToList(); var parts = new List<DialogPart>();
        if (items.Any(i => i.Item.Warning != "")) parts.Add(new("This cannot be undone", items.Where(i => i.Item.Warning != "").Select(i => new Line(i.Item.Title + ": " + i.Item.Warning)).ToList(), Warn: true));
        void Add(string h, CleanupKind k) { var p = items.Where(i => i.Item.Kind == k).Select(i => i.Row).ToList(); if (p.Count > 0) parts.Add(Part(h, p)); }
        Add("Deleted for good, with a downside", CleanupKind.Warn); Add("Deleted for good, and not needed again", CleanupKind.Gone); Add("Deleted, then rebuilt when needed", CleanupKind.Rebuild);
        if (!await AskAsync($"Clean {Sizes.Format(rows.Sum(r => r.Bytes))}?", parts, "Clean")) return;
        var report = new CleanReport(); long bin = 0; var refusedAdmin = false; var done = new List<Row>();
        await BusyAsync("Cleaning", async (progress, cancel) =>
        {
            var normal = items.Where(i => !i.Item.Admin && i.Item.Id != "recycle-bin").ToList();
            try { await Task.Run(() => report.Add(new Cleaner(_pc.Known).Clean(normal.Select(i => i.Item), progress, cancel))); } finally { done.AddRange(normal.Select(i => i.Row)); }
            cancel.ThrowIfCancellationRequested();
            if (items.FirstOrDefault(i => i.Item.Id == "recycle-bin") is { Row: not null } b) { await Task.Run(_pc.Bin.Empty); var after = await Task.Run(() => _pc.Bin.Entries().Sum(e => e.Bytes)); bin = Math.Max(0, b.Item.Bytes - after); done.Add(b.Row); }
            var admin = items.Where(i => i.Item.Admin).ToList();
            if (admin.Count > 0)
            {
                var answer = await _pc.Admin(AdminJobs.CleanWindows, string.Join(',', admin.Select(i => i.Item.Id)), progress);
                if (answer is null) refusedAdmin = true; else { report.Add(JsonSerializer.Deserialize<CleanReport>(answer, AdminJobs.Json)!); done.AddRange(admin.Select(i => i.Row)); }
            }
        });
        if (done.Count == 0) return;
        if (report.Removed.Count > 0) _db.AddRemoval(DateTime.UtcNow, "Cleanup", report.Removed, report.Skipped, RemovalKind.Gone);
        if (bin > 0) _db.AddRemoval(DateTime.UtcNow, "Emptied the Recycle Bin", [("Recycle Bin", bin)], 0, RemovalKind.Gone);
        _clean.Remove(done); foreach (var p in FilePages) p.Remove(p.Groups.SelectMany(g => g.Rows).Where(r => r.CanTick && !Path.Exists(r.Path)).ToList());
        LoadHistory(); ChangedAll();
        await TellAsync($"{Sizes.Format(report.Bytes + bin)} freed", report.InUse > 0 ? $"Left alone because it was in use: {N(report.InUse, "file")}." : "", report.Refused > 0 ? $"Left alone because it could not be removed or did not pass the safety check: {N(report.Refused, "file")}." : "", refusedAdmin ? "The Windows files were left alone, because permission was not given." : "", "The next scan shows anything that is left.");
    }

    async Task CheckWindowsAsync()
    {
        string? answer = null;
        if (!await BusyAsync("Waiting for permission", async (p, _) => answer = await _pc.Admin(AdminJobs.ScanWindows, "", p), false)) return;
        if (answer is null) { await TellAsync("Windows files were not checked", "Permission was not given."); return; }
        var found = JsonSerializer.Deserialize<List<CleanupItem>>(answer, AdminJobs.Json)!;
        foreach (var g in _clean.Groups.Where(g => g.Title == "Windows files").ToList()) _clean.Groups.Remove(g);
        if (found.Count == 0) { await TellAsync("Nothing to clean", "The Windows temp folder, logs and update downloads are already clear."); return; }
        var rows = found.Select(JunkRow).ToList(); foreach (var r in rows) r.Page = _clean;
        _clean.Groups.Insert(0, new("Windows files", "Cleaning these asks for permission once more.", new(rows))); _clean.Ready = true; ChangedAll();
    }

    /// <summary>Every removal of your own files goes through here: plan, show exactly what happens, then do it.</summary>
    async Task ToBinAsync(Page page, IReadOnlyList<Row> rows, RemovalPurpose purpose)
    {
        var own = new OwnFiles(_pc.Known, _pc.Bin); BinPlan plan = null!; var changed = 0;
        if (!await BusyAsync("Checking", (_, cancel) => Task.Run(() =>
        {
            var ok = rows.ToList();
            // For duplicates, make sure the copy being kept is still there and still identical
            if (page == _duplicates) { var f = new DuplicateFinder(_pc.Known, _owner, cancel); ok = rows.Where(r => r.Data is (Core.Scanning.FoundFile keep, Core.Scanning.FoundFile other) && f.StillSame(keep, other)).ToList(); changed = rows.Count - ok.Count; }
            if (page == _photos) { ok = rows.Where(r => r.Data is Core.Scanning.FoundFile keep && File.Exists(keep.Path)).ToList(); changed = rows.Count - ok.Count; }
            plan = own.Plan(ok.Select(r => (r.Path, r.Bytes)), purpose);
        }, cancel))) return;
        var byPath = rows.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase); IEnumerable<Row> R(IEnumerable<string> p) => p.Select(x => byPath[x]);
        var big = plan.TooBig.Where(f => File.Exists(f.Path) && purpose == RemovalPurpose.UserFile).ToList(); var stay = plan.TooBig.Except(big).Select(f => (f.Path, Why: "Too big for the Recycle Bin. Remove it yourself if you are sure")).Concat(plan.Refused).ToList();
        var parts = new List<DialogPart>();
        if (big.Count > 0) parts.Add(Part("Too big for the Recycle Bin, so deleted for good", R(big.Select(b => b.Path)), "You will not be able to restore these.") with { Warn = true });
        if (plan.PushesOutOlder) parts.Add(new("Your Recycle Bin is nearly full", [new("Windows may delete its oldest items for good to make room. Empty it yourself first, or remove fewer files.")], Warn: true));
        if (plan.ToBin.Count > 0) parts.Add(Part("Moved to the Recycle Bin", R(plan.ToBin.Select(b => b.Path)), "You can restore these from History. The space is freed when you empty the bin."));
        if (stay.Count > 0) parts.Add(new("Left where they are", stay.Select(s => new Line(Path.GetFileName(s.Path), "", s.Why)).ToList()));
        if (changed > 0) parts.Add(new("Left where they are", [new($"{N(changed, "file")} changed since the search, or the copy to keep is gone.")]));
        if (plan.ToBin.Count + big.Count == 0) { await AskAsync("Nothing can be removed", parts, "Done", ""); return; }
        var total = plan.ToBin.Concat(big).Sum(f => f.Bytes);
        if (!await AskAsync($"Remove {N(plan.ToBin.Count + big.Count, "item")}, {Sizes.Format(total)}?", parts, big.Count == 0 ? "Move to Recycle Bin" : plan.ToBin.Count == 0 ? "Delete for good" : "Remove and delete")) return;
        CleanReport binned = new(), gone = new();
        await BusyAsync("Removing", (_, _) => Task.Run(() => { binned = own.ToBin(plan.ToBin, purpose); gone = own.ForGood(big); }), false);
        var label = page == _map ? "Storage Map" : page.Name;
        if (binned.Removed.Count > 0) _db.AddRemoval(DateTime.UtcNow, label, binned.Removed, binned.Skipped, RemovalKind.Bin);
        if (gone.Removed.Count > 0) _db.AddRemoval(DateTime.UtcNow, label + ", deleted for good", gone.Removed, gone.Skipped, RemovalKind.Gone);
        var removed = binned.Removed.Concat(gone.Removed).Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in FilePages) p.Remove(p.Groups.SelectMany(g => g.Rows).Where(r => removed.Contains(r.Path)).ToList());
        LoadHistory(); ChangedAll();
        var skipped = binned.Skipped + gone.Skipped;
        await TellAsync(binned.Bytes > 0 || gone.Bytes == 0 ? $"{Sizes.Format(binned.Bytes)} moved to the Recycle Bin" : $"{Sizes.Format(gone.Bytes)} freed", binned.Removed.Count > 0 ? "Empty the Recycle Bin to free the space, or restore items from History." : "", gone.Removed.Count > 0 && binned.Removed.Count > 0 ? $"{Sizes.Format(gone.Bytes)} was deleted for good." : "", skipped > 0 ? $"Left alone because it was in use or could not be moved: {N(skipped, "item")}." : "");
    }

    async Task MoveAsync(string path, long bytes)
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to move " + Path.GetFileName(path) };
        if (pick.ShowDialog() != true) return;
        var to = "";
        if (!await BusyAsync("Copying and checking " + Path.GetFileName(path), async (p, cancel) => to = await Task.Run(() => new OwnFiles(_pc.Known, _pc.Bin).MoveAsync(path, pick.FolderName, new Relay(p, bytes), cancel)))) return;
        _db.AddRemoval(DateTime.UtcNow, "Moved " + Path.GetFileName(path), [(path, bytes)], 0, RemovalKind.Moved, to);
        foreach (var p in new[] { _large, _models, _downloads, _map }) p.Remove(p.Groups.SelectMany(g => g.Rows).Where(r => r.Path == path).ToList());
        LoadHistory(); ChangedAll(); await TellAsync("Moved", "Now at " + to, "Use Move back in History to undo this. Apps that open this file need the new place.");
    }
    sealed class Relay(IProgress<ScanProgress> to, long bytes) : IProgress<double> { public void Report(double f) => to.Report(new("", (long)(bytes * f), f)); }

    async Task OnlineOnlyAsync(IReadOnlyList<Row> rows)
    {
        if (!await AskAsync($"Make {N(rows.Count, "file")} online-only?", [Part("Stay in OneDrive, removed from this PC", rows, "OneDrive only frees a file after it has finished uploading. Open one to download it again.")], "Make online-only")) return;
        await BusyAsync("Telling OneDrive", (_, cancel) => Task.Run(() => { foreach (var r in rows) { cancel.ThrowIfCancellationRequested(); using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "attrib.exe"), ["+U", "-P", r.Path]) { CreateNoWindow = true }); p!.WaitForExit(); } }, cancel));
        _cloud.Remove(rows); await TellAsync("OneDrive is freeing the space", "This can take a few minutes.");
    }

    async Task KeepAsync(string path, long bytes, TrackMode mode)
    {
        _db.Track(path, Path.GetFileName(path), mode, bytes, DateTime.UtcNow); LoadKeep();
        if (mode == TrackMode.AlwaysKeep) foreach (var p in FilePages) p.Remove(p.Groups.SelectMany(g => g.Rows).Where(r => r.Path != "" && Kept(r.Path)).ToList());
        LoadHistory(); LoadSettings(); ChangedAll();
        if (mode == TrackMode.Track) await TellAsync("Tracking " + Path.GetFileName(path), "Each scan notes its size. See it in History, Tracked.");
    }
    void LoadKeep() => _keep = _db.Tracked().Where(t => t.Mode == TrackMode.AlwaysKeep).Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // ---- Slower searches ----
    Task FindDuplicatesAsync() => BusyAsync("Comparing files", async (p, cancel) =>
    {
        var sets = await Task.Run(() => new DuplicateFinder(_pc.Known, _owner, cancel).Find(_drives!.Files.Where(f => !Kept(f.Path)), p), cancel);
        _duplicates.Fill(sets.Take(200).Select(s => (Path.GetFileName(s.Keep.Path), $"{s.Others.Count + 1} copies, {Sizes.Format(s.Keep.Bytes)} each", s.Others.Select(o => FileRowFor(o.Path, o.Bytes, "", data: (s.Keep, o))).Prepend(FileRowFor(s.Keep.Path, s.Keep.Bytes, s.KeepWhy, "Always kept", false)))).ToArray());
    });
    Task FindPhotosAsync() => BusyAsync("Looking at photos", async (p, cancel) =>
    {
        var sets = await Task.Run(() => new SimilarPhotos(cancel).Find(new FileReview(_pc.Known, _owner, DateTime.UtcNow).UserPictures(cancel).Where(f => !FileReview.IsScreenshot(f.Path) && !Kept(f.Path)).ToList(), p), cancel);
        _photos.Fill(sets.Take(200).Select(s => (Path.GetFileName(s.Keep.Path), $"{s.Others.Count + 1} similar photos", s.Others.Select(o => FileRowFor(o.Path, o.Bytes, "", data: s.Keep)).Prepend(FileRowFor(s.Keep.Path, s.Keep.Bytes, s.KeepWhy, "Always kept", false)))).ToArray());
    });

    // ---- Apps ----
    async Task UninstallAsync(InstalledApp app)
    {
        if (!await AskAsync($"Uninstall {app.Name}?", [new("", [new("The app's own uninstaller opens and may ask you questions. Afterwards Prism Cleaner looks for anything it left behind.")])], "Uninstall")) return;
        var still = true; List<AppRow> apps = []; List<Leftover> left = [];
        if (!await BusyAsync("Waiting for the uninstaller of " + app.Name, async (_, cancel) =>
        {
            await _pc.Uninstall(app, cancel);
            await Task.Run(() =>
            {
                var now = DateTime.UtcNow; _facts = _pc.Facts(_db.RemovedApps()); still = _facts.Installed.Any(a => a.Id == app.Id); _db.SaveApps(_facts.Installed, now); _facts = _facts with { Removed = _db.RemovedApps() };
                apps = AppReview.Review(_facts, now, UnusedMonths * 30); left = new LeftoverFinder(_pc.Known, _facts, now, cancel).Find(still ? null : app);
            }, cancel);
        })) return;
        _owner = new(_pc.Known, new AppOwnership(_facts!.Installed)); ShowApps(apps); ShowLeftovers(left);
        if (still) { ChangedAll(); await TellAsync($"{app.Name} is still installed", "The uninstaller was cancelled or is still running. Scan again when it has finished."); return; }
        _db.AddRemoval(DateTime.UtcNow, "Uninstalled " + app.Name, [(app.Name, app.Bytes)], 0, RemovalKind.Uninstalled); LoadHistory(); ChangedAll();
        var mine = left.Where(l => l.Reasons.Any(r => r == app.Name + " was uninstalled")).ToList();
        if (mine.Count > 0 && await AskAsync($"{app.Name} is gone", [new("It left these behind", mine.Select(l => new Line(l.Path, Sizes.Format(l.Bytes))).ToList())], "Review leftovers", "Later")) Go("apps", _leftovers);
        else if (mine.Count == 0) await TellAsync($"{app.Name} is gone", "It left no folders behind.");
    }

    Task FindUpdatesAsync() => BusyAsync("Asking winget", async (_, cancel) => { var u = await _pc.Updates(cancel); _updates.Fill(("", "", u.Select(x => new Row { Title = x.Name, Note = $"{x.Current} to {x.Available}", CanTick = true, SizeText = " ", Data = x }))); });
    async Task UpdateAsync(IReadOnlyList<Row> rows)
    {
        if (!await AskAsync($"Update {rows.Count} app{(rows.Count == 1 ? "" : "s")}?", [new("", rows.Select(r => new Line(r.Title, r.Note)).ToList(), "winget downloads these from the app makers. Updating accepts their licence terms.")], "Update")) return;
        var failed = new List<string>(); var good = new List<Row>();
        await BusyAsync("Updating", async (p, cancel) => { foreach (var r in rows) { cancel.ThrowIfCancellationRequested(); p.Report(new("Updating " + r.Title, 0, (double)(good.Count + failed.Count) / rows.Count)); var (ok, why) = await _pc.Update(((AppUpdate)r.Data!).Id, cancel); if (ok) good.Add(r); else failed.Add($"{r.Title}: {why}"); } });
        _updates.Remove(good); await TellAsync($"{good.Count} updated", failed.Select(f => "Not updated. " + f).ToArray());
    }

    // ---- Storage Map ----
    public IReadOnlyList<Tile> MapTiles { get; private set; } = []; public string MapPath { get; private set; } = ""; public bool CanGoUp { get; private set; }
    FolderNode? _node;
    public void Up() => OpenNode(_node?.Parent);
    static System.Windows.Media.Color C(string s) => (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(s);
    static (string Name, System.Windows.Media.Color Color) Type(string p) => Path.GetExtension(p).ToLowerInvariant() switch
    {
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" => ("Video", C("#ff9db0")), ".jpg" or ".jpeg" or ".png" or ".heic" or ".raw" or ".psd" or ".tif" => ("Picture", C("#ffc78a")), ".zip" or ".7z" or ".rar" or ".iso" or ".gz" or ".cab" => ("Archive", C("#ffe08a")),
        ".exe" or ".dll" or ".msi" or ".sys" or ".pak" => ("App", C("#8fd0ff")), ".gguf" or ".safetensors" or ".ckpt" or ".pth" or ".onnx" => ("AI model", C("#a9ecc0")), ".mp3" or ".flac" or ".wav" => ("Music", C("#9be7e0")), _ => ("File", C("#d5d3e6")),
    };

    void OpenNode(FolderNode? n)
    {
        if (_drives is null) return;
        _node = n; CanGoUp = n is not null && (n.Parent is not null || _drives.Drives.Count > 1); MapPath = n?.Path ?? "All drives";
        var folders = (n?.Folders ?? _drives.Drives).Where(f => f.Bytes > 0).OrderByDescending(f => f.Bytes).ToList(); var files = (n?.BigFiles ?? []).Where(f => File.Exists(f.Path)).OrderByDescending(f => f.Bytes).ToList();
        var rest = n is null ? 0 : n.Bytes - n.Folders.Sum(f => f.Bytes) - n.BigFiles.Sum(f => f.Bytes);
        MapTiles = [.. folders.Take(60).Select(f => new Tile(f.Name, f.Bytes, C("#d9b6f2"), () => OpenNode(f))), .. files.Select(f => new Tile(Path.GetFileName(f.Path), f.Bytes, Type(f.Path).Color, null)), .. rest > 0 ? [new Tile("Small files", rest, C("#b9a3cc"), null)] : Array.Empty<Tile>()];
        _map.Fill(("Folders", "", folders.Take(60).Select(f => new Row { Title = f.Name, Note = N(f.FileCount, "file"), Bytes = f.Bytes, Main = new("Open", () => OpenNode(f)) })),
            ("Files over 20 MB", "", files.Where(f => !Kept(f.Path)).Select(f => { var why = _owner.Lock(f.Path); return FileRowFor(f.Path, f.Bytes, why, Type(f.Path).Name, why == ""); })));
        Changed(nameof(MapTiles)); Changed(nameof(MapPath)); Changed(nameof(CanGoUp));
    }
}
