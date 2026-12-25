using System.Net;
using OddExplorer.Services;

namespace OddExplorer.Commands.Tests;

/// <summary>What the command says to the app. No app is started: a stand-in listens, or the start itself is noted.</summary>
public sealed class AppCommandTests : IDisposable
{
    private readonly Room _room = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<AppMessage> _told = [];

    public void Dispose()
    {
        _stop.Cancel();
        _room.Dispose();
    }

    private void Listen(string? problem = null, Room? room = null)
    {
        room ??= _room;
        AppTalk.Listen(room.Home.Data, message =>
        {
            lock (_told)
                _told.Add(message);
            return Task.FromResult(new AppReply(problem));
        }, _ => { }, _stop.Token);
        Assert.True(SpinWait.SpinUntil(() => AppTalk.IsThere(room.Home.Data), 5000));
    }

    [Fact]
    public async Task Open_tells_the_app_that_runs()
    {
        Listen();
        string folder = _room.Folder("Work"), file = _room.File("Work/a.txt");
        await _room.Do("open");
        await _room.Do("open", folder);
        await _room.Do("open", file, "--show");
        await _room.Do("open", folder, "--new-window");
        await _room.Do("open", "--search", "budget 2026");
        await _room.Do("open", "--settings");
        await _room.Do("open", "--large-files");
        await _room.Do("open", "--large-folders");
        await _room.Do("open", "--duplicates");
        Assert.Equal(["open:", "open:" + folder, "show:" + file, "new-window:" + folder, "search:budget 2026", "open-settings:", "large-files:", "large-folders:", "duplicates:"], _told.Select(one => one.What + ":" + string.Join('|', one.Words)));
        Assert.Equal(2, (await _room.Run("open", "--settings", "--duplicates")).Code);
        Assert.Equal(2, (await _room.Run("open", "--show")).Code);
        Assert.Equal(1, (await _room.Run("open", _room["gone"])).Code);
    }

    [Fact]
    public async Task Open_starts_the_app_when_it_is_closed()
    {
        var started = new List<string>();
        using var room = new Room();
        var home = room.Home with { App = "the app", Starts = (app, words) => { started.Add(app + " " + string.Join(' ', words)); Listen(room: room); } };
        using var other = new Room { Home = home };
        await other.Do("open", other.Folder("Work"));
        Assert.Equal([$"the app --data {home.Data} --background"], started);
        Assert.Equal("open", Assert.Single(_told).What);
    }

    [Fact]
    public async Task The_first_start_asks_its_questions_before_anything_else()
    {
        var started = new List<string>();
        using var room = new Room { Home = _room.Home with { App = "the app", Starts = (_, words) => started.Add(string.Join(' ', words)) } };
        File.Delete(room.Home.Settings);
        Assert.Contains("for the first time", (await room.Do("open", "--search", "x")).Error);
        Assert.Equal(["--data " + room.Home.Data], started);
    }

    [Fact]
    public async Task Files_open_with_their_own_app()
    {
        var opened = new List<string>();
        using var room = new Room { Home = _room.Home with { Opens = opened.Add } };
        await room.Do("open", _room.File("a.txt"));
        Assert.Equal([_room["a.txt"]], opened);
    }

    /// <summary>Which apps there are is a thing of each computer, and a test starts none of them.</summary>
    [Fact]
    public async Task Open_with_an_app_that_is_not_there()
    {
        Assert.Equal(2, (await _room.Run("open", _room.File("a.txt"), "--with", "x", "--show")).Code);
        Assert.Equal(2, (await _room.Run("open", "--with", "x")).Code);
        if (OperatingSystem.IsWindows())
            Assert.Contains("a.txt", (await _room.Run("open", _room["a.txt"], "--with", "An app that nobody has")).Error);
    }

    [Fact]
    public async Task Settings_are_changed_by_the_app_that_runs()
    {
        Listen();
        string before = File.ReadAllText(_room.Home.Settings);
        await _room.Do("settings", "check-copies", "on");
        await _room.Do("left-out", "add", _room.Folder("Work"));
        await _room.Do("settings", "--reset", "--yes");
        await _room.Do("settings", "--forget-views", "--yes");
        Assert.Equal(["change", "change", "reset", "forget-views"], _told.Select(one => one.What));
        Assert.Equal(["check-copies", "on"], _told[0].Words);
        Assert.Equal(before, File.ReadAllText(_room.Home.Settings));
    }

    [Fact]
    public async Task What_the_app_can_not_do_is_said()
    {
        Listen("Files are still being copied.");
        var said = await _room.Run("quit");
        Assert.Equal((1, "oddexplorer: Files are still being copied."), (said.Code, said.Error.Trim()));
        Assert.Equal(1, (await _room.Run("settings", "check-copies", "on")).Code);
    }

    [Fact]
    public async Task Quit_without_an_app_is_fine() => Assert.Contains("is not open", (await _room.Do("quit")).Error);

    private sealed class Answers(Func<string, string?> page) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) => Task.FromResult(page(request.RequestUri!.ToString()) is { } text
            ? new HttpResponseMessage { Content = new StringContent(text) } : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    [Theory]
    [InlineData("99.0.0", true)]
    [InlineData("0.0.1", false)]
    public async Task Update_check_only_says_it(string version, bool isNewer)
    {
        using var room = new Room { Home = _room.Home with { Web = new Answers(address => address.Contains("/releases/latest/download/releases.") ? $$"""{"Assets":[{"Version":"{{version}}","Type":"Full"},{"Version":"0.0.0","Type":"Full"}]}""" : null) } };
        var row = (await room.Do("update", "--check", "--json")).Row;
        Assert.Equal((version, isNewer), (row.GetProperty("newest").GetString(), row.GetProperty("isNewer").GetBoolean()));
        if (isNewer)
            Assert.Contains("There is a newer version: 99.0.0", (await room.Do("update", "--check")).Out);
    }

    [Fact]
    public async Task Update_is_done_by_the_app_that_runs()
    {
        Listen();
        using var room = new Room { Home = _room.Home with { Web = new Answers(_ => """{"Assets":[{"Version":"99.0.0"}]}""") } };
        await room.Do("update");
        Assert.Equal("update", Assert.Single(_told).What);
    }

    [Fact]
    public async Task Without_internet_it_says_so()
    {
        var said = await _room.Run("update", "--check");
        Assert.Equal((1, "oddexplorer: GitHub could not be reached."), (said.Code, said.Error.Trim()));
    }

    [Fact]
    public async Task News_are_the_part_under_whats_new()
    {
        using var room = new Room { Home = _room.Home with { Web = new Answers(address => address.EndsWith("/v1.2.3", StringComparison.Ordinal) ? """{"body":"## Downloads\n- no\n## What's new\n### Search\n- **Fast:** see [this](https://x)\n## More\n- no"}""" : null) } };
        Assert.Equal(["Search", "- Fast: see this"], (await room.Do("news", "1.2.3")).Lines);
        Assert.Equal(1, (await room.Run("news", "9.9.9")).Code);
        Assert.Equal(2, (await room.Run("news", "soon")).Code);
    }

    [Fact]
    public async Task About_says_where_things_are() => Assert.Equal(_room.Home.Data, (await _room.Do("about", "--json")).Row.GetProperty("data").GetString());
}
