using System.Diagnostics;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

/// <summary>
///   speed search &lt;count&gt; [rounds]            searching in C# (Searcher.cs) beside searching in Rust (core/engine/src/search.rs)
///                                         on the same made-up names, in turns: key presses, each kind of question,
///                                         sorted lists, and rows further down a list
/// Rust is asked through the border, as the engine will ask it: the time holds taking the typed text apart in C#,
/// the way there, the search, and the 50 rows coming back with what is marked in them. Before anything is
/// measured, both have to give the same number of results and the same first rows for every question.
/// </summary>
internal static partial class Program
{
    private static void SpeedSearch(int count, int rounds)
    {
        Row("repetitions of each measurement", rounds, "", "0");
        if (!Core.Use) throw new InvalidOperationException("The Rust library is not beside the program.");
        (string rootPath, List<Entry> entries) = MakeEntries(count);
        bool caseSensitive = NameIndex.DefaultCaseSensitive;
        var index = new NameIndex(caseSensitive, count + count / 10);
        index.AddRoot(rootPath);
        using CoreIndex rust = CoreIndex.New(caseSensitive);
        var changes = new CoreIndex.Changes().AddRoot(rootPath);
        foreach (Entry entry in entries)
        {
            index.Add(entry.Parent, entry.Name, entry.Size, entry.Mtime, entry.Flags);
            changes.Add(entry.Parent, entry.Name, entry.Size, entry.Mtime, entry.Flags);
            if (changes.Count < 50_000) continue;
            rust.Do(changes);
            changes = new CoreIndex.Changes();
        }
        rust.Do(changes.TrimExcess());
        index.TrimExcess();
        CoreIndex.Facts facts = rust.Now();
        if ((index.Count, index.Live, index.FolderCount) != (facts.Count, facts.Live, facts.Folders)) throw new InvalidOperationException("The two indexes differ.");
        Row("entries (files and folders)", index.Live, "", "N0");
        int threads = Math.Clamp(Environment.ProcessorCount, 1, 8);
        Row("search threads", threads, "", "0");

        // The same moment for both: how new a file is counts for its place.
        DateTime now = DateTime.UtcNow;
        var env = new SearchEnvironment { Threads = threads, UtcNow = now };
        var fifty = new SearchOptions { Count = 50 };
        SearchResults Old(string text, SearchOptions options) => Searcher.Run(index, QueryParser.Parse(text), options, env, default);
        CoreIndex.Found New(string text, SearchOptions options) => rust.Search(QueryParser.Parse(text), options, threads, now);

        // Not the same answers: nothing to measure. This also warms both up.
        var all = new List<string>();
        foreach (string text in s_typed)
            for (int length = 1; length <= text.Length; length++) all.Add(text[..length]);
        foreach ((string _, string[] queries) in s_kinds) all.AddRange(queries);
        SearchOptions[] orders =
        [
            fifty, new SearchOptions { Count = 50, Sort = SortBy.Name }, new SearchOptions { Count = 50, Sort = SortBy.Path },
            new SearchOptions { Count = 50, Sort = SortBy.Size, Descending = true }, new SearchOptions { Count = 50, Sort = SortBy.Modified, Descending = true },
        ];
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (string text in all)
            {
                foreach (SearchOptions order in pass == 0 ? orders : [fifty])
                {
                    SearchResults old = Old(text, order);
                    CoreIndex.Found found = New(text, order);
                    if ((old.Total, old.ExactCount, old.UsedTypos) != (found.Total, found.Exact, found.UsedTypos) ||
                        !old.Rows.Select(row => row.Path).SequenceEqual(found.Rows.Select(row => row.Path)))
                        throw new InvalidOperationException($"\"{text}\" by {order.Sort}: C# and Rust don't find the same ({old.Total} and {found.Total}).");
                }
            }
        }
        Row("questions that gave the same in C# and in Rust, in five orders", all.Count, "", "0");

