namespace OddExplorer.Engine.Tests;

/// <summary>
/// Searching and ranking in Rust (core/engine/src/search.rs) beside the search in C# (Searcher.cs): the same made-up
/// names in both indexes, the same questions, and the answers have to be the same: how many, which rows, in which
/// order, with the same letters marked.
/// </summary>
[Collection(ReadingFoldersTests.OneWay)]
public class SearchInRustTests
{
    private static readonly DateTime s_now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

    private static readonly string s_root = OperatingSystem.IsWindows() ? @"C:\made up\Root Folder" : "/made up/Root Folder";

    private static readonly string[] s_words =
    [
        "report", "Report", "REPORT final", "annual report", "reporting", "Invoice 2026-03", "Invoice 2026-02", "invoice", "Rechnung", "Résumé",
        "resume", "photo", "IMG_2041", "IMG_2014", "notes", "README", "readme", "файл", "Файл отчёт", "документ", "κείμενο", "ΚΕΊΜΕΝΟ",
        "日本語のファイル", "がっこう", "한글", "budget", "Setup", "myFileName", "camelCaseWord", "snake_case_word", "kebab-case-word", "file2name",
        "x", "a b c", "ÄÖÜ straße", "İstanbul", "👍 ok", "documentation", "dokumentation", "holiday pictures", "my docs", "e\u0301 in two parts",
        "report.final", ".hidden report", "trailing ", "report(1)", "report[2]", "2026", "20260", "The Quick Brown Fox",
    ];

    private static readonly string[] s_extensions =
        [".txt", ".pdf", ".PDF", ".jpg", ".PNG", ".mp4", ".mp3", ".zip", ".cs", ".exe", ".lnk", ".app", ".desktop", "", "", ".tar.gz", ".unknownkind", ".Ёж"];

    private static readonly string[] s_folders =
        ["docs", "Documents", "my docs", "src", "node_modules", "Pictures", "pictures 2026", "work", "Work Reports", "архив", "写真", "a", "deep", "Programs.app", "re"];

    /// <summary>The same entries in both indexes, made the same way, so that every entry has the same number in both.</summary>
    private static (NameIndex Csharp, CoreIndex Rust, List<string> Folders) MadeUp(int files, bool caseSensitive)
    {
        var random = new Random(20261225);
        var csharp = new NameIndex(caseSensitive);
        CoreIndex rust = CoreIndex.New(caseSensitive);
        var changes = new CoreIndex.Changes().AddRoot(s_root);
        var folders = new List<(int Id, string Path, int Depth)> { (csharp.AddRoot(s_root), s_root, 0) };
        void Flush()
        {
            if (changes.Count == 0) return;
            rust.Do(changes);
            changes = new CoreIndex.Changes();
        }
        int Add(int parent, string name, long size, long time, ushort flags)
        {
            changes.Add(parent, name, size, time, flags);
            if (changes.Count >= 20_000) Flush();
            return csharp.Add(parent, name, size, time, flags);
        }
        for (int i = 0; i < files / 25; i++)
        {
            (int parent, string path, int depth) = folders[random.Next(Math.Max(1, folders.Count / (1 + random.Next(4))))];
            if (depth > 9) continue;
            string name = s_folders[random.Next(s_folders.Length)] + (random.Next(3) == 0 ? "" : " " + random.Next(60));
            if (csharp.Find(parent, name) >= 0) continue;
            ushort flags = (ushort)(F.Folder | F.Listed | (random.Next(40) == 0 ? F.Hidden : 0));
            folders.Add((Add(parent, name, 0, s_now.AddDays(-random.Next(900)).Ticks, flags), Path.Join(path, name), depth + 1));
        }
        for (int i = 0; i < files; i++)
        {
            (int parent, _, _) = folders[random.Next(folders.Count)];
            string word = s_words[random.Next(s_words.Length)];
            string name = random.Next(4) switch
            {
                0 => word,
                1 => word + " " + random.Next(3000),
                2 => random.Next(100) + " " + word,
                _ => word + "_" + s_words[random.Next(s_words.Length)],
            } + s_extensions[random.Next(s_extensions.Length)];
            if (csharp.Find(parent, name) >= 0) continue;
            long size = random.Next(6) switch { 0 => 0, 1 => random.Next(1000), 2 => random.Next(20_000_000), 3 => 3L * 1024 * 1024 * 1024, _ => random.Next(100_000) };
            // Minutes, hours, weeks, months and years ago, and some with no time at all.
            long time = random.Next(8) switch
            {
                0 => 0,
                1 => s_now.AddMinutes(-random.Next(600)).Ticks,
                2 => s_now.AddDays(-random.Next(6)).Ticks,
                3 => s_now.AddDays(-random.Next(30)).Ticks,
                4 => s_now.AddDays(-random.Next(360)).Ticks,
                _ => s_now.AddDays(-random.Next(4000)).Ticks,
            };
            ushort flags = (ushort)((random.Next(30) == 0 ? F.Hidden : 0) | (random.Next(50) == 0 ? F.System : 0) | (random.Next(60) == 0 ? F.Cloud : 0) |
                                    (random.Next(70) == 0 ? F.Link : 0));
            Add(parent, name, size, time, flags);
        }
        Flush();
        CoreIndex.Facts facts = rust.Now();
        Assert.Equal((csharp.Count, csharp.Live, csharp.FolderCount), (facts.Count, facts.Live, facts.Folders));
        return (csharp, rust, [.. folders.Select(folder => folder.Path)]);
    }

