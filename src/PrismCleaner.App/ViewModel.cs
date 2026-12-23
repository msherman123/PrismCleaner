using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using PrismCleaner.Core;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Files;

namespace PrismCleaner.App;

public sealed record FileRow(string Size, string Path);

/// <summary>The window's state: sections, scanning, dialogs. What each section does is in the ViewModel.*.cs files.</summary>
public sealed partial class ViewModel : Notifies, IDisposable
{
    readonly Machine _pc; readonly Background _back;
    readonly AppDatabase _db;
    CancellationTokenSource? _cancel;
    bool _scanned, _narrow;
    Section _section;

    public ViewModel(Machine pc, Background back)
    {
        _pc = pc; _back = back;
        _db = new(Path.Combine(_pc.Known.OwnData, "prism.db"));
        BuildPages(); BuildMorePages();
        Settings = new("settings", "Settings", "#262b3d", "#4a546e", "", [], _settings);
        Bottom = [Settings];
        Sections =
        [
            new("smart", "Smart Scan", "#3a1c78", "#96296f", "One scan finds what you may no longer need.", ["Junk|Temp files, caches and updater leftovers", "Unused apps|Not opened for months, installed twice, or left behind", "Large files|With a reason for each suggestion", "Changes|What grew since your last scan"]) { NeedsScan = true },
            new("cleanup", "Cleanup", "#0a4238", "#1f6a38", "Temp files, caches and other junk.", ["Safe by default|Anything with a downside starts unticked", "Nothing hidden|See every file before it goes"], _clean, _system) { NeedsScan = true },
            new("apps", "Applications", "#112f78", "#1b62a2", "Apps you no longer need, and what they leave behind.", ["Not needed?|Not opened for months, or installed twice", "Leftovers|Folders that stayed after an uninstall"], _unused, _allApps, _leftovers, _broken, _updates, _drivers) { NeedsScan = true },
            new("files", "My Files", "#083f50", "#0e6a6c", "Large, duplicate and forgotten files.", ["Sorted for you|Probably not needed, or your call", "Recycle Bin first|So you can change your mind"], _large, _duplicates, _photos, _screenshots, _downloads, _models, _cloud) { NeedsScan = true },
            new("map", "Storage Map", "#46145e", "#84359b", "See what fills your drives.", ["Bigger blocks use more space|Click one to go inside"], _map) { NeedsScan = true },
            new("protect", "Protection", "#2b2a7c", "#6446b8", "", [], _security, _checks, _extensions, _permissions),
            new("perf", "Performance", "#5e2405", "#9c4c0c", "", [], _startup, _services, _memory, _maintenance),
            new("history", "History", "#262b3d", "#4a546e", "", [], _removed, _tracked, _appChanges, _scans),
        ];
        _section = Sections[0];
        LoadHistory(); LoadSettings();
        if (_back.Last is { } last && (DateTime.UtcNow - last.WhenUtc).TotalHours < 24) Show(last);
    }

    public Section[] Sections { get; }
    /// <summary>Kept apart from the tools, at the bottom of the menu.</summary>
    public Section Settings { get; }
    public Section[] Bottom { get; }
    // Each half of the menu knows only its own entries, so the other half never keeps an old highlight that ignores clicks
    public Section? TopChoice { get => _section == Settings ? null : _section; set { if (value is not null) Section = value; } }
    public Section? BottomChoice { get => _section == Settings ? _section : null; set { if (value is not null) Section = value; } }
    Section Find(string key) => key == "settings" ? Settings : Sections.First(s => s.Key == key);
    public Section Section { get => _section; set { if (value is null || value == _section) return; _section = value; ChangedAll(); _ = OpenedAsync(value); } }
    public void Go(string section, Page? page = null) { var s = Find(section); if (page is not null) s.Page = page; Section = s; }

    public Brush Background => new LinearGradientBrush((Color)ColorConverter.ConvertFromString(_section.From), (Color)ColorConverter.ConvertFromString(_section.To), new(0, 0), new(1, 1));
    public bool Narrow { get => _narrow; set { if (_narrow == value) return; _narrow = value; Changed(); Changed(nameof(Wide)); } }
    public bool Wide => !_narrow;
    public bool Idle => !IsBusy;
    public bool ShowLanding => Idle && _section.NeedsScan && !_scanned;
    public bool ShowSmart => Idle && _section.Key == "smart" && _scanned;
    public bool ShowPages => Idle && _section.Key != "smart" && (_scanned || !_section.NeedsScan);
    public bool ShowMap => _section.Key == "map";
    public bool ShowRescan => _section.NeedsScan;

