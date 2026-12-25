using OddExplorer.Files;

namespace OddExplorer.Commands.Tests;

/// <summary>Everything that changes files.</summary>
public sealed class FileCommandTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    [Fact]
    public async Task Copy_writes_the_new_paths_and_leaves_the_originals()
    {
        string a = _room.File("a.txt", "one"), b = _room.File("Sub/b.txt", "two"), to = _room.Folder("To");
        var said = await _room.Do("copy", a, _room["Sub"], "-o", to);
        Assert.Equal([_room["To/a.txt"], _room["To/Sub"]], said.Lines);
        Assert.Equal("two", _room.Text("To/Sub/b.txt"));
        Assert.True(File.Exists(a) && File.Exists(b));
    }

    [Fact]
    public async Task Json_has_each_file_with_its_copy()
    {
        string a = _room.File("a b.txt"), to = _room.Folder("To");
        var row = (await _room.Do("copy", a, "-o", to, "--json")).Row;
        Assert.Equal(a, row.GetProperty("file").GetString());
        Assert.Equal(_room["To/a b.txt"], row.GetProperty("output").GetString());
        Assert.False(row.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task One_that_is_not_there_does_not_stop_the_others()
    {
        string to = _room.Folder("To");
        var said = await _room.Run("copy", _room["gone.txt"], _room.File("a.txt"), "-o", to, "--json");
        Assert.Equal(1, said.Code);
        Assert.Equal("not-found", said.Rows[0].GetProperty("error").GetString());
        Assert.Contains($"oddexplorer: {_room["gone.txt"]}: There is no such file.", said.Error);
        Assert.True(_room.Has("To/a.txt"));
    }

    [Fact]
    public async Task A_taken_name_is_asked_for_and_nothing_is_changed_in_a_script()
    {
        string a = _room.File("a.txt", "new");
        _room.File("To/a.txt", "old");
        var said = await _room.Run("copy", a, "-o", _room["To"]);
        Assert.Equal(3, said.Code);
        Assert.Contains("Add --yes if you want that", said.Error);
        Assert.Equal("old", _room.Text("To/a.txt"));

        Assert.Equal(3, (await _room.Run(["copy", a, "-o", _room["To"]], answers: "\n")).Code); // Enter means no
        Assert.Equal("old", _room.Text("To/a.txt"));
        Assert.Equal(0, (await _room.Run(["copy", a, "-o", _room["To"]], answers: "y\n")).Code);
        Assert.Equal("new", _room.Text("To/a.txt"));
        await _room.Do("undo");
        Assert.Equal("old", _room.Text("To/a.txt"));
    }

    [Theory]
    [InlineData("replace", "new", 1)]
    [InlineData("skip", "old", 1)]
    [InlineData("keep-both", "old", 2)]
    public async Task What_happens_with_a_taken_name_can_be_said_before(string choice, string there, int files)
    {
        _room.File("To/a.txt", "old");
        await _room.Do("copy", _room.File("a.txt", "new"), "-o", _room["To"], "--if-exists", choice);
        Assert.Equal(there, _room.Text("To/a.txt"));
        Assert.Equal(files, _room.Names("To").Length);
    }

    [Theory]
    [InlineData(1, "new")]
    [InlineData(-1, "old")]
    public async Task Newer_only_replaces_older_ones(int days, string stays)
    {
        string old = _room.File("To/a.txt", "old"), a = _room.File("a.txt", "new");
        File.SetLastWriteTimeUtc(a, File.GetLastWriteTimeUtc(old).AddDays(days));
        await _room.Do("copy", a, "-o", _room["To"], "--if-exists", "newer");
        Assert.Equal(stays, _room.Text("To/a.txt"));
    }

    [Fact]
    public async Task Folders_with_the_same_name_are_put_together_and_say_which_files_are_in_the_way()
    {
        _room.File("Trip/a.txt", "new");
        _room.File("Trip/b.txt", "new");
        _room.File("To/Trip/a.txt", "old");
        _room.File("To/Trip/c.txt", "old");
        var said = await _room.Run("copy", _room["Trip"], "-o", _room["To"]);
        Assert.Equal(3, said.Code);
        Assert.Contains("Replace 1 file in", said.Error);
        await _room.Do("copy", _room["Trip"], "-o", _room["To"], "--yes");
        Assert.Equal(["a.txt", "b.txt", "c.txt"], _room.Names("To/Trip"));
        Assert.Equal("new", _room.Text("To/Trip/a.txt"));
    }

    [Fact]
    public async Task A_dry_run_changes_nothing_and_says_what_would_be()
    {
        string a = _room.File("a.txt");
        _room.File("To/a.txt", "old");
        foreach (string[] words in (string[][])[["copy", a, "-o", _room["To"]], ["move", a, "-o", _room["To"]], ["delete", a], ["delete", a, "--forever"], ["rename", a, "b.txt"], ["duplicate", a], ["link", a, "-o", _room["To"]], ["new-folder", _room["N"]], ["new-file", _room["n.txt"]]])
        {
            var said = await _room.Do([.. words, "--dry-run"]);
            Assert.NotEmpty(said.Lines);
            Assert.Contains("Nothing was changed.", said.Error);
        }

        Assert.Equal(["To", "a.txt"], _room.Names());
        Assert.Equal("old", _room.Text("To/a.txt"));
        Assert.Equal(1, (await _room.Run("undo")).Code);
    }

    [Fact]
    public async Task Copy_into_its_own_folder_makes_another_one()
    {
        var said = await _room.Do("copy", _room.File("a.txt"), "-o", _room.Files);
        Assert.Equal(2, _room.Names().Length);
        Assert.NotEqual(_room["a.txt"], Assert.Single(said.Lines));
    }

    [Fact]
    public async Task A_target_can_be_a_new_folder()
    {
        _room.File("Photos/a.txt");
        await _room.Do("copy", _room["Photos"], "-o", _room["Backup"], "--dry-run");
        Assert.Equal(["Photos"], _room.Names());
        await _room.Do("copy", _room["Photos"], "-o", _room["Backup"]);
        Assert.True(_room.Has("Backup/Photos/a.txt"));
        await _room.Do("undo", "--times", "2");
        Assert.Equal(["Photos"], _room.Names());
        await _room.Do("move", _room["Photos/a.txt"], "-o", _room["Other"]);
        Assert.True(_room.Has("Other/a.txt"));
    }

    [Fact]
    public async Task A_target_in_a_folder_that_is_not_there_is_a_mistake()
    {
        var said = await _room.Run("copy", _room.File("a.txt"), "-o", _room["Typo/Backup"]);
        Assert.Equal(1, said.Code);
        Assert.Contains("There is no such folder", said.Error);
        // Somebody wants another name for the file, and gets no folder "b.txt".
        Assert.Equal(2, (await _room.Run("move", _room["a.txt"], "-o", _room["b.txt"])).Code);
        // Nothing to copy: no folder either.
        Assert.NotEqual(0, (await _room.Run("copy", _room["not there.txt"], "-o", _room["Backup"])).Code);
        Assert.Equal(["a.txt"], _room.Names());
        Assert.Equal(2, (await _room.Run("copy", _room["a.txt"])).Code);
    }

    [Fact]
    public async Task Move_takes_it_there_and_undo_brings_it_back()
    {
        string a = _room.File("a.txt");
        Assert.Equal([_room["To/a.txt"]], (await _room.Do("move", a, "-o", _room.Folder("To"))).Lines);
        Assert.False(File.Exists(a));
        await _room.Do("undo");
        Assert.True(File.Exists(a));
        await _room.Do("redo");
        Assert.False(File.Exists(a));
    }

    [Fact]
    public async Task Duplicate_stands_beside_it()
    {
        await _room.Do("duplicate", _room.File("a.txt", "same"));
        string other = Assert.Single(_room.Names(), name => name != "a.txt");
        Assert.Equal("same", _room.Text(other));
    }

    [Fact]
    public async Task Rename_one()
    {
        Assert.Equal([_room["b.txt"]], (await _room.Do("rename", _room.File("a.txt"), "b.txt")).Lines);
        _room.File("c.txt");
        var said = await _room.Run("rename", _room["b.txt"], "c.txt", "--json");
        Assert.Equal(1, said.Code);
        Assert.Equal("name-taken", said.Row.GetProperty("error").GetString());
        Assert.Equal(2, (await _room.Run("rename", _room["b.txt"], "")).Code);
        Assert.Equal(1, (await _room.Run("rename", _room["b.txt"], "a/b.txt")).Code);
        await _room.Do("rename", _room["b.txt"], "B.txt"); // only the capitals
        Assert.Equal(["B.txt", "c.txt"], _room.Names());
    }

    [Fact]
    public async Task Rename_many_with_the_rules_of_the_window()
    {
        foreach (string name in (string[])["IMG 1.JPG", "IMG 2.JPG", "IMG 3.JPG"])
            _room.File(name);
        string[] files = [_room["IMG 1.JPG"], _room["IMG 2.JPG"], _room["IMG 3.JPG"]];
        var shown = await _room.Do(["rename-many", .. files, "--front", "Trip", "--drop-name", "--number", "--digits", "3", "--extension", "lower", "--dry-run"]);
        Assert.Equal(3, shown.Lines.Length);
        Assert.Contains("->", shown.Out);
        Assert.Equal("IMG 1.JPG", _room.Names()[0]);

        await _room.Do(["rename-many", .. files, "--find", "img", "--replace", "Beach"]);
        Assert.Equal(["Beach 1.JPG", "Beach 2.JPG", "Beach 3.JPG"], _room.Names());
        await _room.Do(["rename-many", .. _room.Names().Select(name => _room[name]), "--regex", "--find", @"^Beach (\d)", "--replace", "$1 Sea", "--extension", "lower"]);
        Assert.Equal(["1 Sea.jpg", "2 Sea.jpg", "3 Sea.jpg"], _room.Names());
        await _room.Do("undo");
        Assert.Equal(["Beach 1.JPG", "Beach 2.JPG", "Beach 3.JPG"], _room.Names());
    }

    [Fact]
    public async Task Rename_many_does_all_or_none()
    {
        string a = _room.File("a1.txt"), b = _room.File("a2.txt");
        var said = await _room.Run("rename-many", a, b, "--front", "same", "--drop-name", "--json");
        Assert.Equal(1, said.Code);
        Assert.All(said.Rows, row => Assert.Equal("name-taken", row.GetProperty("error").GetString()));
        Assert.Equal(["a1.txt", "a2.txt"], _room.Names());
        Assert.Equal(2, (await _room.Run("rename-many", a, "--start", "3")).Code);
        Assert.Equal(2, (await _room.Run("rename-many", a, "--regex", "--find", "(")).Code);
        Assert.Contains("No name changes", (await _room.Do("rename-many", a)).Error);
    }

    [Fact]
    public async Task New_folders_and_files()
    {
        Assert.Equal([_room["N"]], (await _room.Do("new-folder", _room["N"])).Lines);
        await _room.Do("new-file", _room["N/empty.txt"]);
        Assert.Equal("", _room.Text("N/empty.txt"));
        Assert.Equal(0, (await _room.Run(["new-file", _room["N/list.txt"], "--from", "-"], null, input: "Milk\n")).Code);
        Assert.Equal("Milk\n", _room.Text("N/list.txt"));
        Assert.Equal(1, (await _room.Run("new-file", _room["N/list.txt"])).Code); // never over one that is there
        Assert.Equal("Milk\n", _room.Text("N/list.txt"));
        Assert.Equal("not-found", (await _room.Run("new-folder", _room["X/Y"], "--json")).Row.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Links_lead_to_the_file()
    {
        string a = _room.File("a.txt");
        string link = Assert.Single((await _room.Do("link", a, "-o", _room.Folder("To"))).Lines);
        Assert.StartsWith(_room["To"], link);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(a, new FileInfo(link).ResolveLinkTarget(true)!.FullName);
    }

    [Fact]
    public async Task Deleted_files_are_in_the_trash_and_come_back()
    {
        string a = _room.File("a.txt", "mine"), b = _room.File("b.txt");
        Assert.Equal([a, b], (await _room.Do("delete", a, b)).Lines);
        Assert.Empty(_room.Names());
        Assert.Equal(2, (await _room.Do("trash")).Lines.Length);
        var row = (await _room.Do("trash", "a.t", "--json")).Row;
        Assert.Equal((a, "a.txt"), (row.GetProperty("file").GetString(), row.GetProperty("name").GetString()));
        Assert.Equal(1, (await _room.Run("trash", "nothing like it")).Code);

        Assert.Equal([a], (await _room.Do("put-back", "a.txt")).Lines);
        Assert.Equal("mine", _room.Text("a.txt"));
        Assert.Equal([b], (await _room.Do("put-back", b)).Lines);
        Assert.Equal("not-in-trash", (await _room.Run("put-back", b, "--json")).Row.GetProperty("error").GetString());
        Assert.Equal(1, (await _room.Run("trash")).Code);
    }

    [Fact]
    public async Task Of_two_with_the_same_name_the_last_one_comes_back()
    {
        await _room.Do("delete", _room.File("a.txt", "first"));
        await Task.Delay(50);
        await _room.Do("delete", _room.File("a.txt", "second"));
        Assert.Contains("2 times", (await _room.Do("put-back", "a.txt")).Error);
        Assert.Equal("second", _room.Text("a.txt"));
    }

    [Fact]
    public async Task Deleting_forever_is_always_asked_for_and_shows_what_goes()
    {
        string a = _room.File("a.txt");
        var said = await _room.Run("delete", a, "--forever");
        Assert.Equal(3, said.Code);
        Assert.Contains(a, said.Error);
        Assert.True(File.Exists(a));
        await _room.Do("delete", a, "--forever", "--yes");
        Assert.False(File.Exists(a));
        Assert.Equal(1, (await _room.Run("trash")).Code);
    }

    [Fact]
    public async Task What_the_trash_does_not_take_stays_unless_forever_is_there()
    {
        ((FolderTrash)_room.Home.Trash!).Takes = _ => false;
        string a = _room.File("a.txt");
        var said = await _room.Run("delete", a, "--yes", "--json");
        Assert.Equal(1, said.Code);
        Assert.Equal("no-trash", said.Rows[0].GetProperty("error").GetString());
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task The_setting_to_ask_before_deleting_counts_here_too()
    {
        string a = _room.File("a.txt");
        await _room.Do("settings", "ask-before-deleting", "on");
        Assert.Equal(3, (await _room.Run("delete", a)).Code);
        await _room.Do("delete", a, "--yes");
        Assert.False(File.Exists(a));
    }

    [Fact]
    public async Task Emptying_the_trash_is_asked_for()
    {
        await _room.Do("delete", _room.File("a.txt"), _room.File("b.txt"), _room.File("c.txt"));
        Assert.Equal(3, (await _room.Run("empty-trash")).Code);
        await _room.Do("empty-trash", "a.txt", "--yes");
        Assert.Equal(2, (await _room.Do("trash")).Lines.Length);
        await _room.Do("empty-trash", "--yes");
        Assert.Equal(1, (await _room.Run("trash")).Code);
        Assert.Contains("is empty", (await _room.Do("empty-trash", "--yes")).Error);
    }

    [Fact]
    public async Task Undo_shows_the_next_step_and_goes_back_several()
    {
        string a = _room.File("a.txt");
        await _room.Do("rename", a, "b.txt");
        await _room.Do("rename", _room["b.txt"], "c.txt");
        var row = (await _room.Do("undo", "--dry-run", "--json")).Row;
        Assert.Equal(("rename", 1), (row.GetProperty("step").GetString(), row.GetProperty("count").GetInt32()));
        Assert.Equal(["c.txt"], _room.Names());
        await _room.Do("undo", "--times", "2");
        Assert.Equal(["a.txt"], _room.Names());
        Assert.Contains("There is nothing to undo.", (await _room.Run("undo")).Error);
        await _room.Do("redo", "--times", "5");
        Assert.Equal(["c.txt"], _room.Names());
    }

    [Fact]
    public async Task Nothing_was_cut_off()
    {
        Assert.Contains("Nothing was cut off", (await _room.Do("unfinished")).Error);
        Assert.Equal(1, (await _room.Run("unfinished", "go-on")).Code);
        Assert.Equal(2, (await _room.Run("unfinished", "explode")).Code);
    }

    [Fact]
    public async Task A_copy_that_may_be_torn_is_named_until_somebody_leaves_it()
    {
        string copy = _room["copy.txt"];
        File.WriteAllText(copy, "half");
        string journal = Directory.CreateDirectory(_room.Home.Journal).FullName;
        var encode = typeof(Files.FileJobs).Assembly.GetType("OddExplorer.Files.Journal")!.GetMethod("Encode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
        File.WriteAllText(Path.Combine(journal, "1.report"), (string)encode.Invoke(null, [new[] { "MayBeTorn", copy }])!);
        for (int i = 0; i < 2; i++)
            Assert.Contains(copy + ": This copy may not be complete, or", (await _room.Do("unfinished")).Error);
        await _room.Do("unfinished", "leave");
        Assert.Contains("Nothing was cut off", (await _room.Do("unfinished")).Error);
        Assert.Equal("half", File.ReadAllText(copy));
    }

    [Fact]
    public async Task Names_come_from_a_pipe_a_file_and_wildcards()
    {
        for (int i = 0; i < 5; i++)
            _room.File($"n{i}.txt");
        _room.File("other.md");
        string to = _room.Folder("To"), pipe = string.Join("\r\n", _room["n0.txt"], _room["n1.txt"], "");
        var said = await _room.Run(["copy", "--files-from", "-", "-o", to], null, pipe);
        Assert.Equal((0, 2), (said.Code, said.Lines.Length));
        string list = _room.File("list", _room["n2.txt"] + "\n");
        await _room.Do("copy", "--files-from", list, "-o", to);
        await _room.Do("copy", _room["n*.txt"], "-o", to, "--if-exists", "skip");
        Assert.Equal(["n0.txt", "n1.txt", "n2.txt", "n3.txt", "n4.txt"], _room.Names("To"));
        Assert.Contains("Nothing fits", (await _room.Run("copy", _room["*.zip"], "-o", to)).Error);
    }

    [Fact]
    public async Task Odd_names_are_only_names()
    {
        string deep = string.Join('/', Enumerable.Repeat(new string('d', 60), 6)); // over 260 letters, which old Windows did not take
        string[] names = ["-dash.txt", "two  spaces .txt", "日本語.txt", "Ünïcödé.txt", "עברית.txt", "🎉.txt", "a'b.txt", "$x & y;.txt", "#%20.txt", "[1].txt", deep + "/far.txt"];
        foreach (string name in names)
            _room.File(name, name);
        string to = _room.Folder("To");
        await _room.Do(["copy", "-o", to, "--", .. names.Select(name => _room[name])]);
        foreach (string name in names)
            Assert.Equal(name, File.ReadAllText(Path.Combine(to, Path.GetFileName(name))));
        await _room.Do(["delete", .. _room.Names("To").Select(name => Path.Combine(to, name))]);
        Assert.Empty(_room.Names("To"));
        await _room.Do("undo");
        Assert.Equal(names.Length, _room.Names("To").Length);
    }

    [Fact]
    public async Task Upper_and_lower_case_are_two_files_only_where_the_system_says_so()
    {
        _room.File("a.txt", "small");
        if (!OperatingSystem.IsLinux())
            return;
        _room.File("A.txt", "large");
        await _room.Do("copy", _room["a.txt"], _room["A.txt"], "-o", _room.Folder("To"));
        Assert.Equal(["A.txt", "a.txt"], _room.Names("To"));
    }

    [Fact]
    public async Task Thousands_of_files()
    {
        for (int i = 0; i < 1000; i++)
            _room.File($"Many/f{i:0000}.txt", "");
        var said = await _room.Do("move", _room["Many/*.txt"], "-o", _room.Folder("To"));
        Assert.Equal(1000, said.Lines.Length);
        Assert.Empty(_room.Names("Many"));
        await _room.Do("undo");
        Assert.Equal(1000, _room.Names("Many").Length);
    }

    [Fact]
    public async Task Ctrl_C_leaves_nothing_half_made()
    {
        string big = _room["big.bin"];
        await using (var file = File.Create(big))
            file.SetLength(600_000_000);
        using var stop = new CancellationTokenSource();
        stop.CancelAfter(60);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var said = await _room.Run(["copy", big, "-o", _room.Folder("To"), "--check", "on"], null, null, stop.Token);
        // A very fast disk may be done by then.
        if (said.Code == 0)
            return;
        Assert.Equal(130, said.Code);
        Assert.True(clock.ElapsedMilliseconds < 1500, $"It took {clock.ElapsedMilliseconds} ms to stop.");
        // It came right after the last byte: then the copy is whole, and stays as those of a longer job do.
        if (_room.Names("To") is ["big.bin"])
            Assert.Equal(new FileInfo(big).Length, new FileInfo(_room["To/big.bin"]).Length);
        else
            Assert.Empty(_room.Names("To"));
        Assert.True(File.Exists(big));
    }
}
