namespace OddExplorer.Engine.Tests;

/// <summary>Search inside files: the background worker, the database and the answers.</summary>
public class ContentTests
{
    private static EngineOptions Fast => new() { Watch = false, BackgroundRefresh = false, ContentIdleMilliseconds = 40 };

    private static Task Settled(SearchEngine engine, int indexed, int skipped = 0) =>
        Wait.Until(() => engine.ContentStatus is { State: ContentState.Idle, Pending: 0 } status && status.Indexed == indexed && status.Skipped == skipped,
            $"{indexed} files read, {skipped} skipped", 40);

    private static List<string> Found(SearchEngine engine, string query) =>
        engine.Search(query, new SearchOptions { Sort = SortBy.Name, Count = 1000 }).Rows.Select(r => r.Name).ToList();

    private static TempFolder Tree()
    {
        var tree = new TempFolder("tree");
        tree.File("docs/a.txt", "the quick brown fox");
        tree.File("docs/b.md", "lazy dogs sleep all day");
        Samples.Docx(tree.Sub("docs", "c.docx"), "Quarterly budget", "for the whole team");
        tree.File("docs/sub/e.txt", "Résumé of Zoë, quick as ever");
        tree.File("other/d.txt", "quick but outside the chosen folder");
        tree.File("docs/picture.png", "quick is not read from pictures without a reader");
        return tree;
    }

