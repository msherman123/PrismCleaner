using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media;
using PrismCleaner.Core;
using PrismCleaner.Core.Cleanup;
using PrismCleaner.Core.Data;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.App;

public abstract class Notifies : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed record Section(string Key, string Name, string From, string To, string Intro, bool Ready, string[] Points)
{
    public ImageSource Icon => Art.Get(Key);
    public override string ToString() => Name;
}

public sealed class ItemRow(CleanupItem item, Action ticked) : Notifies
{
    bool _on = item.Ticked;
    public CleanupItem Item => item;
    public string Title => item.Title;
    public string Note => item.Note;
    public string Tag => item.Tag;
    public bool HasTag => item.Tag != "";
    public bool TagIsGood => item.TagIsGood;
    public string Warning => item.Warning;
    public bool HasWarning => _on && item.Warning != "";
    public string Size => Sizes.Format(item.Bytes);
    public string Count => (item.Id == "recycle-bin" ? $"{item.FileCount:N0} items" : $"{item.FileCount:N0} files") + (item.Held > 0 && item.Purpose == RemovalPurpose.TempOrCache ? $", {item.Held:N0} left alone" : "");
    public string ShowFilesName => "Show files in " + item.Title;
    public bool On { get => _on; set { _on = value; Changed(); Changed(nameof(HasWarning)); ticked(); } }
}

public sealed record GroupRow(string Title, string Note, IReadOnlyList<ItemRow> Items);
public sealed record FileRow(string Size, string Path);
public sealed record Line(string Left, string Right, string Detail = "");

public sealed class ViewModel : Notifies, IDisposable
{
    readonly KnownPaths _known = KnownPaths.FromSystem();
    readonly AppDatabase _db;
    CancellationTokenSource? _cancel;
    CleanupResult? _result;
    Section _section;
    bool _narrow;

    public ViewModel()
    {
        _db = new(Path.Combine(_known.OwnData, "prism.db"));
        _section = Sections[0];
        LoadHistory();
    }

    public Section[] Sections { get; } =
    [
        new("smart", "Smart Scan", "#3a1c78", "#96296f", "One scan finds what you may no longer need.", true, ["Junk|Temp files, caches and updater leftovers", "Changes|What grew, and which apps came or went, since your last scan"]),
        new("cleanup", "Cleanup", "#0a4238", "#1f6a38", "Temp files, caches and other junk.", true, ["Safe by default|Anything with a downside starts unticked", "Nothing hidden|See every file before it goes"]),
        new("apps", "Applications", "#112f78", "#1b62a2", "Apps you no longer need, and what they leave behind.", false, ["Not needed?|Not opened for months, or installed twice", "Leftovers|Files that stayed after an uninstall"]),
        new("files", "My Files", "#083f50", "#0e6a6c", "Large, duplicate and forgotten files.", false, ["Sorted for you|Probably not needed, or your call", "Recycle Bin first|So you can change your mind"]),
        new("map", "Storage Map", "#46145e", "#84359b", "See what fills your drive.", false, ["Bigger blocks use more space|Click to go inside"]),
        new("protect", "Protection", "#2b2a7c", "#6446b8", "Threats, unwanted extensions and privacy.", false, ["Works with Windows Security|It does not replace your antivirus"]),
        new("perf", "Performance", "#5e2405", "#9c4c0c", "Startup apps, memory and maintenance.", false, ["Faster sign-in|See what starts with Windows"]),
        new("history", "History", "#262b3d", "#4a546e", "", true, []),
        new("settings", "Settings", "#262b3d", "#4a546e", "", true, []),
    ];

