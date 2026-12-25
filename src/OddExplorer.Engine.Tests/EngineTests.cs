namespace OddExplorer.Engine.Tests;

/// <summary>The engine on real (made-up) folders in the temp folder: scanning, saving, loading, catching up.</summary>
public class EngineTests
{
    internal static EngineOptions Quiet => new() { Watch = false, BackgroundRefresh = false };

    internal static async Task<SearchEngine> Started(TempFolder data, EngineOptions? options = null, params string[] roots)
    {
        SearchEngine engine = SearchEngine.Open(data.Path, options ?? Quiet);
        foreach (string root in roots) engine.AddRoot(root);
        engine.Start();
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        return engine;
    }

    internal static List<string> Names(SearchEngine engine, string query) =>
        engine.Search(query, new SearchOptions { Count = 100_000, Sort = SortBy.Path }).Rows.Select(r => r.Name).ToList();

    /// <summary>Every path in the index below a root, relative, sorted: for comparing with the disk.</summary>
    internal static List<string> AllPaths(SearchEngine engine, string root)
    {
        var rows = engine.Search(new SearchQuery { InFolder = root }, new SearchOptions { Count = int.MaxValue, Sort = SortBy.Path }).Rows;
        return rows.Select(r => Path.GetRelativePath(root, r.Path).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    internal static List<string> DiskPaths(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();

    [Fact]
    public async Task Scans_a_tree_and_finds_things()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("Documents/report 2024.pdf", new string('x', 2000));
        tree.File("Documents/notes.txt");
        tree.File("Pictures/holiday/IMG_0001.jpg");
        tree.Dir("empty folder");
        using SearchEngine engine = await Started(data, null, tree.Path);

        EngineStatus status = engine.Status;
        Assert.Equal(EngineState.Ready, status.State);
        Assert.Equal(3, status.Files);
        Assert.Equal(5, status.Folders); // root, Documents, Pictures, holiday, empty folder
        Assert.False(status.LoadedFromDisk);
        Assert.Equal(DiskPaths(tree.Path), AllPaths(engine, tree.Path));

        SearchRow row = engine.Search("report").Rows.Single();
        Assert.Equal("report 2024.pdf", row.Name);
        Assert.Equal(tree.Sub("Documents"), row.Folder);
        Assert.Equal(2000, row.Size);
        Assert.Equal(FileKind.Document, row.Kind);
        Assert.True(Math.Abs((row.ModifiedUtc - DateTime.UtcNow).TotalMinutes) < 5);
        Assert.Equal(["holiday"], Names(engine, "kind:folder holi"));
    }

    [Fact]
    public async Task Deep_wide_and_odd_names()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        string deep = string.Join('/', Enumerable.Range(0, 40).Select(i => "d" + i));
        tree.File(deep + "/bottom.txt");
        for (int i = 0; i < 3000; i++) tree.File($"wide/file{i:0000}.dat", "");
        string[] odd =
        [
            "résumé (final) [v2].pdf", "日本語のファイル.txt", "Ελληνικά.txt", "Привет.txt", "مرحبا.txt", "emoji 👍🏽 file.txt",
            "  leading space.txt", "trailing.dots...txt", "semi;colon,comma.txt", "100% #1 & more + = @home ~ `tick' {x}.txt",
            "UPPER.TXT", ".hidden", "noextension", "a.b.c.d.e", new string('n', 200) + ".txt",
        ];
        foreach (string name in odd) tree.File("odd/" + name);
        if (!OperatingSystem.IsWindows())
        {
            // Names Windows cannot have.
            tree.File("odd/back\\slash.txt");
            tree.File("odd/colon:star*question?.txt");
            tree.File("odd/quote\"pipe|less<more>.txt");
            tree.File("odd/new\nline.txt");
        }
        using SearchEngine engine = await Started(data, null, tree.Path);
        Assert.Equal(DiskPaths(tree.Path), AllPaths(engine, tree.Path));
        Assert.Equal(["bottom.txt"], Names(engine, "bottom"));
        Assert.Equal(3000, engine.Search("in:wide").Total);
        Assert.Equal(["résumé (final) [v2].pdf"], Names(engine, "resume final"));
        Assert.Equal(["emoji 👍🏽 file.txt"], Names(engine, "👍🏽"));
        Assert.Single(Names(engine, new string('n', 200)));
        SearchRow bottom = engine.Search("bottom").Rows.Single();
        Assert.Equal(tree.Sub(deep.Split('/')), bottom.Folder);
        Assert.True(File.Exists(bottom.Path));
    }

    [Fact]
    public async Task Case_of_names_follows_the_file_system()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("Readme.md");
        bool sensitive = !File.Exists(tree.Sub("README.MD"));
        if (sensitive) tree.File("README.MD");
        using SearchEngine engine = await Started(data, new EngineOptions { Watch = false, BackgroundRefresh = false, CaseSensitiveNames = sensitive }, tree.Path);
        Assert.Equal(sensitive ? 2 : 1, engine.Search("readme").Total);
        Assert.Equal(DiskPaths(tree.Path), AllPaths(engine, tree.Path));
    }

