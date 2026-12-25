using OddExplorer.Engine;

namespace OddExplorer.Commands.Tests;

/// <summary>Everything that only asks.</summary>
public sealed class FindCommandTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    private async Task Fill()
    {
        _room.File("Work/Budget 2026.xlsx", new string('b', 5000));
        _room.File("Work/Budget old.txt", "the annual meeting is on friday");
        _room.File("Pictures/beach.jpg", new string('p', 90_000));
        _room.File("Pictures/budget beach.png", "p");
        File.SetLastWriteTimeUtc(_room["Work/Budget old.txt"], DateTime.UtcNow.AddYears(-3));
        await _room.Do("index", "build", "--quiet");
    }

    [Fact]
    public async Task Without_a_list_it_says_how_to_make_one()
    {
        var said = await _room.Run("search", "budget");
        Assert.Equal(1, said.Code);
        Assert.Contains("oddexplorer index build", said.Error);
        Assert.False(Directory.Exists(_room.Home.Index));
    }

    [Fact]
    public async Task Search_with_typed_and_chosen_filters()
    {
        await Fill();
        Assert.Equal(3, (await _room.Do("search", "budget")).Lines.Length);
        string excel = _room["Work/Budget 2026.xlsx"], old = _room["Work/Budget old.txt"], beach = _room["Pictures/beach.jpg"], png = _room["Pictures/budget beach.png"];
        await Finds([excel], "budget", "2026");
        await Finds([excel], "budget", "ext:xlsx");
        await Finds([excel], "budget", "--extension", "XLSX");
        await Finds([excel, old], "budget", "-beach", "--sort", "name");
        await Finds([png], "budget", "--kind", "picture");
        await Finds([beach, png], "--kind", "picture", "--sort", "size");
        await Finds([png, beach], "--kind", "picture", "--sort", "size", "--reverse");
        await Finds([beach], "--larger", "50KB", "--kind", "picture");
        await Finds([png], "--smaller", "10", "--kind", "picture");
        await Finds([excel, old], "budget", "--in", _room["Work"], "--sort", "name");
        await Finds([old], "budget", "--changed", "older");
        await Finds([old], "budget", "--changed-before", DateTime.Now.AddYears(-1).ToString("yyyy-MM-dd"));
        await Finds([excel], "budget", "ext:xlsx", "--changed-after", DateTime.Now.AddDays(-2).ToString("yyyy-MM-dd"));
        await Finds([excel], "budget", "--sort", "size", "--limit", "1");
        await Finds([excel], "Budget 2026"); // in quotes in the terminal

        async Task Finds(string[] files, params string[] words) => Assert.Equal(files, (await _room.Do(["search", .. words])).Lines);
    }

    [Fact]
    public async Task Search_counts_and_ends_with_1_when_nothing_is_found()
    {
        await Fill();
        Assert.Equal("3", (await _room.Do("search", "budget", "--count")).Out.Trim());
        Assert.Equal(3, (await _room.Do("search", "budget", "--count", "--json")).Row.GetProperty("count").GetInt32());
        var none = await _room.Run("search", "zzqqxx");
        Assert.Equal((1, ""), (none.Code, none.Out));
        Assert.Equal("0", (await _room.Run("search", "zzqqxx", "--count")).Out.Trim());
    }

    [Fact]
    public async Task Json_print0_and_details()
    {
        await Fill();
        var row = (await _room.Do("search", "2026", "--json")).Row;
        Assert.Equal((_room["Work/Budget 2026.xlsx"], "Budget 2026.xlsx", _room["Work"], "document", false, 5000L),
            (row.GetProperty("path").GetString(), row.GetProperty("name").GetString(), row.GetProperty("folder").GetString(), row.GetProperty("kind").GetString(), row.GetProperty("isFolder").GetBoolean(), row.GetProperty("size").GetInt64()));
        Assert.True(Math.Abs((DateTimeOffset.Now - row.GetProperty("modified").GetDateTimeOffset()).TotalMinutes) < 5);
        Assert.Equal(_room["Work/Budget 2026.xlsx"] + "\0", (await _room.Do("search", "2026", "--print0")).Out);
        Assert.Contains(Say.Size(5000), (await _room.Do("search", "2026", "--details")).Out);
    }

    [Fact]
    public async Task Inside_files()
    {
        await Fill();
        Assert.Equal(1, (await _room.Run("search", "annual meeting", "--inside")).Code);
        await _room.Do("inside-files", "add", _room["Work"]);
        await _room.Do("index", "build");
        Assert.Equal([_room["Work/Budget old.txt"]], (await _room.Do("search", "annual meeting", "--inside")).Lines);
        Assert.Contains("annual meeting", (await _room.Do("search", "annual", "meeting", "--inside", "--excerpts", "--json")).Row.GetProperty("excerpt").GetString());
        Assert.Equal(2, (await _room.Run("search", "x", "--excerpts")).Code);
        Assert.Equal(2, (await _room.Run("search", "--inside")).Code);
    }

    [Fact]
    public async Task A_folder_that_is_not_in_the_list_is_looked_through()
    {
        await Fill();
        string stick = Directory.CreateDirectory(Path.Combine(_room.Root, "Stick", "Deep")).FullName;
        File.WriteAllText(Path.Combine(stick, "Budget stick.txt"), "123");
        File.WriteAllText(Path.Combine(stick, "Budget stick.jpg"), "123456");
        string folder = Path.GetDirectoryName(stick)!;
        Assert.Equal([Path.Combine(stick, "Budget stick.jpg"), Path.Combine(stick, "Budget stick.txt")], (await _room.Do("search", "budget", "--in", folder)).Lines);
        Assert.Equal([Path.Combine(stick, "Budget stick.txt")], (await _room.Do("search", "budget", "ext:txt", "--in", folder)).Lines);
        Assert.Equal([Path.Combine(stick, "Budget stick.jpg")], (await _room.Do("search", "--larger", "5", "--in", folder)).Lines);
        Assert.Equal(1, (await _room.Run("search", "nothing", "--in", folder)).Code);
        Assert.Equal(1, (await _room.Run("search", "x", "--in", _room["gone"])).Code);
    }

    [Fact]
    public async Task List_shows_a_folder_as_the_window_does()
    {
        _room.File("b10.txt", "1234567");
        _room.File("b9.txt", "1");
        _room.File("Zoo/in.txt", "12345");
        await _room.Do("settings", "folders-first", "on"); // a Mac starts without
        Assert.Equal([_room["Zoo"], _room["b9.txt"], _room["b10.txt"]], (await _room.Do("list", _room.Files)).Lines);
        Assert.Equal([_room["Zoo"], _room["b10.txt"], _room["b9.txt"]], (await _room.Do("list", _room.Files, "--sort", "size")).Lines);
        await _room.Do("index", "build");
        Assert.Contains((await _room.Do("list", _room.Files, "--sizes", "--json")).Rows, row => row.GetProperty("name").GetString() == "Zoo" && row.GetProperty("size").GetInt64() == 5);
        Assert.Equal(1, (await _room.Run("list", _room["gone"])).Code);
    }

    [Fact]
    public async Task Hidden_files_are_shown_when_asked_for()
    {
        string hidden = _room.File(".secret");
        if (OperatingSystem.IsWindows())
            File.SetAttributes(hidden, FileAttributes.Hidden);
        Assert.Empty((await _room.Do("list", _room.Files)).Lines);
        Assert.Single((await _room.Do("list", _room.Files, "--hidden")).Lines);
    }

    [Fact]
    public async Task Sizes_and_the_largest()
    {
        await Fill();
        var sizes = await _room.Do("sizes", _room.Files, "--json");
        Assert.Equal([_room["Pictures"], _room["Work"]], sizes.Rows.Select(row => row.GetProperty("path").GetString()));
        Assert.Equal((90_001, 2), (sizes.Rows[0].GetProperty("size").GetInt64(), sizes.Rows[0].GetProperty("files").GetInt64()));
        Assert.Contains(_room["Pictures/beach.jpg"], (await _room.Do("largest", "--limit", "1")).Lines[0]);
        Assert.Contains(_room["Work/Budget 2026.xlsx"], (await _room.Do("largest", _room["Work"], "--limit", "1")).Lines[0]);
        Assert.True((await _room.Do("largest", "--folders", "--json")).Rows[0].GetProperty("isFolder").GetBoolean());
        var other = await _room.Run("sizes", _room.Root);
        Assert.Equal(1, other.Code);
        Assert.Contains("folders add", other.Error);
    }

    [Fact]
    public async Task Duplicates_are_found_and_one_always_stays()
    {
        string same = new('s', 3000);
        _room.File("a.txt", same);
        _room.File("Sub/b.txt", same);
        _room.File("Sub/c.txt", same);
        _room.File("other.txt", new string('o', 3000));
        await _room.Do("index", "build");
        var row = (await _room.Do("duplicates", _room.Files, "--json")).Row;
        Assert.Equal((3000, 6000, 3), (row.GetProperty("size").GetInt64(), row.GetProperty("wasted").GetInt64(), row.GetProperty("files").GetArrayLength()));

        Assert.Equal(2, (await _room.Do("duplicates", "--delete", "--dry-run")).Lines.Length);
        Assert.Equal(3, (await _room.Run("duplicates", "--delete")).Code);
        Assert.Equal(["Sub", "a.txt", "other.txt"], _room.Names());
        await _room.Do("duplicates", "--delete", "--keep", "shortest", "--yes");
        Assert.True(_room.Has("a.txt") && !_room.Has("Sub/b.txt") && !_room.Has("Sub/c.txt"));
        await _room.Do("undo");
        Assert.True(_room.Has("Sub/b.txt") && _room.Has("Sub/c.txt"));
    }

    [Fact]
    public void Two_files_are_the_same_only_when_every_byte_is()
    {
        string a = _room.File("a", new string('x', 600_000)), b = _room.File("b", new string('x', 599_999) + "y");
        Assert.False(FindCommands.Same(a, b, default));
        Assert.True(FindCommands.Same(a, a, default));
        Assert.False(FindCommands.Same(a, _room["gone"], default)); // what can't be read is never called the same
    }

    [Fact]
    public async Task Compare_tells_every_difference()
    {
        _room.File("One/same.txt");
        _room.File("One/other.txt", "1");
        _room.File("One/missing.txt");
        _room.File("Two/same.txt");
        _room.File("Two/other.txt", "2");
        _room.File("Two/extra.txt");
        var said = await _room.Run("compare", _room["One"], _room["Two"], "--json");
        Assert.Equal(1, said.Code);
        Assert.Equal(["extra", "missing", "different"], said.Rows.Select(row => row.GetProperty("state").GetString()));
        Assert.Equal(4, (await _room.Run("compare", _room["One"], _room["Two"], "--all", "--json")).Rows.Length);
        await _room.Do("compare", _room["One/same.txt"], _room["Two/same.txt"]);
    }

    [Fact]
    public async Task Facts_text_and_places()
    {
        string note = _room.File("note.txt", "some words");
        var facts = (await _room.Do("facts", note, "--json")).Row;
        Assert.Equal(("document", 10L), (facts.GetProperty("kind").GetString(), facts.GetProperty("size").GetInt64()));
        Assert.Equal("some words", (await _room.Do("text", note)).Out.Trim());
        Assert.Equal("some words", (await _room.Do("text", note, "--json")).Row.GetProperty("text").GetString());
        Assert.Equal(1, (await _room.Run("text", _room.Files)).Code);
        var drives = await _room.Do("places", "--kind", "drive", "--json");
        Assert.All(drives.Rows, row => Assert.Equal("drive", row.GetProperty("kind").GetString()));
        Assert.Equal("not-found", (await _room.Run("eject", "no such drive", "--json")).Row.GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_running_app_answers_when_it_is_open()
    {
        await Fill();
        using var app = SearchEngine.OpenSaved(_room.Home.Index);
        await app.WhenIdleAsync(CancellationToken.None);
        app.StartPipeServer();
        Assert.Equal(3, (await _room.Do("search", "budget")).Lines.Length);
        Assert.True((await _room.Do("index", "--json")).Row.GetProperty("isAppOpen").GetBoolean());
        app.RecordOpened(_room["Pictures/beach.jpg"]);
        Assert.Equal([_room["Pictures/beach.jpg"]], (await _room.Do("recent")).Lines);
        Assert.Equal(3, (await _room.Run("recent", "--forget")).Code);
        await _room.Do("recent", "--forget", "--yes");
        Assert.Equal(1, (await _room.Run("recent")).Code);
    }

    [Fact]
    public async Task Wrong_words_end_with_2_and_change_nothing()
    {
        foreach (string[] words in (string[][])[["search", "--kind", "banana"], ["search", "--larger", "big"], ["search", "x", "--changed-after", "yesterday"], ["search", "x", "--sort", "best", "--reverse"], ["list", "--ouput", "x"], ["compare", "a"], ["nonsense"], ["duplicates", "--keep", "oldest"], []])
            Assert.Equal(2, (await _room.Run(words)).Code);
        Assert.Contains("Did you mean search?", (await _room.Run("serach", "x")).Error);
    }
}
