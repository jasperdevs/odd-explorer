namespace OddExplorer.Engine;

/// <summary>
/// The answer to one search: how many, and rows on demand for whatever part of the list is on screen. Rows are
/// built from the index when asked for, so a million results cost nothing until someone scrolls there.
/// </summary>
public sealed class SearchResults
{
    private readonly NameIndex _ix;
    private readonly int _epoch;
    private readonly ulong[] _keys;       // entry id in the low half; sorted up to _sorted
    private int _sorted;
    private readonly IComparer<ulong>? _comparer;
    private readonly byte[][] _needles;
    private readonly Func<string, SearchRow?>? _refresh;
    private readonly object _gate = new();

    internal SearchResults(NameIndex ix, int epoch, ulong[] keys, int sorted, IComparer<ulong>? comparer, byte[][] needles,
        ParsedQuery query, Func<string, SearchRow?>? refresh)
    {
        _ix = ix;
        _epoch = epoch;
        _keys = keys;
        _sorted = sorted;
        _comparer = comparer;
        _needles = needles;
        _refresh = refresh;
        Query = query;
    }

    public int Total => _keys.Length;
    public int ExactCount { get; internal set; }
    public bool UsedTypos { get; internal set; }
    public ResultNotice Notice { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
    public ParsedQuery Query { get; }
    public IReadOnlyList<SearchRow> Rows { get; internal set; } = [];

    public IReadOnlyList<SearchRow> GetRows(int first, int count)
    {
        if (first < 0) { count += first; first = 0; }
        if (count <= 0 || first >= _keys.Length) return [];
        _ix.Lock.EnterReadLock();
        try
        {
            return RowsLocked(first, count);
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
    }

    public IReadOnlyList<SearchRow> RefreshRows(int first, int count)
    {
        IReadOnlyList<SearchRow> rows = GetRows(first, count);
        if (_refresh is null || rows.Count == 0) return rows;
        var fresh = new SearchRow[rows.Count];
        for (int i = 0; i < fresh.Length; i++)
        {
            SearchRow row = rows[i];
            if (row.IsGone) { fresh[i] = row; continue; }
            SearchRow? now = _refresh(row.Path);
            fresh[i] = now is null
                ? SearchRow.GoneRow
                : new SearchRow
                {
                    Name = now.Name, Folder = now.Folder, Size = now.Size, ModifiedUtc = now.ModifiedUtc, Kind = now.Kind,
                    Flags = now.Flags, NameMatches = row.NameMatches,
                };
        }
        return fresh;
    }

    // The index's read lock is held.
    internal IReadOnlyList<SearchRow> RowsLocked(int first, int count)
    {
        if (first < 0) { count += first; first = 0; }
        count = Math.Min(count, _keys.Length - first);
        if (count <= 0) return [];
        var rows = new SearchRow[count];
        if (_ix.Epoch != _epoch)
        {
            // The index was renumbered since: these ids mean nothing now. The app searches again on IndexChanged.
            Array.Fill(rows, SearchRow.GoneRow);
            return rows;
        }
        Span<int> ids = count <= 256 ? stackalloc int[count] : new int[count];
        lock (_gate)
        {
            if (first + count > _sorted && _sorted < _keys.Length)
            {
                // Someone scrolled past the best of a huge result: now the rest gets its order.
                if (_comparer is null) Array.Sort(_keys, _sorted, _keys.Length - _sorted);
                else Array.Sort(_keys, _sorted, _keys.Length - _sorted, _comparer);
                _sorted = _keys.Length;
            }
            for (int i = 0; i < count; i++) ids[i] = (int)(uint)_keys[first + i];
        }
        string? lastFolder = null;
        int lastParent = -2;
        for (int i = 0; i < count; i++)
        {
            int id = ids[i];
            if (!_ix.IsValid(id)) { rows[i] = SearchRow.GoneRow; continue; }
            int parent = _ix.Parent[id];
            if (parent != lastParent || lastFolder is null)
            {
                lastFolder = _ix.GetFolderPath(id);
                lastParent = parent >= 0 ? parent : -2;
            }
            rows[i] = RowBuilder.Make(_ix, id, lastFolder, _needles);
        }
        return rows;
    }
}

internal static class RowBuilder
{
    public static SearchRow Make(NameIndex ix, int id, string? folder = null, byte[][]? needles = null)
    {
        ushort flags = ix.Flags[id];
        bool isFolder = (flags & F.Folder) != 0;
        string name = ix.GetName(id);
        int ext = ix.ExtId[id];
        EntryFlags shown = (EntryFlags)(flags & (F.Folder | F.Hidden | F.System | F.Link | F.Cloud));
        if ((ix.Flags[ix.RootOfEntry(id)] & F.Offline) != 0) shown |= EntryFlags.Offline;
        long ticks = ix.Mtime[id];
        return new SearchRow
        {
            Name = name,
            Folder = folder ?? ix.GetFolderPath(id),
            Size = isFolder ? 0 : ix.Size[id],
            ModifiedUtc = ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : default,
            Kind = isFolder ? (ix.Ext.Name(ext) == "app" ? FileKind.App : FileKind.Folder) : ix.Ext.KindOf(ext),
            Flags = shown,
            NameMatches = needles is { Length: > 0 } ? Highlights(name, needles) : [],
        };
    }

    /// <summary>Where the query's words are in a name, as ranges of the name's own characters.</summary>
    internal static MatchRange[] Highlights(string name, byte[][] needles)
    {
        if (name.Length == 0 || name.Length > 1024) return [];
        Span<byte> folded = stackalloc byte[Folding.MaxBytes(name.Length)];
        Span<int> map = stackalloc int[folded.Length];
        int n = Folding.Fold(name, folded, map);
        folded = folded[..n];
        List<MatchRange>? ranges = null;
        foreach (byte[] needle in needles)
        {
            int at = folded.IndexOf(needle);
            if (at < 0) continue;
            // Prefer the place ranking counted: a word start over the middle of a word.
            for (int tries = 0, probe = at; tries < 4 && probe >= 0; tries++)
            {
                if (Searcher.Pass.IsWordStart(folded, default, probe)) { at = probe; break; }
                int next = folded[(probe + 1)..].IndexOf(needle);
                probe = next < 0 ? -1 : probe + 1 + next;
            }
            int start = map[at];
            int lastChar = map[at + needle.Length - 1];
            int end = lastChar + (char.IsHighSurrogate(name[lastChar]) && lastChar + 1 < name.Length ? 2 : 1);
            (ranges ??= []).Add(new MatchRange(start, end - start));
        }
        if (ranges is null) return [];
        ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<MatchRange>(ranges.Count);
        foreach (MatchRange range in ranges)
        {
            if (merged.Count > 0 && range.Start <= merged[^1].Start + merged[^1].Length)
            {
                MatchRange before = merged[^1];
                merged[^1] = new MatchRange(before.Start, Math.Max(before.Length, range.Start + range.Length - before.Start));
            }
            else merged.Add(range);
        }
        return merged.ToArray();
    }
}
