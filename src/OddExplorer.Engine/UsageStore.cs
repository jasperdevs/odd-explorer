using System.Text.Json;

namespace OddExplorer.Engine;

/// <summary>
/// What the user opened from the app: how often and how recently per file (one number that halves every 30 days
/// and grows by one per open), and which file was picked for which typed text. Kept by path in a small user-only
/// file; ranking turns it into bonus points per entry.
/// </summary>
internal sealed class UsageStore
{
    private sealed class Opened
    {
        public double Score;
        public long LastTicks;
        public int Count;
    }

    private sealed class Pick
    {
        public required string Path;
        public int Count;
        public long LastTicks;
    }

    private const int MaxOpened = 5000, MaxPickQueries = 3000;
    private static readonly double s_halfLifeTicks = TimeSpan.FromDays(30).Ticks;

    private readonly object _gate = new();
    private readonly string _file;
    private readonly Dictionary<string, Opened> _opened;
    private readonly Dictionary<string, List<Pick>> _picks = new(StringComparer.Ordinal);
    private readonly StringComparer _pathComparer;
    private long _version = 1;
    private bool _dirty;

    // Paths turned into entry ids, for one state of the index and of this store.
    private long _resolvedIndexVersion = -1, _resolvedVersion = -1;
    private int _resolvedEpoch = -1;
    private Dictionary<string, int> _ids = new();
    private UsageBoosts? _base;

    public UsageStore(string file, bool caseSensitive)
    {
        _file = file;
        _pathComparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _opened = new Dictionary<string, Opened>(_pathComparer);
    }

    public bool Dirty { get { lock (_gate) return _dirty; } }

    private static double Decayed(Opened o, long nowTicks) =>
        o.Score * Math.Pow(0.5, Math.Max(0, nowTicks - o.LastTicks) / s_halfLifeTicks);

    public void Record(string path, string? query, DateTime utcNow)
    {
        long now = utcNow.Ticks;
        lock (_gate)
        {
            if (!_opened.TryGetValue(path, out Opened? opened)) _opened[path] = opened = new Opened();
            opened.Score = Decayed(opened, now) + 1;
            opened.LastTicks = now;
            opened.Count++;
            string key = Folding.FoldToString((query ?? "").Trim());
            if (key.Length > 0 && key.Length <= 200)
            {
                if (!_picks.TryGetValue(key, out List<Pick>? list)) _picks[key] = list = [];
                Pick? pick = list.Find(p => _pathComparer.Equals(p.Path, path));
                if (pick is null) list.Add(pick = new Pick { Path = path });
                pick.Count++;
                pick.LastTicks = now;
                if (list.Count > 8) list.RemoveAt(IndexOfOldest(list));
            }
            Prune(now);
            _version++;
            _dirty = true;
        }
    }

    private static int IndexOfOldest(List<Pick> list)
    {
        int oldest = 0;
        for (int i = 1; i < list.Count; i++)
            if (list[i].LastTicks < list[oldest].LastTicks) oldest = i;
        return oldest;
    }

    private void Prune(long now)
    {
        if (_opened.Count > MaxOpened)
        {
            foreach (string path in _opened.OrderBy(p => Decayed(p.Value, now)).Take(_opened.Count - MaxOpened * 9 / 10).Select(p => p.Key).ToList())
                _opened.Remove(path);
        }
        if (_picks.Count > MaxPickQueries)
        {
            foreach (string key in _picks.OrderBy(p => p.Value.Max(x => x.LastTicks)).Take(_picks.Count - MaxPickQueries * 9 / 10).Select(p => p.Key).ToList())
                _picks.Remove(key);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _opened.Clear();
            _picks.Clear();
            _version++;
            _dirty = true;
        }
    }

    /// <summary>Paths, latest opened first.</summary>
    public List<string> Recent(int count)
    {
        lock (_gate)
            return _opened.OrderByDescending(p => p.Value.LastTicks).Take(Math.Max(0, count)).Select(p => p.Key).ToList();
    }

