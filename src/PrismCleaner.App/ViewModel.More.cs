using System.IO;
using System.Text.Json;
using PrismCleaner.Core;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.App;

public sealed partial class ViewModel
{
    Page _system = null!, _broken = null!, _drivers = null!, _checks = null!, _permissions = null!, _services = null!;

    void BuildMorePages()
    {
        _system = new("Drivers and old Windows", "Old driver versions that no device uses, and the copy Windows keeps after a big update.")
        {
            EmptyText = "No old drivers and no previous Windows installation.", Find = new("Check, with permission", FindSystemAsync), PrimaryLabel = "Remove", Primary = RemoveSystemAsync, FooterNote = "Deleted for good.",
        };
        _broken = new("Broken entries", "Shortcuts, startup apps, services, tasks and app list entries whose program is gone.") { EmptyText = "No broken entries found.", PrimaryLabel = "Remove", Primary = RemoveEntriesAsync, FooterNote = "A copy is kept, so you can put any of these back from History." };
        _drivers = new("Drivers", "New drivers, only from Windows Update.") { EmptyText = "Windows Update has no new drivers for this PC.", Find = new("Check for drivers", FindDriversAsync), PrimaryLabel = "Install", Primary = InstallDriversAsync, FooterNote = "Only needed if something is not working well. The screen may flicker." };
        _checks = new("Takeover checks", "The usual ways unwanted software takes over a browser or your connection. This only looks.");
        _permissions = new("App permissions", "Apps that asked for your camera, microphone, location, contacts or screen. Most recent first.") { EmptyText = "No app has asked for any of these." };
        _services = new("Services", "Background parts of apps. Windows' own services and security software are not shown.") { EmptyText = "No services from other makers." };
    }

    // ---- Old drivers and previous Windows ----
    async Task FindSystemAsync()
    {
        string? answer = null;
        if (!await BusyAsync("Waiting for permission", async (p, _) => answer = await _pc.Admin(AdminJobs.ScanSystem, "", p), false)) return;
        if (answer is null) { await TellAsync("Not checked", "Permission was not given."); return; }
        var found = JsonSerializer.Deserialize<SystemLeftovers>(answer, AdminJobs.Json)!;
        _system.Fill(("Previous Windows installation", "", found.OldWindows > 0 ? [new Row { Title = "Windows.old", Note = "Lets you go back to the version before the last big update. Windows removes it by itself after a while.", Bytes = found.OldWindows, CanTick = true, Data = "windows", Warning = "You can no longer go back to the previous version of Windows, or get files out of it." }] : []),
            ("Old driver versions", "Windows has a newer version of each of these.", found.Drivers.Select(d => new Row { Title = d.Name, Note = $"{d.Maker}, version {d.Version}. Version {d.Newer} is also installed", Bytes = d.Bytes, CanTick = true, Data = d, Warning = "You can no longer go back to this version in Device Manager." })));
        ChangedAll();
    }

