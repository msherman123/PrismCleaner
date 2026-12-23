using Microsoft.Data.Sqlite;
using PrismCleaner.Core.Apps;
using PrismCleaner.Core.Cleanup;

namespace PrismCleaner.Core.Data;

public sealed record ScanRecord(long Id, DateTime StartedUtc, double Seconds, long SafeBytes, long ReviewBytes, int UnreadableFolders);
public sealed record AppChange(string Name, string Publisher, DateTime WhenUtc, bool Removed, string Id = "");
public enum TrackMode { Track, AlwaysKeep }
public sealed record TrackedItem(string Path, string Label, TrackMode Mode, DateTime AddedUtc, long FirstBytes, long LastBytes);
public sealed record Removal(long Id, DateTime WhenUtc, string What, long Bytes, int Files, int Skipped, RemovalKind Kind);
public enum RemovalKind { Gone, Bin, Moved, Uninstalled, Setting, Entry, Backup }
public sealed record RemovedFile(string Path, long Bytes, string MovedTo);

/// <summary>History and tracking, kept in one file on this PC and never sent anywhere.</summary>
public sealed class AppDatabase : IDisposable
{
    readonly SqliteConnection _db;
    readonly Lock _lock = new();

    static readonly string[] Upgrades =
    [
        """
        CREATE TABLE scans(id INTEGER PRIMARY KEY, started INTEGER NOT NULL, seconds REAL NOT NULL, safe INTEGER NOT NULL, review INTEGER NOT NULL, unreadable INTEGER NOT NULL);
        CREATE TABLE scan_items(scan INTEGER NOT NULL REFERENCES scans(id) ON DELETE CASCADE, item TEXT NOT NULL, title TEXT NOT NULL, bytes INTEGER NOT NULL, files INTEGER NOT NULL, PRIMARY KEY(scan, item)) WITHOUT ROWID;
        CREATE TABLE apps(id TEXT PRIMARY KEY, name TEXT NOT NULL, publisher TEXT NOT NULL, version TEXT NOT NULL, location TEXT NOT NULL, first_seen INTEGER NOT NULL, last_seen INTEGER NOT NULL, removed INTEGER, baseline INTEGER NOT NULL);
        CREATE TABLE tracked(path TEXT PRIMARY KEY COLLATE NOCASE, label TEXT NOT NULL, mode INTEGER NOT NULL, added INTEGER NOT NULL, first_bytes INTEGER NOT NULL, last_bytes INTEGER NOT NULL);
        CREATE TABLE removals(id INTEGER PRIMARY KEY, at INTEGER NOT NULL, what TEXT NOT NULL, bytes INTEGER NOT NULL, files INTEGER NOT NULL, skipped INTEGER NOT NULL, restorable INTEGER NOT NULL);
        CREATE TABLE removal_files(removal INTEGER NOT NULL REFERENCES removals(id) ON DELETE CASCADE, path TEXT NOT NULL, bytes INTEGER NOT NULL);
        CREATE INDEX removal_files_by_removal ON removal_files(removal);
        """,
        """
        ALTER TABLE removals RENAME COLUMN restorable TO kind;
        ALTER TABLE removal_files ADD COLUMN moved_to TEXT NOT NULL DEFAULT '';
        CREATE TABLE scan_folders(scan INTEGER NOT NULL REFERENCES scans(id) ON DELETE CASCADE, path TEXT NOT NULL COLLATE NOCASE, bytes INTEGER NOT NULL, PRIMARY KEY(scan, path)) WITHOUT ROWID;
        CREATE TABLE settings(name TEXT PRIMARY KEY, value TEXT NOT NULL);
        """,
        """
        CREATE TABLE places(kind INTEGER NOT NULL, name TEXT NOT NULL COLLATE NOCASE, PRIMARY KEY(kind, name)) WITHOUT ROWID;
        CREATE TABLE app_traces(app TEXT NOT NULL, kind INTEGER NOT NULL, name TEXT NOT NULL COLLATE NOCASE, target TEXT NOT NULL, PRIMARY KEY(app, kind, name)) WITHOUT ROWID;
        """,
    ];

