using System.IO;
using PrismCleaner.Core;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Removal;
using PrismCleaner.Core.Tools;

namespace PrismCleaner.App;

public sealed partial class ViewModel
{
    void BuildToolPages()
    {
        _security = new("Security", "Microsoft Defender does the protecting. This shows how it is doing.");
        _extensions = new("Browser extensions", "Add-ons in Chrome, Edge, Firefox, Brave and Vivaldi. Remove any you do not recognize, from the browser's own Extensions page.") { EmptyText = "No extensions found." };
        _startup = new("Startup apps", "These start when you sign in. Turning one off does not uninstall it.") { EmptyText = "No startup apps." };
        _memory = new("Memory", "Apps using the most memory now.") { NoticeWarns = false, NoticeText = () => { var (t, f) = SystemTools.Memory(); return $"{Sizes.Format(t - f)} of {Sizes.Format(t)} in use."; }, Buttons = [new("Refresh", LoadMemory), new("Free up memory", FreeMemoryAsync)] };
        _maintenance = new("Maintenance", "Run these when something is not working, not as a routine.");
        _removed = new("Removed", "Everything this app removed or moved.") { EmptyText = "Nothing removed yet." };
        _tracked = new("Tracked", "Things you chose to keep an eye on. Each scan updates their size.") { EmptyText = "Nothing tracked. Use the More button beside a file to track it." };
        _appChanges = new("Apps", "Apps that came or went, as noticed by your scans.") { EmptyText = "No changes yet. The first scan makes a list of your apps, and later scans compare against it." };
        _scans = new("Scans", "") { EmptyText = "No scans yet." };
        _settings = new("Settings", "");
    }

    async Task OpenedAsync(Section s)
    {
        if (s.Key == "perf" && !_startup.Ready) { LoadStartup(); LoadServices(); LoadMemory(); LoadMaintenance(); }
        if (s.Key == "protect" && !_security.Ready) await BusyAsync("Asking Microsoft Defender", async (_, cancel) =>
        {
            var d = await _pc.Defender(cancel); var ext = await Task.Run(() => SystemTools.Extensions(_pc.Known), cancel); var unsigned = await Task.Run(() => _pc.Startup.Read().Where(e => e.Signed == false).ToList(), cancel); LoadChecks();
            Row R(string t, string n, string tag, bool good, Act? a = null) => new() { Title = t, Note = n, Tag = tag, TagIsGood = good, Main = a };
            var windows = new Act("Open Windows Security", () => OpenLink("windowsdefender:"));
            _security.Fill(("Microsoft Defender", "", d is null ? [R("Status not available", "Another antivirus may be in charge.", "", false, windows)] :
                [
                    R("Real-time protection", d.RealTime ? "Checks files as you open them." : "Turn this on in Windows Security, unless another antivirus is in charge.", d.RealTime ? "On" : "Off", d.RealTime, windows),
                    R("Virus definitions", d.Definitions is { } u ? $"Updated {u:d MMMM yyyy}" : "No date available", d.Definitions > DateTime.Now.AddDays(-7) ? "Up to date" : "Old", d.Definitions > DateTime.Now.AddDays(-7)),
                    R("Quick scan", d.LastQuickScan is { } q ? $"Last finished {q:d MMMM yyyy}" : "No scan on record", "", false, new("Scan now", () => AdminAsync("Scanning with Microsoft Defender", AdminJobs.DefenderQuick))),
                ]), ("Startup apps without a signature", "The maker cannot be checked. That is common for small apps, but look twice at any you do not know.", unsigned.Select(e => R(e.Name, e.Command, "Not signed", false))));
            _extensions.Fill(ext.GroupBy(e => e.Browser).Select(g => (g.Key, "", g.Select(e => new Row { Title = e.Name, Note = "Version " + e.Version, Tag = e.ReadsAllSites ? "Can read every site" : "", Main = new("Show in folder", () => OpenFolder(e.Folder)) }))).ToArray());
        });
    }