        // In turns: C#, then Rust, then the next repetition. `one` gives the time of each question of one repetition.
        void Both(string name, Func<bool, List<double>> one, params double[] percentiles)
        {
            var times = new[] { new List<List<double>>(), new List<List<double>>() };
            for (int round = 0; round < rounds; round++)
            {
                for (int side = 0; side < 2; side++)
                {
                    bool inRust = side == 1;
                    List<double> list = Quiet(() => one(inRust));
                    list.Sort();
                    times[side].Add(list);
                }
            }
            foreach (double percentile in percentiles)
            {
                string which = percentile switch { 0.5 => "median", 1 => "the slowest", _ => $"{percentile * 100:0}th percentile" };
                for (int side = 0; side < 2; side++)
                    Rounds($"{name}: {which}: {(side == 0 ? "C#" : "Rust")}", [.. times[side].Select(list => percentile >= 1 ? list[^1] : Percentile(list, percentile))], "ms", "0.###");
            }
        }
        double Time(bool inRust, string text, SearchOptions options)
        {
            long start = Stopwatch.GetTimestamp();
            if (inRust) GC.KeepAlive(New(text, options).Rows);
            else GC.KeepAlive(Old(text, options).Rows);
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        // A key press: every beginning of every text is one key and one search. Three passes are one repetition.
        Both("a key press", inRust =>
        {
            var list = new List<double>();
            for (int pass = 0; pass < 3; pass++)
                foreach (string text in s_typed)
                    for (int length = 1; length <= text.Length; length++) list.Add(Time(inRust, text[..length], fifty));
            return list;
        }, 0.5, 0.95, 0.99, 1);

        foreach ((string label, string[] queries) in s_kinds)
        {
            long hits = queries.Sum(text => (long)New(text, fifty).Total);
            Both($"{label} ({hits / queries.Length:N0} results on average)", inRust =>
            {
                var list = new List<double>();
                for (int pass = 0; pass < 3; pass++)
                    foreach (string text in queries) list.Add(Time(inRust, text, fifty));
                return list;
            }, 0.5);
        }

        // Long lists in another order than "the best first".
        string[] broad = ["a", "e", "kind:folder", "report", "ext:pdf", "date:year"];
        long many = broad.Sum(text => (long)New(text, fifty).Total) / broad.Length;
        foreach (SearchOptions order in orders.Skip(1))
        {
            Both($"a long list by {order.Sort.ToString().ToLowerInvariant()} ({many:N0} results on average)", inRust =>
            {
                var list = new List<double>();
                for (int pass = 0; pass < 2; pass++)
                    foreach (string text in broad) list.Add(Time(inRust, text, order));
                return list;
            }, 0.5);
        }

        // Rows further down a list that is already there. C# keeps a number for every result of a search and only
        // makes the rows. Rust keeps nothing between two questions: the app keeps the numbers of the best 1000 and
        // asks for their rows. The first time somebody goes beyond those, the search runs once more and gives the
        // whole order, 4 bytes for each result, which the app then keeps for that list.
        var lists = new List<(string Text, ParsedQuery Parsed, byte[][] Needles, CoreIndex.Found Found)>();
        foreach (string text in broad)
        {
            ParsedQuery parsed = QueryParser.Parse(text);
            lists.Add((text, parsed, CoreIndex.Needles(parsed), rust.Search(parsed, fifty, threads, now)));
        }
        Both("50 rows from row 500 of a list that is there", inRust =>
        {
            var list = new List<double>();
            foreach ((string text, _, byte[][] needles, CoreIndex.Found found) in lists)
            {
                SearchResults old = Old(text, fifty);
                for (int pass = 0; pass < 3; pass++)
                {
                    long start = Stopwatch.GetTimestamp();
                    if (inRust) GC.KeepAlive(rust.Show(found.Epoch, found.Best.AsSpan(Math.Min(500, found.Best.Length), Math.Min(50, Math.Max(0, found.Best.Length - 500))), needles));
                    else GC.KeepAlive(old.GetRows(500, 50));
                    list.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
            }
            return list;
        }, 0.5);
        const int Far = 20_000;
        var far = new SearchOptions { First = Far, Count = 50 };
        Both($"the first 50 rows beyond the best 1,000, from row {Far:N0}: Rust makes the whole order once", inRust =>
        {
            var list = new List<double>();
            foreach ((string text, ParsedQuery parsed, _, _) in lists)
            {
                SearchResults old = Old(text, fifty);
                long start = Stopwatch.GetTimestamp();
                if (inRust) GC.KeepAlive(rust.Search(parsed, far, threads, now, keep: int.MaxValue).Rows);
                else GC.KeepAlive(old.GetRows(Far, 50));
                list.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            return list;
        }, 0.5, 1);
        var whole = lists.ConvertAll(one => (Old: Old(one.Text, fifty), one.Needles, All: rust.Search(one.Parsed, far, threads, now, keep: int.MaxValue)));
        foreach ((SearchResults old, _, CoreIndex.Found ordered) in whole)
            if (ordered.Best.Length != ordered.Total || old.Total != ordered.Total) throw new InvalidOperationException("The whole order is not whole.");
        Both($"50 rows from anywhere after that (rows {Far:N0}, {2 * Far:N0}, the last)", inRust =>
        {
            var list = new List<double>();
            for (int pass = 0; pass < 3; pass++)
            {
                foreach ((SearchResults old, byte[][] needles, CoreIndex.Found ordered) in whole)
                {
                    foreach (int wanted in new[] { Far, 2 * Far, ordered.Total - 50 })
                    {
                        int first = Math.Clamp(wanted, 0, Math.Max(0, ordered.Total - 50)), count = Math.Min(50, ordered.Total - first);
                        long start = Stopwatch.GetTimestamp();
                        if (inRust) GC.KeepAlive(rust.Show(ordered.Epoch, ordered.Best.AsSpan(first, count), needles));
                        else GC.KeepAlive(old.GetRows(first, count));
                        list.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    }
                }
            }
            return list;
        }, 0.5);
        OthersRow();
    }
}
