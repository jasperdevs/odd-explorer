namespace OddExplorer.Engine.Tests;

public class SearchTests
{
    private static FakeIndex Sample()
    {
        var ix = new FakeIndex();
        ix.Add("Documents/report 2024.pdf", 2_000_000);
        ix.Add("Documents/2024 report final.docx", 50_000);
        ix.Add("Documents/Annual Report.xlsx", 80_000);
        ix.Add("Documents/résumé.pdf", 120_000);
        ix.Add("Documents/notes.txt", 0);
        ix.Add("Pictures/holiday/IMG_0001.jpg", 4_000_000);
        ix.Add("Pictures/holiday/IMG_0002.jpg", 15_000_000);
        ix.Add("Pictures/holiday/img_12.jpg", 3_000_000);
        ix.Add("Pictures/logo.png", 20_000);
        ix.Add("Music/song.mp3", 5_000_000);
        ix.Add("Videos/clip.mp4", 900_000_000);
        ix.Add("code/project/src/main.cs", 3_000);
        ix.Add("code/project/node_modules/lib/report.js", 3_000);
        ix.Add("code/project/build.tmp", 10);
        ix.Add("code/archive.zip", 10_000_000);
        ix.Add("Apps/Setup.exe", 30_000_000);
        ix.Add("日本語/ファイル.txt", 10);
        ix.Add("日本語/がっこう.txt", 10);
        ix.Add("日本語/かっこう.txt", 10);
        ix.Add("misc/Ελληνικά κείμενο.txt", 10);
        ix.Add("misc/Привет мир.txt", 10);
        ix.Add("misc/مرحبا بالعالم.txt", 10);
        ix.Add("misc/emoji 👍 file.txt", 10);
        return ix;
    }

    [Fact]
    public void An_installer_does_not_come_before_the_document()
    {
        var ix = new FakeIndex();
        ix.Add("Downloads/invoice-setup.exe", 30_000_000);
        ix.Add("Downloads/invoice.txt", 100);
        Assert.Equal("Downloads/invoice.txt", ix.Find("invoice")[0]);
    }

    [Fact]
    public void Words_match_in_any_order_anywhere_in_the_name()
    {
        FakeIndex ix = Sample();
        var a = ix.Find("report 2024");
        var b = ix.Find("2024 report");
        Assert.Equal(a.OrderBy(x => x), b.OrderBy(x => x));
        Assert.Equal(["Documents/2024 report final.docx", "Documents/report 2024.pdf"], a.OrderBy(x => x));
        Assert.Contains("Documents/Annual Report.xlsx", ix.Find("nnual"));
    }

    [Fact]
    public void Accents_and_case_do_not_matter()
    {
        FakeIndex ix = Sample();
        Assert.Equal(["Documents/résumé.pdf"], ix.Find("resume"));
        Assert.Equal(["Documents/résumé.pdf"], ix.Find("RÉSUMÉ"));
        Assert.Equal(["misc/Ελληνικά κείμενο.txt"], ix.Find("ελληνικα"));
        Assert.Equal(["misc/Привет мир.txt"], ix.Find("ПРИВЕТ"));
        Assert.Equal(["misc/مرحبا بالعالم.txt"], ix.Find("مرحبا"));
        Assert.Equal(["misc/emoji 👍 file.txt"], ix.Find("👍"));
        Assert.Equal(["日本語/ファイル.txt"], ix.Find("ファイル"));
    }

    [Fact]
    public void Japanese_voiced_kana_are_different_letters()
    {
        FakeIndex ix = Sample();
        Assert.Equal(["日本語/がっこう.txt"], ix.Find("がっこう"));
        Assert.Equal(["日本語/かっこう.txt"], ix.Find("かっこう"));
    }

    [Fact]
    public void Phrase_exclude_and_wildcards()
    {
        FakeIndex ix = Sample();
        Assert.Equal(["Documents/2024 report final.docx"], ix.Find("\"report final\""));
        Assert.Empty(ix.Find("\"final report\""));
        Assert.DoesNotContain("Documents/2024 report final.docx", ix.Find("report -final"));
        Assert.Equal(3, ix.Find("report -final").Count);
        Assert.Equal(["code/project/build.tmp"], ix.Find("*.tmp"));
        Assert.Equal(["Pictures/holiday/IMG_0001.jpg", "Pictures/holiday/IMG_0002.jpg"], ix.Find("img_????.jpg").OrderBy(x => x));
        Assert.Equal(["Pictures/holiday/img_12.jpg"], ix.Find("img_??.jpg"));
        Assert.Equal(2, ix.Find("img* -*12*").Count);
        Assert.Equal(["日本語/ファイル.txt"], ix.Find("ファ??.txt")); // ? is a character, not a byte
    }