    private static string Line(SearchRow row) =>
        $"{row.Path} | {row.Size} | {row.ModifiedUtc.Ticks} | {row.Flags} | {row.Kind} | {string.Join(' ', row.NameMatches.Select(m => $"{m.Start}+{m.Length}"))}";

    /// <summary>One question, asked of both, in every order: the answers must be the same.</summary>
    private static int Same(NameIndex csharp, CoreIndex rust, SearchQuery question, int first = 0, int count = 60, bool typos = true,
        UsageBoosts? boosts = null, (long Version, List<(int At, int Points)> Chosen)? usage = null, List<string>? holding = null,
        SortBy[]? sorts = null, int threads = 4)
    {
        ParsedQuery parsed = QueryParser.Parse(question, s_now.ToLocalTime());
        int total = 0;
        foreach (SortBy sort in sorts ?? [SortBy.Relevance, SortBy.Name, SortBy.Path, SortBy.Size, SortBy.Modified])
        {
            // "The best first" is the same list the other way round too: that is only asked where every order is.
            foreach (bool descending in sort == SortBy.Relevance && sorts is not null ? [false] : new[] { false, true })
            {
                var options = new SearchOptions { Sort = sort, Descending = descending, First = first, Count = count, Typos = typos };
                var env = new SearchEnvironment
                {
                    Threads = threads,
                    UtcNow = s_now,
                    Usage = boosts is null ? null : _ => boosts,
                    Content = holding is null ? null : _ => (holding, ResultNotice.None),
                };
                SearchResults old = Searcher.Run(csharp, parsed, options, env, default);
                CoreIndex.Found found = rust.Search(parsed, options, threads, s_now, parsed.Content is null ? null : holding,
                    impossible: parsed.Content is not null && holding is null, keep: 200, usage: usage?.Version ?? -1, chosen: usage?.Chosen);
                string what = $"\"{question.Text}\" by {sort}{(descending ? " backwards" : "")} from {first}";
                Assert.True((old.Total, old.ExactCount, old.UsedTypos) == (found.Total, found.Exact, found.UsedTypos),
                    $"{what}: C# found {old.Total} ({old.ExactCount} as typed, typos {old.UsedTypos}), Rust {found.Total} ({found.Exact}, {found.UsedTypos})");
                List<string> oldRows = [.. old.Rows.Select(Line)], rows = [.. found.Rows.Select(Line)];
                for (int i = 0; i < Math.Min(oldRows.Count, rows.Count); i++)
                    Assert.True(oldRows[i] == rows[i], $"{what}, row {first + i}:\nC#:   {oldRows[i]}\nRust: {rows[i]}");
                Assert.Equal(oldRows.Count, rows.Count);
                // The numbers of the best are those of the rows, and asking for rows by number gives them again.
                Assert.Equal(Math.Min(found.Total, Math.Max(200, first + count)), found.Best.Length);
                int[] shown = [.. found.Best.Skip(first).Take(count)];
                Assert.Equal(rows, rust.Show(found.Epoch, shown, CoreIndex.Needles(parsed)).Select(Line));
                total = found.Total;
            }
        }
        return total;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_same_questions_give_the_same_rows_in_the_same_order(bool caseSensitive)
    {
        (NameIndex csharp, CoreIndex rust, List<string> folders) = MadeUp(30_000, caseSensitive);
        using CoreIndex closing = rust;
        string aFolder = folders[folders.Count / 3], deepFolder = folders.OrderByDescending(folder => folder.Length).First();
        string[] questions =
        [
            // words, capitals, accents, other alphabets
            "report", "REPORT", "Report final", "final report", "annual", "rechnung", "resume", "résumé", "RÉSUMÉ", "файл", "ФАЙЛ", "отчет", "κειμενο", "Κείμενο",
            "日本", "ファイル", "がっこう", "한글", "strasse", "straße", "istanbul", "👍", "e in two", "é in",
            // typing mistakes: letters may be wrong, digits never
            "repotr", "reprot", "raport", "reportt", "rport", "documantation", "dokumantasion", "inovice", "invoice 2026-03", "invoice 2026-04", "invioce 2026-02",
            "IMG_2041", "img_2401", "img 2014", "фаил", "докумнет", "κειμνεο", "holyday pictures", "redame", "x", "xx", "qqqqzzzz",
            // parts of names, word starts, camelCase
            "file name", "File", "case word", "camel", "Word", "quick fox", "brown", "2026", "20260", "03", "_", ".", "(1)", "[2]", "a b c", "b c", "re",
            // quotes, stars, minus
            "\"annual report\"", "\"report final\"", "\"my docs\"", "*.txt", "*.PDF", "rep*", "*port*", "re?ort*", "?", "??", "*", "-report", "report -final",
            "report -*.pdf", "invoice -2026-02", "-\"annual report\" report", "*.tar.gz", "*.ёж",
            // filters
            "kind:picture", "kind:video", "kind:folder", "kind:folder docs", "kind:app", "kind:app setup", "kind:other", "kind:document report", "kind:picture,video",
            "kind:picture kind:video", "ext:pdf", "ext:pdf report", "ext:pdf,jpg,png", "ext:gz", "ext:ёж", "ext:nothing", "kind:picture ext:pdf", "type:code",
            "size:>1mb", "size:<1kb report", "size:empty", "size:huge", "size:1kb..1mb", "size:>5gb", "modified:today", "modified:yesterday report", "date:week",
            "modified:month invoice", "modified:year", "modified:2026", "modified:2020..2024 report",
            // where it lies
            "in:docs", "in:docs report", "in:\"my docs\"", "in:Documents kind:picture", "in:nowhere", "path:docs", "path:docs/", "path:work/re", "path:\"my docs\"",
            "docs/", "docs/report", "work reports/", "src/x", "-docs/ report", "-node_modules/ ext:cs", "deep/deep", "root folder/docs", "made up", "made up/root",
            "архив/", "写真/", "a/", "re/re", @"docs\report", "/",
            // nothing typed, only blanks, only what folds to nothing
            "", "   ", "\u0301", "-", "--",
        ];
        // Every question the best first and in one other order, both ways round: another order each time.
        SortBy[] others = [SortBy.Name, SortBy.Path, SortBy.Size, SortBy.Modified];
        int found = 0;
        for (int i = 0; i < questions.Length; i++) found += Same(csharp, rust, questions[i], sorts: [SortBy.Relevance, others[i % others.Length]]);
        // And some of every kind in every order.
        foreach (string question in new[] { "report", "e", "repotr", "kind:folder", "*.txt", "in:docs", "docs/", "ext:pdf", "файл", "-report", "size:>1mb", "" })
            Same(csharp, rust, question);
        Assert.True(found > 10_000, $"The questions found too little to say much: {found}");

        // The same through the properties of a query instead of typed filters, with whole paths of folders.
        Same(csharp, rust, new SearchQuery { Text = "report", InFolder = aFolder });
        Same(csharp, rust, new SearchQuery { Text = "", InFolder = deepFolder });
        Same(csharp, rust, new SearchQuery { Text = "", InFolder = s_root });
        Same(csharp, rust, new SearchQuery { Text = "", InFolder = s_root + Path.DirectorySeparatorChar });
        Same(csharp, rust, new SearchQuery { Text = "invoice", PathContains = Path.GetFileName(aFolder) });
        Same(csharp, rust, new SearchQuery { Text = "", Kind = FileKind.Audio, MinSize = 1, MaxSize = 50_000 });
        Same(csharp, rust, new SearchQuery { Text = "kind:picture", Kind = FileKind.Video }); // cannot both hold
        Same(csharp, rust, new SearchQuery { Text = "ext:pdf", Extensions = ["PDF", ".jpg"] });
        Same(csharp, rust, new SearchQuery { Text = "x", ModifiedFrom = s_now.AddDays(-40), ModifiedBefore = s_now.AddDays(-3) });
        Same(csharp, rust, new SearchQuery { Text = "x", ModifiedFrom = s_now, ModifiedBefore = s_now.AddDays(-3) });

        // Without typing mistakes, further down the list, past its end, and with one thread.
        string[] some = ["repotr", "report", "e", "kind:folder", "*.txt", "in:docs"];
        for (int i = 0; i < some.Length; i++)
        {
            string question = some[i];
            SortBy[] two = [SortBy.Relevance, others[i % others.Length]], twoMore = [SortBy.Relevance, others[(i + 2) % others.Length]];
            Same(csharp, rust, question, typos: false, sorts: two);
            Same(csharp, rust, question, first: 150, count: 40);
            Same(csharp, rust, question, first: 190, count: 300, sorts: twoMore);
            Same(csharp, rust, question, first: 5000, count: 25, sorts: two);
            Same(csharp, rust, question, first: 70_000, count: 10, sorts: twoMore);
            Same(csharp, rust, question, count: 0, sorts: two);
            Same(csharp, rust, question, threads: 1, sorts: twoMore);
        }
    }

    [Fact]
    public void What_was_opened_before_and_what_is_inside_files_count_the_same()
    {
        (NameIndex csharp, CoreIndex rust, _) = MadeUp(30_000, NameIndex.DefaultCaseSensitive);
        using CoreIndex closing = rust;
        // Files that were opened, with points, files that were only chosen for a text, and paths the index does not have.
        var random = new Random(7);
        var paths = new List<(string Path, int? Points)>();
        var boost = new Dictionary<int, int>();
        ulong[] bits = csharp.NewBits();
        var chosen = new List<(int At, int Points)>();
        var merged = new Dictionary<int, int>();
        for (int i = 0; i < 400; i++)
        {
            int id = random.Next(csharp.Count);
            string path = csharp.GetPath(id);
            int? points = random.Next(4) == 0 ? null : random.Next(2600);
            if (paths.Any(known => known.Path == path)) continue;
            paths.Add((random.Next(9) == 0 ? path + " that is gone" : path, points));
            if (paths[^1].Path != path) continue;
            if (points is int worth)
            {
                boost[id] = worth;
                bits[id >> 6] |= 1UL << id;
            }
            if (random.Next(3) != 0) continue;
            int extra = random.Next(2) == 0 ? 5000 + random.Next(6) * 200 : 2500;
            chosen.Add((paths.Count - 1, extra));
            if (random.Next(5) == 0) chosen.Add((paths.Count - 1, extra - 300)); // twice: the most counts
            merged[id] = extra;
        }
        chosen.Add((99_999, 5000)); // a number that is no path: nothing happens
        rust.Usage(12, paths);
        var all = new Dictionary<int, int>(boost);
        ulong[] allBits = (ulong[])bits.Clone();
        foreach ((int id, int points) in merged)
        {
            all[id] = all.GetValueOrDefault(id) + points;
            allBits[id >> 6] |= 1UL << id;
        }
        SortBy[] best = [SortBy.Relevance];
        foreach (string question in new[] { "report", "invoice", "x", "e", "photo jpg", "kind:folder", "repotr", "файл" })
        {
            // Only what was opened.
            Same(csharp, rust, question, boosts: new UsageBoosts { Bits = bits, Boost = boost }, usage: (12, new List<(int At, int Points)>()), sorts: best);
            // And what was chosen for this text on top.
            Same(csharp, rust, question, boosts: new UsageBoosts { Bits = allBits, Boost = all }, usage: (12, chosen), sorts: best);
            // A list that the index was not given: nothing of it counts.
            Same(csharp, rust, question, boosts: null, usage: (11, chosen), sorts: best);
        }

        // Text inside files: the files that hold it are given by their paths, and only they can be found.
        var holding = new List<string>();
        for (int i = 0; i < 3000; i++) holding.Add(csharp.GetPath(random.Next(csharp.Count)));
        holding.Add(Path.Join(s_root, "not in the index.txt"));
        foreach (string question in new[] { "content:whatever", "content:whatever report", "content:\"two words\" kind:document", "report content:x -final" })
        {
            Same(csharp, rust, question, holding: holding);
            Same(csharp, rust, question, holding: []);
            Same(csharp, rust, question, holding: null); // the search inside files is off
        }
    }

    [Fact]
    public void Rows_by_number_say_when_an_entry_is_gone()
    {
        (NameIndex csharp, CoreIndex rust, _) = MadeUp(3000, false);
        using CoreIndex closing = rust;
        ParsedQuery parsed = QueryParser.Parse("report", s_now);
        CoreIndex.Found found = rust.Search(parsed, new SearchOptions { Count = 20 }, 2, s_now);
        Assert.Equal(20, found.Rows.Length);
        Assert.DoesNotContain(found.Rows, row => row.IsGone);
        Assert.All(found.Rows, row => Assert.NotEmpty(row.NameMatches));

        // One of them leaves the index: its row says so, the others stay.
        int gone = Array.FindIndex(found.Rows, row => !row.IsFolder);
        rust.Do(new CoreIndex.Changes().Remove(found.Best[gone]));
        SearchRow[] rows = rust.Show(found.Epoch, found.Best.AsSpan(0, 20), CoreIndex.Needles(parsed));
        Assert.True(rows[gone].IsGone);
        Assert.Equal(found.Rows.Where((_, i) => i != gone).Select(Line), rows.Where((_, i) => i != gone).Select(Line));
        // A number that is none, and one that is far too big.
        Assert.All(rust.Show(found.Epoch, [-1, int.MaxValue, csharp.Count]), row => Assert.True(row.IsGone));
        // After the entries got new numbers, the old numbers mean nothing.
        Assert.Equal(1, rust.Do(new CoreIndex.Changes().Compact())[0]);
        Assert.All(rust.Show(found.Epoch, found.Best.AsSpan(0, 20)), row => Assert.True(row.IsGone));
        CoreIndex.Found again = rust.Search(parsed, new SearchOptions { Count = 20 }, 2, s_now);
        Assert.Equal(found.Total - 1, again.Total);
        Assert.NotEqual(found.Epoch, again.Epoch);
    }

    [Fact]
    public async Task A_search_that_is_stopped_gives_all_or_nothing()
    {
        (_, CoreIndex rust, _) = MadeUp(40_000, false);
        using CoreIndex closing = rust;
        ParsedQuery parsed = QueryParser.Parse("e", s_now);
        int all = rust.Search(parsed, new SearchOptions(), 4, s_now).Total;
        Assert.True(all > 1000);
        // Stopped before it began.
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => rust.Search(parsed, new SearchOptions(), 4, s_now, cancel: stopped.Token));
        // Stopped at some moment while it runs, as the next key does: it ends with everything or with nothing.
        int ended = 0, given = 0;
        for (int round = 0; round < 60; round++)
        {
            using var stop = new CancellationTokenSource();
            Task<int> search = Task.Run(() => rust.Search(parsed, new SearchOptions { Sort = SortBy.Name }, 4, s_now, cancel: stop.Token).Total);
            if (round % 3 > 0) await Task.Delay(TimeSpan.FromMilliseconds(round % 7 * 0.3), TestContext.Current.CancellationToken);
            stop.Cancel();
            try
            {
                Assert.Equal(all, await search);
                given++;
            }
            catch (OperationCanceledException)
            {
                ended++;
            }
        }
        Assert.Equal(60, ended + given);
        // And the next one works as if nothing had been.
        Assert.Equal(all, rust.Search(parsed, new SearchOptions(), 4, s_now).Total);
    }
}
