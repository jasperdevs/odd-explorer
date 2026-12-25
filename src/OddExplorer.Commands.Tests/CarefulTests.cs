using System.Diagnostics;
using System.Text;
using OddExplorer.Engine;
using OddExplorer.Services;

namespace OddExplorer.Commands.Tests;

/// <summary>What a script gets wrong, and what several do at once, must not cost anybody a file or a setting.</summary>
public sealed class CarefulTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    // A variable with nothing in it. The folder of this process is the one of the tests, so nothing here may change anything.

    [Theory]
    [InlineData("delete", "", "--dry-run")]
    [InlineData("delete", "--dry-run", "--", "")]
    [InlineData("delete", "a.txt", "", "--forever", "--dry-run")]
    [InlineData("copy", "", "-o", "To", "--dry-run")]
    [InlineData("copy", "a.txt", "-o", "", "--dry-run")]
    [InlineData("move", "a.txt", "--output=", "--dry-run")]
    [InlineData("link", "", "-o", "To", "--dry-run")]
    [InlineData("duplicate", "", "--dry-run")]
    [InlineData("rename", "", "b.txt", "--dry-run")]
    [InlineData("rename", "a.txt", "", "--dry-run")]
    [InlineData("rename-many", "", "--front", "x", "--dry-run")]
    [InlineData("new-folder", "", "--dry-run")]
    [InlineData("new-file", "", "--dry-run")]
    [InlineData("zip", "", "--dry-run")]
    [InlineData("extract", "", "--dry-run")]
    [InlineData("rotate", "", "--dry-run")]
    [InlineData("print", "", "--dry-run")]
    [InlineData("background", "", "--dry-run")]
    [InlineData("keep-here", "", "--dry-run")]
    [InlineData("free-up", "", "--dry-run")]
    [InlineData("put-back", "", "--dry-run")]
    [InlineData("empty-trash", "", "--dry-run")]
    [InlineData("list", "")]
    [InlineData("sizes", "")]
    [InlineData("largest", "")]
    [InlineData("duplicates", "", "--dry-run")]
    [InlineData("compare", "a.txt", "")]
    [InlineData("facts", "")]
    [InlineData("text", "")]
    [InlineData("search", "x", "--in", "")]
    [InlineData("folders", "add", "")]
    [InlineData("left-out", "add", "")]
    [InlineData("favorites", "add", "")]
    [InlineData("open", "")]
    public async Task An_empty_word_is_a_mistake_and_never_the_folder_where_one_is(params string[] words)
    {
        string settings = File.ReadAllText(_room.Home.Settings);
        var said = await _room.Run(words);
        Assert.True(said.Code == 2, said.ToString());
        Assert.Empty(said.Out);
        Assert.Equal(settings, File.ReadAllText(_room.Home.Settings));
    }

    [Fact]
    public async Task A_drive_is_the_drive_and_a_space_is_no_folder()
    {
        if (OperatingSystem.IsWindows())
            Assert.Contains("a whole drive", (await _room.Run("delete", Environment.CurrentDirectory[..2], "--dry-run")).Error);
        var said = await _room.Run("delete", " ", "--dry-run");
        Assert.Equal((1, ""), (said.Code, said.Out));
    }

    [Theory]
    [InlineData("{0}\n\n{1}\n")]
    [InlineData("\n{0}\n")]
    [InlineData("{0}\0\0{1}\0")]
    public async Task An_empty_line_is_a_mistake_too_and_nothing_is_done(string list)
    {
        string a = _room.File("a.txt"), b = _room.File("b.txt");
        var said = await _room.Run(["delete", "--files-from", "-"], null, string.Format(null, list, a, b));
        Assert.Equal(2, said.Code);
        Assert.Equal(["a.txt", "b.txt"], _room.Names());
    }

    [Fact]
    public async Task An_empty_list_names_nothing()
    {
        _room.File("a.txt");
        var said = await _room.Run(["delete", "--files-from", "-"], null, "");
        Assert.Equal((0, ""), (said.Code, said.Out));
        Assert.Equal(["a.txt"], _room.Names());
    }

    // Names from a list

    /// <summary>Windows PowerShell 5.1 writes each letter that is not English as a question mark.</summary>
    [Fact]
    public async Task A_question_mark_in_a_list_is_not_another_file()
    {
        foreach (string name in (string[])["Mueller.txt", "Maaller.txt", "all.txt"])
            _room.File(name);
        var said = await _room.Run(["delete", "--files-from", "-", "--json"], null, _room["M??ller.txt"] + "\r\n" + _room["*.txt"] + "\r\n");
        Assert.Equal(1, said.Code);
        Assert.All(said.Rows, row => Assert.Equal("not-found", row.GetProperty("error").GetString()));
        Assert.Equal(["Maaller.txt", "Mueller.txt", "all.txt"], _room.Names());

        await _room.Do("delete", _room["Mueller.txt"]);
        Assert.Equal(1, (await _room.Run(["put-back", "--files-from", "-"], null, "M??ller.txt\n")).Code);
        Assert.False(_room.Has("Mueller.txt"));
        await _room.Do("put-back", "M??ller.txt"); // typed it is a pattern
        Assert.True(_room.Has("Mueller.txt"));
    }

    [Fact]
    public async Task Lists_as_the_programs_of_Windows_write_them()
    {
        string a = _room.File("ä.txt"), b = _room.File("b.txt"), c = _room.File("c.txt"), to = _room.Folder("To");
        Assert.Equal(0, (await _room.Run(["copy", "--files-from", "-", "-o", to], null, "\uFEFF\uFEFF" + a + "\r\n")).Code);
        File.WriteAllText(_room["list"], b + "\r\n", Encoding.Unicode); // > in Windows PowerShell
        await _room.Do("copy", "--files-from", _room["list"], "-o", to);
        Assert.Equal(0, (await _room.Run(["copy", "--files-from", "-", "-o", to], null, c + "\0\r\n")).Code); // it puts a line end behind what goes through a pipe
        Assert.Equal(3, _room.Names("To").Length);
    }

    [Fact]
    public async Task A_zero_byte_or_a_line_end_is_between_names_and_nothing_else()
    {
        string a = _room.File("a.txt"), b = _room.File("b.txt"), to = _room.Folder("To");
        Assert.Equal(0, (await _room.Run(["copy", "--files-from", "-", "-o", to], null, a + "\0" + b)).Code);
        Assert.Equal(["a.txt", "b.txt"], _room.Names("To"));

        // One name with a return in it, and not two files.
        Assert.Equal(1, (await _room.Run(["delete", "--files-from", "-"], null, a + "\r" + b + "\n")).Code);
        Assert.True(File.Exists(a) && File.Exists(b));
        if (OperatingSystem.IsWindows())
            return;
        string[] names = ["one\ntwo.txt", "three\rfour.txt", "five\r"];
        foreach (string name in (string[])[.. names, "one", "two.txt", "three", "four.txt", "five"])
            _room.File("Odd/" + name);
        var found = await _room.Do("list", _room["Odd"], "--print0");
        Assert.Equal(8, found.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(0, (await _room.Run(["delete", "--files-from", "-"], null, string.Concat(names.Select(name => _room["Odd/" + name] + "\0")))).Code);
        Assert.Equal(["five", "four.txt", "one", "three", "two.txt"], _room.Names("Odd"));
        Assert.Equal(0, (await _room.Run(["delete", "--files-from", "-"], null, _room.File("Odd/five\r") + "\n")).Code);
        Assert.True(_room.Has("Odd/five"));
    }

    [Fact]
    public async Task What_print0_writes_can_be_read_again()
    {
        _room.File("a 1.txt");
        _room.File("b 2.txt");
        await _room.Do("index", "build");
        var found = await _room.Do("search", "ext:txt", "--print0");
        Assert.Equal(0, (await _room.Run(["delete", "--files-from", "-"], null, found.Out)).Code);
        Assert.Empty(_room.Names());
    }

    // Two that would have the same name

    [Theory]
    [InlineData("move", "--yes")]
    [InlineData("copy", "--yes")]
    [InlineData("move", "--if-exists=replace")]
    [InlineData("copy", "--if-exists=newer")]
    [InlineData("move", "--check-nothing")]
    public async Task Of_two_folders_with_the_same_name_both_arrive(string what, string how)
    {
        string[] more = how == "--check-nothing" ? [] : [how];
        _room.File("2023/photos/IMG_1.jpg", "first");
        _room.File("2024/photos/IMG_1.jpg", "second");
        string usb = _room.Folder("usb");
        var shown = await _room.Do([what, _room["2023/photos"], _room["2024/photos"], "-o", usb, .. more, "--dry-run", "--json"]);
        Assert.Equal([_room["usb/photos"], _room["usb/photos (2)"]], shown.Rows.Select(row => row.GetProperty("output").GetString()));
        Assert.Contains("Both would be kept", shown.Error);
        Assert.Empty(_room.Names("usb"));

        var said = await _room.Do([what, _room["2023/photos"], _room["2024/photos"], "-o", usb, .. more]);
        Assert.Equal(["first", "second"], All("usb"));
        Assert.Equal([_room["usb/photos"], _room["usb/photos (2)"]], said.Lines);
        Assert.Contains("Both are kept", said.Error);
    }

    [Theory]
    [InlineData("move")]
    [InlineData("copy")]
    public async Task Also_when_a_folder_with_this_name_is_there_already(string what)
    {
        _room.File("2023/photos/IMG_1.jpg", "first");
        _room.File("2024/photos/IMG_1.jpg", "second");
        _room.File("usb/photos/other.jpg", "third");
        await _room.Do(what, _room["2023/photos"], _room["2024/photos"], "-o", _room["usb"], "--yes");
        Assert.Equal(["first", "second", "third"], All("usb"));
    }

    [Fact]
    public async Task Of_two_files_with_the_same_name_the_first_is_not_replaced()
    {
        string a = _room.File("A/n.txt", "first"), b = _room.File("B/n.txt", "second"), c = _room.File("C/n.txt", "third");
        _room.File("To/n.txt", "old");
        var shown = await _room.Do("move", a, b, c, "-o", _room["To"], "--if-exists", "replace", "--dry-run");
        Assert.Equal([_room["To/n.txt"], _room["To/n (2).txt"], _room["To/n (3).txt"]], shown.Lines);
        await _room.Do("move", a, b, c, "-o", _room["To"], "--yes");
        Assert.Equal(["first", "second", "third"], All("To"));
        Assert.Equal("first", _room.Text("To/n.txt"));
    }

    private string[] All(string folder) => [.. Directory.EnumerateFiles(_room[folder], "*", SearchOption.AllDirectories).Select(File.ReadAllText).Order(StringComparer.Ordinal)];

    // Something of another kind is there

    private void Junction(string name, string to)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", _room[name], to]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit();
        else
            Directory.CreateSymbolicLink(_room[name], to);
        Assert.NotNull(new DirectoryInfo(_room[name]).LinkTarget);
    }

    [Theory]
    [InlineData("--yes")]
    [InlineData("--if-exists=replace")]
    [InlineData("--if-exists=newer")]
    public async Task A_folder_is_not_replaced_by_a_file_nor_a_link_by_a_folder(string how)
    {
        _room.File("From/thing", "a file");
        _room.File("From/linked/new.txt", "new");
        _room.File("From/link2", "a file");
        _room.File("From/z.txt", "goes on");
        _room.File("From/plain/x.txt");
        _room.File("From/deep/thing", "a file");
        _room.File("To/thing/precious.txt", "precious");
        _room.File("To/plain", "a file");
        _room.File("To/deep/thing/precious.txt", "precious");
        _room.File("Elsewhere/mine.txt", "mine");
        Junction("To/linked", _room["Elsewhere"]);
        Junction("To/link2", _room["Elsewhere"]);
        foreach (string name in (string[])["From/thing", "From/link2", "From/deep/thing"])
            File.SetLastWriteTimeUtc(_room[name], DateTime.UtcNow.AddDays(2));
        string[] sources = [.. _room.Names("From").Select(name => _room["From/" + name])];
        foreach (string[] more in (string[][])[["--dry-run"], []])
        {
            var said = await _room.Run(["copy", .. sources, "-o", _room["To"], how, "--json", .. more]);
            Assert.Equal(1, said.Code);
            var refused = said.Rows.Where(row => row.TryGetProperty("error", out _)).ToList();
            Assert.All(refused, row => Assert.Equal("kind-differs", row.GetProperty("error").GetString()));
            Assert.Equal(["link2", "linked", "plain", "thing", "thing"], refused.Select(row => Path.GetFileName(row.GetProperty("file").GetString())!).Order(StringComparer.Ordinal));
            Assert.Equal(more.Length == 0, _room.Has("To/z.txt"));
        }

        Assert.Equal("precious", _room.Text("To/thing/precious.txt"));
        Assert.Equal("precious", _room.Text("To/deep/thing/precious.txt"));
        Assert.Equal("a file", _room.Text("To/plain"));
        Assert.Equal(["mine.txt"], _room.Names("Elsewhere"));
        Assert.NotNull(new DirectoryInfo(_room["To/linked"]).LinkTarget);
        Assert.NotNull(new DirectoryInfo(_room["To/link2"]).LinkTarget);
    }

    [Fact]
    public async Task A_link_does_not_replace_a_folder()
    {
        _room.File("Elsewhere/mine.txt", "mine");
        _room.Folder("From");
        Junction("From/one", _room["Elsewhere"]);
        _room.File("To/one/precious.txt", "precious");
        var said = await _room.Run("copy", _room["From/one"], "-o", _room["To"], "--yes", "--json");
        Assert.Equal("kind-differs", said.Row.GetProperty("error").GetString());
        Assert.Equal("precious", _room.Text("To/one/precious.txt"));
    }

    // Looking first

    [Theory]
    [InlineData("replace", "a.txt", "would be replaced")]
    [InlineData("newer", "", "would stay")]
    [InlineData("skip", "", "would stay")]
    [InlineData("keep-both", "a (2).txt", "Both would be kept")]
    public async Task A_dry_run_says_what_the_choice_does(string choice, string output, string note)
    {
        string old = _room.File("To/a.txt", "old"), a = _room.File("a.txt", "new");
        File.SetLastWriteTimeUtc(a, File.GetLastWriteTimeUtc(old).AddDays(-1));
        var said = await _room.Do("copy", a, "-o", _room["To"], "--if-exists", choice, "--dry-run");
        Assert.Contains(old, said.Error);
        Assert.Contains(note, said.Error);
        Assert.Equal(output.Length == 0 ? [] : [_room["To/" + output]], said.Lines);
        Assert.Equal("old", _room.Text("To/a.txt"));
        // And that is what happens.
        Assert.Equal(said.Lines, (await _room.Do("copy", a, "-o", _room["To"], "--if-exists", choice)).Lines);
    }

    // Several at once

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_that_are_changed_at_once_all_stay(bool isAppOpen)
    {
        using var stop = new CancellationTokenSource();
        using var app = _room.Home.ReadSettings();
        if (isAppOpen)
        {
            var turn = new Lock(); // the app does one thing after the other, too
            AppTalk.Listen(_room.Home.Data, message =>
            {
                lock (turn)
                {
                    SettingList.Find(message.Words[0])!.Set(app.Settings, message.Words[1]);
                    return Task.FromResult(new AppReply(app.SaveNow(othersWait: true)));
                }
            }, _ => { }, stop.Token);
            Assert.True(SpinWait.SpinUntil(() => AppTalk.IsThere(_room.Home.Data), 5000));
        }

        string[] folders = [.. Enumerable.Range(0, 12).Select(i => _room.Folder("F" + i))];
        await Task.WhenAll([.. folders.Select(folder => Task.Run(() => _room.Do("left-out", "add", folder))), Task.Run(() => _room.Do("settings", "log", "on")), Task.Run(() => _room.Do("settings", "check-copies", "on"))]);
        var now = _room.Home.ReadSettings().Settings;
        Assert.Equal(folders.Order(), now.LeftOut.Order());
        Assert.True(now is { WriteDiagnosticLogs: true, Explorer.CheckCopies: true });
        stop.Cancel();
    }

    [Fact]
    public async Task A_folder_more_does_not_end_the_search_everywhere_else()
    {
        _room.Settings("""{"HasSetUp":true}""");
        string work = _room.Folder("Work");
        await _room.Do("folders", "add", work);
        Assert.Equal([.. EngineDefaults.Roots(), work], _room.Home.ReadSettings().Settings.Folders);
        await _room.Do("folders", "remove", work);
        Assert.Equal(EngineDefaults.Roots(), _room.Home.ReadSettings().Settings.Folders);
    }

    [Fact]
    public async Task An_app_that_does_not_answer_is_not_waited_for_for_ever()
    {
        using var stop = new CancellationTokenSource();
        var never = new TaskCompletionSource<AppReply>(); // held, or it is cleaned up together with the one who waits for it
        AppTalk.Listen(_room.Home.Data, _ => never.Task, _ => { }, stop.Token);
        Assert.True(SpinWait.SpinUntil(() => AppTalk.IsThere(_room.Home.Data), 5000));
        // A new version takes as long as it takes.
        var update = AppTalk.AskAsync(_room.Home.Data, new AppMessage("update", []), stop.Token);
        var said = await _room.Run("settings", "log", "on").WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((1, "oddexplorer: OddExplorer is open, but it doesn't answer."), (said.Code, said.Error.Trim()));
        await Task.Delay(1000);
        Assert.False(update.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<Exception>(() => update);
        GC.KeepAlive(never);
    }

    // Undo

    [Theory]
    [InlineData("move", "-o", "To")]
    [InlineData("delete")]
    public async Task Undo_does_not_replace_what_came_since_and_can_be_done_later(params string[] words)
    {
        string a = _room.File("a.txt", "old");
        await _room.Do([words[0], a, .. words[1..].Select(word => word == "To" ? _room.Folder("To") : word)]);
        _room.File("a.txt", "new");
        var said = await _room.Run("undo", "--json");
        Assert.Equal(3, said.Code);
        Assert.Contains("Add --yes", said.Error);
        Assert.Equal("name-taken", said.Row.GetProperty("error").GetString()); // and no row that says it is done
        Assert.Equal("new", _room.Text("a.txt"));

        // In a terminal it is asked.
        Assert.Equal(3, (await _room.Run(["undo"], answers: "n\n")).Code);
        var row = (await _room.Do("undo", "--yes", "--json")).Row;
        Assert.Equal((words[0], "a.txt"), (row.GetProperty("step").GetString(), row.GetProperty("name").GetString()));
        Assert.Equal("old", _room.Text("a.txt"));
    }

    [Fact]
    public async Task An_undo_that_does_not_work_does_not_say_that_it_did()
    {
        string a = _room.File("a.txt", "old");
        await _room.Do("rename", a, "b.txt");
        _room.File("a.txt", "new");
        var said = await _room.Run("undo", "--json");
        Assert.Equal(1, said.Code); // a rename never replaces another file, so --yes would not help
        Assert.DoesNotContain("--yes", said.Error);
        Assert.Equal("name-taken", said.Row.GetProperty("error").GetString());
        File.Delete(a);
        Assert.Equal("a.txt", (await _room.Do("undo", "--json")).Row.GetProperty("name").GetString());
        Assert.Equal("old", _room.Text("a.txt"));
    }

    [Fact]
    public async Task Several_undo_at_once_each_name_what_they_took_back()
    {
        string[] names = [.. Enumerable.Range(0, 6).Select(i => $"f{i}.txt")];
        foreach (string name in names)
            await _room.Do("rename", _room.File(name), "new " + name);
        var all = await Task.WhenAll(names.Select(_ => Task.Run(() => _room.Do("undo", "--json"))));
        Assert.Equal(names, all.Select(said => said.Row.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(names, _room.Names());
    }
}
