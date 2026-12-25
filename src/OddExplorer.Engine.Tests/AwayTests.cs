using OddExplorer.Engine;
using Xunit;

namespace OddExplorer.Engine.Tests;

/// <summary>
/// A root that is away (a stick pulled out, a computer on the network that is off, here: a folder that is moved
/// away) gives an error for everything in it. Its entries stay in the index. Only what the disk clearly says is
/// gone leaves, and only while the root answers.
/// </summary>
public class AwayTests
{
    private static TempFolder Tree()
    {
        var tree = new TempFolder("away");
        tree.File("top.txt", "12345");
        tree.File("docs/report.txt", "123");
        tree.File("docs/old/notes.txt");
        tree.File("docs/old/deep/er/file.bin");
        tree.Dir("empty");
        return tree;
    }

    /// <summary>Moves the root away for as long as the action runs, like pulling out a stick and putting it back in.</summary>
    private static void WhileAway(TempFolder tree, Action then)
    {
        string elsewhere = tree.Path + " moved away";
        Directory.Move(tree.Path, elsewhere);
        try
        {
            then();
        }
        finally
        {
            Directory.Move(elsewhere, tree.Path);
        }
    }

    [Fact]
    public void Gone_is_only_what_the_disk_says_is_gone_while_the_root_answers()
    {
        using TempFolder tree = Tree();
        string file = tree.Sub("top.txt"), folder = tree.Sub("docs"), never = tree.Sub("docs", "never was.txt");
        Assert.False(DiskNow.ReallyGone(file, tree.Path));
        Assert.False(DiskNow.ReallyGone(folder, tree.Path, wasFolder: true));
        Assert.True(DiskNow.ReallyGone(never, tree.Path));
        Assert.True(DiskNow.ReallyGone(tree.Sub("no folder", "x.txt"), tree.Path));
        // A file where a folder was: the folder is gone. A folder where a file was is for the scan of its folder to say.
        Assert.True(DiskNow.ReallyGone(file, tree.Path, wasFolder: true));
        Assert.False(DiskNow.ReallyGone(folder, tree.Path));
        // Without a root nothing is known.
        Assert.False(DiskNow.ReallyGone(never, null));
        Assert.False(DiskNow.ReallyGone(never, ""));
        Assert.False(DiskNow.ReallyGone("", tree.Path));

        WhileAway(tree, () =>
        {
            Assert.False(DiskNow.ReallyGone(file, tree.Path));
            Assert.False(DiskNow.ReallyGone(folder, tree.Path, wasFolder: true));
            Assert.False(DiskNow.ReallyGone(never, tree.Path));
        });
        Assert.False(DiskNow.ReallyGone(file, tree.Path));

        // An error that is no "not found": a name that the system does not even take as a name.
        if (OperatingSystem.IsWindows())
        {
            Assert.False(DiskNow.ReallyGone(tree.Sub("what?.txt"), tree.Path));
            Assert.False(DiskNow.ReallyGone(tree.Sub("a\0b.txt"), tree.Path));
            // A drive that is not there, also as the root: nothing on it is "gone".
            string? free = Enumerable.Range('D', 23).Select(letter => (char)letter + @":\").FirstOrDefault(drive => !Directory.Exists(drive));
            if (free is not null) Assert.False(DiskNow.ReallyGone(free + @"folder\file.txt", free));
        }
        else
        {
            Assert.False(DiskNow.ReallyGone(tree.Sub("a\0b.txt"), tree.Path));
        }
    }

    [Fact]
    public async Task A_root_that_is_away_keeps_every_entry_when_its_rows_are_refreshed()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, EngineTests.Quiet, tree.Path);
        List<string> before = EngineTests.AllPaths(engine, tree.Path);
        Assert.Equal(9, before.Count);
        string top = tree.Sub("top.txt"), docs = tree.Sub("docs"), deep = tree.Sub("docs", "old", "deep", "er", "file.bin");
        SearchResults shown = engine.Search("", new SearchOptions { Count = 100, Sort = SortBy.Path });
        Assert.False(engine.Status.Roots.Single().Offline);

        WhileAway(tree, () =>
        {
            // What the list on the screen does for every row it shows: a file, a folder (with everything below it), a deep file.
            SearchRow? file = engine.RefreshEntry(top);
            Assert.NotNull(file);
            Assert.Equal(5, file.Size);                       // as the index has it
            Assert.True(file.Flags.HasFlag(EntryFlags.Offline));
            Assert.NotNull(engine.RefreshEntry(docs));
            Assert.NotNull(engine.RefreshEntry(deep));
            Assert.NotNull(engine.RefreshEntry(tree.Path));
            Assert.Null(engine.RefreshEntry(tree.Sub("never was.txt"))); // not in the index: nothing to keep
            IReadOnlyList<SearchRow> rows = shown.RefreshRows(0, 100);
            Assert.DoesNotContain(rows, row => row.IsGone);
            Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
            Assert.True(engine.Status.Roots.Single().Offline);
            Assert.True(engine.HasFolder(docs));              // it was read, and the index still has it
        });