    async Task RemoveSystemAsync(IReadOnlyList<Row> rows)
    {
        var old = rows.FirstOrDefault(r => r.Data is string); var drivers = rows.Where(r => r.Data is OldDriver).ToList(); var parts = new List<DialogPart>();
        parts.Add(new("This cannot be undone", rows.Select(r => r.Warning).Distinct().Select(w => new Line(w)).ToList(), Warn: true));
        if (old is not null) parts.Add(Part("Removed by Windows Disk Cleanup", [old]));
        if (drivers.Count > 0) parts.Add(Part("Old driver versions", drivers, "Windows makes a restore point first, if System Protection is on. It refuses to remove a driver that any device uses."));
        if (!await AskAsync($"Remove {Sizes.Format(rows.Sum(r => r.Bytes))}?", parts, "Delete for good")) return;
        var gone = new List<Row>(); var notes = new List<string>(); var refused = false;
        await BusyAsync("Waiting for permission", async (p, _) =>
        {
            if (drivers.Count > 0)
            {
                var a = await _pc.Admin(AdminJobs.RemoveDrivers, string.Join(',', drivers.Select(d => ((OldDriver)d.Data!).Inf)), p);
                if (a is null) refused = true; else { var done = JsonSerializer.Deserialize<List<OldDriver>>(a, AdminJobs.Json)!.Select(d => d.Inf).ToHashSet(StringComparer.OrdinalIgnoreCase); gone.AddRange(drivers.Where(d => done.Contains(((OldDriver)d.Data!).Inf))); if (done.Count < drivers.Count) notes.Add($"Windows kept {N(drivers.Count - done.Count, "driver")}, because a device still uses it."); }
            }
            if (old is not null && !refused) { var a = await _pc.Admin(AdminJobs.RemoveOldWindows, "", p); if (a is null) refused = true; else if (a == "") gone.Add(old); else notes.Add(a); }
        }, false);
        if (gone.Count > 0) _db.AddRemoval(DateTime.UtcNow, "Old drivers and Windows", gone.Select(g => (g.Title, g.Bytes)).ToList(), rows.Count - gone.Count, RemovalKind.Gone);
        _system.Remove(gone); LoadHistory(); ChangedAll();
        await TellAsync(gone.Count > 0 ? $"{Sizes.Format(gone.Sum(g => g.Bytes))} freed" : "Nothing was removed", [.. notes, refused ? "Permission was not given." : ""]);
    }

    // ---- Broken entries ----
    static string KindName(EntryKind k) => k switch { EntryKind.Shortcut => "Shortcut", EntryKind.Startup => "Startup app", EntryKind.Service => "Service", EntryKind.Task => "Scheduled task", _ => "App list entry" };

    void ShowBroken(IEnumerable<DeadEntry> found) => _broken.Fill(found.Where(e => !Kept(e.Target)).GroupBy(e => e.Kind).OrderBy(g => g.Key).Select(g => (KindName(g.Key) + "s", g.Key == EntryKind.Service ? "Windows forgets a removed service at the next restart." : "", g.OrderBy(e => e.Name).Select(e => new Row
    { Title = e.Name, Note = "Points to " + e.Target, Detail = "That program is not there any more.", Tag = e.NeedsAdmin ? "Administrator" : "", SizeText = " ", CanTick = true, Data = e, Main = e.Kind == EntryKind.Shortcut ? new("Show in folder", () => OpenFolder(e.Id)) : null }))).Select(g => (g.Item1.Replace("entrys", "entries"), g.Item2, g.Item3)).ToArray());