    public Section Section
    {
        get => _section;
        set { if (value is null) return; _section = value; Changed(); Changed(nameof(Background)); Refresh(); }
    }
    public Brush Background => new LinearGradientBrush((Color)ColorConverter.ConvertFromString(_section.From), (Color)ColorConverter.ConvertFromString(_section.To), new(0, 0), new(1, 1));
    public IEnumerable<Line> Points => _section.Points.Select(p => p.Split('|')).Select(p => new Line(p[0], p[1]));
    public bool Narrow { get => _narrow; set { if (_narrow != value) { _narrow = value; Changed(); Changed(nameof(Wide)); } } }
    public bool Wide => !_narrow;

    bool Scans => _section.Key is "smart" or "cleanup";
    public bool IsScanning => _cancel is not null;
    public bool ShowScanning => Scans && IsScanning;
    public bool ShowLanding => !_section.Ready || (Scans && !IsScanning && _result is null);
    public bool ShowNotBuilt => !_section.Ready;
    public bool ShowScanButton => _section.Ready;
    public bool ShowSmart => _section.Key == "smart" && !IsScanning && _result is not null;
    public bool ShowCleanup => _section.Key == "cleanup" && !IsScanning && _result is not null;
    public bool ShowHistory => _section.Key == "history";
    public bool ShowSettings => _section.Key == "settings";
    void Refresh() { foreach (var n in new[] { nameof(IsScanning), nameof(ShowScanning), nameof(ShowLanding), nameof(ShowNotBuilt), nameof(ShowScanButton), nameof(ShowSmart), nameof(ShowCleanup), nameof(ShowHistory), nameof(ShowSettings), nameof(Points) }) Changed(n); }

    public string ScanPercent { get; private set; } = "";
    public string ScanDoing { get; private set; } = "";
    public string ScanFound { get; private set; } = "";
    public string Problem { get; private set; } = "";
    public bool HasProblem => Problem != "";

    public async Task ScanAsync()
    {
        if (IsScanning) return;
        using var cancel = _cancel = new CancellationTokenSource();
        Problem = ""; Changed(nameof(HasProblem));
        Report(new("Getting ready", 0, 0)); Refresh();
        try
        {
            var scanner = new CleanupScanner(_known, CleanupRules.BuiltIn());
            var result = await scanner.ScanAsync(new Progress<ScanProgress>(Report), cancel.Token);
            await Task.Run(() => { _db.SaveScan(result); _db.SaveApps(AppInventory.Read(), DateTime.UtcNow); });
            _result = result;
            Groups.Clear();
            foreach (var g in result.Groups) Groups.Add(new(g.Title, g.Note, g.Items.Select(i => new ItemRow(i, SelectionChanged)).ToList()));
            LoadHistory(); SelectionChanged();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            Problem = "The scan stopped: " + e.Message; Changed(nameof(Problem)); Changed(nameof(HasProblem));
        }
        finally { _cancel = null; Refresh(); Changed(nameof(SafeSize)); Changed(nameof(SafeTitle)); Changed(nameof(ReviewText)); Changed(nameof(UnreadableText)); Changed(nameof(BinText)); Changed(nameof(HasBin)); }
    }

    public void StopScan() => _cancel?.Cancel();

    void Report(ScanProgress p)
    {
        ScanPercent = $"{p.Fraction * 100:0}%"; ScanDoing = p.Fraction >= 1 ? "Finishing" : "Looking at: " + p.Doing; ScanFound = p.BytesFound > 0 ? Sizes.Format(p.BytesFound) + " found so far" : "";
        Changed(nameof(ScanPercent)); Changed(nameof(ScanDoing)); Changed(nameof(ScanFound));
    }

