using System.Diagnostics;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

/// <summary>
///   speed search &lt;count&gt; [rounds]            searching made-up names the way the engine does it: key presses, each
///                                         kind of question, sorted lists, and rows further down a list
/// The time of a search holds everything between the typed text and the rows on the screen: taking the text
/// apart in C#, the way to Rust, the search (core/engine/src/search.rs), and the 50 rows coming back with what is
/// marked in them. Until the engine moved to Rust this measured the search in C# beside it; those numbers are in
/// docs-internal/SPEED.md.
/// </summary>
internal static partial class Program
{
    private static void SpeedSearch(int count, int rounds)
    {
        Row("repetitions of each measurement", rounds, "", "0");
        using CoreIndex index = MakeIndex(count);
        Row("entries (files and folders)", index.Now().Live, "", "N0");
        int threads = Math.Clamp(Environment.ProcessorCount, 1, 8);
        Row("search threads", threads, "", "0");

        var env = new SearchEnvironment { Threads = threads, UtcNow = DateTime.UtcNow };
        var fifty = new SearchOptions { Count = 50 };
        SearchResults Search(string text, SearchOptions options) => Searcher.Run(index, QueryParser.Parse(text), options, env, default);

        var all = new List<string>();
        foreach (string text in s_typed)
            for (int length = 1; length <= text.Length; length++) all.Add(text[..length]);
        foreach ((string _, string[] queries) in s_kinds) all.AddRange(queries);
        SearchOptions[] orders =
        [
            fifty, new SearchOptions { Count = 50, Sort = SortBy.Name }, new SearchOptions { Count = 50, Sort = SortBy.Path },
            new SearchOptions { Count = 50, Sort = SortBy.Size, Descending = true }, new SearchOptions { Count = 50, Sort = SortBy.Modified, Descending = true },
        ];
        // Warm up: everything compiled, the tables for sorting made.
        for (int pass = 0; pass < 2; pass++)
            foreach (string text in all)
                foreach (SearchOptions order in pass == 0 ? orders : [fifty]) Search(text, order);

        // `one` gives the time of each question of one repetition.
        void Measure(string name, Func<List<double>> one, params double[] percentiles)
        {
            var times = new List<List<double>>();
            for (int round = 0; round < rounds; round++)
            {
                List<double> list = Quiet(one);
                list.Sort();
                times.Add(list);
            }
            foreach (double percentile in percentiles)
            {
                string which = percentile switch { 0.5 => "median", 1 => "the slowest", _ => $"{percentile * 100:0}th percentile" };
                Rounds($"{name}: {which}", [.. times.Select(list => percentile >= 1 ? list[^1] : Percentile(list, percentile))], "ms", "0.###");
            }
        }
        double Time(string text, SearchOptions options)
        {
            long start = Stopwatch.GetTimestamp();
            GC.KeepAlive(Search(text, options).Rows);
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        static double Rows(SearchResults list, int first)
        {
            long start = Stopwatch.GetTimestamp();
            GC.KeepAlive(list.GetRows(first, 50));
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        // A key press: every beginning of every text is one key and one search. Three passes are one repetition.
        Measure("a key press", () =>
        {
            var list = new List<double>();
            for (int pass = 0; pass < 3; pass++)
                foreach (string text in s_typed)
                    for (int length = 1; length <= text.Length; length++) list.Add(Time(text[..length], fifty));
            return list;
        }, 0.5, 0.95, 0.99, 1);

        foreach ((string label, string[] queries) in s_kinds)
        {
            long hits = queries.Sum(text => (long)Search(text, fifty).Total);
            Measure($"{label} ({hits / queries.Length:N0} results on average)", () =>
            {
                var list = new List<double>();
                for (int pass = 0; pass < 3; pass++)
                    foreach (string text in queries) list.Add(Time(text, fifty));
                return list;
            }, 0.5);
        }

        // Long lists in another order than "the best first".
        string[] broad = ["a", "e", "kind:folder", "report", "ext:pdf", "date:year"];
        long many = broad.Sum(text => (long)Search(text, fifty).Total) / broad.Length;
        foreach (SearchOptions order in orders.Skip(1))
        {
            Measure($"a long list by {order.Sort.ToString().ToLowerInvariant()} ({many:N0} results on average)", () =>
            {
                var list = new List<double>();
                for (int pass = 0; pass < 2; pass++)
                    foreach (string text in broad) list.Add(Time(text, order));
                return list;
            }, 0.5);
        }

        // Rows further down a list that is there. A list keeps the numbers of its best 1,000 entries and asks for
        // their rows. Beyond those the search runs once more and gives the whole order, 4 bytes for each result:
        // beside, from the moment somebody comes to row 500, so that only who jumps straight to the far end waits.
        Measure("50 rows from row 400 of a list that is there", () =>
        {
            var list = new List<double>();
            foreach (string text in broad)
            {
                SearchResults results = Search(text, fifty);
                for (int pass = 0; pass < 3; pass++) list.Add(Rows(results, 400));
            }
            return list;
        }, 0.5);
        const int Far = 20_000;
        // Far down, and always beyond the best: row 20,000, or the last rows of a list that is shorter than that.
        static int FarIn(SearchResults list) => Math.Max(SearchResults.Kept, Math.Min(Far, list.Total - 50));
        Measure($"the first 50 rows beyond the best 1,000 (row {Far:N0}, or the end of a shorter list), for who jumps straight there", () =>
        {
            var list = new List<double>();
            foreach (string text in broad)
            {
                SearchResults results = Search(text, fifty);
                list.Add(Rows(results, FarIn(results)));
            }
            return list;
        }, 0.5, 1);
        Measure("50 rows from row 500, where the whole order is begun beside", () =>
        {
            var list = new List<double>();
            foreach (string text in broad) list.Add(Rows(Search(text, fifty), 500));
            return list;
        }, 0.5, 1);
        Measure("the first 50 rows beyond the best 1,000, half a second after row 500", () =>
        {
            var list = new List<double>();
            foreach (string text in broad)
            {
                SearchResults results = Search(text, fifty);
                results.GetRows(500, 50);
                Thread.Sleep(500);
                list.Add(Rows(results, FarIn(results)));
            }
            return list;
        }, 0.5, 1);
        Measure($"50 rows from anywhere after that (row {Far:N0}, row {2 * Far:N0}, the last)", () =>
        {
            var list = new List<double>();
            foreach (string text in broad)
            {
                SearchResults results = Search(text, fifty);
                results.GetRows(FarIn(results), 50);
                foreach (int wanted in new[] { Far, 2 * Far, results.Total - 50 }) list.Add(Rows(results, Math.Clamp(wanted, 0, Math.Max(0, results.Total - 50))));
            }
            return list;
        }, 0.5);
        OthersRow();
    }
}
