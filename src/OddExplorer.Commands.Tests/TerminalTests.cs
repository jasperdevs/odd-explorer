using OddExplorer.Services;

namespace OddExplorer.Commands.Tests;

/// <summary>"Use in the terminal", and what shells complete.</summary>
public sealed class TerminalTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    /// <summary>This changes what belongs to the person who is signed in, so only GitHub's machines do it.</summary>
    [Fact]
    public void On_and_off_leaves_everything_as_it_was()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_DESKTOP") == "1", "Only on a machine that belongs to nobody.");
        string program = _room.File("command/oddexplorer" + (OperatingSystem.IsWindows() ? ".exe" : "")), before = NewPath();
        Assert.False(TerminalPath.IsOn(program));
        TerminalPath.Set(program, true);
        TerminalPath.Set(program, true);
        Assert.True(TerminalPath.IsOn(program));
        if (OperatingSystem.IsWindows())
            Assert.Single(NewPath().Split(';'), Path.GetDirectoryName(program));
        TerminalPath.Set(program, false);
        Assert.False(TerminalPath.IsOn(program));
        Assert.Equal(before.TrimEnd(';'), NewPath().TrimEnd(';'));

        static string NewPath() => OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "" : "";
    }

    [Fact]
    public void A_copy_from_a_build_folder_is_never_put_there()
    {
        Assert.True(TerminalPath.IsTriedOut("/home/me/odd-explorer/src/OddExplorer.Cli/bin/Debug/net9.0/oddexplorer"));
        Assert.True(TerminalPath.IsTriedOut(@"C:\code\odd-explorer\artifacts\build-win-x64\command\oddexplorer.exe"));
        Assert.True(TerminalPath.IsTriedOut(""));
        Assert.False(TerminalPath.IsTriedOut(@"C:\Users\me\AppData\Local\JasperDevs.OddExplorer\current\command\oddexplorer.exe"));
        Assert.False(TerminalPath.IsTriedOut("/Applications/OddExplorer.app/Contents/MacOS/command/oddexplorer"));
    }

    [Fact]
    public void The_command_is_looked_for_beside_the_app()
    {
        string app = _room.File("app/OddExplorer");
        Assert.Null(TerminalPath.CommandOf(app));
        string program = _room.File("app/command/oddexplorer" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        Assert.Equal(program, TerminalPath.CommandOf(app));
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("fish")]
    public async Task Every_shell_learns_all_commands(string shell)
    {
        string script = (await _room.Do("completions", shell)).Out;
        Assert.All(ExplorerCommands.For(_room.Home).Commands, command => Assert.Contains(command.Name, script));
        Assert.Contains("files-from", script);
    }

    [Fact]
    public async Task A_made_up_place_offers_no_settings_of_the_system() => Assert.DoesNotContain((await _room.Do("settings")).Lines, line => line.StartsWith("terminal", StringComparison.Ordinal));
}