    [Fact]
    public void Words_with_a_slash_match_the_path()
    {
        FakeIndex ix = Sample();
        Assert.Equal(["Pictures/holiday/img_12.jpg"], ix.Find("holiday/img_1"));
        Assert.Equal(["Pictures/holiday/img_12.jpg"], ix.Find("holiday\\img_1"));
        Assert.Equal(["code/project/src", "code/project/src/main.cs"], ix.Find("project/src").OrderBy(x => x));
        Assert.Equal(["code/project/node_modules/lib/report.js"], ix.Find("report ject/node_modules/lib/"));
        Assert.Equal(3, ix.Find("holiday/").Count);
        Assert.Equal(3, ix.Find("report -node_modules/").Count);
        Assert.Empty(ix.Find("nothere/img"));
        // The root's own path counts too.
        Assert.Equal(["Music/song.mp3"], ix.Find("data/music/song"));
    }

    [Fact]
    public void Filters()
    {
        FakeIndex ix = Sample();
        Assert.Equal(4, ix.Find("kind:picture").Count);
        Assert.Equal(["Pictures/holiday/IMG_0002.jpg"], ix.Find("kind:picture size:>10mb"));
        Assert.Equal(["Apps/Setup.exe"], ix.Find("kind:app"));
        Assert.Equal(["Videos/clip.mp4"], ix.Find("kind:video"));
        Assert.Equal(["Music/song.mp3"], ix.Find("kind:audio"));
        Assert.Equal(["code/archive.zip"], ix.Find("kind:archive"));
        Assert.Contains("Documents", ix.Find("kind:folder"));
        Assert.DoesNotContain("Documents/notes.txt", ix.Find("kind:folder"));
        Assert.Equal(["Documents/report 2024.pdf", "Documents/résumé.pdf"], ix.Find("ext:pdf").OrderBy(x => x));
        Assert.Equal(5, ix.Find("ext:jpg,png,mp3").Count);
        Assert.Equal(["Documents/notes.txt"], ix.Find("size:empty"));
        Assert.Equal(["Videos/clip.mp4"], ix.Find("size:large"));
        Assert.Equal(["Documents/report 2024.pdf"], ix.Find("size:1mb..3mb ext:pdf"));
        Assert.Equal(["Documents/report 2024.pdf"], ix.Find("report in:Documents ext:pdf"));
        Assert.Equal(3, ix.Find("in:holiday").Count);
        Assert.Equal(3, ix.Find("in:Pictures/holiday").Count);
        Assert.Equal(3, ix.Find("in:" + ix.Full("Pictures/holiday")).Count);
        Assert.Equal(["code/project/node_modules/lib/report.js"], ix.Find("report path:node_modules"));
        Assert.Equal(["code/project/node_modules/lib/report.js"], ix.Find("report path:project/node"));
        Assert.Empty(ix.Find("kind:picture kind:nothing ext:zip"));
    }

    [Fact]
    public void Filters_as_properties_are_the_same()
    {
        FakeIndex ix = Sample();
        Assert.Equal(["Pictures/holiday/IMG_0002.jpg"],
            ix.Find("", query: new SearchQuery { Kind = FileKind.Picture, MinSize = 10 * 1024 * 1024 }));
        Assert.Equal(3, ix.Find("", query: new SearchQuery { InFolder = ix.Full("Pictures/holiday") }).Count);
        Assert.Equal(["Documents/report 2024.pdf"], ix.Find("", query: new SearchQuery { Text = "report", Extensions = ["pdf"] }));
        Assert.Empty(ix.Find("", query: new SearchQuery { Text = "kind:video", Kind = FileKind.Picture }));
    }