    [Fact]
    public async Task Links_are_entries_and_are_never_followed()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        using var outside = new TempFolder("outside");
        outside.File("secret.txt");
        tree.File("a/b/real.txt");
        try
        {
            // A circle (a/b/up -> a), a link out of the tree, one to a file, and a dead one.
            Directory.CreateSymbolicLink(tree.Sub("a", "b", "up"), tree.Sub("a"));
            Directory.CreateSymbolicLink(tree.Sub("out"), outside.Path);
            File.CreateSymbolicLink(tree.Sub("link to real.txt"), tree.Sub("a", "b", "real.txt"));
            File.CreateSymbolicLink(tree.Sub("dead.txt"), tree.Sub("nowhere.txt"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not let the test make symbolic links: " + e.Message);
        }
        using SearchEngine engine = await Started(data, null, tree.Path);
        Assert.Equal(0, engine.Search("secret").Total);
        Assert.Equal(["real.txt"], Names(engine, "real -link"));
        SearchRow up = engine.Search("up").Rows.Single();
        Assert.True((up.Flags & EntryFlags.Link) != 0);
        Assert.True((engine.Search("out").Rows.Single().Flags & EntryFlags.Link) != 0);
        Assert.True((engine.Search("\"link to real\"").Rows.Single().Flags & EntryFlags.Link) != 0);
        Assert.Equal(1, engine.Search("dead").Total);
        // a, b, up, real.txt, out, link, dead
        Assert.Equal(7, AllPaths(engine, tree.Path).Count);
    }

    [Fact]
    public async Task Windows_junction_circle_is_not_followed()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Junctions are a Windows thing.");
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("a/real.txt");
        // mklink /J needs no special rights.
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{tree.Sub("a", "loop")}\" \"{tree.Path}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using (var process = System.Diagnostics.Process.Start(start)!)
        {
            process.WaitForExit(10_000);
            if (process.ExitCode != 0) Assert.Skip("Could not make a junction.");
        }
        try
        {
            using SearchEngine engine = await Started(data, null, tree.Path);
            Assert.Equal(1, engine.Search("real").Total);
            Assert.True((engine.Search("loop").Rows.Single().Flags & EntryFlags.Link) != 0);
        }
        finally
        {
            Directory.Delete(tree.Sub("a", "loop")); // removes the junction, not what it points to
        }
    }

