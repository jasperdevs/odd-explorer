namespace OddExplorer.Engine.Tests;

/// <summary>Live updates: what happens on disk while the engine runs shows up without a rescan.</summary>
public class WatchTests
{
    private static EngineOptions Live(int buffer = 64 * 1024) => new() { BackgroundRefresh = false, BatchMilliseconds = 50, WatcherBufferBytes = buffer };

    private static Task SameAsDisk(SearchEngine engine, TempFolder tree, int seconds = 30) =>
        Wait.Until(() => EngineTests.AllPaths(engine, tree.Path).SequenceEqual(EngineTests.DiskPaths(tree.Path)), "the index is the same as the disk", seconds);

    private static TempFolder Tree()
    {
        var tree = new TempFolder("tree");
        tree.File("docs/report.txt", "12345");
        tree.File("docs/old/notes.txt");
        tree.File("docs/old/deep/er/file.bin");
        tree.File("pics/photo.jpg");
        tree.Dir("empty");
        return tree;
    }

    [Fact]
    public async Task New_changed_and_deleted_files()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);
        Assert.True(engine.Status.Roots.Single().Watching);
        int changes = 0;
        engine.IndexChanged += () => Interlocked.Increment(ref changes);

        tree.File("docs/brand new.txt", "abc");
        await Wait.Until(() => engine.Search("brand new").Total == 1, "the new file is found");
        Assert.Equal(3, engine.Search("brand new").Rows[0].Size);
        await Wait.Until(() => Volatile.Read(ref changes) > 0, "IndexChanged was raised"); // a quarter of a second later, by design

        File.AppendAllText(tree.Sub("docs", "brand new.txt"), new string('x', 997));
        await Wait.Until(() => engine.Search("brand new").Rows[0].Size == 1000, "the new size is known");

        File.Delete(tree.Sub("docs", "brand new.txt"));
        await Wait.Until(() => engine.Search("brand new").Total == 0, "the deleted file is gone");

        // A whole folder with things in it, made at once.
        tree.File("fresh/a/one.txt");
        tree.File("fresh/a/b/two.txt");
        tree.File("fresh/three.txt");
        await SameAsDisk(engine, tree);
        Assert.Equal(1, engine.Search("two.txt").Total);

        Directory.Delete(tree.Sub("docs", "old"), true);
        await SameAsDisk(engine, tree);
        Assert.Equal(0, engine.Search("notes").Total);
        Assert.Equal(0, engine.Search("file.bin").Total);
        Assert.Equal(EngineState.Ready, engine.Status.State);
    }

    [Fact]
    public async Task Renames_and_moves_keep_what_is_inside()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);

        File.Move(tree.Sub("docs", "report.txt"), tree.Sub("docs", "summary.txt"));
        await Wait.Until(() => engine.Search("summary").Total == 1 && engine.Search("report").Total == 0, "the file has its new name");
        Assert.Equal(5, engine.Search("summary").Rows[0].Size);

        Directory.Move(tree.Sub("docs", "old"), tree.Sub("docs", "archive"));
        await SameAsDisk(engine, tree);
        Assert.Equal(tree.Sub("docs", "archive", "deep", "er"), engine.Search("file.bin").Rows.Single().Folder);

        // To another folder.
        Directory.Move(tree.Sub("docs", "archive"), tree.Sub("empty", "archive"));
        File.Move(tree.Sub("pics", "photo.jpg"), tree.Sub("empty", "photo.jpg"));
        await SameAsDisk(engine, tree);
        Assert.Equal(tree.Sub("empty", "archive"), engine.Search("notes.txt").Rows.Single().Folder);
        Assert.Equal(tree.Sub("empty"), engine.Search("photo").Rows.Single().Folder);

        // Only the case of the letters.
        File.Move(tree.Sub("docs", "summary.txt"), tree.Sub("docs", "SUMMARY.txt"));
        await Wait.Until(() => engine.Search("summary").Rows is [{ Name: "SUMMARY.txt" }], "the name has its new case");
        Directory.Move(tree.Sub("empty", "archive"), tree.Sub("empty", "Archive"));
        await Wait.Until(() => engine.Search("kind:folder archive").Rows is [{ Name: "Archive" }], "the folder has its new case");
        await SameAsDisk(engine, tree);

        // Out of the indexed folder and back in.
        using var outside = new TempFolder("outside");
        Directory.Move(tree.Sub("empty", "Archive"), outside.Sub("gone"));
        await SameAsDisk(engine, tree);
        Assert.Equal(0, engine.Search("notes.txt").Total);
        Directory.Move(outside.Sub("gone"), tree.Sub("back"));
        await SameAsDisk(engine, tree);
        Assert.Equal(tree.Sub("back"), engine.Search("notes.txt").Rows.Single().Folder);
    }

    [Fact]
    public async Task A_burst_that_overflows_the_watcher_is_caught_up()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(4096), tree.Path);

        // Far more events than a 4 KB buffer holds: some are lost for sure, and a scan makes up for it.
        for (int d = 0; d < 20; d++)
        {
            Directory.CreateDirectory(tree.Sub("burst", "d" + d));
            for (int f = 0; f < 150; f++) File.WriteAllText(tree.Sub("burst", "d" + d, $"a file with a rather long name number {f}.txt"), "");
        }
        for (int d = 0; d < 20; d += 2)
            for (int f = 0; f < 150; f += 3) File.Delete(tree.Sub("burst", "d" + d, $"a file with a rather long name number {f}.txt"));
        Directory.Delete(tree.Sub("burst", "d7"), true);
        Directory.Move(tree.Sub("burst", "d9"), tree.Sub("burst", "moved"));

        await SameAsDisk(engine, tree, 60);
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(EngineTests.DiskPaths(tree.Path), EngineTests.AllPaths(engine, tree.Path));
    }

    [Fact]
    public async Task A_reported_overflow_starts_a_catch_up()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);
        var states = new List<EngineState>();
        engine.StatusChanged += s => { lock (states) states.Add(s.State); };

        engine.Feed!.SimulateOverflow(tree.Path);
        await Wait.Until(() => { lock (states) return states.Contains(EngineState.CatchingUp) && states[^1] == EngineState.Ready; }, "a catch-up ran");
        Assert.Equal(EngineTests.DiskPaths(tree.Path), EngineTests.AllPaths(engine, tree.Path));
    }

    [Fact]
    public async Task Nothing_is_watched_after_stop_and_changes_are_found_at_the_next_start()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);
        engine.Stop();
        Assert.Equal(EngineState.Stopped, engine.Status.State);
        tree.File("docs/while stopped.txt");
        File.Delete(tree.Sub("pics", "photo.jpg"));
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(0, engine.Search("while stopped").Total);

        engine.Start();
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(EngineTests.DiskPaths(tree.Path), EngineTests.AllPaths(engine, tree.Path));
        tree.File("docs/after restart.txt");
        await Wait.Until(() => engine.Search("after restart").Total == 1, "watching again");
    }
}