    [Fact]
    public async Task Finds_words_inside_files_of_the_chosen_folders()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Fast, tree.Path);

        Assert.False(engine.ContentEnabled);
        Assert.Equal(ContentState.Off, engine.ContentStatus.State);
        SearchResults off = engine.Search("content:quick");
        Assert.Equal(ResultNotice.ContentIndexOff, off.Notice);
        Assert.Equal(0, off.Total);

        int told = 0;
        engine.ContentChanged += () => Interlocked.Increment(ref told);
        Assert.False(engine.ContentStatus.IsReading);
        engine.ContentEnabled = true;
        Assert.True(engine.AddContentFolder(tree.Sub("docs")));
        Assert.True(engine.ContentStatus.IsReading); // from the first moment on, or a search says that there is nothing
        Assert.False(engine.AddContentFolder(tree.Sub("docs") + Path.DirectorySeparatorChar));
        Assert.Equal([tree.Sub("docs")], engine.ContentFolders);
        await Settled(engine, 4);
        await Wait.Until(() => !engine.ContentStatus.IsReading && Volatile.Read(ref told) > 0, "everything is read, and it was told", 40);

        Assert.Equal(["a.txt", "e.txt"], Found(engine, "content:quick"));
        Assert.Equal(["a.txt"], Found(engine, "content:\"brown fox\""));
        Assert.Equal(["a.txt"], Found(engine, "content:fox content:quick"));
        Assert.Equal(["c.docx"], Found(engine, "content:budget"));
        Assert.Equal(["c.docx"], engine.Search(new SearchQuery { Content = "BUDGET team" }).Rows.Select(r => r.Name));
        Assert.Equal(["e.txt"], Found(engine, "content:resume")); // no accents, no case, like names
        Assert.Equal(["e.txt"], Found(engine, "content:ZOË"));
        Assert.Equal(["a.txt"], Found(engine, "content:row")); // the middle of a word
        Assert.Empty(Found(engine, "content:elephant"));
        // Together with words for the name and with filters.
        Assert.Equal(["e.txt"], Found(engine, "e content:quick"));
        Assert.Empty(Found(engine, "fox content:quick"));
        Assert.Equal(["a.txt", "e.txt"], Found(engine, "ext:txt content:quick"));
        Assert.Equal(["e.txt"], engine.Search(new SearchQuery { Content = "quick", InFolder = tree.Sub("docs", "sub") }).Rows.Select(r => r.Name));

        SearchResults tooShort = engine.Search("content:qu");
        Assert.Equal(ResultNotice.ContentNeedsThreeLetters, tooShort.Notice);
        Assert.Equal(0, tooShort.Total);
        Assert.Equal(ResultNotice.None, engine.Search("content:quick").Notice);
        // Odd text does no harm.
        Assert.Empty(Found(engine, "content:\"\"\"*)(\""));
        Assert.Empty(Found(engine, "content:NEAR(a b) content:AND"));

        Assert.Equal("the quick brown fox", engine.GetExcerpt(tree.Sub("docs", "a.txt"), "brown"));
        Assert.Contains("Résumé of Zoë", engine.GetExcerpt(tree.Sub("docs", "sub", "e.txt"), "resume", 20));
        Assert.Equal("Quarterly budget for the whole team", engine.GetExcerpt(tree.Sub("docs", "c.docx"), "budget"));
        Assert.Null(engine.GetExcerpt(tree.Sub("docs", "a.txt"), "elephant"));
        Assert.Null(engine.GetExcerpt(tree.Sub("docs", "missing.txt"), "quick"));

        ContentStatus status = engine.ContentStatus;
        Assert.True(status.Enabled);
        Assert.True(status.DatabaseBytes > 0);
        Assert.True(File.Exists(Path.Combine(data.Path, "content.db")));
    }

    [Fact]
    public async Task Changed_files_are_read_again_and_deleted_ones_forgotten()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Fast, tree.Path);
        engine.ContentEnabled = true;
        engine.AddContentFolder(tree.Sub("docs"));
        await Settled(engine, 4);

        File.WriteAllText(tree.Sub("docs", "a.txt"), "a slow turtle walks by");
        File.Delete(tree.Sub("docs", "b.md"));
        tree.File("docs/new.txt", "freshly written words");
        engine.Rescan(true);
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        await Wait.Until(() => Found(engine, "content:turtle").Count == 1 && Found(engine, "content:freshly").Count == 1, "the new text is found", 40);
        await Settled(engine, 4);

        Assert.Equal(["e.txt"], Found(engine, "content:quick"));
        Assert.Empty(Found(engine, "content:lazy"));
        Assert.Equal(["new.txt"], Found(engine, "content:freshly"));
    }

    [Fact]
    public async Task Unreadable_files_are_counted_and_not_tried_again()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("good.txt", "readable words");
        File.WriteAllBytes(tree.Sub("broken.pdf"), [1, 2, 3, 0, 5, 6, 7, 8, 9]);
        File.WriteAllBytes(tree.Sub("binary.txt"), [0, 1, 0, 2, 0, 3, 0, 0, 0, 9, 9, 0]);
        var reader = new CountingReader();
        var options = new EngineOptions { Watch = false, BackgroundRefresh = false, ContentIdleMilliseconds = 40, TextInPictures = reader };
        tree.File("scan.png", "not really a picture");
        using SearchEngine engine = await EngineTests.Started(data, options, tree.Path);
        engine.ContentEnabled = true;
        engine.AddContentFolder(tree.Path);
        await Settled(engine, 2, 2);

        Assert.Equal(["scan.png"], Found(engine, "content:letters")); // what the app's reader said
        Assert.Equal(1, reader.Calls);

        // Another round over the same files reads nothing again.
        engine.Rescan(true);
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        tree.File("later.txt", "one more");
        engine.Rescan(true);
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        await Settled(engine, 3, 2);
        Assert.Equal(1, reader.Calls);
    }

    [Fact]
    public async Task The_text_survives_a_restart_and_goes_when_the_folder_is_taken_out()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using (SearchEngine first = await EngineTests.Started(data, Fast, tree.Path))
        {
            first.ContentEnabled = true;
            first.AddContentFolder(tree.Sub("docs"));
            first.AddContentFolder(tree.Sub("other"));
            await Settled(first, 5);
        }

        using SearchEngine engine = await EngineTests.Started(data, Fast);
        Assert.True(engine.ContentEnabled);
        Assert.Equal(2, engine.ContentFolders.Count);
        Assert.Equal(["a.txt", "d.txt", "e.txt"], Found(engine, "content:quick")); // at once, nothing is read again
        Assert.Equal(5, engine.ContentStatus.Indexed);

        Assert.True(engine.RemoveContentFolder(tree.Sub("other")));
        Assert.False(engine.RemoveContentFolder(tree.Sub("other")));
        Assert.Equal(["a.txt", "e.txt"], Found(engine, "content:quick"));
        await Settled(engine, 4);

        engine.ContentEnabled = false;
        Assert.Equal(ResultNotice.ContentIndexOff, engine.Search("content:quick").Notice);
        Assert.Equal(ContentState.Off, engine.ContentStatus.State);
        // Taken out while switched off: gone from the file all the same.
        Assert.True(engine.RemoveContentFolder(tree.Sub("docs")));
        engine.ContentEnabled = true;
        Assert.Empty(Found(engine, "content:quick"));
        await Settled(engine, 0);
    }

    [Fact]
    public async Task A_damaged_database_is_built_again()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using (SearchEngine first = await EngineTests.Started(data, Fast, tree.Path))
        {
            first.ContentEnabled = true;
            first.AddContentFolder(tree.Sub("docs"));
            await Settled(first, 4);
        }
        foreach (string file in Directory.GetFiles(data.Path, "content.db*")) File.WriteAllBytes(file, new byte[5000]);
        File.WriteAllText(Path.Combine(data.Path, "content.db"), "this is no database at all, just some words that are long enough to look like a page");

        using SearchEngine engine = await EngineTests.Started(data, Fast);
        await Settled(engine, 4);
        Assert.Equal(["a.txt", "e.txt"], Found(engine, "content:quick"));
    }

    [Fact]
    public void A_database_that_somebody_holds_is_not_thrown_away()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere nobody can keep a file from others
        using var data = new TempFolder("data");
        string file = data.Sub("content.db");
        using (ContentIndex index = ContentIndex.Open(file)!)
        {
            index.Put("a picture", 1, 1, "words that only the app can read in it");
            index.Commit();
        }
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Null(ContentIndex.Open(file));
        using (ContentIndex index = ContentIndex.Open(file)!) Assert.Equal(["a picture"], index.Search("words").Paths);
    }

    [Fact]
    public void Trigram_and_word_tables_answer_alike_for_whole_words()
    {
        using var data = new TempFolder("data");
        foreach (bool trigram in new[] { true, false })
        {
            string file = Path.Combine(data.Path, trigram ? "t.db" : "w.db");
            string x = Path.Combine(data.Path, "x");
            string a = Path.Combine(x, "a.txt"), b = Path.Combine(x, "b.txt"), c = Path.Combine(x, "c.txt");
            using ContentIndex index = ContentIndex.Open(file, trigram)!;
            index.Put(a, 1, 1, "The quick brown fox");
            index.Put(b, 1, 1, "Lazy dogs");
            index.Put(c, 1, 1, null);
            index.Commit();
            Assert.Equal(2, index.IndexedCount);
            Assert.Equal(1, index.SkippedCount);
            Assert.Equal([a], index.Search("quick").Paths);
            Assert.Equal([a], index.Search("QUI fox").Paths);
            Assert.Equal(trigram ? [a] : [], index.Search("uick").Paths!);
            Assert.Equal(trigram ? ResultNotice.ContentNeedsThreeLetters : ResultNotice.None, index.Search("la").Notice);

            index.Put(a, 2, 2, "something else now");
            index.Commit();
            Assert.Empty(index.Search("quick").Paths!);
            Assert.Equal([a], index.Search("else").Paths);
            index.RemoveBelow(x, true);
            Assert.Equal(0, index.IndexedCount);
            Assert.Equal(0, index.SkippedCount);
            Assert.Empty(index.Search("lazy").Paths!);
        }
    }

    private sealed class CountingReader : ITextInPictures
    {
        public int Calls;
        public bool CanRead(string extension) => extension == "png";
        public string? ReadText(string path, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return "letters seen in the picture";
        }
    }
}