    // ---- One piece of work at a time, with progress and Stop ----
    public bool IsBusy => _cancel is not null;
    public bool CanStop { get; private set; }
    public string BusyPercent { get; private set; } = "";
    public string BusyDoing { get; private set; } = "";
    public string BusyFound { get; private set; } = "";

    void Report(ScanProgress p)
    {
        if (!IsBusy) return;
        BusyPercent = p.Fraction > 0 ? $"{Math.Min(1, p.Fraction) * 100:0}%" : ""; if (p.Doing != "") BusyDoing = p.Doing; BusyFound = p.BytesFound > 0 ? Sizes.Format(p.BytesFound) : "";
        Changed(nameof(BusyPercent)); Changed(nameof(BusyDoing)); Changed(nameof(BusyFound));
    }

    async Task<bool> BusyAsync(string doing, Func<IProgress<ScanProgress>, CancellationToken, Task> work, bool canStop = true)
    {
        if (IsBusy) return false;
        using var cancel = _cancel = new(); CanStop = canStop; var ok = false; string? problem = null;
        BusyPercent = ""; BusyDoing = doing; BusyFound = ""; ChangedAll();
        try { await work(new Progress<ScanProgress>(Report), cancel.Token); ok = true; }
        catch (OperationCanceledException) { }
        catch (AggregateException e) when (e.InnerExceptions.All(i => i is OperationCanceledException)) { }
        // Whatever goes wrong in one job is shown, and the app carries on
        catch (Exception e) when (e is not OutOfMemoryException) { problem = e.GetBaseException().Message; }
        finally { _cancel = null; ChangedAll(); }
        if (problem is not null) await TellAsync("That did not work", problem);
        return ok;
    }

    public void Stop() { if (_cancel is null) return; _cancel.Cancel(); BusyDoing = "Stopping"; Changed(nameof(BusyDoing)); }

    // ---- Dialogs ----
    public Dialog? Dialog { get; private set; }
    public bool HasDialog => Dialog is not null;
    async Task<bool> AskAsync(string title, IReadOnlyList<DialogPart> parts, string yes, string no = "Cancel")
    {
        Dialog = new(title, parts, yes, no); Changed(nameof(Dialog)); Changed(nameof(HasDialog));
        var answer = await Dialog.Answer.Task;
        Dialog = null; Changed(nameof(Dialog)); Changed(nameof(HasDialog)); return answer;
    }
    Task TellAsync(string title, params string[] lines) => AskAsync(title, [new("", lines.Where(l => l != "").Select(l => new Line(l)).ToList())], "Done", "");

    // ---- Show files ----
    public string FilesTitle { get; private set; } = "";
    public string FilesNote { get; private set; } = "";
    public ICollectionView? Files { get; private set; }
    public bool HasFiles => Files is not null;
    string _filter = "";
    public string Filter { get => _filter; set { _filter = value; Changed(); Files?.Refresh(); } }
    void ShowFiles(string title, IEnumerable<(string Path, long Bytes)> files)
    {
        var rows = files.OrderByDescending(f => f.Bytes).ToList(); _filter = ""; FilesTitle = title; FilesNote = $"{N(rows.Count, "file")}, {Sizes.Format(rows.Sum(r => r.Bytes))}, largest first. Double-click one to see it in its folder.";
        Files = new ListCollectionView(rows.Select(f => new FileRow(Sizes.Format(f.Bytes), f.Path)).ToList()) { Filter = o => _filter == "" || ((FileRow)o).Path.Contains(_filter, StringComparison.OrdinalIgnoreCase) };
        foreach (var n in new[] { nameof(FilesTitle), nameof(FilesNote), nameof(Files), nameof(HasFiles), nameof(Filter) }) Changed(n);
    }
    public void CloseFiles() { Files = null; Changed(nameof(Files)); Changed(nameof(HasFiles)); }

    public static void OpenFolder(string path) { if (Path.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")); }
    static void OpenLink(string uri) => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    static string N(long n, string one) => $"{n:N0} {one}{(n == 1 ? "" : "s")}";
    static string When(DateTime utc) => utc.ToLocalTime().ToString("d MMMM yyyy, HH:mm");

    public void Dispose() { _cancel?.Cancel(); _db.Dispose(); }
}