    void LoadStartup()
    {
        Row R(StartupEntry e) => new() { Title = Path.GetFileNameWithoutExtension(e.Name) is { Length: > 0 } n && e.Name.EndsWith(".lnk") ? n : e.Name, Note = e.Command, Tag = e.Signed == false ? "Not signed" : "", Main = new(e.Enabled ? "Turn off" : "Turn on", () => SwitchAsync(e)) };
        var all = _pc.Startup.Read(); _startup.Fill(("On", "", all.Where(e => e.Enabled).Select(R)), ("Off", "", all.Where(e => !e.Enabled).Select(R)));
    }
    async Task SwitchAsync(StartupEntry e)
    {
        var refused = false;
        if (!await BusyAsync(e.NeedsAdmin ? "Waiting for permission" : "Changing", async (p, _) => { if (!e.NeedsAdmin) _pc.Startup.Set(e.Place, e.Name, !e.Enabled); else refused = await _pc.Admin(e.Enabled ? AdminJobs.StartupOff : AdminJobs.StartupOn, $"{e.Place}|{e.Name}", p) is null; }, false)) return;
        if (refused) return;
        _db.AddRemoval(DateTime.UtcNow, $"Turned {(e.Enabled ? "off" : "on")} {e.Name} at startup", [], 0, RemovalKind.Setting); LoadStartup(); LoadHistory(); ChangedAll();
    }

    void LoadMemory() => _memory.Fill(("", "", _pc.RunningApps().Take(25).Select(a => new Row { Title = a.Name, Note = a.Count > 1 ? $"{a.Count} parts" : "", Bytes = a.Bytes, Main = new("Close", () => CloseAsync(a)) })));
    async Task CloseAsync(RunningApp a) { if (!SystemTools.AskToClose(a)) { await TellAsync("Nothing to close", $"{a.Name} has no window of its own. Use Task Manager if you need to stop it."); return; } await Task.Delay(1200); LoadMemory(); }
    async Task FreeMemoryAsync() { long got = 0; await BusyAsync("Freeing memory", (_, _) => Task.Run(() => got = SystemTools.FreeMemory()), false); LoadMemory(); await TellAsync(got > 0 ? $"{Sizes.Format(got)} freed for now" : "Nothing to free", "Apps take back the memory they need, so this mostly helps right before you open something big."); }

    void LoadMaintenance()
    {
        Row R(string t, string n, Func<Task> run, string tag = "Administrator") => new() { Title = t, Note = n, Tag = tag, Main = new("Run", run) };
        _maintenance.Fill(("", "", [
            R("Flush DNS cache", "Helps when websites do not open although the internet works.", async () => { var ok = false; await BusyAsync("Flushing", async (_, _) => ok = await SystemTools.FlushDnsAsync(), false); await TellAsync(ok ? "DNS cache flushed" : "Windows could not flush the DNS cache"); }, ""),
            R("Make a restore point", "A way back for Windows settings before a big change. Windows makes at most one a day.", () => AdminAsync("Making a restore point", AdminJobs.RestorePoint)),
            R("Check and repair Windows files", "For crashes and features that stopped working. Can take 30 minutes or more.", () => AdminAsync("Checking Windows files", AdminJobs.RepairWindows)),
            R("Clear old Windows update files", "Frees space held by replaced updates. Can take several minutes.", () => AdminAsync("Clearing old update files", AdminJobs.TidyComponents)),
            new Row { Title = "Old driver versions and previous Windows installations", Note = "These are under Cleanup.", Main = new("Open", () => Go("cleanup", _system)) },
        ]));
    }
    async Task AdminAsync(string doing, string job) { string? a = null; if (await BusyAsync(doing, async (p, _) => a = await _pc.Admin(job, "", p), false)) await TellAsync(a is null ? "Not started" : "Finished", a ?? "Permission was not given."); }

