namespace OddExplorer.Commands.Tests;

/// <summary>Turning is done with made-up files. Printing and the background are only decided: the act is one of the test.</summary>
public sealed class PictureCommandTests : IDisposable
{
    // 2 x 1 pixels, gray: black, then white.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAAAAADRSSBWAAAAC0lEQVR4nGNg+A8AAQIBAEK+vGgAAAAASUVORK5CYII=");
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    private string Picture(string name)
    {
        string path = _room.File(name);
        File.WriteAllBytes(path, Png);
        return path;
    }

    [Fact]
    public async Task Rotate_turns_and_undo_brings_the_old_one_back()
    {
        string a = Picture("a.png"), b = Picture("In/b.png");
        Assert.Equal([a, b], (await _room.Do("rotate", a, b)).Lines.Order());
        Assert.Equal((1, 2), (File.ReadAllBytes(a)[19], File.ReadAllBytes(a)[23]));
        Assert.Equal(["In", "a.png"], _room.Names());
        await _room.Do("rotate", a, "--left");
        Assert.Equal((2, 1), (File.ReadAllBytes(a)[19], File.ReadAllBytes(a)[23]));
        for (int i = 0; i < 3; i++)
            await _room.Do("undo");
        Assert.Equal(Png, File.ReadAllBytes(a));
        Assert.Equal(Png, File.ReadAllBytes(b));
        Assert.Empty(Directory.GetFiles(Path.Combine(_room.Root, "data"), "*.txt", SearchOption.AllDirectories).Where(file => file.Contains("arrivals")));
    }

    [Fact]
    public async Task Rotate_leaves_alone_what_would_lose_something()
    {
        string a = Picture("a.png"), text = _room.File("b.txt"), broken = _room.File("c.png");
        Assert.Equal("Nothing was changed.", (await _room.Do("rotate", a, "--dry-run")).Error.Trim());
        Assert.Equal(Png, File.ReadAllBytes(a));
        Assert.Equal("other", (await _room.Run("rotate", text, "--json")).Row.GetProperty("error").GetString());
        Assert.Equal("lost-parts", (await _room.Run("rotate", broken, "--json")).Row.GetProperty("error").GetString());
        Assert.Equal("text", _room.Text("c.png"));
        Assert.Equal("not-a-file", (await _room.Run("rotate", _room.Folder("F"), "--json")).Row.GetProperty("error").GetString());
        Assert.Equal(["F", "a.png", "b.txt", "c.png"], _room.Names());
    }

    [Fact]
    public async Task Background_takes_one_picture()
    {
        string a = Picture("a.png"), text = _room.File("b.txt");
        string? set = null;
        using var room = new Room();
        var home = room.Home with { SetsBackground = file => { set = file; return true; } };
        if (OddExplorer.Shell.SystemActions.CanBeBackground(a))
        {
            await _room.Do("background", a, "--dry-run"); // or the made-up act of the room would be an error
            Assert.Equal(0, await Run(home, "background", a));
            Assert.Equal(a, set);
        }

        Assert.Equal(1, await Run(home, "background", text));
        Assert.Equal(2, await Run(home, "background", a, text));
        Assert.True(set is null || set == a);
    }

    [Fact]
    public async Task Print_gives_the_files_to_the_system_only_when_asked()
    {
        string text = _room.File("b.txt"), odd = _room.File("b.odd-not-a-kind");
        IReadOnlyList<string>? printed = null;
        using var room = new Room();
        var home = room.Home with { Prints = files => { printed = files; return true; } };
        Assert.Equal(1, await Run(home, "print", odd));
        Assert.Null(printed);
        if (!OddExplorer.Shell.SystemActions.CanPrint([text]))
            return; // a Linux without a way to print
        Assert.Equal(0, await Run(home, "print", text, "--dry-run"));
        Assert.Null(printed);
        Assert.Equal(0, await Run(home, "print", text));
        Assert.Equal([text], printed);
    }

    private static async Task<int> Run(Home home, params string[] words)
    {
        using var output = new StringWriter();
        using var terminal = new Odd.Commands.Terminal(output, output, null, null);
        return await ExplorerCommands.For(home).RunAsync(words, terminal, default);
    }

    [Fact]
    public async Task A_new_file_can_begin_with_what_an_app_has()
    {
        var said = await _room.Run("new-file", _room["a.odd-not-a-kind"], "--template", "--json");
        Assert.Equal((1, "not-found"), (said.Code, said.Row.GetProperty("error").GetString()));
        Assert.Equal(2, (await _room.Run("new-file", _room["a.txt"], "--template", "--from", "x")).Code);
        Assert.Empty(_room.Names());
    }
}

/// <summary>The cloud is one of the test: what was asked of it is written down.</summary>
public sealed class CloudCommandTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    [Fact]
    public async Task Files_of_a_cloud_are_kept_and_freed()
    {
        string here = _room.File("here.txt"), online = _room.File("online.txt"), going = _room.File("going.txt"), none = _room.File("none.txt");
        var acts = new List<(string, bool?)>();
        using var cloud = new Room();
        using var room = new Room
        {
            Home = cloud.Home with
            {
                Cloud = (file => Path.GetFileName(file) switch
                {
                    "here.txt" => new(OddExplorer.Shell.CloudState.Here, CanKeep: true, CanFree: true),
                    "online.txt" => new(OddExplorer.Shell.CloudState.Online, CanKeep: true),
                    "going.txt" => new(OddExplorer.Shell.CloudState.Syncing, CanKeep: true),
                    _ => null,
                }, (file, keep) => { acts.Add((file, keep)); return true; })
            }
        };
        await room.Do("keep-here", here, online);
        Assert.Equal([(here, true), (online, true)], acts);
        acts.Clear();
        await room.Do("free-up", here, online); // the second one is free already
        Assert.Equal([(here, (bool?)null)], acts);
        acts.Clear();
        await room.Do("free-up", here, "--dry-run");
        Assert.Equal(1, (await room.Run("free-up", going)).Code); // or the only copy would be gone
        Assert.Equal(1, (await room.Run("keep-here", none)).Code);
        Assert.Empty(acts);
        Assert.Contains("only online", (await room.Do("facts", online)).Out);
        Assert.DoesNotContain("Cloud", (await room.Do("facts", none)).Out);
    }
}