    [Fact]
    public async Task Folder_without_rights_is_skipped_and_counted()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Taking rights away needs ACL calls on Windows; covered on Linux and macOS.");
        if (Environment.UserName == "root") Assert.Skip("root may read everything.");
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("open/a.txt");
        tree.File("locked/b.txt");
        File.SetUnixFileMode(tree.Sub("locked"), UnixFileMode.None);
        try
        {
            using SearchEngine engine = await Started(data, null, tree.Path);
            Assert.Equal(1, engine.Status.UnreadableFolders);
            Assert.Equal(["a.txt"], Names(engine, "txt"));
            Assert.Equal(["locked"], Names(engine, "locked"));
            Assert.Contains(engine.Status.Warnings, w => w.Contains("could not be read"));
        }
        finally
        {
            File.SetUnixFileMode(tree.Sub("locked"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Excluded_folders_are_listed_but_not_entered()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("keep/a.txt");
        tree.File("$RECYCLE.BIN/deleted.txt");
        tree.File(".Trash-1000/files/old.txt");
        tree.File("node_modules/pkg/index.js");
        using SearchEngine engine = await Started(data, null, tree.Path);
        Assert.Equal(0, engine.Search("deleted").Total);
        Assert.Equal(0, engine.Search("old").Total);
        Assert.Equal(1, engine.Search("$recycle").Total);
        Assert.Equal(1, engine.Search("index.js").Total);

        // The list is the user's to change: now node_modules goes and the recycle bin comes.
        engine.SetExcludes(["node_modules", tree.Sub(".Trash-1000")]);
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, engine.Search("index.js").Total);
        Assert.Equal(1, engine.Search("node_modules").Total);
        Assert.Equal(1, engine.Search("deleted").Total);
        Assert.Equal(0, engine.Search("old").Total);
        Assert.Equal(["node_modules", tree.Sub(".Trash-1000")], engine.Excludes);
    }

    [Fact]
    public async Task Roots_can_be_added_and_removed_while_running()
    {
        using var data = new TempFolder("data");
        using var one = new TempFolder("one");
        using var two = new TempFolder("two");
        one.File("first.txt");
        two.File("second.txt");
        two.File("inner/third.txt");
        using SearchEngine engine = await Started(data, null, one.Path);
        Assert.Equal(0, engine.Search("second").Total);
        Assert.True(engine.AddRoot(two.Path + Path.DirectorySeparatorChar));
        Assert.False(engine.AddRoot(two.Path));
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.False(engine.AddRoot(two.Sub("inner"))); // inside a root already
        Assert.Equal(1, engine.Search("second").Total);
        Assert.Equal([one.Path, two.Path], engine.Roots);
        Assert.Equal(2, engine.Status.Roots.Count);

        Assert.True(engine.RemoveRoot(one.Path));
        Assert.False(engine.RemoveRoot(one.Path));
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, engine.Search("first").Total);
        Assert.Equal(2, engine.Search("in:" + two.Path + " txt").Total);
    }

