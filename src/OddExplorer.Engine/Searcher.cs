using System.Diagnostics;

namespace OddExplorer.Engine;

/// <summary>What a search needs besides the index and the query.</summary>
internal sealed class SearchEnvironment
{
    public int Threads = 1;
    /// <summary>What was opened before. Null: nothing of it counts.</summary>
    public UsageStore? Usage;
    /// <summary>Asks the content index: paths of files that hold the text. Null: the search inside files is off.</summary>
    public Func<string, (IReadOnlyList<string>? Paths, ResultNotice Notice)>? Content;
    public Func<string, SearchRow?>? Refresh;
    public DateTime? UtcNow;
}

/// <summary>
/// One search, as far as it is the app's work: the files that hold a text are asked for first, what was opened
/// before is handed over, and the answer becomes a list that gives rows when somebody looks at them. Finding and
/// ranking is Rust's (core/engine/src/search.rs).
/// </summary>
internal static class Searcher
{
    public static SearchResults Run(CoreIndex ix, ParsedQuery query, SearchOptions options, SearchEnvironment env, CancellationToken ct)
    {
        long started = Stopwatch.GetTimestamp();
        // Text inside files: the files that hold it are found first, and only they can be results.
        ResultNotice notice = ResultNotice.None;
        IReadOnlyList<string>? holding = null;
        bool impossible = query.Impossible;
        if (query.Content is not null)
        {
            if (env.Content is null)
            {
                notice = ResultNotice.ContentIndexOff;
                impossible = true;
            }
            else
            {
                (holding, notice) = env.Content(query.Content);
                impossible |= holding is null;
            }
        }
        ct.ThrowIfCancellationRequested();
        DateTime now = env.UtcNow ?? DateTime.UtcNow;
        // What was opened before only counts for "the best first".
        (long usage, List<(int At, int Points)>? chosen) = env.Usage is not null && options.Sort == SortBy.Relevance
            ? env.Usage.For(ix, Folding.FoldToString(query.Text.Trim()), now)
            : (-1, null);
        IReadOnlyList<string>? given = query.Content is null ? null : holding ?? [];
        CoreIndex.Found Ask(int keep, int first, int count, CancellationToken cancel) =>
            ix.Search(query, new SearchOptions { Sort = options.Sort, Descending = options.Descending, Typos = options.Typos, First = first, Count = count },
                Math.Max(1, env.Threads), now, given, impossible, keep, usage, chosen, cancel);
        CoreIndex.Found found = Ask(SearchResults.Kept, options.First, options.Count, ct);
        return new SearchResults(ix, found, query, () => Ask(int.MaxValue, 0, 0, default), env.Refresh)
        {
            Notice = notice,
            Elapsed = Stopwatch.GetElapsedTime(started),
        };
    }
}