    async Task RemoveEntriesAsync(IReadOnlyList<Row> rows)
    {
        var all = rows.Select(r => (DeadEntry)r.Data!).ToList();
        if (!await AskAsync($"Remove {N(all.Count, "broken entr")}?".Replace("entrs", "entries").Replace("entr?", "entry?"), [new("Removed, with a copy kept", all.Take(12).Select(e => new Line(e.Name, KindName(e.Kind), e.Target)).Concat(all.Count > 12 ? [new Line($"and {all.Count - 12:N0} more")] : []).ToList(), "You can put these back from History.")], "Remove")) return;
        var done = new Dictionary<string, string>(); var refused = false;
        await BusyAsync("Removing", async (p, _) =>
        {
            foreach (var (k, v) in await Task.Run(() => _pc.Entries().Remove(all.Where(e => !e.NeedsAdmin).Select(e => e.Key).ToHashSet(), false))) done[k] = v;
            if (all.Where(e => e.NeedsAdmin).Select(e => e.Key).ToList() is { Count: > 0 } admin)
            {
                var a = await _pc.Admin(AdminJobs.RemoveEntries, JsonSerializer.Serialize(admin), p);
                if (a is null) refused = true; else foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(a, AdminJobs.Json)!) done[k] = v;
            }
        }, false);
        foreach (var e in all.Where(e => done.ContainsKey(e.Key))) _db.AddRemoval(DateTime.UtcNow, $"{KindName(e.Kind)}: {e.Name}", [(e.Target, 0)], 0, RemovalKind.Entry, done[e.Key]);
        _broken.Remove(rows.Where(r => done.ContainsKey(((DeadEntry)r.Data!).Key)).ToList()); LoadHistory(); ChangedAll();
        await TellAsync($"{done.Count} removed", refused ? "The ones that need an administrator were left, because permission was not given." : done.Count < all.Count ? "The rest changed since the scan or were in use, so they were left alone." : "");
    }

    async Task RestoreEntryAsync(Removal r)
    {
        var where = _db.RemovedFiles(r.Id).Single().MovedTo.Split('|', 2); var refused = false;
        if (!await BusyAsync("Putting it back", async (p, _) => { if (where[0] == "U") await Task.Run(() => _pc.Entries().Restore(where[1], false)); else refused = await _pc.Admin(AdminJobs.RestoreEntry, where[1], p) is null; }, false)) return;
        if (refused) { await TellAsync("Not put back", "Permission was not given."); return; }
        _db.SetRemovalKind(r.Id, RemovalKind.Setting); _db.AddRemoval(DateTime.UtcNow, "Put back " + r.What, [], 0, RemovalKind.Setting); LoadHistory(); ChangedAll(); await TellAsync("Put back", r.What);
    }

    // ---- Moving an app ----
    async Task MoveAppAsync(InstalledApp app)
    {
        if (AppMover.OwnMove(app) is { } own) { if (await AskAsync($"Move {app.Name}", [new("", [new(own.How)])], "Open")) OpenLink(own.Link); return; }
        string? id = null; List<string> folders = []; var mover = _pc.Mover();
        if (!await BusyAsync($"Checking whether {app.Name} can be moved", async (_, cancel) => { id = await _pc.WingetId(app.Name, cancel); if (id is not null && !await _pc.CanInstall(id, cancel)) id = null; folders = await Task.Run(() => mover.SettingsFolders(app, _facts!.Installed, _facts.Traces.GetValueOrDefault(app.Id) ?? []), cancel); })) return;
        if (id is null) { if (await AskAsync($"{app.Name} cannot be moved for you", [new("", [new("Windows' app source does not have it, so it could not be installed again automatically."), new("You can uninstall it and install it again yourself, choosing the other drive. A backup of its settings first is a good idea.")])], "Back up settings")) await BackupAsync(app, folders); return; }
        if (_pc.PickFolder("Choose the folder or drive for " + app.Name) is not { } chosen) return;
        if (Path.GetPathRoot(chosen)!.Equals(Path.GetPathRoot(app.Location is { Length: > 3 } l ? l : _pc.Known.ProgramFiles[0]), StringComparison.OrdinalIgnoreCase) && _pc.NeedsOtherDrive) { await TellAsync("That is the same drive", "Choose a folder on another drive."); return; }
        var to = Path.Combine(chosen, string.Concat(app.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim(' ', '.'));
        if (!await AskAsync($"Reinstall {app.Name} on {Path.GetPathRoot(to)}?", [
            new("What happens", [new("1. Its settings are copied and checked."), new("2. Its own uninstaller runs."), new($"3. The newest version is installed to {to}."), new("4. Settings that went missing are put back.")]),
            new("Settings that are backed up", folders.Count > 0 ? folders.Select(f => new Line(f)).ToList() : [new("No settings folders were found for this app.")], "These stay on the Windows drive, as every app keeps them there."),
            new("Before you start", [new("Some apps need their licence or sign-in again."), new("Some installers ignore the chosen folder. You are told if that happens."), new("Settings an app keeps in unusual places are not included.")], Warn: true)], "Back up and reinstall")) return;
        var backup = ""; var gone = false; var installed = false; InstalledApp? now = null;
        var fine = await BusyAsync("Copying settings", async (p, cancel) =>
        {
            backup = await Task.Run(() => mover.BackupAsync(app, folders, new Relay(p, 0), cancel), cancel); SaveBackup(app, backup);
            p.Report(new("Waiting for the uninstaller", 0, 0)); await _pc.Uninstall(app, cancel);
            gone = await Task.Run(() => !_pc.Installed().Any(a => a.Id == app.Id), cancel); if (!gone) return;
            // From here on stopping would leave the app missing, so it always finishes
            CanStop = false; Changed(nameof(CanStop)); p.Report(new("Installing " + app.Name, 0, 0)); installed = await _pc.Install(id, to, default);
            await Task.Run(() => { now = _pc.Installed().FirstOrDefault(a => a.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase) || a.Id == app.Id); if (installed) mover.Restore(backup, _pc.Bin, true); });
        });
        if (backup != "" && gone) { _db.AddRemoval(DateTime.UtcNow, installed ? $"Reinstalled {app.Name} in {(now?.Location is { Length: > 0 } w ? w : to)}" : "Uninstalled " + app.Name, [], 0, RemovalKind.Setting); await RefreshAppsAsync(); }
        LoadHistory(); ChangedAll(); if (!fine) return;
        if (!gone) await TellAsync($"{app.Name} was not moved", "It is still installed, so the uninstaller was cancelled or is still running. Nothing else was changed.");
        else if (!installed) await TellAsync($"{app.Name} still has to be installed again", $"It was uninstalled, but the new install did not finish. Install it yourself, or run this in a terminal: winget install --id {id}", "Its settings are safe. Put them back from History after installing.");
        else if (now?.Location is { Length: > 3 } at && !at.StartsWith(chosen.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) await TellAsync($"{app.Name} ignored the chosen folder", $"Its installer put it in {at}. It works as before, with its settings.");
        else await TellAsync($"{app.Name} is reinstalled", $"In {to}.", "Open it to check that everything is there. The settings backup stays in History.");
    }

    void SaveBackup(InstalledApp app, string folder) => _db.AddRemoval(DateTime.UtcNow, "Settings backup of " + app.Name, [(app.Name, 0)], 0, RemovalKind.Backup, folder);

    async Task BackupAsync(InstalledApp app, List<string>? folders = null)
    {
        var mover = _pc.Mover(); folders ??= mover.SettingsFolders(app, _facts!.Installed, _facts.Traces.GetValueOrDefault(app.Id) ?? []);
        if (folders.Count == 0) { await TellAsync("No settings found", $"No settings folder clearly belongs to {app.Name}."); return; }
        var to = "";
        if (!await BusyAsync("Copying settings", async (p, cancel) => to = await Task.Run(() => mover.BackupAsync(app, folders, new Relay(p, 0), cancel), cancel))) return;
        SaveBackup(app, to); LoadHistory(); ChangedAll(); await TellAsync($"Settings of {app.Name} are backed up", [.. folders, "Put them back from History."]);
    }

    async Task RestoreBackupAsync(Removal r)
    {
        if (!await AskAsync("Put these settings back?", [new("", [new(r.What), new("Close the app first. Its settings of today go to the Recycle Bin.")])], "Put back")) return;
        var from = _db.RemovedFiles(r.Id).Single().MovedTo;
        if (await BusyAsync("Putting settings back", (_, _) => Task.Run(() => _pc.Mover().Restore(from, _pc.Bin, false)), false)) await TellAsync("Settings are back", r.What);
    }

    // ---- Drivers ----
    Task FindDriversAsync() => BusyAsync("Asking Windows Update", async (_, cancel) => { var u = await Task.Run(_pc.DriverUpdates, cancel).WaitAsync(cancel); _drivers.Fill(("", "", u.Select(d => new Row { Title = d.Title, Note = d.Maker, Bytes = d.Bytes, CanTick = true, Data = d }))); });
    async Task InstallDriversAsync(IReadOnlyList<Row> rows)
    {
        if (!await AskAsync($"Install {N(rows.Count, "driver")}?", [Part("From Windows Update", rows, "Windows makes a restore point first, if System Protection is on. Installing accepts the makers' licence terms.")], "Install")) return;
        string? a = null; if (!await BusyAsync("Waiting for permission", async (p, _) => a = await _pc.Admin(AdminJobs.InstallDrivers, string.Join(',', rows.Select(r => ((DriverUpdate)r.Data!).Id)), p), false)) return;
        if (a is not null) { _drivers.Remove(rows); _db.AddRemoval(DateTime.UtcNow, $"Installed {N(rows.Count, "driver")}", [], 0, RemovalKind.Setting); LoadHistory(); ChangedAll(); }
        await TellAsync(a is null ? "Not installed" : "Finished", a ?? "Permission was not given.");
    }

    // ---- Services ----
    void LoadServices()
    {
        Row R(ServiceEntry s) => new() { Title = s.Title, Note = s.Company == "" ? "Maker not given" : s.Company, Detail = s.Program, Main = new(s.Automatic ? "Start only when needed" : "Start with Windows", () => SwitchServiceAsync(s)) };
        var all = _pc.Services().Read(); _services.Fill(("Start with Windows", "", all.Where(s => s.Automatic).Select(R)), ("Start only when needed", "", all.Where(s => !s.Automatic).Select(R)));
    }
    async Task SwitchServiceAsync(ServiceEntry s)
    {
        if (s.Automatic && !await AskAsync($"Start {s.Title} only when needed?", [new("", [new("Its app may update or sync less, or miss something it does in the background."), new("Leave backup, VPN, printer and hardware services as they are."), new("You can switch it back here. It takes effect at the next restart.")])], "Change it")) return;
        var refused = false;
        if (!await BusyAsync("Waiting for permission", async (p, _) => refused = await _pc.Admin(s.Automatic ? AdminJobs.ServiceManual : AdminJobs.ServiceAuto, s.Name, p) is null, false) || refused) return;
        _db.AddRemoval(DateTime.UtcNow, $"{s.Title}: starts {(s.Automatic ? "only when needed" : "with Windows")}", [], 0, RemovalKind.Setting); LoadServices(); LoadHistory(); ChangedAll();
    }

    // ---- Checks and permissions ----
    void LoadChecks()
    {
        var apps = AppReview.Review(_facts ?? new AppFacts { Installed = _pc.Installed() }, DateTime.UtcNow, UnusedMonths * 30);
        var found = _pc.Checks().Hijacks(_pc.Entries(), apps, _pc.Startup.Read(), _pc.Tasks);
        Row R(Check c) => new() { Title = c.Title, Note = c.Note, Tag = c.Fine ? "OK" : "Take a look", TagIsGood = c.Fine, Main = c.Open == "" ? null : c.Open.StartsWith("ms-settings:") ? new("Open Windows Settings", () => OpenLink(c.Open)) : new("Show in folder", () => OpenFolder(c.Open)) };
        _checks.Fill(("Worth a look", "", found.Where(c => !c.Fine).Select(R)), ("Fine", "", found.Where(c => c.Fine).Select(R)));
        _permissions.Fill(_pc.Checks().Permissions().GroupBy(p => p.What).Select(g => (g.Key, "", g.Select(p => new Row { Title = p.App, Note = p.Path, Detail = p.LastUsed is { } l ? "Last used " + When(l) : "Not used yet", Tag = p.Allowed ? "Allowed" : "Blocked", TagIsGood = !p.Allowed, Main = new("Change", () => OpenLink(p.Settings)) }))).ToArray());
    }

    // ---- Automatic scans and alerts ----
    IEnumerable<Row> AutoRows()
    {
        Row Switch(string key, string otherwise, string title, string note) => new() { Title = title, Note = note, Start = false, SwitchStart = _db.Setting(key, otherwise) == "on", Switch = on => { _db.SetSetting(key, on ? "on" : "off"); _back.Refresh(); LoadSettings(); } };
        var auto = _db.Setting("auto-scans", "off") == "on"; string[] every = ["day", "week", "month"]; var now = _db.Setting("auto-every", "week");
        yield return Switch("auto-scans", "off", "Automatic scans", "Looks for things to clean when the PC is plugged in, and tells you if it finds something. It never removes anything by itself.");
        if (auto)
        {
            yield return new Row { Title = "How often", SizeText = "Every " + now, Main = new("Change", () => { _db.SetSetting("auto-every", every[(Array.IndexOf(every, now) + 1) % 3]); LoadSettings(); }) };
            yield return Switch("alert-growth", "on", "Growth alert", "Tells you after an automatic scan when a folder grew by more than 1 GB.");
        }
        yield return Switch("alert-space", "off", "Low space alert", "Tells you when a drive has less than 10% free, at most once a week.");
    }
}