    /// <summary>Bonus points per entry for this typed text. Called with the index's read lock held.</summary>
    public UsageBoosts? Boosts(NameIndex ix, string foldedQuery, DateTime utcNow)
    {
        lock (_gate)
        {
            if (_opened.Count == 0 && _picks.Count == 0) return null;
            long now = utcNow.Ticks;
            if (_base is null || _resolvedIndexVersion != ix.Version || _resolvedVersion != _version || _resolvedEpoch != ix.Epoch)
            {
                var ids = new Dictionary<string, int>(_pathComparer);
                var boost = new Dictionary<int, int>();
                ulong[] bits = ix.NewBits();
                foreach ((string path, Opened opened) in _opened)
                {
                    int id = ix.FindPath(path);
                    if (id < 0) continue;
                    ids[path] = id;
                    // One open is worth 600 points, each doubling of use another 600.
                    boost[id] = (int)Math.Min(2500, 600 * Math.Log2(1 + Decayed(opened, now)));
                    bits[id >> 6] |= 1UL << id;
                }
                foreach (List<Pick> list in _picks.Values)
                    foreach (Pick pick in list)
                        if (!ids.ContainsKey(pick.Path) && ix.FindPath(pick.Path) is >= 0 and int id) ids[pick.Path] = id;
                _ids = ids;
                _base = new UsageBoosts { Bits = bits, Boost = boost };
                _resolvedIndexVersion = ix.Version;
                _resolvedVersion = _version;
                _resolvedEpoch = ix.Epoch;
            }
            if (foldedQuery.Length == 0 || _picks.Count == 0) return _base;

            // What was picked for exactly this text counts most; for a text that starts the same (the user
            // typed one letter more or less) half.
            Dictionary<int, int>? extra = null;
            foreach ((string key, List<Pick> list) in _picks)
            {
                int worth = key == foldedQuery ? 5000
                    : key.StartsWith(foldedQuery, StringComparison.Ordinal) || foldedQuery.StartsWith(key, StringComparison.Ordinal) ? 2500 : 0;
                if (worth == 0) continue;
                foreach (Pick pick in list)
                {
                    if (!_ids.TryGetValue(pick.Path, out int id)) continue;
                    extra ??= new Dictionary<int, int>();
                    int points = worth + Math.Min(pick.Count, 5) * 200;
                    if (!extra.TryGetValue(id, out int had) || had < points) extra[id] = points;
                }
            }
            if (extra is null) return _base;
            var merged = new Dictionary<int, int>(_base.Boost);
            ulong[] mergedBits = (ulong[])_base.Bits.Clone();
            foreach ((int id, int points) in extra)
            {
                merged[id] = merged.GetValueOrDefault(id) + points;
                mergedBits[id >> 6] |= 1UL << id;
            }
            return new UsageBoosts { Bits = mergedBits, Boost = merged };
        }
    }

    public void Save()
    {
        byte[] bytes;
        lock (_gate)
        {
            if (!_dirty) return;
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("v", 1);
                json.WriteStartArray("opened");
                foreach ((string path, Opened o) in _opened)
                {
                    json.WriteStartObject();
                    json.WriteString("p", path);
                    json.WriteNumber("s", o.Score);
                    json.WriteNumber("t", o.LastTicks);
                    json.WriteNumber("n", o.Count);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteStartArray("picks");
                foreach ((string key, List<Pick> list) in _picks)
                    foreach (Pick pick in list)
                    {
                        json.WriteStartObject();
                        json.WriteString("q", key);
                        json.WriteString("p", pick.Path);
                        json.WriteNumber("n", pick.Count);
                        json.WriteNumber("t", pick.LastTicks);
                        json.WriteEndObject();
                    }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            bytes = stream.ToArray();
            _dirty = false;
        }
        try
        {
            SafeFile.WriteAtomic(_file, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lock (_gate) _dirty = true;
        }
    }

    /// <summary>A missing or damaged file means starting without history, nothing worse.</summary>
    public void Load()
    {
        lock (_gate)
        {
            _opened.Clear();
            _picks.Clear();
            _version++;
            try
            {
                if (!File.Exists(_file)) return;
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(_file));
                JsonElement root = document.RootElement;
                if (root.TryGetProperty("opened", out JsonElement opened) && opened.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in opened.EnumerateArray())
                    {
                        string? path = item.GetProperty("p").GetString();
                        if (string.IsNullOrEmpty(path)) continue;
                        double score = item.GetProperty("s").GetDouble();
                        if (double.IsNaN(score) || score < 0 || score > 1e6) continue;
                        _opened[path] = new Opened { Score = score, LastTicks = item.GetProperty("t").GetInt64(), Count = item.GetProperty("n").GetInt32() };
                    }
                }
                if (root.TryGetProperty("picks", out JsonElement picks) && picks.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in picks.EnumerateArray())
                    {
                        string? key = item.GetProperty("q").GetString();
                        string? path = item.GetProperty("p").GetString();
                        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(path)) continue;
                        if (!_picks.TryGetValue(key, out List<Pick>? list)) _picks[key] = list = [];
                        list.Add(new Pick { Path = path, Count = item.GetProperty("n").GetInt32(), LastTicks = item.GetProperty("t").GetInt64() });
                    }
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                _opened.Clear();
                _picks.Clear();
            }
        }
    }
}
