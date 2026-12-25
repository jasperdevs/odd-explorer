namespace OddExplorer.Engine;

/// <summary>
/// The answer to one search: how many, and rows on demand for whatever part of the list is on screen. Rows are
/// made from the index when asked for, so a million results cost nothing until someone scrolls there.
/// </summary>
public sealed class SearchResults
{
    /// <summary>So many of the best are kept by number from the start. That is more than anybody reads, and it keeps a key press short.</summary>
    internal const int Kept = 1000;

    private readonly CoreIndex _ix;
    private readonly long _epoch;
    private readonly byte[][] _needles;
    private readonly Func<string, SearchRow?>? _refresh;
    private readonly object _gate = new();
    private int[] _ids;                    // entries in the order of the list: the best, or all of them
    private Func<CoreIndex.Found>? _whole; // searches once more and gives the whole order; null when nothing is beyond the best
    private Task<int[]?>? _making;         // that search, running beside or done

    internal SearchResults(CoreIndex ix, CoreIndex.Found found, ParsedQuery query, Func<CoreIndex.Found>? whole, Func<string, SearchRow?>? refresh)
    {
        _ix = ix;
        _epoch = found.Epoch;
        _ids = found.Best;
        _whole = found.Best.Length < found.Total ? whole : null;
        _needles = CoreIndex.Needles(query);
        _refresh = refresh;
        Query = query;
        Total = found.Total;
        ExactCount = found.Exact;
        UsedTypos = found.UsedTypos;
        Rows = found.Rows;
    }

    public int Total { get; }
    public int ExactCount { get; internal set; }
    public bool UsedTypos { get; internal set; }
    public ResultNotice Notice { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
    public ParsedQuery Query { get; }
    public IReadOnlyList<SearchRow> Rows { get; internal set; } = [];

    public IReadOnlyList<SearchRow> GetRows(int first, int count)
    {
        if (first < 0) { count += first; first = 0; }
        if (first >= Total) return [];
        count = Math.Min(count, Total - first);
        if (count <= 0) return [];
        var rows = new SearchRow[count];
        Array.Fill(rows, SearchRow.GoneRow);
        try
        {
            int[] ids = Order(first + count);
            int have = Math.Clamp(ids.Length - first, 0, count);
            if (have > 0) _ix.Show(_epoch, ids.AsSpan(first, have), _needles).CopyTo(rows, 0);
        }
        catch (ObjectDisposedException)
        {
            // The engine was closed while this list was still shown: nothing of it is there any more.
        }
        return rows;
    }

    /// <summary>
    /// The entries in the order of the list, as far as `upTo` rows need them. Past the best of a long list the
    /// search runs once more and gives the whole order: a number for each result, 4 bytes. That takes as long as
    /// a search, so it is begun beside, already when somebody comes to the middle of the best, and nobody who
    /// scrolls waits for it. Only who jumps straight to the far end waits, once. After that every part of the
    /// list is there at once.
    /// </summary>
    private int[] Order(int upTo)
    {
        Task<int[]?>? making;
        lock (_gate)
        {
            if (_whole is null || upTo <= _ids.Length / 2) return _ids;
            Func<CoreIndex.Found> whole = _whole;
            making = _making ??= Task.Run(() =>
            {
                try
                {
                    CoreIndex.Found all = whole();
                    // The entries got new numbers meanwhile: nothing of the list means anything now, and the
                    // app searches again when it hears that the index changed.
                    return all.Epoch == _epoch ? all.Best : [];
                }
                catch (Exception e) when (e is ObjectDisposedException or Odd.Core.EngineException)
                {
                    return null; // closed meanwhile, or no memory for it: the best stay what there is
                }
            });
            if (upTo <= _ids.Length && !making.IsCompleted) return _ids;
        }
        int[]? order = making.GetAwaiter().GetResult();
        lock (_gate)
        {
            if (_whole is not null)
            {
                _whole = null;
                _making = null;
                if (order is not null) _ids = order;
            }
            return _ids;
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
}

internal static class RowBuilder
{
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
                if (IsWordStart(folded, probe)) { at = probe; break; }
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

    // The same rule as `is_word_start` in core/engine/src/search.rs, but for the capital inside a word: after a
    // space, a sign, or where letters and digits meet.
    private static bool IsWordStart(ReadOnlySpan<byte> name, int at)
    {
        if (at == 0) return true;
        byte before = name[at - 1], here = name[at];
        bool beforeDigit = (uint)(before - '0') <= 9, hereDigit = (uint)(here - '0') <= 9;
        if (before < 0x80 && !beforeDigit && (uint)(before - 'a') > 25) return true; // space - _ . ( and so on
        return beforeDigit != hereDigit;
    }
}