    [Fact]
    public async Task A_root_inside_a_root_is_not_listed_twice()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("outer.txt");
        tree.File("node_modules/deep/inner.txt");
        // node_modules is excluded by the user, then chosen as a root of its own.
        SearchEngine engine = SearchEngine.Open(data.Path, Quiet);
        engine.SetExcludes(["node_modules"]);
        engine.AddRoot(tree.Path);
        engine.Start();
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, engine.Search("inner").Total);
        Assert.True(engine.AddRoot(tree.Sub("node_modules")));
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, engine.Search("inner").Total);
        Assert.Equal(1, engine.Search("node_modules kind:folder").Total);
        Assert.Equal(tree.Sub("node_modules", "deep", "inner.txt"), engine.Search("inner").Rows.Single().Path);
        engine.Dispose();
    }

    [Fact]
    public async Task Saved_index_loads_and_answers_the_same()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 300; i++) tree.File($"f{i % 9}/sub{i % 4}/file {i}.txt", new string('y', i));
        tree.File("Ünïcödé/名前.txt");
        List<string> before;
        using (SearchEngine engine = await Started(data, null, tree.Path))
        {
            before = AllPaths(engine, tree.Path);
            Assert.Equal(DiskPaths(tree.Path), before);
        }
        Assert.True(File.Exists(data.Sub("index.odx")));
        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode mode = File.GetUnixFileMode(data.Sub("index.odx"));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(data.Path));
        }
        Assert.Empty(Directory.GetFiles(data.Path, "*.tmp"));

        // Loaded without looking at the disk at all: same content.
        using SearchEngine again = SearchEngine.Open(data.Path, new EngineOptions { Watch = false, ScanOnStart = false });
        again.Start();
        await again.WhenIdleAsync(TestContext.Current.CancellationToken);
        Assert.True(again.Status.LoadedFromDisk);
        Assert.Equal(before, AllPaths(again, tree.Path));
        Assert.Equal(1, again.Search("名前").Total);
        Assert.Equal(17, again.Search("\"file 17.txt\"").Rows.Single().Size);
        Assert.Equal([tree.Path], again.Roots);
    }

    [Theory]
    [InlineData("cut-half")]
    [InlineData("cut-one")]
    [InlineData("cut-header")]
    [InlineData("empty")]
    [InlineData("flip-header")]
    [InlineData("flip-middle")]
    [InlineData("flip-last")]
    [InlineData("version")]
    [InlineData("garbage")]
    [InlineData("append")]
    public async Task Damaged_index_file_is_not_trusted_and_nothing_crashes(string damage)
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 200; i++) tree.File($"d{i % 5}/file{i}.txt");
        using (SearchEngine engine = await Started(data, null, tree.Path)) { }
        string file = data.Sub("index.odx");
        byte[] bytes = File.ReadAllBytes(file);
        switch (damage)
        {
            case "cut-half": bytes = bytes[..(bytes.Length / 2)]; break;
            case "cut-one": bytes = bytes[..^1]; break;
            case "cut-header": bytes = bytes[..20]; break;
            case "empty": bytes = []; break;
            case "flip-header": bytes[17] ^= 0x40; break;
            case "flip-middle": bytes[bytes.Length / 2] ^= 0x01; break;
            case "flip-last": bytes[^9] ^= 0x80; break;
            case "version": bytes[8] ^= 0x02; break;
            case "garbage": new Random(7).NextBytes(bytes); break;
            case "append": bytes = [.. bytes, 1, 2, 3]; break;
        }
        File.WriteAllBytes(file, bytes);

        // Loading alone: starts empty.
        using (SearchEngine loaded = SearchEngine.Open(data.Path, new EngineOptions { Watch = false, ScanOnStart = false }))
        {
            loaded.Start();
            await loaded.WhenIdleAsync(TestContext.Current.CancellationToken);
            Assert.False(loaded.Status.LoadedFromDisk);
            Assert.Equal(0, loaded.Search("file").Total);
        }
        // Normal start: scans again and is whole.
        File.WriteAllBytes(file, bytes);
        using SearchEngine engine2 = await Started(data);
        Assert.False(engine2.Status.LoadedFromDisk);
        Assert.Equal(DiskPaths(tree.Path), AllPaths(engine2, tree.Path));
    }

    [Fact]
    public async Task Both_ways_of_listing_a_folder_on_windows_see_the_same()
    {
        // The engine's own listing on Windows (one open per folder) against the ordinary .NET one, which it also
        // falls back to. Elsewhere there is only one way and this compares it with itself.
        using var tree = new TempFolder("tree");
        tree.File("a/one.txt", "12345");
        tree.File("a/b/two with a long name " + new string('x', 150) + ".bin", "1");
        tree.File("a/b/c/" + new string('y', 120) + "/" + new string('z', 120) + "/deep.txt", "123"); // a path over 260 letters
        tree.File("Ünïcödé/файл.txt", "12");
        tree.File(".hidden/x");
        tree.Dir("empty");
        for (int i = 0; i < 700; i++) tree.File($"many/file {i:000}.dat", new string('q', i % 7)); // more than one buffer full
        var seen = new List<List<string>>();
        try
        {
            foreach (bool oneHandle in new[] { true, false })
            {
                Scanner.OneHandleListing = oneHandle;
                using var data = new TempFolder("data");
                using SearchEngine engine = await Started(data, null, tree.Path);
                seen.Add(engine.Search(new SearchQuery { InFolder = tree.Path }, new SearchOptions { Count = int.MaxValue, Sort = SortBy.Path }).Rows
                    .Select(row => $"{Path.GetRelativePath(tree.Path, row.Path)} | {row.Size} | {row.ModifiedUtc.Ticks} | {row.Flags}").ToList());
                Assert.Equal(DiskPaths(tree.Path), AllPaths(engine, tree.Path));
                Assert.Equal(0, engine.Status.UnreadableFolders);
            }
        }
        finally
        {
            Scanner.OneHandleListing = true;
        }
        Assert.Equal(seen[1], seen[0]);
        Assert.True(seen[0].Count > 700);
    }

    [Fact]
    public void Every_single_flipped_byte_is_noticed()
    {
        var ix = new FakeIndex();
        for (int i = 0; i < 40; i++) ix.Add($"d{i % 3}/f{i}.txt", i);
        using var data = new TempFolder("data");
        string file = data.Sub("index.odx");
        IndexFile.Save(ix.Index, file, new Dictionary<string, string> { ["k"] = "v" });
        byte[] good = File.ReadAllBytes(file);
        var probe = new NameIndex(ix.Index.CaseSensitive);
        Assert.True(IndexFile.TryLoad(probe, file, out var meta));
        Assert.Equal("v", meta["k"]);
        Assert.Equal(ix.Index.Live, probe.Live);
        // Every byte, in memory: thousands of files written and read back take minutes where a virus scanner looks
        // at each one (ten minutes were not enough on the Windows machine of Actions).
        Assert.True(IndexFile.TryLoad(new NameIndex(ix.Index.CaseSensitive), new MemoryStream(good), out _));
        for (int at = 0; at < good.Length; at++)
        {
            byte[] bad = (byte[])good.Clone();
            bad[at] ^= 0x10;
            Assert.False(IndexFile.TryLoad(new NameIndex(ix.Index.CaseSensitive), new MemoryStream(bad), out _), "flip at byte " + at);
        }
        for (int length = 0; length < good.Length; length++)
            Assert.False(IndexFile.TryLoad(new NameIndex(ix.Index.CaseSensitive), new MemoryStream(good, 0, length), out _), "cut at byte " + length);
        // A few through the real file as well.
        for (int at = 3; at < good.Length; at += Math.Max(1, good.Length / 12))
        {
            byte[] bad = (byte[])good.Clone();
            bad[at] ^= 0x10;
            File.WriteAllBytes(file, bad);
            Assert.False(IndexFile.TryLoad(new NameIndex(ix.Index.CaseSensitive), file, out _), "flip in the file at byte " + at);
        }
        File.WriteAllBytes(file, good[..(good.Length / 2)]);
        Assert.False(IndexFile.TryLoad(new NameIndex(ix.Index.CaseSensitive), file, out _), "half a file");
        File.WriteAllBytes(file, good);
        Assert.True(IndexFile.TryLoad(new NameIndex(ix.Index.CaseSensitive), file, out _));
    }

    [Fact]
    public async Task Damaged_settings_and_usage_files_do_not_stop_the_engine()
    {
        using var data = new TempFolder("data");
        File.WriteAllText(data.Sub("engine.json"), "{ this is not json");
        File.WriteAllText(data.Sub("usage.json"), "[[[[");
        using var tree = new TempFolder("tree");
        tree.File("a.txt");
        using SearchEngine engine = await Started(data, null, tree.Path);
        Assert.Equal(1, engine.Search("a.txt").Total);
        engine.RecordOpened(tree.Sub("a.txt"), "a");
        Assert.Single(engine.RecentlyOpened(5));
    }

    [Fact]
    public async Task Catches_up_after_a_restart_by_folder_times()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 50; i++) tree.File($"keep{i % 5}/file{i}.txt");
        tree.File("goes/away.txt");
        tree.File("stays/renamed-old.txt");
        tree.File("stays/deleted.txt");
        tree.File("moves/inner/deep.txt");
        using (SearchEngine first = await Started(data, null, tree.Path)) { }

        // While the engine is not running:
        await Task.Delay(1100, TestContext.Current.CancellationToken); // file systems with whole-second folder times
        tree.File("keep1/new.txt");
        tree.File("brand/new/folder/x.txt");
        Directory.Delete(tree.Sub("goes"), true);
        File.Move(tree.Sub("stays", "renamed-old.txt"), tree.Sub("stays", "renamed-new.txt"));
        File.Delete(tree.Sub("stays", "deleted.txt"));
        Directory.Move(tree.Sub("moves", "inner"), tree.Sub("keep2", "inner"));

        using SearchEngine second = await Started(data);
        Assert.True(second.Status.LoadedFromDisk);
        Assert.Equal(DiskPaths(tree.Path), AllPaths(second, tree.Path));
        Assert.Equal(tree.Sub("keep2", "inner"), second.Search("deep.txt").Rows.Single().Folder);
    }

    [Fact]
    public async Task Catch_up_lists_only_changed_folders()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 40; i++) tree.File($"d{i % 8}/s/file{i}.txt");
        using (SearchEngine first = await Started(data, null, tree.Path)) { }
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        tree.File("d3/s/added.txt");

        // The scanner says how many entries it read from disk: one folder's worth, not the tree's.
        var index = new NameIndex(NameIndex.DefaultCaseSensitive);
        Assert.True(IndexFile.TryLoad(index, data.Sub("index.odx"), out _));
        if (!Volumes.FolderTimesTrusted(tree.Path)) Assert.Skip("The temp folder's file system does not keep folder times we rely on.");
        var scanner = new Scanner(index, new ExcludeList(EngineDefaults.Excludes, index.CaseSensitive));
        scanner.ScanRoot(index.RootIdOf(tree.Path), tree.Path, ScanMode.CatchUp, 2, ThreadPriority.Normal, default);
        Assert.Equal(6, scanner.Entries); // the 5 old files and the new one in d3/s
        Assert.True(index.FindPath(tree.Sub("d3", "s", "added.txt")) >= 0);
    }

    [Fact]
    public async Task A_scan_that_was_cut_short_is_finished_next_time()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 30; i++) tree.File($"d{i % 6}/file{i}.txt");
        using (SearchEngine first = await Started(data, null, tree.Path)) { }
        // Pretend the first scan never got to two of the folders: take what is in them out and mark them unread.
        var index = new NameIndex(NameIndex.DefaultCaseSensitive);
        Assert.True(IndexFile.TryLoad(index, data.Sub("index.odx"), out var meta));
        foreach (string name in new[] { "d1", "d4" })
        {
            int id = index.FindPath(tree.Sub(name));
            index.RemoveChildren(id);
            index.SetFlag(id, F.Listed, false);
        }
        IndexFile.Save(index, data.Sub("index.odx"), meta);
        using SearchEngine second = await Started(data);
        Assert.Equal(DiskPaths(tree.Path), AllPaths(second, tree.Path));
    }

    [Fact]
    public async Task A_root_that_is_not_there_keeps_its_entries_marked_offline()
    {
        using var data = new TempFolder("data");
        var tree = new TempFolder("tree");
        tree.File("on the stick/photo.jpg");
        using (SearchEngine first = await Started(data, null, tree.Path)) { }
        string parked = tree.Path + "-unplugged";
        Directory.Move(tree.Path, parked);
        try
        {
            using SearchEngine second = await Started(data);
            SearchRow row = second.Search("photo").Rows.Single();
            Assert.True((row.Flags & EntryFlags.Offline) != 0);
            Assert.True(second.Status.Roots.Single().Offline);
            Assert.Contains(second.Status.Warnings, w => w.Contains("not connected"));
            // Plugged in again:
            Directory.Move(parked, tree.Path);
            second.Rescan();
            await second.WhenIdleAsync(TestContext.Current.CancellationToken);
            Assert.False((second.Search("photo").Rows.Single().Flags & EntryFlags.Offline) != 0);
            Assert.False(second.Status.Roots.Single().Offline);
        }
        finally
        {
            if (Directory.Exists(parked)) Directory.Move(parked, tree.Path);
            tree.Dispose();
        }
    }

    [Fact]
    public async Task Refresh_reads_one_entry_from_disk()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        string file = tree.File("grows.txt", "12345");
        string doomed = tree.File("doomed.txt");
        using SearchEngine engine = await Started(data, null, tree.Path);
        Assert.Equal(5, engine.Search("grows").Rows.Single().Size);
        File.WriteAllText(file, new string('z', 999));
        File.Delete(doomed);
        Assert.Equal(999, engine.RefreshEntry(file)!.Size);
        Assert.Equal(999, engine.Search("grows").Rows.Single().Size);
        Assert.Null(engine.RefreshEntry(doomed));
        Assert.Equal(0, engine.Search("doomed").Total);
        Assert.Null(engine.RefreshEntry(tree.Sub("never was.txt")));

        File.WriteAllText(file, "1");
        SearchResults results = engine.Search("grows");
        Assert.Equal(999, results.Rows.Single().Size);          // what the index knew
        Assert.Equal(1, results.RefreshRows(0, 10).Single().Size); // what the disk says
    }

    [Fact]
    public async Task Search_while_scanning_and_status_events()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 4000; i++) tree.File($"d{i % 40}/file{i}.txt", "");
        using SearchEngine engine = SearchEngine.Open(data.Path, Quiet);
        var states = new System.Collections.Concurrent.ConcurrentQueue<EngineState>();
        int changed = 0;
        engine.StatusChanged += s => states.Enqueue(s.State);
        engine.IndexChanged += () => Interlocked.Increment(ref changed);
        engine.AddRoot(tree.Path);
        engine.Start();
        // Searching from several threads while the scan fills the index must simply work.
        Task[] searchers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            int last = 0;
            for (int i = 0; i < 200; i++)
            {
                int total = engine.Search("file").Total;
                Assert.True(total >= last);
                last = total;
            }
        }, TestContext.Current.CancellationToken)).ToArray();
        await engine.WhenIdleAsync(TestContext.Current.CancellationToken);
        await Task.WhenAll(searchers);
        Assert.Equal(4000, engine.Search("file").Total);
        Assert.Contains(EngineState.Loading, states);
        Assert.Contains(EngineState.Scanning, states);
        Assert.Equal(EngineState.Ready, states.Last());
        await Wait.Until(() => Volatile.Read(ref changed) > 0, "IndexChanged");
    }

    [Fact]
    public async Task Latest_search_wins()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 500; i++) tree.File($"d{i % 10}/file{i}.txt", "");
        using SearchEngine engine = await Started(data, null, tree.Path);
        Task<SearchResults?>[] tasks = Enumerable.Range(0, 30).Select(i => engine.SearchLatestAsync("file" + (i % 10))).ToArray();
        SearchResults?[] results = await Task.WhenAll(tasks);
        Assert.NotNull(results[^1]);
        Assert.Equal(engine.Search("file9").Total, results[^1]!.Total);
        Assert.Contains(results, r => r is null); // the superseded ones say so
    }

    [Fact]
    public async Task Use_is_remembered_across_restarts_and_can_be_forgotten()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        tree.File("rep.txt");
        tree.File("quarterly report.txt");
        tree.File("other.txt");
        using (SearchEngine engine = await Started(data, null, tree.Path))
        {
            Assert.Equal("rep.txt", engine.Search("rep").Rows[0].Name);
            engine.RecordOpened(tree.Sub("quarterly report.txt"), "rep");
            engine.RecordOpened(tree.Sub("other.txt"));
            engine.RecordOpened(tree.Sub("not in the index.txt"));
            Assert.Equal("quarterly report.txt", engine.Search("rep").Rows[0].Name);
            Assert.Equal(["other.txt", "quarterly report.txt"], engine.RecentlyOpened(10).Select(r => r.Name));
            Assert.Single(engine.RecentlyOpened(1));
        }
        using (SearchEngine engine = await Started(data))
        {
            Assert.Equal("quarterly report.txt", engine.Search("rep").Rows[0].Name);
            engine.LearnFromOpened = false;
            Assert.Equal("rep.txt", engine.Search("rep").Rows[0].Name);
            engine.RecordOpened(tree.Sub("rep.txt"), "quarterly"); // ignored while off
            engine.LearnFromOpened = true;
            Assert.Equal("quarterly report.txt", engine.Search("quarterly").Rows[0].Name);
            engine.ForgetOpened();
            Assert.Equal("rep.txt", engine.Search("rep").Rows[0].Name);
            Assert.Empty(engine.RecentlyOpened(10));
        }
        using (SearchEngine engine = await Started(data))
            Assert.Empty(engine.RecentlyOpened(10));
    }

    [Fact]
    public async Task Removed_entries_are_squeezed_out_on_save()
    {
        using var data = new TempFolder("data");
        using var tree = new TempFolder("tree");
        for (int i = 0; i < 3000; i++) tree.File($"junk/file{i}.tmp", "");
        tree.File("keep/a.txt");
        using (SearchEngine first = await Started(data, null, tree.Path)) { }
        long big = new FileInfo(data.Sub("index.odx")).Length;
        Directory.Delete(tree.Sub("junk"), true);
        using (SearchEngine second = await Started(data))
        {
            Assert.Equal(DiskPaths(tree.Path), AllPaths(second, tree.Path));
            Assert.Equal(0, second.Index.Dead);
        }
        Assert.True(new FileInfo(data.Sub("index.odx")).Length < big / 5);
        using SearchEngine third = await Started(data);
        Assert.Equal(DiskPaths(tree.Path), AllPaths(third, tree.Path));
    }
}