    // ---- History ----
    void LoadHistory()
    {
        _removed.Fill(("", "", _db.Removals().Select(r => new Row
        {
            Title = r.What, Note = When(r.WhenUtc), Detail = (r.Kind is RemovalKind.Gone or RemovalKind.Bin ? N(r.Files, "item") : "") + (r.Skipped > 0 ? $", {r.Skipped:N0} left alone" : ""), Bytes = r.Bytes, Tag = r.Kind == RemovalKind.Bin ? "In Recycle Bin" : r.Kind == RemovalKind.Moved ? "Moved" : "", TagIsGood = true,
            Main = r.Kind == RemovalKind.Bin ? new("Restore", () => RestoreAsync(r)) : r.Kind == RemovalKind.Moved ? new("Move back", () => MoveBackAsync(r)) : r.Kind == RemovalKind.Entry ? new("Put back", () => RestoreEntryAsync(r)) : r.Kind == RemovalKind.Backup ? new("Put settings back", () => RestoreBackupAsync(r)) : r.Files > 0 && r.Kind == RemovalKind.Gone ? new("Show files", () => ShowFiles(r.What, _db.RemovedFiles(r.Id).Select(f => (f.Path, f.Bytes)))) : null,
            More = r.Kind == RemovalKind.Bin ? [new("Show files", () => ShowFiles(r.What, _db.RemovedFiles(r.Id).Select(f => (f.Path, f.Bytes))))] : [],
        })));
        _tracked.Fill(("", "", _db.Tracked().Where(t => t.Mode == TrackMode.Track).Select(t => new Row
        { Title = t.Label, Note = t.Path, Detail = $"Tracked since {t.AddedUtc.ToLocalTime():d MMMM yyyy}. " + (t.LastBytes == 0 ? "Not found at the last scan" : t.LastBytes == t.FirstBytes ? "Same size since then" : $"{(t.LastBytes > t.FirstBytes ? "Grew" : "Shrank")} by {Sizes.Format(Math.Abs(t.LastBytes - t.FirstBytes))}"), Bytes = t.LastBytes, Main = new("Stop tracking", () => { _db.Untrack(t.Path); LoadHistory(); }) })));
        var changes = _db.AppChanges(); var traces = _db.Traces();
        string Came(AppChange a)
        {
            var with = changes.Where(b => !b.Removed && b.WhenUtc == a.WhenUtc && b.Id != a.Id).Select(b => b.Name).ToList();
            return a.Removed ? "" : (traces.GetValueOrDefault(a.Id) is { Count: > 0 } t ? ". Added " + AppTraces.Describe(t) : "") + (with.Count is > 0 and < 6 ? ". Arrived together with " + string.Join(", ", with) : "");
        }
        _appChanges.Fill(("", "", changes.Take(100).Select(a => new Row { Title = a.Name, Note = a.Publisher, Detail = "Noticed " + When(a.WhenUtc) + Came(a),
            Main = !a.Removed && traces.GetValueOrDefault(a.Id) is { Count: > 0 } all ? new("Show what it added", () => TellAsync("Added with " + a.Name, all.Select(x => $"{x.Kind}: {x.Name.Split('|')[^1]}").Take(40).ToArray())) : null, Tag = a.Removed ? "Uninstalled" : "New", TagIsGood = !a.Removed })));
        var scans = _db.Scans(); _scans.Fill(("", "", scans.Select(s => new Row { Title = When(s.StartedUtc), Note = $"{Sizes.Format(s.SafeBytes)} looked safe to clean", Detail = $"{Sizes.Format(s.ReviewBytes)} to review" })));
        ChangeTitle = scans.Count > 1 ? "Since your last scan, " + When(scans[1].StartedUtc) : "Changes";
        if (scans.Count < 2) ChangeLines = [new("Your next scan will show what grew since this one.")];
        else
        {
            var apps = _db.AppChanges().Where(a => a.WhenUtc >= scans[1].StartedUtc).Take(5).Select(a => new Line(a.Name, a.Removed ? "Uninstalled" : "New app"));
            ChangeLines = [.. _db.Growth(scans[1].Id, scans[0].Id).Select(g => new Line(g.Path, "+" + Sizes.Format(g.Change))), .. apps];
            if (ChangeLines.Count == 0) ChangeLines = [new("No folder grew by more than 200 MB, and no apps came or went.")];
        }
    }

