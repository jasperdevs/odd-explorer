using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

/// <summary>
/// The numbers of docs-internal/SPEED.md. Every measurement is repeated (five times unless told otherwise) and the
/// middle value counts. Before each repetition the program waits until the computer is quiet, and it writes down
/// how much of the processors other programs used meanwhile, so a reader can tell a clean run from a disturbed one.
///   speed names &lt;count&gt; [rounds]            made-up names straight into the index: filling it, memory, a search per key, saving, loading
///   speed tree &lt;count&gt; &lt;folder&gt; [rounds]    real empty files in an oddexplorer-... folder in the temp folder (made if missing, kept):
///                                         first index, first result, catching up, a new process, idle
///   clean &lt;folder&gt;                         removes that folder again
/// </summary>
internal static partial class Program
{
    // ---- is the computer quiet? ----

    private static class Load
    {
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        /// <summary>Busy and total processor time of the whole computer so far, in any unit. False where it cannot be read.</summary>
        public static bool TryRead(out double busy, out double total)
        {
            busy = total = 0;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    if (!GetSystemTimes(out long idle, out long kernel, out long user)) return false;
                    total = kernel + user; // the kernel's time includes the idle time
                    busy = total - idle;
                    return true;
                }
                if (OperatingSystem.IsLinux())
                {
                    string[] parts = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    double[] values = parts.Skip(1).Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                    total = values.Take(8).Sum();
                    busy = total - values[3] - values[4]; // without idle and waiting for the disk
                    return true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or IndexOutOfRangeException)
            {
            }
            return false;
        }