    [Fact]
    public void Date_filter()
    {
        var ix = new FakeIndex();
        ix.Add("today.txt", 1, ix.Now.AddHours(-1));
        ix.Add("lastweek.txt", 1, ix.Now.AddDays(-5));
        ix.Add("old.txt", 1, new DateTime(2024, 3, 10, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal(["today.txt"], ix.Find("date:today"));
        Assert.Equal(["lastweek.txt", "today.txt"], ix.Find("date:week").OrderBy(x => x));
        Assert.Equal(["old.txt"], ix.Find("date:2024"));
        Assert.Equal(["old.txt"], ix.Find("date:2024-03"));
        Assert.Empty(ix.Find("date:2024-04"));
        Assert.Equal(["old.txt"], ix.Find("date:2024-03-01..2024-03-31"));
        Assert.Equal(2, ix.Find("date:>2025-01-01").Count);
    }

    [Fact]
    public void Empty_query_gives_nothing_and_unknown_prefix_is_text()
    {
        FakeIndex ix = Sample();
        Assert.Equal(0, ix.Run("").Total);
        Assert.Equal(0, ix.Run("   ").Total);
        ix.Add("misc/foo:bar notes.txt".Replace(':', OperatingSystem.IsWindows() ? '_' : ':'));
        if (!OperatingSystem.IsWindows()) Assert.Single(ix.Find("foo:bar"));
    }

    [Fact]
    public void Ranking_whole_name_then_start_then_word_then_anywhere()
    {
        var ix = new FakeIndex();
        ix.Add("a/preport.txt");          // anywhere
        ix.Add("a/annual report.txt");    // a word starts with it
        ix.Add("a/reporting.txt");        // name starts with it
        ix.Add("a/report.txt");           // whole name
        ix.Add("a/MyReport.txt");         // camelCase word
        ix.Add("a/x_report.txt");         // word after _
        List<string> found = ix.Find("report");
        Assert.Equal("a/report.txt", found[0]);
        Assert.Equal("a/reporting.txt", found[1]);
        Assert.Equal("a/preport.txt", found[^1]);
        Assert.Equal(new[] { "a/MyReport.txt", "a/annual report.txt", "a/x_report.txt" }.OrderBy(x => x), found.Skip(2).Take(3).OrderBy(x => x));
    }

    [Fact]
    public void Ranking_shorter_names_win_ties()
    {
        var ix = new FakeIndex();
        ix.Add("a/report of the year twenty.txt");
        ix.Add("a/report b.txt");
        Assert.Equal(["a/report b.txt", "a/report of the year twenty.txt"], ix.Find("report"));
    }

    [Fact]
    public void Ranking_where_it_is_matters()
    {
        var ix = new FakeIndex();
        ix.Add("project/node_modules/pkg/readme.md");
        ix.Add("AppData/Local/thing/readme.md");
        ix.Add(".hidden/readme.md");
        ix.Add("stuff/readme.md");
        ix.Add("Documents/readme.md");
        ix.Add("stuff/a/b/c/d/e/readme.md");
        List<string> found = ix.Find("readme");
        Assert.Equal("Documents/readme.md", found[0]);
        Assert.Equal("stuff/readme.md", found[1]);
        Assert.Equal("stuff/a/b/c/d/e/readme.md", found[2]); // deep, but not in a bad place
        Assert.True(found.IndexOf(".hidden/readme.md") > 2);
        Assert.True(found.IndexOf("project/node_modules/pkg/readme.md") > 2);
        Assert.True(found.IndexOf("AppData/Local/thing/readme.md") > 2);
    }

    [Fact]
    public void Ranking_recent_is_a_small_bonus()
    {
        var ix = new FakeIndex();
        ix.Add("a/budget one.txt", 1, ix.Now.AddDays(-400));
        ix.Add("a/budget two.txt", 1, ix.Now.AddHours(-2));
        Assert.Equal("a/budget two.txt", ix.Find("budget")[0]);
        // ...but it does not beat a better match.
        ix.Add("a/budget.txt", 1, ix.Now.AddDays(-400));
        Assert.Equal("a/budget.txt", ix.Find("budget")[0]);
    }

    [Fact]
    public void Ranking_use_beats_match_quality()
    {
        var ix = new FakeIndex();
        ix.Add("a/rep.txt");
        ix.Add("a/reply to bank.txt");
        ix.Add("a/annual report.txt");
        var store = new UsageStore(Path.Combine(Path.GetTempPath(), "oddexplorer-never-written-" + Guid.NewGuid().ToString("N")), ix.Index.CaseSensitive);
        ix.Usage = text => store.Boosts(ix.Index, text, ix.Now);
        Assert.Equal("a/rep.txt", ix.Find("rep")[0]);
        store.Record(ix.Full("a/annual report.txt"), "rep", ix.Now);
        Assert.Equal("a/annual report.txt", ix.Find("rep")[0]);
        // One letter more is nearly the same question.
        Assert.Equal("a/annual report.txt", ix.Find("repo")[0]);
        // For another text it only has the general bonus of a file that is used.
        store.Record(ix.Full("a/reply to bank.txt"), null, ix.Now);
        store.Record(ix.Full("a/reply to bank.txt"), null, ix.Now);
        Assert.Equal("a/reply to bank.txt", ix.Find("txt")[0]);
        store.Clear();
        Assert.Equal("a/rep.txt", ix.Find("rep")[0]);
    }

    [Fact]
    public void Use_decays()
    {
        var ix = new FakeIndex();
        ix.Add("a/old favourite.txt");
        ix.Add("a/new favourite.txt");
        var store = new UsageStore(Path.Combine(Path.GetTempPath(), "oddexplorer-never-written-" + Guid.NewGuid().ToString("N")), ix.Index.CaseSensitive);
        ix.Usage = text => store.Boosts(ix.Index, text, ix.Now);
        for (int i = 0; i < 3; i++) store.Record(ix.Full("a/old favourite.txt"), null, ix.Now.AddDays(-300));
        store.Record(ix.Full("a/new favourite.txt"), null, ix.Now.AddDays(-1));
        Assert.Equal("a/new favourite.txt", ix.Find("favourite")[0]);
    }

    [Fact]
    public void Typos_only_when_nothing_is_found_as_typed()
    {
        var ix = new FakeIndex();
        ix.Add("a/reprot.txt");      // swapped
        ix.Add("a/repot.txt");       // missing letter
        ix.Add("a/repport.txt");     // extra letter
        ix.Add("a/resort.txt");      // wrong letter
        ix.Add("a/unrelated.txt");
        SearchResults results = ix.Run("report");
        Assert.True(results.UsedTypos);
        Assert.Equal(0, results.ExactCount);
        Assert.Equal(new[] { "a/repot.txt", "a/repport.txt", "a/reprot.txt", "a/resort.txt" }, results.Rows.Select(ix.Relative).OrderBy(x => x));
        Assert.Equal(0, ix.Run("report", new SearchOptions { Typos = false }).Total);

        // One name that holds the word as typed, and the look-alikes are not mixed in: not by relevance and not
        // in a list sorted by something else, where nobody could tell them apart.
        ix.Add("a/report.txt");
        results = ix.Run("report");
        Assert.False(results.UsedTypos);
        Assert.Equal(1, results.ExactCount);
        Assert.Equal(["a/report.txt"], results.Rows.Select(ix.Relative));
        Assert.Equal(["a/report.txt"], ix.Run("report", new SearchOptions { Sort = SortBy.Name }).Rows.Select(ix.Relative));
        Assert.Equal(["a/report.txt"], ix.Run("report", new SearchOptions { Sort = SortBy.Modified, Descending = true }).Rows.Select(ix.Relative));

        // Short words get no typos; long ones two.
        ix.Add("a/cat.txt");
        Assert.Empty(ix.Find("cot"));
        ix.Add("a/documentation.txt");
        Assert.Equal(["a/documentation.txt"], ix.Find("dokumentatoin"));
        Assert.Empty(ix.Find("dokkumentatoinn"));

        for (int i = 0; i < 25; i++) ix.Add($"b/report {i}.txt");
        SearchResults many = ix.Run("report");
        Assert.False(many.UsedTypos);
        Assert.Equal(26, many.Total);
    }

    [Fact]
    public void Numbers_are_never_typos()
    {
        var ix = new FakeIndex();
        ix.Add("a/Invoice 2026-03 Lindner.txt");
        ix.Add("a/Invoice 2026-02 Lindner.txt");
        ix.Add("a/IMG_2041.jpg");
        ix.Add("a/IMG_2014.jpg");
        ix.Add("a/holiday2019.mov");
        ix.Add("a/chapter 12 draft.txt");
        ix.Add("a/version1.2.3 notes.txt");

        SearchResults march = ix.Run("2026-03");
        Assert.Equal(1, march.Total);
        Assert.False(march.UsedTypos);
        Assert.Equal(["a/Invoice 2026-03 Lindner.txt"], march.Rows.Select(ix.Relative));
        Assert.Empty(ix.Find("2026-04"));            // nothing as typed, and a digit off is not a typo
        Assert.Empty(ix.Find("2062-03"));            // swapped digits
        Assert.Empty(ix.Find("20260-03"));           // an extra digit
        Assert.Empty(ix.Find("226-03"));             // a missing digit
        Assert.Equal(["a/IMG_2041.jpg"], ix.Find("IMG_2041"));
        Assert.Equal(["a/IMG_2014.jpg"], ix.Find("img_2014"));
        Assert.Empty(ix.Find("IMG_2040"));
        Assert.Empty(ix.Find("IMG_2401"));

        // Letters next to digits may still be typos; the digits beside them may not.
        Assert.Equal(["a/holiday2019.mov"], ix.Find("hoilday2019"));
        Assert.Equal(["a/holiday2019.mov"], ix.Find("holliday2019"));
        Assert.Empty(ix.Find("holiday2018"));
        Assert.Empty(ix.Find("hoilday2018"));
        Assert.Empty(ix.Find("holiday2091"));
        Assert.Empty(ix.Find("holiday219"));
        Assert.Empty(ix.Find("holiday20199"));
        // A digit in the name is not taken for a mistyped or extra letter of the word either.
        ix.Add("a/rep0rt.txt");
        ix.Add("a/repo7rt.txt");
        Assert.Empty(ix.Find("report"));
        // Several words: the word with letters may be off, the number beside it may not.
        Assert.Equal(["a/Invoice 2026-03 Lindner.txt"], ix.Find("invocie 2026-03"));
        Assert.Equal(["a/Invoice 2026-02 Lindner.txt", "a/Invoice 2026-03 Lindner.txt"], ix.Find("invocie lindner").OrderBy(x => x));
        Assert.Empty(ix.Find("invocie 2026-05"));
        Assert.Empty(ix.Find("chapter 21 draft"));
        Assert.Equal(["a/chapter 12 draft.txt"], ix.Find("chatper 12 darft"));
        Assert.Empty(ix.Find("version1.2.4"));
        Assert.Equal(["a/version1.2.3 notes.txt"], ix.Find("verison1.2.3"));
    }

    [Theory]
    [InlineData("report", "reprot", 1)]
    [InlineData("report", "rep-ort", 1)]          // a sign too many in the name is a typo, a digit is not
    [InlineData("report", "rep1ort", -1)]
    [InlineData("report", "rep0rt", -1)]
    [InlineData("report", "eport", 1)]
    [InlineData("report1", "eport1", 1)]
    [InlineData("report1", "report2", -1)]
    [InlineData("report1", "report", -1)]
    [InlineData("report12", "report21", -1)]
    [InlineData("report-a", "report_a", -1)]      // signs of the typed word must be there as typed
    [InlineData("1report", "report", -1)]
    [InlineData("1report", "1eport", 1)]
    [InlineData("documentation", "dokumentatoin", 2)]
    [InlineData("documentation9", "dokumentatoin9", 2)]
    [InlineData("documentation9", "dokumentatoin8", -1)]
    [InlineData("documentation", "d0kumentation", -1)]
    public void How_many_typos_between_a_word_and_a_name(string word, string name, int expected)
    {
        FuzzyPattern? pattern = FuzzyPattern.For(Folding.FoldToBytes(word));
        Assert.NotNull(pattern);
        Assert.Equal(expected, pattern.Errors(Folding.FoldToBytes(name)));
    }

    [Theory]
    [InlineData("2026-03")]
    [InlineData("IMG_2041")]     // three letters: too few for a typo, like any three-letter word
    [InlineData("12345678")]
    [InlineData("a1b2c3")]
    [InlineData("cat")]
    public void Words_that_get_no_typos_at_all(string word) => Assert.Null(FuzzyPattern.For(Folding.FoldToBytes(word)));

    [Fact]
    public void Typos_with_several_words()
    {
        var ix = new FakeIndex();
        ix.Add("a/annual report 2024.txt");
        ix.Add("a/annual review 2024.txt");
        Assert.Equal(["a/annual report 2024.txt"], ix.Find("anual reprot 2024"));
        Assert.Empty(ix.Find("anual reprot 2025")); // numbers get no typos
    }

    [Fact]
    public void Sorting()
    {
        var ix = new FakeIndex();
        ix.Add("b/zeta.txt", 300, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        ix.Add("a/Alpha.txt", 100, new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        ix.Add("c/mid.txt", 200, new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(["a/Alpha.txt", "c/mid.txt", "b/zeta.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Name }));
        Assert.Equal(["b/zeta.txt", "c/mid.txt", "a/Alpha.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Name, Descending = true }));
        Assert.Equal(["a/Alpha.txt", "b/zeta.txt", "c/mid.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Path }));
        Assert.Equal(["c/mid.txt", "b/zeta.txt", "a/Alpha.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Path, Descending = true }));
        Assert.Equal(["a/Alpha.txt", "c/mid.txt", "b/zeta.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Size }));
        Assert.Equal(["b/zeta.txt", "c/mid.txt", "a/Alpha.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Size, Descending = true }));
        Assert.Equal(["b/zeta.txt", "c/mid.txt", "a/Alpha.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Modified }));
        Assert.Equal(["a/Alpha.txt", "c/mid.txt", "b/zeta.txt"], ix.Find("txt", new SearchOptions { Sort = SortBy.Modified, Descending = true }));
    }

    [Fact]
    public void Many_results_by_path_come_in_the_same_order_as_few()
    {
        var ix = new FakeIndex();
        var random = new Random(5);
        string[] parts = ["alpha", "Beta", "gamma delta", "épsilon", "Zeta", "eta-2", "b", "B2", "a.b", "a"];
        for (int i = 0; i < 9000; i++)
        {
            int depth = random.Next(5);
            string folder = string.Concat(Enumerable.Range(0, depth).Select(_ => parts[random.Next(parts.Length)] + "/"));
            ix.Add($"{folder}{parts[random.Next(parts.Length)]} {random.Next(40)}.txt");
        }
        // Few results go through the comparer of paths, many through the table of path order: both must agree.
        var comparer = new EntryComparer(ix.Index, SortBy.Path, false);
        foreach (bool descending in new[] { false, true })
        {
            SearchResults all = ix.Run("txt", new SearchOptions { Sort = SortBy.Path, Descending = descending, Count = 100_000 });
            Assert.True(all.Total > Searcher.PathRankFrom);
            List<string> paths = all.Rows.Select(r => r.Path).ToList();
            var ids = all.Rows.Select(r => (ulong)(uint)ix.Index.FindPath(r.Path)).ToList();
            var expected = new List<ulong>(ids);
            expected.Sort(comparer);
            if (descending) expected.Reverse();
            Assert.Equal(expected, ids);
            List<string> few = ix.Run("\"alpha 7.txt\"", new SearchOptions { Sort = SortBy.Path, Descending = descending, Count = 100_000 }).Rows.Select(r => r.Path).ToList();
            Assert.InRange(few.Count, 2, Searcher.PathRankFrom);
            Assert.Equal(few, paths.Where(few.Contains).ToList());
        }
        // The table follows the index.
        ix.Add("0 first/alpha 7.txt");
        Assert.Equal(ix.Full("0 first/alpha 7.txt"), ix.Run("txt", new SearchOptions { Sort = SortBy.Path, Count = 1 }).Rows[0].Path);
    }

    [Fact]
    public void Rows_have_what_the_list_shows()
    {
        var ix = new FakeIndex();
        var when = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        ix.Add("Docs/Annual Résumé Report.pdf", 12345, when, F.Hidden);
        ix.Add("Docs/cloud.bin", 5, when, F.Cloud);
        SearchRow row = ix.Run("report resume").Rows.Single();
        Assert.Equal("Annual Résumé Report.pdf", row.Name);
        Assert.Equal(ix.Full("Docs"), row.Folder);
        Assert.Equal(ix.Full("Docs/Annual Résumé Report.pdf"), row.Path);
        Assert.Equal(12345, row.Size);
        Assert.Equal(when, row.ModifiedUtc);
        Assert.Equal(FileKind.Document, row.Kind);
        Assert.Equal(EntryFlags.Hidden, row.Flags);
        Assert.Equal([new MatchRange(7, 6), new MatchRange(14, 6)], row.NameMatches);
        Assert.Equal("Résumé", row.Name.Substring(7, 6));

        SearchRow folder = ix.Run("docs").Rows.Single();
        Assert.True(folder.IsFolder);
        Assert.Equal(FileKind.Folder, folder.Kind);
        Assert.Equal(ix.Root, folder.Folder);
        Assert.Equal([new MatchRange(0, 4)], folder.NameMatches);
        Assert.True(ix.Run("cloud").Rows.Single().IsCloudPlaceholder);

        SearchRow root = ix.Run("data kind:folder").Rows.Single();
        Assert.Equal("data", root.Name);
        Assert.Equal(ix.Root, root.Path);
    }

    [Fact]
    public void Window_and_total_for_a_virtual_list()
    {
        var ix = new FakeIndex();
        for (int i = 0; i < 500; i++) ix.Add($"d{i % 7}/file {i:000}.txt");
        SearchResults results = ix.Run("file", new SearchOptions { Sort = SortBy.Name, First = 10, Count = 5 });
        Assert.Equal(500, results.Total);
        Assert.Equal(["file 010.txt", "file 011.txt", "file 012.txt", "file 013.txt", "file 014.txt"], results.Rows.Select(r => r.Name));
        Assert.Equal(["file 498.txt", "file 499.txt"], results.GetRows(498, 10).Select(r => r.Name));
        Assert.Empty(results.GetRows(500, 10));
        Assert.Empty(results.GetRows(0, 0));
        Assert.Equal(2, results.GetRows(-3, 5).Count);
    }

    [Fact]
    public void Huge_results_are_sorted_lazily_but_correctly()
    {
        var ix = new FakeIndex();
        int n = Searcher.FullSortLimit + 5000;
        for (int i = 0; i < n; i++) ix.Add($"d{i % 300}/item {i:0000000}.dat", i);
        ix.Add("d0/item.dat", 1);
        SearchResults relevance = ix.Run("item", new SearchOptions { Count = 3 });
        Assert.Equal(n + 1, relevance.Total);
        Assert.Equal("item.dat", relevance.Rows[0].Name);

        SearchResults bySize = ix.Run("item", new SearchOptions { Sort = SortBy.Size, Descending = true, Count = 3 });
        Assert.Equal([n - 1, n - 2, n - 3], bySize.Rows.Select(r => (int)r.Size));
        // Far beyond the part that was sorted at once:
        Assert.Equal([n - 1 - 50_000, n - 2 - 50_000], bySize.GetRows(50_000, 2).Select(r => (int)r.Size));
        IReadOnlyList<SearchRow> all = bySize.GetRows(0, n + 1);
        for (int i = 1; i < all.Count; i++) Assert.True(all[i - 1].Size >= all[i].Size);
        Assert.Equal(n + 1, all.Select(r => r.Path).Distinct().Count());
    }

    [Fact]
    public void Removed_entries_come_back_as_gone()
    {
        var ix = new FakeIndex();
        int id = ix.Add("a/keep.txt");
        int gone = ix.Add("a/gone.txt");
        SearchResults results = ix.Run("txt", new SearchOptions { Sort = SortBy.Name });
        ix.Index.Remove(gone);
        IReadOnlyList<SearchRow> rows = results.GetRows(0, 10);
        Assert.True(rows[0].IsGone);
        Assert.Equal("keep.txt", rows[1].Name);
        Assert.Equal(1, ix.Run("txt").Total);
        // After the index was renumbered old results know nothing any more, and say so.
        ix.Index.Compact();
        Assert.All(results.GetRows(0, 10), r => Assert.True(r.IsGone));
        Assert.Equal("keep.txt", ix.Run("txt").Rows.Single().Name);
        _ = id;
    }

    [Fact]
    public void Case_sensitive_file_systems_keep_both_names()
    {
        var ix = new FakeIndex(caseSensitive: true);
        int a = ix.Index.Add(ix.Index.Roots[0], "Readme.md", 1, 0, 0);
        int b = ix.Index.Add(ix.Index.Roots[0], "README.md", 2, 0, 0);
        Assert.Equal(a, ix.Index.Find(ix.Index.Roots[0], "Readme.md"));
        Assert.Equal(b, ix.Index.Find(ix.Index.Roots[0], "README.md"));
        Assert.Equal(-1, ix.Index.Find(ix.Index.Roots[0], "readme.md"));
        Assert.Equal(2, ix.Run("readme").Total);

        var insensitive = new FakeIndex(caseSensitive: false);
        int c = insensitive.Index.Add(insensitive.Index.Roots[0], "Readme.md", 1, 0, 0);
        Assert.Equal(c, insensitive.Index.Find(insensitive.Index.Roots[0], "README.MD"));
        // Accents are never folded away for identity: these are two files everywhere.
        Assert.Equal(-1, insensitive.Index.Find(insensitive.Index.Roots[0], "Réadme.md"));
    }

    [Fact]
    public void A_cancelled_search_stops()
    {
        var ix = new FakeIndex();
        for (int i = 0; i < 30_000; i++) ix.Add($"d{i % 50}/file{i}.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            Searcher.Run(ix.Index, QueryParser.Parse("file"), new SearchOptions(), new SearchEnvironment { Threads = 4 }, cts.Token));
    }
}

public class FuzzyTests
{
    // The plain textbook way: fewest edits (wrong, missing, extra, swapped neighbours) to find the word anywhere in the text.
    private static int Slow(string word, string text)
    {
        int best = int.MaxValue;
        for (int start = 0; start <= text.Length; start++)
            for (int end = start; end <= text.Length; end++)
                best = Math.Min(best, Distance(word, text[start..end]));
        return best;
    }

    private static int Distance(string a, string b)
    {
        int[,] d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    [Fact]
    public void Agrees_with_the_textbook_on_random_words()
    {
        var random = new Random(12345);
        const string letters = "abcde";
        for (int round = 0; round < 4000; round++)
        {
            string word = Make(random, letters, random.Next(4, 11));
            string text = Make(random, letters, random.Next(0, 16));
            FuzzyPattern pattern = FuzzyPattern.For(System.Text.Encoding.ASCII.GetBytes(word))!;
            int slow = Slow(word, text);
            int expected = slow <= pattern.MaxErrors ? slow : -1;
            int fast = pattern.Errors(System.Text.Encoding.ASCII.GetBytes(text));
            // It stops at the first place that needs one error, even if the word is there exactly further on.
            bool same = expected == fast || (expected == 0 && fast == 1);
            Assert.True(same, $"word '{word}' in '{text}': expected {expected}, got {fast}");
        }
    }

    private static string Make(Random random, string letters, int length) =>
        new(Enumerable.Range(0, length).Select(_ => letters[random.Next(letters.Length)]).ToArray());

    [Fact]
    public void Letters_count_not_bytes()
    {
        var ix = new FakeIndex();
        ix.Add("a/Привет мир.txt");
        ix.Add("a/Ελληνικά.txt");
        Assert.Equal(["a/Привет мир.txt"], ix.Find("приет"));    // a letter missing
        Assert.Equal(["a/Привет мир.txt"], ix.Find("пирвет"));   // two swapped
        Assert.Equal(["a/Привет мир.txt"], ix.Find("приввет"));  // one extra
        Assert.Equal(["a/Ελληνικά.txt"], ix.Find("ελληνηκα"));   // one wrong (8 letters: two allowed)
        Assert.Null(FuzzyPattern.For(Folding.FoldToBytes("がっこう")));
        Assert.Null(FuzzyPattern.For(Folding.FoldToBytes("2024")));
        Assert.Null(FuzzyPattern.For(Folding.FoldToBytes("v2024")));      // one letter: nothing that could be a typo
        Assert.NotNull(FuzzyPattern.For(Folding.FoldToBytes("plan2024")));
    }

    [Fact]
    public void Short_words_have_no_pattern()
    {
        Assert.Null(FuzzyPattern.For("cat"u8.ToArray()));
        Assert.Equal(1, FuzzyPattern.For("cats"u8.ToArray())!.MaxErrors);
        Assert.Equal(1, FuzzyPattern.For("reports"u8.ToArray())!.MaxErrors);
        Assert.Equal(2, FuzzyPattern.For("reported"u8.ToArray())!.MaxErrors);
        Assert.Null(FuzzyPattern.For(new byte[65]));
    }
}