    public ObservableCollection<GroupRow> Groups { get; } = [];
    IEnumerable<ItemRow> Ticked => Groups.SelectMany(g => g.Items).Where(i => i.On);
    public string SafeSize => Sizes.Format(_result?.SafeBytes ?? 0);
    public string SafeTitle => $"{SafeSize} looks safe to clean";
    public string ReviewText => $"Another {Sizes.Format(_result?.ReviewBytes ?? 0)} is worth reviewing. Nothing of yours is ever ticked for you.";
    public string UnreadableText => _result is { UnreadableFolders: > 0 } r ? $"{r.UnreadableFolders:N0} folders need administrator access, so they were not checked. That includes the Windows temp folder and Windows Update downloads. A later version will ask for access." : "";
    CleanupItem? Bin => _result?.Items.FirstOrDefault(i => i.Id == "recycle-bin");
    public bool HasBin => Bin is { Bytes: > 30L << 30 };
    public string BinText => Bin is { } b ? $"Your Recycle Bin is holding {Sizes.Format(b.Bytes)}. Emptying it would free more than anything else here." : "";
    public string SelectionText => $"{Sizes.Format(Ticked.Sum(i => i.Item.Bytes))} selected";
    void SelectionChanged() => Changed(nameof(SelectionText));

    // Show files
    public ItemRow? Open { get; private set; }
    public bool IsOpen => Open is not null;
    public ICollectionView? Files { get; private set; }
    string _filter = "";
    public string Filter { get => _filter; set { _filter = value; Changed(); Files?.Refresh(); } }
    public void ShowFiles(ItemRow? row)
    {
        Open = row; _filter = "";
        Files = row is null ? null : new ListCollectionView(row.Item.Files.Select(f => new FileRow(Sizes.Format(f.Bytes), f.Path)).ToList()) { Filter = o => _filter == "" || ((FileRow)o).Path.Contains(_filter, StringComparison.OrdinalIgnoreCase) };
        foreach (var n in new[] { nameof(Open), nameof(IsOpen), nameof(Files), nameof(Filter) }) Changed(n);
    }

    // History and settings
    public List<Line> ScanLines { get; private set; } = [];
    public List<Line> ChangeLines { get; private set; } = [];
    public List<Line> AppLines { get; private set; } = [];
    public string ChangeTitle { get; private set; } = "";
    public string DataFolder => _known.OwnData;
    public string Version => "Prism Cleaner " + typeof(ViewModel).Assembly.GetName().Version!.ToString(3);

    void LoadHistory()
    {
        var scans = _db.Scans();
        ScanLines = scans.Select(s => new Line($"{s.StartedUtc.ToLocalTime():d MMMM yyyy, HH:mm}", $"{Sizes.Format(s.SafeBytes)} safe to clean", $"{Sizes.Format(s.ReviewBytes)} to review, took {s.Seconds:0} seconds")).ToList();
        AppLines = _db.AppChanges().Take(20).Select(a => new Line(a.Name, a.Removed ? "Uninstalled" : "Installed", $"Noticed {a.WhenUtc.ToLocalTime():d MMMM yyyy}")).ToList();
        if (scans.Count > 1)
        {
            ChangeTitle = $"Since your last scan, {scans[1].StartedUtc.ToLocalTime():d MMMM 'at' HH:mm}";
            ChangeLines = _db.Changes(scans[1].Id, scans[0].Id).Where(c => Math.Abs(c.Change) >= 1 << 20).Take(6).Select(c => new Line(c.Title, (c.Change > 0 ? "+" : "") + Sizes.Format(c.Change))).ToList();
            if (ChangeLines.Count == 0) ChangeLines = [new("Nothing changed by more than 1 MB", "")];
        }
        else { ChangeTitle = "Changes"; ChangeLines = [new("Your next scan will show what grew or shrank since this one", "")]; }
        foreach (var n in new[] { nameof(ScanLines), nameof(AppLines), nameof(ChangeLines), nameof(ChangeTitle), nameof(NoScans), nameof(NoApps), nameof(HasScans), nameof(HasApps) }) Changed(n);
    }
    public bool NoScans => ScanLines.Count == 0;
    public bool NoApps => AppLines.Count == 0;
    public bool HasScans => !NoScans;
    public bool HasApps => !NoApps;

    public void Dispose() { _cancel?.Cancel(); _db.Dispose(); }
}