        /// <summary>The share of all processors that was busy during the wait, 0 to 1. -1 where it cannot be read.</summary>
        public static double Sample(int milliseconds)
        {
            if (!TryRead(out double busy0, out double total0)) return -1;
            Thread.Sleep(milliseconds);
            if (!TryRead(out double busy1, out double total1) || total1 <= total0) return -1;
            return (busy1 - busy0) / (total1 - total0);
        }
    }

    private static readonly List<double> s_othersLoad = [];
    private static double s_waitedForQuiet;

    /// <summary>
    /// Waits until less than a tenth of the processors is busy, twice in a row. At most 20 seconds each time and
    /// five minutes in one run: on a computer that never gets quiet the measurement goes on and says so.
    /// </summary>
    private static void WaitForQuiet()
    {
        long start = Stopwatch.GetTimestamp();
        int calm = 0;
        while (calm < 2 && Stopwatch.GetElapsedTime(start).TotalSeconds < 20 && s_waitedForQuiet + Stopwatch.GetElapsedTime(start).TotalSeconds < 300)
        {
            double share = Load.Sample(400);
            if (share < 0) break;
            calm = share < 0.10 ? calm + 1 : 0;
        }
        if (calm < 2) s_notQuiet++;
        s_gates++;
        s_waitedForQuiet += Stopwatch.GetElapsedTime(start).TotalSeconds;
    }

    private static int s_gates, s_notQuiet;

    /// <summary>Runs one repetition after a quiet moment and notes what other programs used of the processors meanwhile.</summary>
    private static T Quiet<T>(Func<T> measure)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        WaitForQuiet();
        using Process me = Process.GetCurrentProcess();
        bool known = Load.TryRead(out double busy0, out double total0);
        TimeSpan mine0 = me.TotalProcessorTime;
        long start = Stopwatch.GetTimestamp();
        T result = measure();
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        me.Refresh();
        if (known && Load.TryRead(out double busy1, out double total1) && total1 > total0 && seconds > 0.05)
        {
            double all = (busy1 - busy0) / (total1 - total0);
            double mine = (me.TotalProcessorTime - mine0).TotalSeconds / (seconds * Environment.ProcessorCount);
            s_othersLoad.Add(Math.Clamp(all - mine, 0, 1));
        }
        return result;
    }

    private static double Middle(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }

    /// <summary>One row: the middle of the repetitions, with the lowest and highest beside it.</summary>
    private static void Rounds(string name, List<double> values, string unit, string format = "0.##")
    {
        string F(double v) => v.ToString(format, CultureInfo.InvariantCulture);
        s_rows.Add((name, $"{F(Middle(values))}  ({F(values.Min())} to {F(values.Max())}, {values.Count} runs)", unit));
        s_json[name] = Math.Round(Middle(values), 3);
        s_json[name + " (all runs)"] = values.Select(v => Math.Round(v, 3)).ToArray();
    }

    private static void OthersRow()
    {
        if (s_othersLoad.Count == 0)
        {
            Text("other programs meanwhile", "could not be read on this system");
            return;
        }
        Text("other programs used of all processors meanwhile: middle / highest of the measured stretches",
            $"{Middle(s_othersLoad) * 100:0.#} % / {s_othersLoad.Max() * 100:0.#} %");
        Row("waited for a quiet computer, all together", s_waitedForQuiet, "s", "0");
        Text("measured stretches that started without a quiet moment", $"{s_notQuiet} of {s_gates}");
    }

    private static double Seconds(Action action)
    {
        long start = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(start).TotalSeconds;
    }

    // ---- made-up names, no disk ----

    private static void SpeedNames(int count, int rounds)
    {
        Row("repetitions of each measurement", rounds, "", "0");
        NameIndex? ix = null;
        var fills = new List<double>();
        for (int i = 0; i < rounds; i++)
        {
            ix = null;
            fills.Add(Quiet(() => Seconds(() => ix = MakeIndex(count))));
        }
        NameIndex index = ix!;
        Row("entries (files and folders)", index.Live, "", "N0");
        Row("folders among them", index.FolderCount, "", "N0");
        Rounds("first index: putting the made-up names in, one thread", fills, "s");
        Row("memory of the index per entry", (double)index.MemoryBytes / index.Live, "bytes", "0.0");
        Row("memory of the index per million entries", (double)index.MemoryBytes / index.Live * 1_000_000 / 1048576.0, "MB", "0.0");
        int threads = Math.Clamp(Environment.ProcessorCount, 1, 8);
        Row("search threads", threads, "", "0");

        var env = new SearchEnvironment { Threads = threads };
        var options = new SearchOptions { Count = 50 };
        SearchResults Search(string text) => Searcher.Run(index, QueryParser.Parse(text), options, env, default);

        // Warm up: everything compiled, pools filled.
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (string q in s_typed)
                for (int n = 1; n <= q.Length; n++) Search(q[..n]);
            foreach ((string _, string[] queries) in s_kinds)
                foreach (string q in queries) Search(q);
        }

        // A key press: every prefix of every text is one key and one search. Three passes are one repetition.
        var medians = new List<double>();
        var p95s = new List<double>();
        var p99s = new List<double>();
        var worst = new List<double>();
        int keys = 0;
        for (int i = 0; i < rounds; i++)
        {
            List<double> times = Quiet(() =>
            {
                var list = new List<double>();
                for (int pass = 0; pass < 3; pass++)
                {
                    foreach (string q in s_typed)
                    {
                        for (int n = 1; n <= q.Length; n++)
                        {
                            long start = Stopwatch.GetTimestamp();
                            SearchResults results = Search(q[..n]);
                            list.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                            GC.KeepAlive(results.Rows);
                        }
                    }
                }
                list.Sort();
                return list;
            });
            keys = times.Count;
            medians.Add(Percentile(times, 0.5));
            p95s.Add(Percentile(times, 0.95));
            p99s.Add(Percentile(times, 0.99));
            worst.Add(times[^1]);
        }
        Row("key presses in one repetition", keys, "", "0");
        Rounds("a key press: median", medians, "ms");
        Rounds("a key press: 95th percentile", p95s, "ms");
        Rounds("a key press: 99th percentile", p99s, "ms");
        Rounds("a key press: the slowest", worst, "ms");

        foreach ((string label, string[] queries) in s_kinds)
        {
            var kindMedians = new List<double>();
            long hits = 0;
            for (int i = 0; i < rounds; i++)
            {
                kindMedians.Add(Quiet(() =>
                {
                    var list = new List<double>();
                    hits = 0;
                    for (int pass = 0; pass < 3; pass++)
                    {
                        foreach (string q in queries)
                        {
                            long start = Stopwatch.GetTimestamp();
                            SearchResults results = Search(q);
                            list.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                            if (pass == 0) hits += results.Total;
                        }
                    }
                    list.Sort();
                    return Percentile(list, 0.5);
                }));
            }
            Rounds($"{label} ({hits / queries.Length:N0} results on average): median", kindMedians, "ms");
        }

        string folder = Path.Combine(Path.GetTempPath(), "oddexplorer-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "index.odx");
            var saves = new List<double>();
            for (int i = 0; i < rounds; i++) saves.Add(Quiet(() => Seconds(() => IndexFile.Save(index, file, new Dictionary<string, string>())) * 1000));
            Rounds("saving the index", saves, "ms", "0");
            long bytes = new FileInfo(file).Length;
            Row("index file", bytes / 1048576.0, "MB", "0.0");
            Row("index file per entry", (double)bytes / index.Live, "bytes", "0.0");
            var loads = new List<double>();
            for (int i = 0; i < rounds; i++)
            {
                loads.Add(Quiet(() =>
                {
                    var fresh = new NameIndex(index.CaseSensitive);
                    bool ok = false;
                    double ms = Seconds(() => ok = IndexFile.TryLoad(fresh, file, out _)) * 1000;
                    if (!ok || fresh.Live != index.Live) throw new InvalidOperationException("The saved index did not load.");
                    return ms;
                }));
            }
            Rounds("loading the index file (in the system's cache, checksums verified)", loads, "ms", "0");
        }
        finally
        {
            Remove(folder);
        }
        OthersRow();
        GC.KeepAlive(index);
    }

    // ---- real empty files ----

    private static void SpeedTree(int count, string folder, int rounds)
    {
        Row("repetitions of each measurement", rounds, "", "0");
        string data = folder + "-data";
        int existing = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count() : 0;
        if (existing == 0)
        {
            Row("making the files", Seconds(() => MakeTree(count, folder)), "s", "0");
            Thread.Sleep(3000); // let the virus scanner finish with them
        }
        else if (existing != count)
        {
            throw new ArgumentException($"{folder} holds {existing:N0} files, not {count:N0}. Remove it with `clean` first.");
        }
        var options = new EngineOptions { BackgroundRefresh = false };
        try
        {
            // 1. The first index: nothing saved, eight threads, watching, until everything is in and saved.
            var first = new List<double>();
            int files = 0, folders = 0;
            double bytesPerEntry = 0, fileMb = 0;
            for (int i = 0; i < rounds; i++)
            {
                Remove(data);
                first.Add(Quiet(() =>
                {
                    using SearchEngine engine = SearchEngine.Open(data, options);
                    engine.AddRoot(folder);
                    double seconds = Seconds(() =>
                    {
                        engine.Start();
                        engine.WhenIdleAsync().GetAwaiter().GetResult();
                    });
                    EngineStatus status = engine.Status;
                    files = status.Files;
                    folders = status.Folders;
                    bytesPerEntry = (double)engine.Index.MemoryBytes / Math.Max(1, engine.Index.Live);
                    return seconds;
                }));
                fileMb = new FileInfo(Path.Combine(data, "index.odx")).Length / 1048576.0;
            }
            Row("files", files, "", "N0");
            Row("folders", folders, "", "N0");
            Rounds("first index of the real files (8 threads, watching, saved at the end)", first, "s");
            Row("the same as entries per second (middle run)", (files + folders) / Middle(first), "entries/s", "N0");
            Row("memory of the index per entry", bytesPerEntry, "bytes", "0.0");
            Row("index file", fileMb, "MB", "0.0");

            // 2. The first result while the first index is still being made.
            var firstResult = new List<double>();
            for (int i = 0; i < rounds; i++)
            {
                Remove(data);
                firstResult.Add(Quiet(() =>
                {
                    using SearchEngine engine = SearchEngine.Open(data, options);
                    engine.AddRoot(folder);
                    var one = new SearchOptions { Count = 20 };
                    long start = Stopwatch.GetTimestamp();
                    engine.Start();
                    while (engine.Search("report", one).Total == 0 && Stopwatch.GetElapsedTime(start).TotalSeconds < 120) Thread.Sleep(1);
                    double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    engine.WhenIdleAsync().GetAwaiter().GetResult();
                    return ms;
                }));
            }
            Rounds("first index: the first result for \"report\" is there after", firstResult, "ms", "0");

            // 3. Starting again with the saved index, nothing changed: loaded and searchable, then sure that nothing changed.
            var searchable = new List<double>();
            var unchanged = new List<double>();
            for (int i = 0; i < rounds; i++)
            {
                (double a, double b) = Quiet(() =>
                {
                    using SearchEngine engine = SearchEngine.Open(data, options);
                    long start = Stopwatch.GetTimestamp();
                    engine.Start();
                    while (engine.Status.Files == 0 && Stopwatch.GetElapsedTime(start).TotalSeconds < 120) Thread.Yield();
                    double loaded = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    engine.WhenIdleAsync().GetAwaiter().GetResult();
                    if (!engine.Status.LoadedFromDisk) throw new InvalidOperationException("The saved index was not used.");
                    return (loaded, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                });
                searchable.Add(a);
                unchanged.Add(b);
            }
            Rounds("start with the saved index: searchable after", searchable, "ms", "0");
            Rounds("catching up when nothing changed (every folder asked for its time)", unchanged, "ms", "0");

            // 4. Catching up after changes that happened while nothing was running: 1,000 new files in 200 folders
            //    and 1,000 removed from 200 other folders (each repetition removes the files of the one before).
            string[] some = Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            if (some.Length < (rounds + 1) * 200) throw new ArgumentException("The tree has too few folders for this measurement.");
            var changed = new List<double>();
            var exact = new SearchOptions { Count = 1, Typos = false };
            string Added(int round, int n) => Path.Combine(some[(round * 200 + n % 200) * 53 % some.Length], $"speedround{round}x{n}.txt");
            for (int n = 0; n < 1000; n++) File.WriteAllBytes(Added(0, n), []);
            using (SearchEngine engine = SearchEngine.Open(data, options))
            {
                engine.Start();
                engine.WhenIdleAsync().GetAwaiter().GetResult();
            }
            for (int i = 1; i <= rounds; i++)
            {
                for (int n = 0; n < 1000; n++)
                {
                    File.Delete(Added(i - 1, n));
                    File.WriteAllBytes(Added(i, n), []);
                }
                int round = i;
                changed.Add(Quiet(() =>
                {
                    using SearchEngine engine = SearchEngine.Open(data, options);
                    double ms = Seconds(() =>
                    {
                        engine.Start();
                        engine.WhenIdleAsync().GetAwaiter().GetResult();
                    }) * 1000;
                    int now = engine.Search($"speedround{round}x", exact).Total;
                    int before = engine.Search($"speedround{round - 1}x", exact).Total;
                    if (now != 1000 || before != 0 || engine.Status.Files != files + 1000)
                        throw new InvalidOperationException($"Catching up missed something: {now} new, {before} old, {engine.Status.Files} files.");
                    return ms;
                }));
            }
            for (int n = 0; n < 1000; n++) File.Delete(Added(rounds, n));
            Rounds("catching up after 1,000 new files in 200 folders and 1,000 removed from 200 others", changed, "ms", "0");

            // 5. While it runs: a new file, and doing nothing.
            var appears = new List<double>();
            var idle = new List<double>();
            using (SearchEngine engine = SearchEngine.Open(data, options))
            {
                engine.Start();
                engine.WhenIdleAsync().GetAwaiter().GetResult();
                for (int i = 0; i < rounds; i++)
                {
                    string word = $"newprobe{i}here";
                    string probe = Path.Combine(folder, word + ".txt");
                    appears.Add(Quiet(() =>
                    {
                        long start = Stopwatch.GetTimestamp();
                        File.WriteAllBytes(probe, []);
                        while (engine.Search(word, exact).Total == 0 && Stopwatch.GetElapsedTime(start).TotalSeconds < 30) Thread.Sleep(2);
                        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    }));
                    File.Delete(probe);
                    Thread.Sleep(700);
                }
                engine.WhenIdleAsync().GetAwaiter().GetResult();
                GC.Collect();
                Thread.Sleep(2000);
                using Process me = Process.GetCurrentProcess();
                for (int i = 0; i < rounds; i++)
                {
                    me.Refresh();
                    TimeSpan cpu = me.TotalProcessorTime;
                    Thread.Sleep(10_000);
                    me.Refresh();
                    idle.Add((me.TotalProcessorTime - cpu).TotalMilliseconds);
                }
                me.Refresh();
                Row("memory of the whole measuring process with the index loaded (working set)", me.WorkingSet64 / 1048576.0, "MB", "0");
            }
            Rounds("a new file is in the results after", appears, "ms", "0");
            Rounds("processor time used in 10 s of watching while nothing happens", idle, "ms", "0.#");

            // 6. A new process, as after turning the computer on: the runtime starts, the saved index is read, a search answers.
            var cold = new List<double>();
            for (int i = 0; i < rounds + 1; i++)
            {
                double ms = Quiet(() => FirstInNewProcess(folder));
                if (i > 0) cold.Add(ms); // the first one only brings the program's own files into the system's cache
            }
            Rounds("a new process with the saved index: first result after (from the start of the process)", cold, "ms", "0");
            OthersRow();
        }
        finally
        {
            Remove(data);
        }
    }

    private static double FirstInNewProcess(string folder)
    {
        string? program = Environment.ProcessPath;
        string library = typeof(Program).Assembly.Location;
        if (program is null || library.Length == 0) throw new InvalidOperationException("Cannot start a second process of this program.");
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Started through "dotnet": the library is the first argument. As a program of its own it needs none.
        if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(library);
        start.ArgumentList.Add("speed");
        start.ArgumentList.Add("first");
        start.ArgumentList.Add(folder);
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The second process did not start.");
        child.ErrorDataReceived += (_, _) => { };
        child.BeginErrorReadLine();
        string text = child.StandardOutput.ReadToEnd();
        if (!child.WaitForExit(120_000))
        {
            child.Kill(true);
            throw new InvalidOperationException("The second process did not end.");
        }
        if (child.ExitCode != 0 || !double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ms))
            throw new InvalidOperationException("The second process failed: " + text);
        return ms;
    }

    /// <summary>
    /// Reading folders, the old way in C# beside Rust, in turns on the same made-up tree: the whole first index
    /// (every folder read, everything put into the index, the index saved), not watching.
    /// </summary>
    private static void SpeedWalk(string folder, int rounds)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException("Run `speed tree <count> <folder>` first: it makes the files.");
        Row("repetitions of each measurement", rounds, "", "0");
        Text("the Rust library is there", Core.Use ? "yes" : "NO: every row below is C#");
        (string Name, bool Rust, bool OneHandle)[] ways = OperatingSystem.IsWindows()
            ? [("C#, each folder opened twice (as .NET lists)", false, false), ("C#, each folder opened once", false, true), ("Rust", true, true)]
            : [("C#", false, true), ("Rust", true, true)];
        long entries = 0;
        foreach (int threads in new[] { 1, 8 })
        {
            var times = ways.Select(_ => new List<double>()).ToArray();
            // One round more than counted: the first one warms the system's cache for all of them.
            for (int round = 0; round <= rounds; round++)
            {
                for (int w = 0; w < ways.Length; w++)
                {
                    string data = Path.Combine(Path.GetTempPath(), "oddexplorer-benchdata-" + Guid.NewGuid().ToString("N"));
                    Core.Allowed = ways[w].Rust;
                    Scanner.OneHandleListing = ways[w].OneHandle;
                    try
                    {
                        double seconds = Quiet(() =>
                        {
                            using SearchEngine engine = SearchEngine.Open(data, new EngineOptions { BackgroundRefresh = false, Watch = false, ScanThreads = threads });
                            engine.AddRoot(folder);
                            long start = Stopwatch.GetTimestamp();
                            engine.Start();
                            engine.WhenIdleAsync().GetAwaiter().GetResult();
                            double took = Stopwatch.GetElapsedTime(start).TotalSeconds;
                            EngineStatus status = engine.Status;
                            entries = status.Files + status.Folders;
                            return took;
                        });
                        if (round > 0) times[w].Add(seconds);
                    }
                    finally
                    {
                        Core.Allowed = true;
                        Scanner.OneHandleListing = true;
                        Remove(data);
                    }
                }
            }
            for (int w = 0; w < ways.Length; w++)
                Rounds($"first index, {threads} thread{(threads == 1 ? "" : "s")}: {ways[w].Name}", times[w], "s", "0.###");
        }
        // Where the time goes: the reading alone (what Rust found crosses the border and is thrown away), and the
        // reading with the index but without the engine around it (no saving, no events).
        if (Core.Use)
        {
            foreach (int threads in new[] { 1, 8 })
            {
                var alone = new List<double>();
                var both = new[] { new List<double>(), new List<double>() };
                var each = new[] { new List<double>(), new List<double>() };
                for (int round = 0; round <= rounds; round++)
                {
                    double seconds = Quiet(() =>
                    {
                        long start = Stopwatch.GetTimestamp();
                        long found = 0;
                        Core.Walk([folder], threads, !NameIndex.DefaultCaseSensitive, [], [], [], (_, _, _, listing) => found += listing.Entries.Count, default);
                        GC.KeepAlive(found);
                        return Stopwatch.GetElapsedTime(start).TotalSeconds;
                    });
                    if (round > 0) alone.Add(seconds);
                    for (int w = 0; w < 2; w++)
                    {
                        Core.Allowed = w == 1;
                        try
                        {
                            seconds = Quiet(() =>
                            {
                                var ix = new NameIndex(NameIndex.DefaultCaseSensitive);
                                int root = ix.AddRoot(folder);
                                long start = Stopwatch.GetTimestamp();
                                new Scanner(ix, new ExcludeList([], ix.CaseSensitive)).ScanRoot(root, folder, ScanMode.Full, threads, ThreadPriority.Normal, default);
                                return Stopwatch.GetElapsedTime(start).TotalSeconds;
                            });
                        }
                        finally
                        {
                            Core.Allowed = true;
                        }
                        if (round > 0) both[w].Add(seconds);
                    }
                    // One question for each folder, as the watcher and catching up ask: the same tree, read that way.
                    for (int w = 0; w < 2; w++)
                    {
                        Core.Allowed = w == 1;
                        try
                        {
                            seconds = Quiet(() =>
                            {
                                var ix = new NameIndex(NameIndex.DefaultCaseSensitive);
                                int root = ix.AddRoot(folder);
                                long start = Stopwatch.GetTimestamp();
                                new Scanner(ix, new ExcludeList([], ix.CaseSensitive)).Scan([(root, folder, true)], ScanMode.Shallow, threads, ThreadPriority.Normal, default);
                                return Stopwatch.GetElapsedTime(start).TotalSeconds;
                            });
                        }
                        finally
                        {
                            Core.Allowed = true;
                        }
                        if (round > 0) each[w].Add(seconds);
                    }
                }
                string with = $"{threads} thread{(threads == 1 ? "" : "s")}";
                Rounds($"reading alone, {with}: Rust, across the border, nothing kept", alone, "s", "0.###");
                Rounds($"reading into the index, nothing saved, {with}: C#", both[0], "s", "0.###");
                Rounds($"reading into the index, nothing saved, {with}: Rust", both[1], "s", "0.###");
                Rounds($"the same, one question for each folder, {with}: C#", each[0], "s", "0.###");
                Rounds($"the same, one question for each folder, {with}: Rust", each[1], "s", "0.###");
            }
        }
        Row("files and folders", entries, "", "N0");
        OthersRow();
    }

    /// <summary>
    /// Indexes the folder and then answers on the engine's pipe until a file "stop" appears in the data folder: the
    /// engine as the app runs it, for measuring `oddexplorer` from outside (compare-everything.ps1). Prints one line
    /// "ready files folders seconds" when everything is in.
    /// </summary>
    private static int SpeedServe(string folder)
    {
        string data = folder + "-data";
        Remove(data);
        using SearchEngine engine = SearchEngine.Open(data, new EngineOptions { BackgroundRefresh = false });
        engine.AddRoot(folder);
        double seconds = Seconds(() =>
        {
            engine.Start();
            engine.WhenIdleAsync().GetAwaiter().GetResult();
        });
        engine.StartPipeServer();
        EngineStatus status = engine.Status;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ready {status.Files} {status.Folders} {seconds:0.###}"));
        Console.Out.Flush();
        string stop = Path.Combine(data, "stop");
        while (!File.Exists(stop)) Thread.Sleep(200);
        engine.StopPipeServer();
        return 0;
    }

    /// <summary>The second process: from its own start to the first results out of the saved index, in milliseconds.</summary>
    private static int SpeedFirst(string folder)
    {
        string data = folder + "-data";
        using SearchEngine engine = SearchEngine.Open(data, new EngineOptions { BackgroundRefresh = false });
        engine.Start();
        var one = new SearchOptions { Count = 20 };
        long start = Stopwatch.GetTimestamp();
        int found = 0;
        while (found == 0 && Stopwatch.GetElapsedTime(start).TotalSeconds < 60)
        {
            found = engine.Search("report", one).Total;
            if (found == 0) Thread.Yield();
        }
        using Process me = Process.GetCurrentProcess();
        double ms = (DateTime.Now - me.StartTime).TotalMilliseconds;
        if (found == 0 || !engine.Status.LoadedFromDisk) return 1;
        Console.WriteLine(ms.ToString("0.###", CultureInfo.InvariantCulture));
        return 0;
    }
}