    public AppDatabase(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, ForeignKeys = true, Pooling = false }.ToString());
        _db.Open();
        Run("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        var version = (int)Scalar("PRAGMA user_version");
        if (version > Upgrades.Length) { _db.Dispose(); throw new InvalidDataException("The history file was made by a newer version of Prism Cleaner."); }
        for (; version < Upgrades.Length; version++)
        {
            using var t = _db.BeginTransaction();
            Run(Upgrades[version] + $"PRAGMA user_version={version + 1};", t);
            t.Commit();
        }
    }

    public string Setting(string name, string otherwise) => Query("SELECT value FROM settings WHERE name=$0", r => r.GetString(0), name).FirstOrDefault() ?? otherwise;
    public void SetSetting(string name, string value) { lock (_lock) Run("INSERT INTO settings VALUES($0,$1) ON CONFLICT(name) DO UPDATE SET value=$1", null, name, value); }

    public long SaveScan(CleanupResult r, IEnumerable<(string Path, long Bytes)>? folders = null)
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction();
            var id = Scalar("INSERT INTO scans(started,seconds,safe,review,unreadable) VALUES($0,$1,$2,$3,$4) RETURNING id", t, Ticks(r.StartedUtc), r.Took.TotalSeconds, r.SafeBytes, r.ReviewBytes, r.UnreadableFolders);
            foreach (var i in r.Items) Run("INSERT INTO scan_items VALUES($0,$1,$2,$3,$4)", t, id, i.Id, i.Title, i.Bytes, i.FileCount);
            foreach (var (p, b) in folders ?? []) Run("INSERT OR REPLACE INTO scan_folders VALUES($0,$1,$2)", t, id, p, b);
            // Older folder sizes are only needed for comparing with the scan before
            Run("DELETE FROM scan_folders WHERE scan NOT IN (SELECT id FROM scans ORDER BY id DESC LIMIT 10)", t);
            t.Commit();
            return id;
        }
    }

    public List<ScanRecord> Scans(int limit = 50) => Query("SELECT id,started,seconds,safe,review,unreadable FROM scans ORDER BY id DESC LIMIT $0",
        r => new ScanRecord(r.GetInt64(0), Date(r.GetInt64(1)), r.GetDouble(2), r.GetInt64(3), r.GetInt64(4), r.GetInt32(5)), limit);

    /// <summary>How each item's size changed between two scans, largest change first.</summary>
    public List<(string Title, long Change)> Changes(long olderScan, long newerScan) => Query("""
        SELECT title, SUM(d) c FROM (SELECT item, title, bytes d FROM scan_items WHERE scan=$1 UNION ALL SELECT item, title, -bytes FROM scan_items WHERE scan=$0)
        GROUP BY item HAVING c<>0 ORDER BY ABS(c) DESC
        """, r => (r.GetString(0), r.GetInt64(1)), olderScan, newerScan);

    /// <summary>Folders that grew the most between two scans. Of a folder and the folder inside it that caused the growth, only the inner one is listed.</summary>
    public List<(string Path, long Change)> Growth(long olderScan, long newerScan, long least = 200 << 20)
    {
        var grew = Query("SELECT n.path, n.bytes-IFNULL(o.bytes,0) d FROM scan_folders n LEFT JOIN scan_folders o ON o.scan=$0 AND o.path=n.path WHERE n.scan=$1 AND EXISTS(SELECT 1 FROM scan_folders WHERE scan=$0) AND (o.path IS NOT NULL OR n.bytes>=1200000000) AND d>=$2 ORDER BY d DESC", r => (Path: r.GetString(0), Change: r.GetInt64(1)), olderScan, newerScan, least);
        return grew.Where(g => !grew.Any(i => i.Path != g.Path && i.Path.StartsWith(g.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) && i.Change * 10 >= g.Change * 8)).Take(8).ToList();
    }

    /// <summary>Compares installed apps with the last look, and records the date anything appeared or went away.</summary>
    public void SaveApps(IReadOnlyCollection<InstalledApp> apps, DateTime nowUtc, bool storeKnown = true)
    {
        lock (_lock)
        {
            // An empty list means the read failed. Recording it would mark every app as uninstalled.
            if (apps.Count == 0) return;
            using var t = _db.BeginTransaction();
            var now = Ticks(nowUtc);
            // Apps found on the very first look were there already, so they are not "new installs"
            var baseline = Scalar("SELECT COUNT(*) FROM apps", t) == 0 ? 1 : 0;
            // Store apps were not listed by older versions, so their first look counts separately
            var storeBaseline = Scalar("SELECT COUNT(*) FROM apps WHERE id LIKE 'Store\\%'", t) == 0 ? 1 : 0;
            foreach (var a in apps)
                Run("""
                    INSERT INTO apps VALUES($0,$1,$2,$3,$4,$5,$5,NULL,$6)
                    ON CONFLICT(id) DO UPDATE SET name=$1, publisher=$2, version=$3, location=CASE WHEN $4='' THEN location ELSE $4 END, last_seen=$5,
                      first_seen=CASE WHEN removed IS NULL THEN first_seen ELSE $5 END, baseline=CASE WHEN removed IS NULL THEN baseline ELSE 0 END, removed=NULL
                    """, t, a.Id, a.Name, a.Publisher, a.Version, a.Location, now, a.Id.StartsWith("Store\\", StringComparison.Ordinal) ? storeBaseline : baseline);
            Run("UPDATE apps SET removed=$0 WHERE removed IS NULL AND last_seen<$0" + (storeKnown ? "" : " AND id NOT LIKE 'Store\\%'"), t, now);
            t.Commit();
        }
    }

    public List<AppChange> AppChanges() => Query("""
        SELECT name,publisher,first_seen w,0,id FROM apps WHERE baseline=0 AND removed IS NULL UNION ALL SELECT name,publisher,removed,1,id FROM apps WHERE removed IS NOT NULL ORDER BY w DESC
        """, r => new AppChange(r.GetString(0), r.GetString(1), Date(r.GetInt64(2)), r.GetInt64(3) == 1, r.GetString(4)));

    /// <summary>Remembers what is on the PC now and returns what was not there last time. The first look returns nothing.</summary>
    public List<Trace> SavePlaces(IReadOnlyList<Trace> now)
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction();
            var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var c = Command("SELECT kind,name FROM places", t, [])) using (var r = c.ExecuteReader()) while (r.Read()) before.Add(r.GetInt64(0) + "|" + r.GetString(1));
            string Key(Trace p) => (int)p.Kind + "|" + p.Name;
            var fresh = now.Where(p => !before.Contains(Key(p))).ToList(); var here = now.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in fresh) Run("INSERT OR IGNORE INTO places VALUES($0,$1)", t, (int)p.Kind, p.Name);
            foreach (var gone in before.Where(b => !here.Contains(b))) { var s = gone.Split('|', 2); Run("DELETE FROM places WHERE kind=$0 AND name=$1", t, int.Parse(s[0]), s[1]); }
            t.Commit(); return before.Count == 0 ? [] : fresh;
        }
    }

    public void AddTraces(IEnumerable<(string AppId, Trace Trace)> traces) { lock (_lock) foreach (var (a, p) in traces) Run("INSERT OR IGNORE INTO app_traces VALUES($0,$1,$2,$3)", null, a, (int)p.Kind, p.Name, p.Target); }

    public Dictionary<string, List<Trace>> Traces() => Query("SELECT app,kind,name,target FROM app_traces", r => (App: r.GetString(0), Trace: new Trace((TraceKind)r.GetInt32(1), r.GetString(2), r.GetString(3)))).GroupBy(x => x.App).ToDictionary(g => g.Key, g => g.Select(x => x.Trace).ToList());

    /// <summary>Apps first seen after the given date, leaving out those that were there on the very first look.</summary>
    public HashSet<string> NewSince(DateTime utc) => Query("SELECT id FROM apps WHERE baseline=0 AND removed IS NULL AND first_seen>=$0", r => r.GetString(0), Ticks(utc)).ToHashSet();

    /// <summary>Apps seen on this PC before that are not installed any more.</summary>
    public List<InstalledApp> RemovedApps() => Query("SELECT id,name,publisher,version,location FROM apps WHERE removed IS NOT NULL", r => new InstalledApp(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)));

    public void Track(string path, string label, TrackMode mode, long bytes, DateTime nowUtc)
    {
        lock (_lock) Run("INSERT INTO tracked VALUES($0,$1,$2,$3,$4,$4) ON CONFLICT(path) DO UPDATE SET label=$1, mode=$2, last_bytes=$4", null, path, label, (int)mode, Ticks(nowUtc), bytes);
    }

    public void Untrack(string path) { lock (_lock) Run("DELETE FROM tracked WHERE path=$0", null, path); }

    public List<TrackedItem> Tracked() => Query("SELECT path,label,mode,added,first_bytes,last_bytes FROM tracked ORDER BY last_bytes DESC",
        r => new TrackedItem(r.GetString(0), r.GetString(1), (TrackMode)r.GetInt32(2), Date(r.GetInt64(3)), r.GetInt64(4), r.GetInt64(5)));

    public long AddRemoval(DateTime nowUtc, string what, IReadOnlyList<(string Path, long Bytes)> files, int skipped, RemovalKind kind, string movedTo = "")
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction();
            var id = Scalar("INSERT INTO removals(at,what,bytes,files,skipped,kind) VALUES($0,$1,$2,$3,$4,$5) RETURNING id", t, Ticks(nowUtc), what, files.Sum(f => f.Bytes), files.Count, skipped, (int)kind);
            foreach (var (p, b) in files) Run("INSERT INTO removal_files VALUES($0,$1,$2,$3)", t, id, p, b, movedTo);
            t.Commit();
            return id;
        }
    }

    public List<Removal> Removals() => Query("SELECT id,at,what,bytes,files,skipped,kind FROM removals ORDER BY id DESC LIMIT 200",
        r => new Removal(r.GetInt64(0), Date(r.GetInt64(1)), r.GetString(2), r.GetInt64(3), r.GetInt32(4), r.GetInt32(5), (RemovalKind)r.GetInt32(6)));

    public List<RemovedFile> RemovedFiles(long removal) => Query("SELECT path,bytes,moved_to FROM removal_files WHERE removal=$0", r => new RemovedFile(r.GetString(0), r.GetInt64(1), r.GetString(2)), removal);
    public void SetRemovalKind(long removal, RemovalKind kind) { lock (_lock) Run("UPDATE removals SET kind=$1 WHERE id=$0", null, removal, (int)kind); }
    public void ClearHistory() { lock (_lock) Run("DELETE FROM removals; DELETE FROM removal_files; DELETE FROM scans; DELETE FROM scan_items; DELETE FROM scan_folders;"); }

    static long Ticks(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    static DateTime Date(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

    SqliteCommand Command(string sql, SqliteTransaction? t, object[] args)
    {
        var c = _db.CreateCommand(); c.CommandText = sql; c.Transaction = t;
        for (var i = 0; i < args.Length; i++) c.Parameters.AddWithValue("$" + i, args[i]);
        return c;
    }
    void Run(string sql, SqliteTransaction? t = null, params object[] args) { using var c = Command(sql, t, args); c.ExecuteNonQuery(); }
    long Scalar(string sql, SqliteTransaction? t = null, params object[] args) { using var c = Command(sql, t, args); return Convert.ToInt64(c.ExecuteScalar()); }
    List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object[] args)
    {
        lock (_lock)
        {
            using var c = Command(sql, null, args); using var r = c.ExecuteReader();
            var list = new List<T>(); while (r.Read()) list.Add(map(r)); return list;
        }
    }

    public void Dispose() => _db.Dispose();
}
