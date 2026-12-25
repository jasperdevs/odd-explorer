using System.Reflection;
using OddExplorer.Explorer;
using OddExplorer.Services;
using OddSnap.Models;

namespace OddExplorer.Commands.Tests;

public sealed class SettingCommandTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    [Fact]
    public async Task Shows_all_shows_one_and_changes_one()
    {
        Assert.Contains((await _room.Do("settings")).Lines, line => line.StartsWith("check-copies", StringComparison.Ordinal));
        Assert.Equal("off", (await _room.Do("settings", "log")).Out.Trim());
        Assert.Equal("on", (await _room.Do("settings", "log", "on")).Out.Trim());
        Assert.True(_room.Home.ReadSettings().Settings.WriteDiagnosticLogs);
        var row = (await _room.Do("settings", "Log", "--json")).Row;
        Assert.Equal(("log", "on"), (row.GetProperty("name").GetString(), row.GetProperty("value").GetString()));
    }

    [Fact]
    public async Task Each_setting_takes_what_it_shows_and_nothing_wrong()
    {
        foreach (var setting in SettingList.All)
        {
            var settings = new AppSettings();
            string now = setting.Get(settings);
            Assert.True(setting.Set(settings, now), $"{setting.Name} does not take its own value {now}.");
            Assert.Equal(now, setting.Get(settings));
            Assert.False(setting.Set(settings, "?!"), $"{setting.Name} takes nonsense.");
            Assert.EndsWith(".", setting.About);
            if (setting.Values == "on or off")
            {
                string other = now == "on" ? "off" : "on";
                Assert.True(setting.Set(settings, other));
                Assert.Equal(other, setting.Get(settings));
            }
        }

        var said = await _room.Run("settings", "size", "900");
        Assert.Equal(2, said.Code);
        Assert.Contains("80 to 140", said.Error);
        Assert.Equal(2, (await _room.Run("settings", "nonsense")).Code);
        Assert.Contains("a command of its own", (await _room.Run("settings", "folders")).Error);
    }

    [Theory]
    [InlineData("Win+Shift+F")]
    [InlineData("Ctrl+Alt+Space")]
    [InlineData("Alt+F5")]
    [InlineData("off")]
    public void A_shortcut_is_read_as_it_is_written(string text)
    {
        var keys = SettingList.Shortcut.Read(text);
        Assert.NotNull(keys);
        Assert.Equal(keys, SettingList.Shortcut.Read(SettingList.Shortcut.Write(keys.Value.Held, keys.Value.Key)));
    }

    [Theory]
    [InlineData("F")]
    [InlineData("Shift+F")]
    [InlineData("Ctrl+")]
    [InlineData("Banana+F")]
    public void A_shortcut_that_would_take_a_letter_from_everybody_is_not_taken(string text) => Assert.Null(SettingList.Shortcut.Read(text));

    /// <summary>What the file has beside the settings that somebody chooses. Each with why.</summary>
    private static readonly Dictionary<string, string> NoSetting = new()
    {
        ["HasSetUp"] = "whether the first questions were answered", ["LastNewsSeen"] = "which news were shown", ["Explorer"] = "has its own properties, below",
        ["ShowHidden"] = "nothing in the window uses it", ["UseFileTable"] = "has no switch in the window",
        ["HotkeyModifiers"] = "shortcut", ["HotkeyKey"] = "shortcut",
    };

    /// <summary>Sizes and places of windows, which are dragged and not chosen.</summary>
    private static bool IsPlace(string name) => name.EndsWith("Width", StringComparison.Ordinal) || name.EndsWith("Height", StringComparison.Ordinal) || name.Contains("Window", StringComparison.Ordinal) || name is "IsMaximized" or "Tabs" or "CurrentTab" or "Left" or "Top";

    [Fact]
    public void Every_setting_of_the_file_has_a_name_here()
    {
        var missing = new List<string>();
        foreach (var (type, find) in new (Type, Func<AppSettings, object>)[] { (typeof(AppSettings), s => s), (typeof(ExplorerSettings), s => s.Explorer) })
            foreach (var property in type.GetProperties().Where(p => p.CanWrite && !NoSetting.ContainsKey(p.Name) && !IsPlace(p.Name)))
                if (!SettingList.All.Concat(SettingList.Lists).Any(setting => Changes(setting, property, find)))
                    missing.Add(type.Name + "." + property.Name);
        Assert.True(missing.Count == 0, "No command changes " + string.Join(", ", missing));

        static bool Changes(Setting setting, PropertyInfo property, Func<AppSettings, object> find)
        {
            string folder = OperatingSystem.IsWindows() ? @"[""C:\\made up""]" : @"[""/made up""]";
            foreach (string value in (string[])["on", "off", "de", "120", "Ctrl+Alt+X", "show", "open", "list", "grid", "size", "kind", folder])
            {
                var settings = new AppSettings();
                string before = System.Text.Json.JsonSerializer.Serialize(property.GetValue(find(settings)));
                if (setting.Set(settings, value) && System.Text.Json.JsonSerializer.Serialize(property.GetValue(find(settings))) != before)
                    return true;
            }

            return false;
        }
    }

    [Fact]
    public async Task Folders_are_added_and_removed()
    {
        string work = _room.Folder("Work"), old = _room.Folder("Work/Old");
        Assert.Equal([_room.Files], (await _room.Do("folders")).Lines);
        Assert.Equal([work], (await _room.Do("left-out", "add", work)).Lines);
        Assert.Contains("already", (await _room.Do("left-out", "add", work)).Error);
        await _room.Do("left-out", "add", old);
        Assert.Equal([work, old], (await _room.Do("left-out")).Lines);
        await _room.Do("left-out", "remove", work);
        Assert.Equal([old], (await _room.Do("left-out")).Lines);
        Assert.Equal("not-found", (await _room.Run("left-out", "remove", work, "--json")).Row.GetProperty("error").GetString());
        Assert.Equal(1, (await _room.Run("folders", "add", _room["gone"])).Code);
        Assert.Equal(2, (await _room.Run("folders", "eat", work)).Code);
        Assert.Equal(2, (await _room.Run("folders", "add")).Code);
    }

    [Fact]
    public async Task What_is_left_out_is_not_found_after_the_next_build()
    {
        _room.File("Work/a budget.txt");
        _room.File("b budget.txt");
        await _room.Do("index", "build");
        Assert.Equal(2, (await _room.Do("search", "budget")).Lines.Length);
        await _room.Do("left-out", "add", _room["Work"]);
        await _room.Do("index", "build");
        Assert.Equal([_room["b budget.txt"]], (await _room.Do("search", "budget")).Lines);
        Assert.Equal(1, (await _room.Do("index", "--json")).Row.GetProperty("files").GetInt64());
    }

    [Fact]
    public async Task Favorites_have_an_order()
    {
        string a = _room.Folder("A"), b = _room.Folder("B");
        await _room.Do("favorites", "add", a);
        await _room.Do("favorites", "add", b, "--at", "1");
        var all = (await _room.Do("favorites")).Lines;
        Assert.Equal((b, a), (all[0], all[^1]));
        await _room.Do("favorites", "add", a, "--at", "1");
        Assert.Equal([a, b], (await _room.Do("favorites")).Lines[..2]);
        await _room.Do("favorites", "remove", a, b);
        Assert.DoesNotContain(a, (await _room.Do("favorites")).Lines);
    }

    [Fact]
    public async Task Export_import_and_reset()
    {
        string file = _room["mine.json"], usual = (await _room.Do("settings", "folders-first")).Out.Trim(), other = usual == "on" ? "off" : "on"; // a Mac starts with off
        await _room.Do("settings", "folders-first", other);
        Assert.Equal([file], (await _room.Do("settings", "--export", file)).Lines);
        Assert.Equal(3, (await _room.Run("settings", "--export", file)).Code);
        Assert.Equal(3, (await _room.Run("settings", "--reset")).Code);
        await _room.Do("settings", "--reset", "--yes");
        Assert.Equal(usual, (await _room.Do("settings", "folders-first")).Out.Trim());
        await _room.Do("settings", "--import", file, "--yes");
        Assert.Equal(other, (await _room.Do("settings", "folders-first")).Out.Trim());
        Assert.Equal(1, (await _room.Run("settings", "--import", _room.File("x.json", "no settings"), "--yes")).Code);
        File.WriteAllText(_room.Home.Views, "{}");
        await _room.Do("settings", "--forget-views", "--yes");
        Assert.False(File.Exists(_room.Home.Views));
    }
}