    async Task RestoreAsync(Removal r)
    {
        var problems = new List<string>(); var back = 0; var files = _db.RemovedFiles(r.Id);
        if (!await BusyAsync("Restoring", (_, _) => Task.Run(() =>
        {
            var bin = _pc.Bin.Entries();
            foreach (var f in files)
            {
                var e = bin.Where(b => b.OriginalPath.Equals(f.Path, StringComparison.OrdinalIgnoreCase) && b.DeletedUtc >= r.WhenUtc.AddMinutes(-10)).MinBy(b => b.DeletedUtc);
                if (e is null) { problems.Add($"{Path.GetFileName(f.Path)}: no longer in the Recycle Bin."); continue; }
                if (BinRestore.Restore(e) is { } why) problems.Add($"{Path.GetFileName(f.Path)}: {why}"); else back++;
            }
        }), false)) return;
        if (problems.Count == 0) { _db.SetRemovalKind(r.Id, RemovalKind.Setting); _db.AddRemoval(DateTime.UtcNow, "Restored " + r.What, [], 0, RemovalKind.Setting); }
        LoadHistory(); ChangedAll(); await TellAsync($"{back:N0} of {files.Count:N0} restored", [.. problems.Take(8), "Scan again to see them in the lists."]);
    }

    async Task MoveBackAsync(Removal r)
    {
        var f = _db.RemovedFiles(r.Id).Single();
        if (!await BusyAsync("Moving back", async (p, cancel) => await Task.Run(() => new OwnFiles(_pc.Known, _pc.Bin).MoveAsync(f.MovedTo, Path.GetDirectoryName(f.Path)!, new Relay(p, f.Bytes), cancel)))) return;
        _db.SetRemovalKind(r.Id, RemovalKind.Setting); LoadHistory(); ChangedAll(); await TellAsync("Moved back", f.Path);
    }

    // ---- Settings ----
    void LoadSettings()
    {
        Act Next(string name, string now, string[] choices) => new("Change", () => { _db.SetSetting(name, choices[(Array.IndexOf(choices, now) + 1) % choices.Length]); LoadSettings(); });
        string mb = _db.Setting("large-mb", "500"), months = _db.Setting("unused-months", "6");
        _settings.Fill(("Automatic", "While either of these is on, Prism Cleaner starts with Windows and stays as an icon by the clock.", AutoRows()), ("Scanning", "Used from the next scan on.", [
                new Row { Title = "A file counts as large from", SizeText = Sizes.Format(long.Parse(mb) << 20), Main = Next("large-mb", mb, ["100", "250", "500", "1024"]) },
                new Row { Title = "An app counts as unused after", SizeText = months + " months", Main = Next("unused-months", months, ["3", "6", "12", "24"]) }]),
            ("Always keep", "These are never suggested.", _db.Tracked().Where(t => t.Mode == TrackMode.AlwaysKeep).Select(t => new Row { Title = t.Label, Note = t.Path, Main = new("Remove from list", () => { _db.Untrack(t.Path); LoadKeep(); LoadSettings(); }) })),
            ("Your data", "Scan history stays on this PC and is never sent anywhere.", [
                new Row { Title = "Where it is kept", Note = _pc.Known.OwnData, Main = new("Show in folder", () => OpenFolder(Path.Combine(_pc.Known.OwnData, "prism.db"))) },
                new Row { Title = "Clear history", Note = "Forgets past scans and removals. Restore from here stops working, but the Recycle Bin is not touched.", Main = new("Clear", async () => { if (await AskAsync("Clear history?", [new("", [new("This cannot be undone.")])], "Clear")) { _db.ClearHistory(); LoadHistory(); ChangedAll(); } }) }]),
            ("About", "", [new Row { Title = "Prism Cleaner", SizeText = typeof(ViewModel).Assembly.GetName().Version!.ToString(3) }]));
    }
}