        // It is back. Nothing was forgotten, without reading the disk again, and the first file that answers says so.
        Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
        SearchRow? back = engine.RefreshEntry(top);
        Assert.NotNull(back);
        Assert.False(back.Flags.HasFlag(EntryFlags.Offline));
        Assert.False(engine.Status.Roots.Single().Offline);
        Assert.Equal(1, engine.Search("file.bin").Total);

        // And what is really gone still leaves, a folder with everything below it.
        File.Delete(top);
        Directory.Delete(tree.Sub("docs", "old"), true);
        Assert.Null(engine.RefreshEntry(top));
        Assert.Null(engine.RefreshEntry(tree.Sub("docs", "old")));
        Assert.Equal(["docs", "docs/report.txt", "empty"], EngineTests.AllPaths(engine, tree.Path));
    }

    [Fact]
    public async Task A_file_that_cannot_be_asked_is_not_taken_for_gone()
    {
        // An error that is no "not found". Only Linux and macOS let a program make one: a folder that may not be passed.
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, EngineTests.Quiet, tree.Path);
        List<string> before = EngineTests.AllPaths(engine, tree.Path);
        string docs = tree.Sub("docs");
        File.SetUnixFileMode(docs, UnixFileMode.None);
        try
        {
            Assert.False(DiskNow.ReallyGone(tree.Sub("docs", "report.txt"), tree.Path));
            SearchRow? row = engine.RefreshEntry(tree.Sub("docs", "report.txt"));
            Assert.NotNull(row);
            Assert.Equal(3, row.Size);
            Assert.False(row.Flags.HasFlag(EntryFlags.Offline)); // the root is there, only this folder is closed
            Assert.NotNull(engine.RefreshEntry(tree.Sub("docs", "old")));
            Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
            // A full scan meets a folder it may not read: it stays, with what the index knows of it.
            engine.Rescan();
            await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
        }
        finally
        {
            File.SetUnixFileMode(docs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Changes_that_are_reported_while_the_root_is_away_remove_nothing()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, new EngineOptions { BackgroundRefresh = false, BatchMilliseconds = 50 }, tree.Path);
        engine.Feed!.Stop(tree.Path); // nobody watches now: only the events made up below arrive
        List<string> before = EngineTests.AllPaths(engine, tree.Path);
        long version = 0;
        WhileAway(tree, () =>
        {
            // What a system may still report about a disk that is going away.
            engine.Feed.SimulateEvent(tree.Sub("top.txt"), null, true);
            engine.Feed.SimulateEvent(tree.Sub("docs"), null, true);
            engine.Feed.SimulateEvent(tree.Sub("docs", "renamed.txt"), tree.Sub("docs", "report.txt"), true);
            engine.WhenIdleAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            Thread.Sleep(300);
            Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
            version = engine.Status.Files;
        });
        Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
        Assert.Equal(version, engine.Status.Files);

        // With the root back, the same reports about files that really went are believed.
        File.Delete(tree.Sub("top.txt"));
        Directory.Delete(tree.Sub("docs"), true);
        engine.Feed.SimulateEvent(tree.Sub("top.txt"), null, true);
        engine.Feed.SimulateEvent(tree.Sub("docs"), null, true);
        await Wait.Until(() => EngineTests.AllPaths(engine, tree.Path).SequenceEqual(["empty"]), "what is gone left the index");
    }

    /// <summary>A program that was given C:\Users\RUNNER~1 writes there, and Windows reports it under that name.</summary>
    [Fact]
    public async Task A_short_name_of_Windows_is_not_another_file()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has short names");
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        string folder = tree.Sub("A folder with a long name");
        Directory.CreateDirectory(folder);
        string file = System.IO.Path.Combine(folder, "a letter with a long name.txt");
        File.WriteAllText(file, "x");
        var text = new System.Text.StringBuilder(1024);
        _ = GetShortPathName(file, text, text.Capacity);
        Assert.SkipUnless(text.ToString().Contains('~'), "This drive makes no short names");
        using SearchEngine engine = await EngineTests.Started(data, new EngineOptions { BackgroundRefresh = false, BatchMilliseconds = 50 }, tree.Path);
        List<string> before = EngineTests.AllPaths(engine, tree.Path);
        engine.Feed!.Stop(tree.Path);
        // Only the folder itself, as C:\Users\RUNNER~1 is: the ones around it have their real names.
        string shortly = tree.Sub(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(text.ToString())!));
        engine.Feed.SimulateEvent(shortly, null, true);
        engine.Feed.SimulateEvent(System.IO.Path.Combine(shortly, System.IO.Path.GetFileName(file)), null, true);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
    }

    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "GetShortPathNameW")]
    private static extern int GetShortPathName(string path, System.Text.StringBuilder shortPath, int size);

    [Fact]
    public async Task A_scan_that_meets_a_root_that_went_away_keeps_its_entries()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, EngineTests.Quiet, tree.Path);
        List<string> before = EngineTests.AllPaths(engine, tree.Path);
        WhileAway(tree, () =>
        {
            engine.Rescan(full: true);
            engine.WhenIdleAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
            Assert.True(engine.Status.Roots.Single().Offline);
        });
        engine.Rescan();
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(before, EngineTests.AllPaths(engine, tree.Path));
        Assert.False(engine.Status.Roots.Single().Offline);
    }

    [Fact]
    public void A_folder_that_cannot_be_listed_because_its_root_went_away_stays()
    {
        // The root is looked at before a scan begins. This is the scan that is already below it when the root goes:
        // every folder it comes to "is not there".
        using TempFolder tree = Tree();
        using CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive);
        index.ScanRoot(tree.Path);
        int live = index.Live();
        Assert.Equal(10, live);
        string docs = tree.Sub("docs"), old = tree.Sub("docs", "old");
        WhileAway(tree, () =>
        {
            foreach (ScanMode mode in new[] { ScanMode.Full, ScanMode.Shallow, ScanMode.CatchUp })
                index.Scan([docs, old], mode, 2, [true, mode != ScanMode.CatchUp]);
            Assert.Equal(live, index.Live());
            Assert.True(index.FindPath(tree.Sub("docs", "old", "deep", "er", "file.bin")) >= 0);
        });
        // Back, and one folder really went: that one leaves, with what was in it.
        Directory.Delete(old, true);
        index.Scan([old], ScanMode.Full, 2);
        Assert.Equal(live - 5, index.Live());
        Assert.True(index.FindPath(old) < 0 && index.FindPath(tree.Sub("docs", "report.txt")) >= 0);
        // A file where a folder was: the folder leaves too.
        Directory.Delete(tree.Sub("empty"));
        File.WriteAllText(tree.Sub("empty"), "a file now");
        index.Scan([tree.Sub("empty")], ScanMode.Full, 1);
        Assert.True(index.FindPath(tree.Sub("empty")) < 0);
    }

    [Fact]
    public async Task Has_folder_is_true_only_for_a_folder_that_was_read()
    {
        using var data = new TempFolder("data");
        using var outside = new TempFolder("outside");
        using TempFolder tree = Tree();
        outside.File("behind the link.txt");
        tree.File("node_modules/left out.js");
        bool linked = false;
        try
        {
            Directory.CreateSymbolicLink(tree.Sub("link"), outside.Path);
            linked = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        try
        {
            using SearchEngine engine = await EngineTests.Started(data, EngineTests.Quiet, tree.Path);
            engine.SetExcludes(["node_modules"]);
            await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
            Assert.True(engine.HasFolder(tree.Path));
            Assert.True(engine.HasFolder(tree.Sub("docs")));
            Assert.True(engine.HasFolder(tree.Sub("docs", "old", "deep", "er") + Path.DirectorySeparatorChar));
            Assert.True(engine.HasFolder(tree.Sub("empty")));
            // An entry, found by searching, but nobody looked into it.
            Assert.Equal(1, engine.Search("kind:folder node_modules").Total);
            Assert.False(engine.HasFolder(tree.Sub("node_modules")));
            if (linked)
            {
                Assert.Equal(1, engine.Search("kind:folder link").Total);
                Assert.False(engine.HasFolder(tree.Sub("link")));
            }
            // No folder, no entry, outside every root, no path at all.
            Assert.False(engine.HasFolder(tree.Sub("top.txt")));
            Assert.False(engine.HasFolder(tree.Sub("not there")));
            Assert.False(engine.HasFolder(outside.Path));
            Assert.False(engine.HasFolder(""));
            Assert.False(engine.HasFolder("  "));
            // A new folder that the index only knows by name is not read yet.
            Directory.CreateDirectory(tree.Sub("docs", "fresh"));
            Assert.False(engine.HasFolder(tree.Sub("docs", "fresh")));
            engine.Rescan();
            await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
            Assert.True(engine.HasFolder(tree.Sub("docs", "fresh")));
        }
        finally
        {
            if (linked) Directory.Delete(tree.Sub("link"));
        }
    }
}
