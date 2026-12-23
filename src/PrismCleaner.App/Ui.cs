using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using PrismCleaner.Core;

namespace PrismCleaner.App;

public abstract class Notifies : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected void ChangedAll() => PropertyChanged?.Invoke(this, new(null));
}

public sealed record Act(string Label, Func<Task> Run)
{
    public Act(string label, Action run) : this(label, () => { run(); return Task.CompletedTask; }) { }
}
public sealed record Line(string Left, string Right = "", string Detail = "");

/// <summary>One line in any list: something that can be ticked, looked at or acted on.</summary>
public sealed class Row : Notifies
{
    bool _on;
    public Page? Page { get; set; }
    public required string Title { get; init; }
    public string Note { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Tag { get; init; } = "";
    public bool TagIsGood { get; init; }
    public string Warning { get; init; } = "";
    public long Bytes { get; init; }
    public string SizeText { get; init; } = "";
    public bool CanTick { get; init; }
    public Act? Main { get; init; }
    public IReadOnlyList<Act> More { get; init; } = [];
    public string Path { get; init; } = "";
    public object? Data { get; init; }
    public bool Start { init => _on = value; }

    public bool On { get => _on && CanTick; set { _on = value; Changed(); Changed(nameof(HasWarning)); Page?.SelectionChanged(); } }
    public string Size => SizeText != "" ? SizeText : Bytes > 0 ? Sizes.Format(Bytes) : "";
    public bool HasNote => Note != "";
    public bool HasDetail => Detail != "";
    public bool HasTag => Tag != "";
    public bool HasWarning => On && Warning != "";
    /// <summary>Set for settings that are simply on or off.</summary>
    public Action<bool>? Switch { get; init; }
    bool _switched;
    public bool SwitchStart { init => _switched = value; }
    public bool Switched { get => _switched; set { if (_switched == value) return; _switched = value; Changed(); Switch?.Invoke(value); } }
    public bool HasSwitch => Switch is not null;
    public bool HasMain => Main is not null;
    public bool HasMore => More.Count > 0;
    public string MainName => $"{Main?.Label}: {Title}";
    public string MoreName => "More for " + Title;
}

public sealed record Group(string Title, string Note, ObservableCollection<Row> Rows)
{
    public bool HasTitle => Title != "";
    public bool HasNote => Note != "";
}

/// <summary>One tab. Every section is made of these, so they all look and behave the same.</summary>
public sealed class Page(string name, string intro) : Notifies
{
    public string Name => name;
    public string Intro => intro;
    public override string ToString() => name;
    public ObservableCollection<Group> Groups { get; } = [];
    /// <summary>Headings and rows in one list, so only what is on screen has to be drawn.</summary>
    public IReadOnlyList<object> Items => Groups.SelectMany(g => g.HasTitle ? g.Rows.Prepend<object>(g) : g.Rows).ToList();
    public string EmptyText { get; init; } = "Nothing to show.";
    public string PrimaryLabel { get; init; } = "";
    public Func<IReadOnlyList<Row>, Task>? Primary { get; init; }
    public string FooterNote { get; init; } = "";
    /// <summary>Set for slower searches that only run when asked.</summary>
    public Act? Find { get; init; }
    public Func<string>? NoticeText { get; init; }
    public IReadOnlyList<Act> Buttons { get; init; } = [];

    bool _ready;
    public bool Ready { get => _ready; set { _ready = value; ChangedAll(); } }
    public bool ShowFind => !_ready && Find is not null;
    public bool ShowEmpty => _ready && Groups.Count == 0;
    public bool ShowFooter => Primary is not null && Groups.Any(g => g.Rows.Any(r => r.CanTick));
    public string Notice => _ready ? NoticeText?.Invoke() ?? "" : "";
    public bool NoticeWarns { get; init; } = true;
    public bool HasNotice => Notice != "";
    public IReadOnlyList<Row> Ticked => Groups.SelectMany(g => g.Rows).Where(r => r.On).ToList();
    public bool AnyTicked => Ticked.Count > 0;
    public string SelectionText => Ticked is { Count: > 0 } t ? $"{t.Count:N0} selected, {Sizes.Format(t.Sum(r => r.Bytes))}" : "Nothing selected";
    public void SelectionChanged() { Changed(nameof(SelectionText)); Changed(nameof(AnyTicked)); }

    public void Fill(params (string Title, string Note, IEnumerable<Row> Rows)[] groups)
    {
        Groups.Clear();
        foreach (var (t, n, rows) in groups) { var list = rows.ToList(); if (list.Count == 0) continue; foreach (var r in list) r.Page = this; Groups.Add(new(t, n, new(list))); }
        Ready = true;
    }

    public void Remove(IEnumerable<Row> rows)
    {
        var gone = rows.ToHashSet();
        foreach (var g in Groups.ToList()) { foreach (var r in g.Rows.Where(gone.Contains).ToList()) g.Rows.Remove(r); if (g.Rows.Count == 0) Groups.Remove(g); }
        ChangedAll();
    }
}

public sealed class Section(string key, string name, string from, string to, string intro, string[] points, params Page[] pages) : Notifies
{
    public string Key => key; public string Name => name; public string From => from; public string To => to; public string Intro => intro;
    public ImageSource Icon => Art.Get(key);
    public IReadOnlyList<Line> Points { get; } = points.Select(p => p.Split('|')).Select(p => new Line(p[0], p[1])).ToList();
    public Page[] Pages => pages;
    public bool HasTabs => pages.Length > 1;
    /// <summary>Shows a start page until the first scan.</summary>
    public bool NeedsScan { get; init; }
    Page? _page = pages.FirstOrDefault();
    public Page? Page { get => _page; set { if (value is null) return; _page = value; Changed(); } }
    public override string ToString() => name;
}

public sealed record DialogPart(string Heading, IReadOnlyList<Line> Lines, string Note = "", bool Warn = false)
{
    public bool HasNote => Note != "";
    public bool Plain => !Warn;
}

public sealed class Dialog(string title, IReadOnlyList<DialogPart> parts, string yes, string no)
{
    public TaskCompletionSource<bool> Answer { get; } = new();
    public string Title => title; public IReadOnlyList<DialogPart> Parts => parts; public string Yes => yes; public string No => no; public bool HasNo => no != "";
}
