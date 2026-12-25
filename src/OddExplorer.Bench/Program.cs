using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

/// <summary>
/// Measurements of the engine, to repeat on any machine:
///   speed names &lt;count&gt; [rounds]            the numbers of docs-internal/SPEED.md without a disk: each one repeated, the middle counts
///   speed tree &lt;count&gt; &lt;folder&gt; [rounds]    the numbers of SPEED.md with real made-up files (the tree stays until `clean`)
///   fold-table &lt;fold_table.rs&gt; &lt;FoldTable.cs&gt;  writes the one table by which Rust and C# fold names (see FoldTable.cs here)
///   speed make &lt;count&gt; &lt;folder&gt;            only makes the made-up files, for `speed walk` and core/engine/examples/walks.rs
///   speed walk &lt;folder&gt; [rounds]            reading folders in C# beside Rust, in turns, on the tree that `speed tree` made
///   speed index &lt;count&gt; [rounds] [file]     the index in C# beside the index in Rust on the same made-up entries (SpeedIndex.cs)
///   speed index-tree &lt;folder&gt; [rounds]      the same two on the tree that `speed make` made: reading it all in, and catching up
///   speed search &lt;count&gt; [rounds]           searching in C# beside searching in Rust on the same made-up names, in turns (SpeedSearch.cs)
///   speed serve &lt;folder&gt;                    indexes the tree and answers on the pipe until a file "stop" is in the data folder (compare-everything.ps1)
///   names &lt;count&gt;            made-up names straight into the index (no disk): search per typed letter, memory, save, load
///   tree &lt;count&gt; &lt;folder&gt;    made-up empty files in a folder under the temp folder: first index, restart, idle CPU, search
///   content &lt;documents&gt;      made-up text in both kinds of full-text table: size and speed (which tokenizer to use)
///   start &lt;folder&gt;           after `tree ... --keep`, in a new process: how long until the saved index answers, and until it caught up
///   scan &lt;folder&gt;            after `tree ... --keep`: listing the folder plainly against indexing it, with 1, 4 and 8 threads
///   clean &lt;folder&gt;           removes a folder that `tree` made, and its data folder
/// Prints a markdown table and writes the same numbers as JSON (--out file). Never touches real files: `tree` and
/// `clean` refuse any folder that is not an "oddexplorer-..." folder under the temp folder.
/// </summary>
internal static partial class Program
{
    private static readonly List<(string Name, string Value, string Unit)> s_rows = [];
    private static readonly Dictionary<string, object> s_json = new(StringComparer.Ordinal);

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var words = new List<string>();
            string? outFile = null;
            bool keep = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--out" && i + 1 < args.Length) outFile = args[++i];
                else if (args[i] == "--keep") keep = true;
                else words.Add(args[i]);
            }
            if (words.Count == 0) return Usage();
            string title;
            switch (words[0])
            {
                case "names" when words.Count == 2 && int.TryParse(words[1], out int count) && count is >= 1000 and <= 20_000_000:
                    title = $"names {count}";
                    Machine();
                    Names(count);
                    break;
                case "tree" when words.Count == 3 && int.TryParse(words[1], out int count) && count is >= 100 and <= 5_000_000:
                    title = $"tree {count}";
                    Machine();
                    Tree(count, SafeFolder(words[2]), keep);
                    break;
                case "content" when words.Count == 2 && int.TryParse(words[1], out int count) && count is >= 10 and <= 1_000_000:
                    title = $"content {count}";
                    Machine();
                    Content(count);
                    break;
                case "speed" when words.Count is 3 or 4 && words[1] == "names" && int.TryParse(words[2], out int count) && count is >= 1000 and <= 20_000_000:
                    title = $"speed names {count}";
                    Machine();
                    SpeedNames(count, RoundsOf(words, 3));
                    break;
                case "speed" when words.Count is 4 or 5 && words[1] == "tree" && int.TryParse(words[2], out int count) && count is >= 20_000 and <= 5_000_000:
                    title = $"speed tree {count}";
                    Machine();
                    SpeedTree(count, SafeFolder(words[3]), RoundsOf(words, 4));
                    break;
                case "speed" when words.Count == 4 && words[1] == "make" && int.TryParse(words[2], out int count) && count is >= 100 and <= 5_000_000:
                    if (Directory.Exists(SafeFolder(words[3]))) throw new ArgumentException("That folder is there already. `clean` it first.");
                    MakeTree(count, SafeFolder(words[3]));
                    Console.WriteLine("Made.");
                    return 0;
                case "speed" when words.Count is >= 3 and <= 5 && words[1] == "index" && int.TryParse(words[2], out int count) && count is >= 1000 and <= 20_000_000:
                {
                    title = $"speed index {count}";
                    Machine();
                    // The last word may be a file for the entries: in an oddexplorer-... folder under the temp folder, like every file this program writes.
                    string? entriesFile = words.Count > 3 && !int.TryParse(words[^1], out _) ? words[^1] : null;
                    if (entriesFile is not null) Directory.CreateDirectory(SafeFolder(Path.GetDirectoryName(Path.GetFullPath(entriesFile))!));
                    SpeedIndex(count, RoundsOf(words, 3), entriesFile);
                    break;
                }
                case "speed" when words.Count is 3 or 4 && words[1] == "search" && int.TryParse(words[2], out int count) && count is >= 1000 and <= 20_000_000:
                    title = $"speed search {count}";
                    Machine();
                    SpeedSearch(count, RoundsOf(words, 3));
                    break;
                case "speed" when words.Count is 3 or 4 && words[1] == "index-tree":
                    title = "speed index-tree";
                    Machine();
                    SpeedIndexTree(SafeFolder(words[2]), RoundsOf(words, 3));
                    break;
                case "speed" when words.Count is 3 or 4 && words[1] == "walk":
                    title = "speed walk";
                    Machine();
                    SpeedWalk(SafeFolder(words[2]), RoundsOf(words, 3));
                    break;
                case "temp" when words.Count == 1:
                    Console.Write(Path.GetTempPath()); // where `tree` and `speed tree` may make their folder, for scripts
                    return 0;
                case "speed" when words.Count == 3 && words[1] == "serve":
                    return SpeedServe(SafeFolder(words[2]));
                case "speed" when words.Count == 3 && words[1] == "first":
                    return SpeedFirst(SafeFolder(words[2]));
                case "start" when words.Count == 2:
                    title = "start";
                    Machine();
                    StartAgain(SafeFolder(words[1]));
                    break;
                case "scan" when words.Count == 2:
                    title = "scan";
                    Machine();
                    Scan(SafeFolder(words[1]));
                    break;
                case "fold-table" when words.Count == 3 && words[1].EndsWith("fold_table.rs", StringComparison.Ordinal) &&
                                       words[2].EndsWith("FoldTable.cs", StringComparison.Ordinal):
                    FoldTable(words[1], words[2]);
                    return 0;
                case "clean" when words.Count == 2:
                    Remove(SafeFolder(words[1]));
                    Remove(SafeFolder(words[1]) + "-data");
                    Console.WriteLine("Removed.");
                    return 0;
                default:
                    return Usage();
            }
            Print(title, outFile);
            return 0;
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private static int RoundsOf(List<string> words, int at) =>
        words.Count > at && int.TryParse(words[at], out int rounds) ? Math.Clamp(rounds, 1, 99) : 5;

    private static int Usage()
    {
        Console.Error.WriteLine("speed names <count> [rounds] | speed tree <count> <folder under temp, named oddexplorer-...> [rounds]   (the numbers of SPEED.md)");
        Console.Error.WriteLine("names <count> | tree <count> <folder under temp, named oddexplorer-...> [--keep] | start <folder> | scan <folder> | content <documents> | clean <folder>   [--out file.json]");
        return 2;
    }

    // The one rule that keeps this program away from real files.
    private static string SafeFolder(string folder)
    {
        string full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        StringComparison comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!string.Equals(Path.GetDirectoryName(full), temp, comparison) || !Path.GetFileName(full).StartsWith("oddexplorer-", StringComparison.Ordinal))
            throw new ArgumentException($"Only a folder directly in {temp} whose name starts with oddexplorer- is used, not {full}");
        return full;
    }

    private static void Remove(string folder)
    {
        for (int attempt = 0; attempt < 5 && Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, true); }
            catch (IOException) { Thread.Sleep(300); }
            catch (UnauthorizedAccessException) { Thread.Sleep(300); }
        }
    }

    // ---- output ----

    private static void Row(string name, double value, string unit, string format = "0.##")
    {
        s_rows.Add((name, value.ToString(format, CultureInfo.InvariantCulture), unit));
        s_json[name] = Math.Round(value, 3);
    }

    private static void Text(string name, string value)
    {
        s_rows.Add((name, value, ""));
        s_json[name] = value;
    }

    private static void Machine()
    {
        using Process me = Process.GetCurrentProcess();
        Text("machine", $"{Environment.ProcessorCount} logical processors, {RuntimeInformation.OSArchitecture}, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1L << 30)} GB RAM");
        if (Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") is { Length: > 0 } cpu) Text("processor", cpu);
        Text("system", RuntimeInformation.OSDescription);
        Text("runtime", RuntimeInformation.FrameworkDescription);
        string priority;
        try { priority = me.PriorityClass.ToString(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { priority = "unknown"; }
        Text("process priority", priority);
#if DEBUG
        Text("build", "DEBUG (numbers mean nothing: use -c Release)");
#else
        Text("build", "Release");
#endif
    }

    private static void Print(string title, string? outFile)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### {title}").AppendLine().AppendLine("| measurement | value | unit |").AppendLine("|---|---:|---|");
        foreach ((string name, string value, string unit) in s_rows) sb.AppendLine($"| {name} | {value} | {unit} |");
        Console.WriteLine(sb.ToString());
        outFile ??= Path.Combine(Path.GetTempPath(), "oddexplorer-bench-" + title.Replace(' ', '-') + ".json");
        File.WriteAllText(outFile, JsonSerializer.Serialize(s_json, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("JSON: " + outFile);
    }

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1 < 0 ? 0 : (int)Math.Ceiling(p * sorted.Count) - 1)];

    // ---- made-up names ----

    private static readonly string[] s_words =
        ("report invoice budget summary notes meeting project plan draft final review contract letter resume photo holiday family birthday wedding " +
         "summer winter beach mountain city garden kitchen house car travel ticket receipt tax bank statement insurance medical school homework thesis " +
         "paper slides presentation chart data export import backup archive config settings readme license changelog index main app server client " +
         "utils helper model view controller service manager handler parser reader writer test spec mock sample demo example template layout style " +
         "theme icon logo banner cover screenshot scan copy new old temp cache log error debug build release setup install update patch music song " +
         "album video movie episode trailer podcast recording interview lecture tutorial guide manual handbook recipe list todo journal diary map").Split(' ');

    private static readonly string[] s_folders =
        ("Documents Pictures Music Videos Downloads Desktop Projects Work Personal Archive Backup src bin obj lib include tests docs assets images " +
         "node_modules packages dist build out target vendor scripts tools config data cache logs tmp 2019 2020 2021 2022 2023 2024 2025 January " +
         "February March April Camera Screenshots Invoices Taxes School Travel Recipes Books Games Fonts Templates Clients .git .vscode").Split(' ');

    private static string Cap(string w) => char.ToUpperInvariant(w[0]) + w[1..];

    private static string MakeName(Random r)
    {
        string W() => s_words[r.Next(s_words.Length)];
        switch (r.Next(100))
        {
            case < 12: return $"IMG_{r.Next(10000):0000}.jpg";
            case < 16: return $"DSC{r.Next(100000):00000}.JPG";
            case < 20: return $"Screenshot {2019 + r.Next(7)}-{1 + r.Next(12):00}-{1 + r.Next(28):00} at {r.Next(24):00}.{r.Next(60):00}.{r.Next(60):00}.png";
            case < 30: return $"{W()}{Cap(W())}.{Pick(r, "cs", "js", "ts", "py", "h", "cpp", "java", "go", "rs")}";
            case < 38: return $"{W()}.{Pick(r, "json", "xml", "yml", "md", "txt", "css", "html", "map", "d.ts")}";
            case < 42: return Pick(r, "index.js", "package.json", "README.md", "LICENSE", ".gitignore", "main.cs", "Makefile", "__init__.py", "tsconfig.json", "thumbs.db");
            case < 54: return $"{Cap(W())} {W()} {2015 + r.Next(11)}.{Pick(r, "pdf", "docx", "xlsx", "pptx", "odt")}";
            case < 60: return $"{W()}-{W()}-v{1 + r.Next(9)}.{Pick(r, "pdf", "docx", "zip", "txt")}";
            case < 66: return $"{Cap(W())} - {Cap(W())} {Cap(W())}.{Pick(r, "mp3", "flac", "m4a")}";
            case < 69: return $"{Cap(W())}.{Cap(W())}.S{1 + r.Next(9):00}E{1 + r.Next(24):00}.1080p.mkv";
            case < 80: return $"{r.Next():x8}{r.Next():x8}.{Pick(r, "dat", "tmp", "bin", "cache", "o", "pyc")}";
            case < 88: return $"{W()}.{Pick(r, "dll", "exe", "so", "lib", "pdb", "jar")}";
            case < 94: return $"{W()}_{W()}_{r.Next(1000)}.{Pick(r, "png", "svg", "gif", "webp")}";
            case < 97: return $"{Cap(W())} {Cap(W())} {Cap(W())} ({1 + r.Next(5)}).{Pick(r, "pdf", "epub", "zip")}";
            default: return $"Grüße {W()} café {r.Next(100)}.txt";
        }
    }

    private static string Pick(Random r, params string[] options) => options[r.Next(options.Length)];

    /// <summary>A tree like a real disk: about one folder per twelve files, a few very full folders, depth up to twelve.</summary>
    internal static NameIndex MakeIndex(int count, int seed = 12345)
    {
        var r = new Random(seed);
        var ix = new NameIndex(NameIndex.DefaultCaseSensitive, count + count / 10);
        string rootPath = OperatingSystem.IsWindows() ? @"X:\made-up" : "/made-up";
        int root = ix.AddRoot(rootPath);
        var folders = new List<(int Id, int Depth)> { (root, 0) };
        var used = new HashSet<(int, string)>();
        long day = TimeSpan.TicksPerDay, now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        int made = 0, folderTarget = Math.Max(8, count / 13);
        while (made < count)
        {
            bool folder = folders.Count < folderTarget && r.Next(13) == 0;
            // Mostly recent folders (deep trees), sometimes any (wide ones).
            (int parent, int depth) = r.Next(4) == 0 ? folders[r.Next(folders.Count)] : folders[Math.Max(0, folders.Count - 1 - r.Next(Math.Min(folders.Count, 400)))];
            long mtime = now - (long)(Math.Pow(r.NextDouble(), 3) * 3000) * day;
            if (folder)
            {
                if (depth >= 12) continue;
                string name = r.Next(3) == 0 ? s_words[r.Next(s_words.Length)] + (r.Next(4) == 0 ? "-" + r.Next(100) : "") : s_folders[r.Next(s_folders.Length)];
                if (!used.Add((parent, name))) continue;
                int id = ix.Add(parent, name, 0, mtime, (ushort)(F.Folder | F.Listed));
                folders.Add((id, depth + 1));
            }
            else
            {
                string name = MakeName(r);
                if (!used.Add((parent, name))) continue;
                long size = (long)(Math.Pow(r.NextDouble(), 6) * 2_000_000_000) + r.Next(4096);
                ix.Add(parent, name, size, mtime, 0);
            }
            made++;
        }
        ix.TrimExcess();
        return ix;
    }

    private static readonly string[] s_typed =
        ["report", "invoice 2023", "img_20", "readme", "package.json", "holiday photo", "budget", "screenshot 2024", "main.cs", "index", "tax statement",
         "meeting notes", "s01e02", "backup", "grüße", "thumbs", "wedding", "config.yml", "draft final", "music"];

    private static readonly (string Label, string[] Queries)[] s_kinds =
    [
        ("1 letter", ["a", "r", "s", "e", "m", "i", "p", "t"]),
        ("3 letters", ["rep", "inv", "img", "pho", "doc", "bud", "mai", "scr"]),
        ("one word", ["report", "invoice", "screenshot", "holiday", "budget", "readme", "wedding", "config"]),
        ("two words", ["report 2024", "holiday photo", "tax statement", "meeting notes", "draft final", "budget summary", "img jpg", "main cs"]),
        ("typo", ["reprot", "invocie", "screnshot", "hloiday", "bugdet", "weding", "recipt", "sumary"]),
        ("filter only", ["kind:picture", "ext:pdf", "size:>100mb", "date:week", "kind:video size:>1gb", "ext:cs", "kind:folder", "date:2024"]),
        ("word and filter", ["report ext:pdf", "photo kind:picture", "budget size:>1mb", "notes date:year", "main ext:cs", "holiday kind:picture", "tax ext:xlsx", "song kind:audio"]),
        ("path", ["src/main", "docs/", "in:Documents report", "path:projects readme", "2024/invoice", "node_modules index", "work/budget", "in:src utils"]),
        ("wildcard", ["*.pdf", "img_*.jpg", "report*2024*", "*.d.ts", "s??e??*", "*budget*", "read*.md", "*.tmp"]),
        ("no hits", ["qzxjkvw", "zzzzqqqq", "xjqzvkw kqz", "nothinglikethis", "qqqqqq", "wxyzwxyz", "vvkkjjqq", "zqzqzqzq"]),
    ];

    private static void MeasureSearches(Func<string, SearchResults> search)
    {
        // Warm up: code paths compiled, pools touched.
        foreach ((string _, string[] queries) in s_kinds)
            foreach (string q in queries) search(q);
        foreach (string q in s_typed)
            for (int n = 1; n <= q.Length; n++) search(q[..n]);

        // Typing: every prefix of every text is one key press and one search.
        var typed = new List<double>();
        int gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2);
        TimeSpan paused = GC.GetTotalPauseDuration();
        long allocated = GC.GetTotalAllocatedBytes();
        var byLength = new SortedDictionary<int, List<double>>();
        for (int round = 0; round < 6; round++)
        {
            foreach (string q in s_typed)
            {
                for (int n = 1; n <= q.Length; n++)
                {
                    long start = Stopwatch.GetTimestamp();
                    SearchResults results = search(q[..n]);
                    double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    GC.KeepAlive(results.Rows);
                    typed.Add(ms);
                    int bucket = Math.Min(n, 4);
                    if (!byLength.TryGetValue(bucket, out List<double>? list)) byLength[bucket] = list = [];
                    list.Add(ms);
                }
            }
        }
        Row("typing: memory handed out per search", (GC.GetTotalAllocatedBytes() - allocated) / 1024.0 / typed.Count, "KB", "0");
        Text("typing: garbage collections (all / full)", $"{GC.CollectionCount(0) - gen0} / {GC.CollectionCount(2) - gen2}");
        Row("typing: all garbage collection pauses together", (GC.GetTotalPauseDuration() - paused).TotalMilliseconds, "ms", "0.#");
        typed.Sort();
        Row("typing: searches measured", typed.Count, "", "0");
        Row("typing: median per key", Percentile(typed, 0.5), "ms");
        Row("typing: 95th percentile per key", Percentile(typed, 0.95), "ms");
        Row("typing: 99th percentile per key", Percentile(typed, 0.99), "ms");
        Row("typing: slowest key", typed[^1], "ms");
        foreach ((int length, List<double> list) in byLength)
        {
            list.Sort();
            Row($"typing: {(length == 4 ? "4 or more letters" : length + (length == 1 ? " letter" : " letters"))}, median / 95th", Percentile(list, 0.5), "ms");
            s_rows[^1] = (s_rows[^1].Name, s_rows[^1].Value + " / " + Percentile(list, 0.95).ToString("0.##", CultureInfo.InvariantCulture), "ms");
            s_json[$"typing p95 length {length}"] = Math.Round(Percentile(list, 0.95), 3);
        }

        foreach ((string label, string[] queries) in s_kinds)
        {
            var times = new List<double>();
            long hits = 0;
            for (int round = 0; round < 12; round++)
            {
                foreach (string q in queries)
                {
                    long start = Stopwatch.GetTimestamp();
                    SearchResults results = search(q);
                    times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    if (round == 0) hits += results.Total;
                }
            }
            times.Sort();
            Row($"{label}: median / 95th", Percentile(times, 0.5), "ms");
            s_rows[^1] = (s_rows[^1].Name, s_rows[^1].Value + " / " + Percentile(times, 0.95).ToString("0.##", CultureInfo.InvariantCulture) +
                                           $"  ({hits / queries.Length:N0} hits on average)", "ms");
            s_json[$"{label} p95"] = Math.Round(Percentile(times, 0.95), 3);
        }
    }

    private static void Names(int count)
    {
        long before = GC.GetTotalMemory(true);
        long start = Stopwatch.GetTimestamp();
        NameIndex ix = MakeIndex(count);
        double buildSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        long after = GC.GetTotalMemory(true);
        int threads = Math.Clamp(Environment.ProcessorCount, 1, 8);
        Row("entries (files and folders)", ix.Live, "", "N0");
        Row("folders", ix.FolderCount, "", "N0");
        Row("filling the index (made-up names, one thread)", buildSeconds, "s");
        Row("index memory per entry (its arrays)", (double)ix.MemoryBytes / ix.Live, "bytes", "0.0");
        Row("index memory per entry (managed heap growth)", (double)(after - before) / ix.Live, "bytes", "0.0");
        Row("index memory", ix.MemoryBytes / 1048576.0, "MB", "0.0");
        Row("search threads", threads, "", "0");

        var env = new SearchEnvironment { Threads = threads };
        var options = new SearchOptions { Count = 50 };
        MeasureSearches(q => Searcher.Run(ix, QueryParser.Parse(q), options, env, default));

        // Sorting by something else than relevance, and a far scroll in a big result.
        foreach (SortBy sort in new[] { SortBy.Name, SortBy.Path, SortBy.Size, SortBy.Modified })
        {
            foreach (bool descending in new[] { false, true })
            {
                var sorts = new List<double>();
                for (int round = 0; round < 5; round++)
                {
                    start = Stopwatch.GetTimestamp();
                    Searcher.Run(ix, QueryParser.Parse("e"), new SearchOptions { Count = 50, Sort = sort, Descending = descending }, env, default);
                    sorts.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
                sorts.Sort();
                Row($"1 letter sorted by {sort.ToString().ToLowerInvariant()}{(descending ? ", turned around" : "")}: median / worst", Percentile(sorts, 0.5), "ms");
                s_rows[^1] = (s_rows[^1].Name, s_rows[^1].Value + " / " + sorts[^1].ToString("0.##", CultureInfo.InvariantCulture), "ms");
            }
        }
        SearchResults big = Searcher.Run(ix, QueryParser.Parse("e"), options, env, default);
        start = Stopwatch.GetTimestamp();
        big.GetRows(big.Total / 2, 50);
        Row($"scrolling to the middle of {big.Total:N0} results (once)", Stopwatch.GetElapsedTime(start).TotalMilliseconds, "ms");

        // Saving and loading, in a made-up folder of our own.
        string folder = Path.Combine(Path.GetTempPath(), "oddexplorer-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "index.odx");
            start = Stopwatch.GetTimestamp();
            IndexFile.Save(ix, file, new Dictionary<string, string>());
            Row("saving", Stopwatch.GetElapsedTime(start).TotalMilliseconds, "ms", "0");
            long bytes = new FileInfo(file).Length;
            Row("saved file", bytes / 1048576.0, "MB", "0.0");
            Row("saved file per entry", (double)bytes / ix.Live, "bytes", "0.0");
            var loads = new List<double>();
            for (int i = 0; i < 7; i++)
            {
                var fresh = new NameIndex(ix.CaseSensitive);
                start = Stopwatch.GetTimestamp();
                bool ok = IndexFile.TryLoad(fresh, file, out _);
                loads.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                if (!ok || fresh.Live != ix.Live) throw new InvalidOperationException("The saved index did not load.");
            }
            Row("loading (first time, file just written so in the system's cache)", loads[0], "ms", "0");
            loads.Sort();
            Row("loading (median of 7, checksums verified)", Percentile(loads, 0.5), "ms", "0");
        }
        finally
        {
            Remove(folder);
        }
        GC.KeepAlive(ix);
    }

    // ---- real (empty) files ----

    private static void Tree(int count, string folder, bool keep)
    {
        string data = folder + "-data";
        Remove(data);
        try
        {
            long start = Stopwatch.GetTimestamp();
            int existing = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count() : 0;
            if (existing == 0)
            {
                MakeTree(count, folder);
                Row("making the files", Stopwatch.GetElapsedTime(start).TotalSeconds, "s", "0.0");
            }
            else Text("files", $"{existing:N0} were there already and are used as they are");

            using Process me = Process.GetCurrentProcess();
            var options = new EngineOptions { BackgroundRefresh = false };
            using (SearchEngine engine = SearchEngine.Open(data, options))
            {
                engine.AddRoot(folder);
                start = Stopwatch.GetTimestamp();
                engine.Start();
                engine.WhenIdleAsync().GetAwaiter().GetResult();
                double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
                EngineStatus status = engine.Status;
                Row("files", status.Files, "", "N0");
                Row("folders", status.Folders, "", "N0");
                Row("first index (no saved index, includes saving)", seconds, "s");
                Row("first index speed", (status.Files + status.Folders) / seconds, "entries/s", "N0");
                Row("index memory per entry", (double)engine.Index.MemoryBytes / Math.Max(1, engine.Index.Live), "bytes", "0.0");
                me.Refresh();
                Row("process memory (working set, whole benchmark process)", me.WorkingSet64 / 1048576.0, "MB", "0");
                Row("saved file", new FileInfo(Path.Combine(data, "index.odx")).Length / 1048576.0, "MB", "0.0");

                var search = new SearchOptions { Count = 50 };
                MeasureSearches(q => engine.Search(q, search));

                // Nothing happens for twenty seconds: how much processor time did watching cost?
                GC.Collect();
                Thread.Sleep(1500);
                me.Refresh();
                TimeSpan cpu = me.TotalProcessorTime;
                Thread.Sleep(20_000);
                me.Refresh();
                double used = (me.TotalProcessorTime - cpu).TotalMilliseconds;
                Row("idle for 20 s while watching: processor time used", used, "ms", "0.#");
                Row("idle: share of one processor", used / 20_000 * 100, "%", "0.###");

                // One change while it runs.
                string probe = Path.Combine(folder, "a new file that was not there.txt");
                start = Stopwatch.GetTimestamp();
                File.WriteAllText(probe, "");
                while (engine.Search("\"a new file that was not there\"").Total == 0 && Stopwatch.GetElapsedTime(start).TotalSeconds < 30) Thread.Sleep(5);
                Row("a new file shows up in results after", Stopwatch.GetElapsedTime(start).TotalMilliseconds, "ms", "0");
                File.Delete(probe);
                engine.WhenIdleAsync().GetAwaiter().GetResult();
            }

            // Start again from what was saved.
            using (SearchEngine engine = SearchEngine.Open(data, options))
            {
                start = Stopwatch.GetTimestamp();
                engine.Start();
                while (engine.Status.Files == 0 && Stopwatch.GetElapsedTime(start).TotalSeconds < 60) Thread.Sleep(1);
                Row("restart: saved index loaded and searchable after", Stopwatch.GetElapsedTime(start).TotalMilliseconds, "ms", "0");
                engine.WhenIdleAsync().GetAwaiter().GetResult();
                Row("restart: caught up with the disk after", Stopwatch.GetElapsedTime(start).TotalSeconds, "s");
                Text("restart: loaded from disk", engine.Status.LoadedFromDisk ? "yes" : "NO");
            }
        }
        finally
        {
            if (!keep)
            {
                Remove(data);
                Remove(folder);
            }
        }
    }

    // A new process, like the app after a reboot: nothing compiled yet, the saved index on disk.
    private static void StartAgain(string folder)
    {
        string data = folder + "-data";
        if (!File.Exists(Path.Combine(data, "index.odx"))) throw new ArgumentException("Run `tree <count> <folder> --keep` first.");
        using Process me = Process.GetCurrentProcess();
        foreach (bool reread in new[] { false, true })
        {
            long start = Stopwatch.GetTimestamp();
            using SearchEngine engine = SearchEngine.Open(data, new EngineOptions { BackgroundRefresh = reread });
            engine.Start();
            int found = 0;
            while (Stopwatch.GetElapsedTime(start).TotalSeconds < 60)
            {
                found = engine.Search("report", new SearchOptions { Count = 50 }).Total;
                if (found > 0) break;
                Thread.Yield();
            }
            string label = reread ? "second start, with the background reread of sizes" : "first start in this process";
            Row($"{label}: first results after", Stopwatch.GetElapsedTime(start).TotalMilliseconds, "ms", "0");
            TimeSpan cpu = me.TotalProcessorTime;
            engine.WhenIdleAsync().GetAwaiter().GetResult();
            me.Refresh();
            Row($"{label}: all work done after", Stopwatch.GetElapsedTime(start).TotalSeconds, "s");
            Row($"{label}: processor time for that work", (me.TotalProcessorTime - cpu).TotalMilliseconds, "ms", "0");
            EngineStatus status = engine.Status;
            Row($"{label}: files", status.Files, "", "N0");
            Text($"{label}: loaded from disk", status.LoadedFromDisk ? "yes" : "NO");
        }
    }

    private static void Scan(string folder)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException("Run `tree <count> <folder> --keep` first.");
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
        for (int round = 0; round < 2; round++)
        {
            long start = Stopwatch.GetTimestamp();
            long entries = 0, bytes = 0;
            foreach (FileSystemInfo info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
            {
                entries++;
                if (info is FileInfo file) bytes += file.Length;
            }
            double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
            Row($"plain listing with .NET, one thread, run {round + 1}", entries / seconds, "entries/s", "N0");
            GC.KeepAlive(bytes);
        }
        // Twice, in turns, so that a machine that gets busier or quieter in between does not decide the comparison.
        foreach ((int threads, bool oneHandle) in new[] { (1, false), (1, true), (8, false), (8, true), (4, true), (1, false), (1, true), (8, false), (8, true) })
        {
            string data = Path.Combine(Path.GetTempPath(), "oddexplorer-benchdata-" + Guid.NewGuid().ToString("N"));
            Scanner.OneHandleListing = oneHandle;
            try
            {
                using SearchEngine engine = SearchEngine.Open(data, new EngineOptions { BackgroundRefresh = false, Watch = false, ScanThreads = threads });
                engine.AddRoot(folder);
                long start = Stopwatch.GetTimestamp();
                engine.Start();
                engine.WhenIdleAsync().GetAwaiter().GetResult();
                double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
                EngineStatus status = engine.Status;
                string way = !OperatingSystem.IsWindows() ? "" : oneHandle ? ", each folder opened once" : ", each folder opened twice (.NET listing)";
                Row($"first index, {threads} thread{(threads == 1 ? "" : "s")}, not watching{way}", (status.Files + status.Folders) / seconds, "entries/s", "N0");
            }
            finally
            {
                Scanner.OneHandleListing = true;
                Remove(data);
            }
        }
    }

    private static void MakeTree(int count, string folder)
    {
        // About fifty files per folder, three levels deep, names like on a real disk.
        int perFolder = 50, folders = Math.Max(1, count / perFolder);
        Parallel.For(0, folders, new ParallelOptions { MaxDegreeOfParallelism = 4 }, f =>
        {
            var r = new Random(1000 + f);
            string path = Path.Combine(folder, s_folders[f % s_folders.Length] + "-" + f % 97, s_words[f / 97 % s_words.Length] + "-" + f / 97, "d" + f);
            Directory.CreateDirectory(path);
            int files = f == folders - 1 ? count - perFolder * (folders - 1) : perFolder;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files; i++)
            {
                string name = MakeName(r);
                if (!used.Add(name)) name = i + " " + name;
                File.WriteAllBytes(Path.Combine(path, name), []);
            }
        });
    }

    // ---- text inside files: which tokenizer ----

    private static void Content(int documents)
    {
        string folder = Path.Combine(Path.GetTempPath(), "oddexplorer-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            long chars = 0;
            foreach (bool trigram in new[] { true, false })
            {
                string label = trigram ? "trigram" : "unicode61";
                var r = new Random(99);
                using ContentIndex index = ContentIndex.Open(Path.Combine(folder, label + ".db"), trigram)!;
                var sb = new StringBuilder();
                chars = 0;
                long start = Stopwatch.GetTimestamp();
                for (int d = 0; d < documents; d++)
                {
                    sb.Clear();
                    int words = 200 + r.Next(1200); // one to eight thousand characters, like notes, mails and source files
                    for (int w = 0; w < words; w++)
                    {
                        string word = s_words[(int)(Math.Pow(r.NextDouble(), 2) * s_words.Length)];
                        sb.Append(r.Next(12) == 0 ? Cap(word) : word).Append(r.Next(15) == 0 ? ".\n" : r.Next(40) == 0 ? " " + r.Next(100000) + " " : " ");
                    }
                    chars += sb.Length;
                    index.Put(Path.Combine(folder, "doc" + d + ".txt"), sb.Length, d, sb.ToString());
                    if (d % 64 == 63) index.Commit();
                }
                index.Commit();
                index.Checkpoint();
                double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
                if (trigram)
                {
                    Row("documents", documents, "", "N0");
                    Row("text", chars / 1048576.0, "MB", "0.0");
                }
                Row($"{label}: database size", index.DatabaseBytes / 1048576.0, "MB", "0.0");
                Row($"{label}: database size / text size", (double)index.DatabaseBytes / chars, "x", "0.00");
                Row($"{label}: indexing", chars / 1048576.0 / seconds, "MB/s", "0.0");
                foreach (string q in new[] { "budget", "wedding recipe", "tutor", "ecip", "handbook 4711" })
                {
                    var times = new List<double>();
                    int hits = 0;
                    for (int i = 0; i < 9; i++)
                    {
                        start = Stopwatch.GetTimestamp();
                        hits = index.Search(q).Paths?.Count ?? 0;
                        times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    }
                    times.Sort();
                    Row($"{label}: \"{q}\" ({hits:N0} files)", Percentile(times, 0.5), "ms");
                }
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Remove(folder);
        }
    }
}
