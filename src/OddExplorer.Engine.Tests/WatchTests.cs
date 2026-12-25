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
    public async Task The_first_scan_does_not_wait_for_the_watching_and_misses_nothing()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using var watch = new ManualResetEventSlim();
        CancellationToken stop = TestContext.Current.CancellationToken;
        // As on Linux with very many folders: the system takes its time until it reports changes.
        var options = new EngineOptions { BackgroundRefresh = false, BatchMilliseconds = 50, WatchBesideFirstScan = true, WatchingBegins = () => watch.Wait(TimeSpan.FromSeconds(60), stop) };
        using SearchEngine engine = SearchEngine.Open(data.Path, options);
        engine.AddRoot(tree.Path);
        engine.Start();
        await Wait.Until(() => engine.Search("report").Total == 1 && engine.Search("file.bin").Total == 1, "files are found before anything is watched");
        Assert.False(engine.Status.Roots.Single().Watching);
        Assert.NotEqual(EngineState.Ready, engine.Status.State);

        // Nobody reports these. The folders were read already.
        await Task.Delay(50, stop); // so that the folders get another time
        tree.File("docs/made meanwhile.txt");
        File.Delete(tree.Sub("pics", "photo.jpg"));
        watch.Set();
        await engine.WhenIdleAsync(stop);
        Assert.Equal(EngineTests.DiskPaths(tree.Path), EngineTests.AllPaths(engine, tree.Path));
        Assert.True(engine.Status.Roots.Single().Watching);
        Assert.Equal(EngineState.Ready, engine.Status.State);
    }

    [Fact]
    public async Task A_first_scan_that_cannot_read_the_root_comes_to_an_end()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        int begins = 0;
        using SearchEngine engine = SearchEngine.Open(data.Path, new EngineOptions { BackgroundRefresh = false, WatchBesideFirstScan = true, WatchingBegins = () => Interlocked.Increment(ref begins) });
        engine.AddRoot(tree.Sub("not there"));
        engine.Start();
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        await engine.WhenIdleAsync(patience.Token);
        Assert.Equal(EngineState.Ready, engine.Status.State);
        Assert.Equal(1, Volatile.Read(ref begins));
    }

    [Fact]
    public async Task Closing_does_not_wait_for_the_watching()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using var watch = new ManualResetEventSlim();
        SearchEngine engine = SearchEngine.Open(data.Path, new EngineOptions { WatchBesideFirstScan = true, WatchingBegins = () => watch.Wait(TimeSpan.FromSeconds(60)) });
        engine.AddRoot(tree.Path);
        engine.Start();
        await Wait.Until(() => engine.Search("report").Total == 1, "files are found");
        var time = System.Diagnostics.Stopwatch.StartNew();
        engine.Dispose();
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(20), $"It took {time.Elapsed}.");
        watch.Set();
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
    public async Task New_capitals_are_noticed_also_when_no_rename_is_reported()
    {
        if (OperatingSystem.IsLinux()) Assert.Skip("Capitals count on Linux: other capitals are another file.");
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);
        engine.Feed!.Stop(tree.Path); // nobody watches now: only the events made up below arrive

        // macOS reports such a rename as two separate events, each a "made" for a file that is there already,
        // and a path found without minding capitals does not say how the disk spells it. Here: only the old one.
        File.Move(tree.Sub("docs", "report.txt"), tree.Sub("docs", "REPORT.txt"));
        engine.Feed.SimulateEvent(tree.Sub("docs", "report.txt"), null, true);
        await Wait.Until(() => engine.Search("report").Rows is [{ Name: "REPORT.txt" }], "the file has its new capitals");
        Assert.Equal(5, engine.Search("report").Rows[0].Size);

        // A folder, told as "changed" with the new spelling; what is in it stays.
        Directory.Move(tree.Sub("docs", "old"), tree.Sub("docs", "Old"));
        engine.Feed.SimulateEvent(tree.Sub("docs", "Old"), null, false);
        await Wait.Until(() => engine.Search("kind:folder old").Rows is [{ Name: "Old" }], "the folder has its new capitals");
        Assert.Equal(tree.Sub("docs", "Old"), engine.Search("notes.txt").Rows.Single().Folder);
        Assert.Equal(tree.Sub("docs", "Old", "deep", "er"), engine.Search("file.bin").Rows.Single().Folder);

        // Two events for one path in one batch, the second with the right spelling.
        File.Move(tree.Sub("pics", "photo.jpg"), tree.Sub("pics", "Photo.JPG"));
        engine.Feed.SimulateEvent(tree.Sub("pics", "photo.jpg"), null, false);
        engine.Feed.SimulateEvent(tree.Sub("pics", "Photo.JPG"), null, false);
        await Wait.Until(() => engine.Search("photo").Rows is [{ Name: "Photo.JPG" }], "the picture has its new capitals");
        Assert.Equal(EngineTests.DiskPaths(tree.Path), EngineTests.AllPaths(engine, tree.Path));

        // Reported as a rename, but with the two names the wrong way round: the disk decides.
        File.Move(tree.Sub("pics", "Photo.JPG"), tree.Sub("pics", "PHOTO.jpg"));
        engine.Feed.SimulateEvent(tree.Sub("pics", "Photo.JPG"), tree.Sub("pics", "PHOTO.jpg"), true);
        await Wait.Until(() => engine.Search("photo").Rows is [{ Name: "PHOTO.jpg" }], "the picture has the capitals of the disk");

        // Many in one folder at once (the folder's names are then read once for all of them).
        for (int i = 0; i < 30; i++) tree.File($"many/file {i}.txt");
        engine.Feed.SimulateEvent(tree.Sub("many"), null, true);
        await Wait.Until(() => engine.Search("in:many ext:txt").Total == 30, "the new folder was read");
        for (int i = 0; i < 30; i++) File.Move(tree.Sub("many", $"file {i}.txt"), tree.Sub("many", $"FILE {i}.txt"));
        for (int i = 0; i < 30; i++) engine.Feed.SimulateEvent(tree.Sub("many", $"file {i}.txt"), null, true);
        await Wait.Until(() => engine.Search("in:many ext:txt").Rows.Count(r => r.Name.StartsWith("FILE ", StringComparison.Ordinal)) == 30, "all thirty have their new capitals");
        Assert.Equal(EngineTests.DiskPaths(tree.Path), EngineTests.AllPaths(engine, tree.Path));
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
    public async Task A_file_made_right_before_its_folder_is_renamed_is_found()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);
        engine.Feed!.Stop(tree.Path); // only the events made up below arrive

        // Both events are looked at when the folder has its new name already: nothing is at the first one's path.
        string made = tree.File("docs/old/made.txt"), deep = tree.File("docs/old/deep/er/made too.txt");
        Directory.Move(tree.Sub("docs", "old"), tree.Sub("docs", "new"));
        engine.Feed.SimulateEvent(made, null, true);
        engine.Feed.SimulateEvent(deep, null, true);
        engine.Feed.SimulateEvent(tree.Sub("docs", "new"), tree.Sub("docs", "old"), true);
        await SameAsDisk(engine, tree);
        Assert.Equal(tree.Sub("docs", "new"), engine.Search("made.txt").Rows.Single().Folder);
    }

    [Fact]
    public async Task A_folder_that_was_read_before_it_was_watched_is_looked_at_again()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);
        engine.Feed!.Stop(tree.Path); // only the events made up below arrive

        // Linux: a scan was in the folders before .NET watched them, and nobody reports the files made in between.
        tree.File("docs/old/unreported.txt");
        tree.File("docs/old/deep/er/unreported too.txt");
        engine.Feed.SimulateEvent(tree.Sub("docs", "old"), null, true);
        await SameAsDisk(engine, tree);
    }

    [Fact]
    public void Looking_at_what_is_in_a_folder_refuses_nobody_who_renames_it()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Only Windows refuses to rename a folder while something in it is open.");
        using TempFolder tree = Tree();
        if (DiskNow.Probe(tree.Path) is null || !Volumes.FolderTimesTrusted(tree.Path)) Assert.Skip("A file system that has to open what it looks at.");
        bool stop = false;
        var looking = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
                foreach (string name in new[] { "docs", "other" })
                {
                    DiskNow.Probe(tree.Sub(name, "old", "notes.txt"));
                    DiskNow.Probe(tree.Sub(name, "old", "deep"));
                    DiskNow.ReallyGone(tree.Sub(name, "old", "not there"), tree.Path);
                }
        });
        looking.Start();
        int refused = 0;
        for (int i = 0; i < 1000; i++)
        {
            string from = tree.Sub(i % 2 == 0 ? "docs" : "other"), to = tree.Sub(i % 2 == 0 ? "other" : "docs");
            for (int again = 0; ; again++)
                try { Directory.Move(from, to); break; }
                catch (IOException) when (again < 1000) { if (again == 0) refused++; }
        }
        Volatile.Write(ref stop, true);
        looking.Join();
        // A virus scanner may do it now and then. When the files were opened, it was more than every second time.
        Assert.True(refused < 50, $"{refused} of 1000 renames were refused");
        Assert.Null(DiskNow.TrueName(tree.Sub("no such folder", "file.txt")));
        Assert.Equal("notes.txt", DiskNow.TrueName(tree.Sub("docs", "old", "NOTES.TXT")));
        Assert.Equal(2, DiskNow.Names(tree.Sub("docs", "old")).Count());
    }

    [Fact]
    public async Task What_changes_while_folders_are_read_is_looked_at_once_more_afterwards()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, Live(), tree.Path);
        engine.Feed!.Stop(tree.Path); // only the events made up below arrive

        engine.Feed.ReadingBegins();
        string made = tree.File("docs/made.txt");
        engine.Feed.SimulateEvent(made, null, true);
        await Wait.Until(() => engine.Search("made.txt").Total == 1, "a change counts at once, also during a scan");
        // The names of a folder that was read before the file was made: the file leaves the index again.
        engine.Index.Do(new CoreIndex.Changes().Remove(engine.Index.FindPath(made)));
        Assert.Equal(0, engine.Search("made.txt").Total);
        engine.Feed.ReadingEnded();
        await SameAsDisk(engine, tree);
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
