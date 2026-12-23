using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismCleaner.Core.Safety;
using PrismCleaner.Core.Scanning;

namespace PrismCleaner.Core.Cleanup;

/// <summary>Gone: not needed again. Rebuild: comes back when needed. Warn: something is lost, so it is never ticked.</summary>
public enum CleanupKind { Gone, Rebuild, Warn }

public sealed record LocationRule
{
    public required string Path { get; init; }
    public string[] Match { get; init; } = [];
    public int MinAgeHours { get; init; }
    public bool WholeEntries { get; init; }
    public bool TopOnly { get; init; }
    public bool SharesFiles { get; init; }
    public string[] NeedsBeside { get; init; } = [];
    public string[] SkipFolders { get; init; } = [];
}

public sealed record ItemRule
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Note { get; init; } = "";
    public bool Ticked { get; init; }
    public CleanupKind Kind { get; init; }
    /// <summary>Only administrators can read or clear it, so the helper does.</summary>
    public bool Admin { get; init; }
    public RemovalPurpose Purpose { get; init; } = RemovalPurpose.TempOrCache;
    public string Warning { get; init; } = "";
    public LocationRule[] Locations { get; init; } = [];
}

public sealed record GroupRule
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Note { get; init; } = "";
    public string Finder { get; init; } = "";
    public ItemRule[] Items { get; init; } = [];
}

public sealed record CleanupRules
{
    public GroupRule[] Groups { get; init; } = [];

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static CleanupRules Parse(string json)
    {
        var rules = JsonSerializer.Deserialize<CleanupRules>(json, Json) ?? throw new InvalidDataException("The cleanup locations file is empty.");
        foreach (var i in rules.Groups.SelectMany(g => g.Items))
            if (i.Ticked && i.Kind == CleanupKind.Warn) throw new InvalidDataException($"'{i.Id}' loses something, so it must not be ticked.");
        return rules;
    }

    public static CleanupRules BuiltIn()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("cleanup-locations.json")!;
        using var r = new StreamReader(s);
        return Parse(r.ReadToEnd());
    }
}

/// <param name="Root">The approved folder this file was found in. Removal is refused outside it.</param>
public readonly record struct CleanupFile(string Path, long Bytes, string Root);

public sealed record CleanupItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Note { get; init; } = "";
    public string Tag { get; init; } = "";
    public bool TagIsGood { get; init; }
    public bool Ticked { get; init; }
    public CleanupKind Kind { get; init; }
    public RemovalPurpose Purpose { get; init; }
    public string Warning { get; init; } = "";
    public long Bytes { get; init; }
    public int FileCount { get; init; }
    public IReadOnlyList<CleanupFile> Files { get; init; } = [];
    /// <summary>Folders judged as one thing: if any file inside is in use, the whole folder stays.</summary>
    public bool WholeEntries { get; init; }
    public bool Admin { get; init; }
    public DateTime FoundUtc { get; init; }
    /// <summary>Files left out by the safety rules or because they are recent or running.</summary>
    public int Held { get; init; }
}

public sealed record CleanupGroup(string Id, string Title, string Note, IReadOnlyList<CleanupItem> Items);

public sealed record CleanupResult(IReadOnlyList<CleanupGroup> Groups, DateTime StartedUtc, TimeSpan Took, int UnreadableFolders)
{
    public IEnumerable<CleanupItem> Items => Groups.SelectMany(g => g.Items);
    public long SafeBytes => Items.Where(i => i.Ticked).Sum(i => i.Bytes);
    public long ReviewBytes => Items.Where(i => !i.Ticked).Sum(i => i.Bytes);
}

public readonly record struct ScanProgress(string Doing, long BytesFound, double Fraction);
