using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace OddExplorer.Commands.Tests;

/// <summary>The program itself, with real pipes around it.</summary>
public sealed class ProgramTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    private Process Start(params string[] words)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "oddexplorer.exe" : "oddexplorer"), words)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = _room.Files,
        };
        start.Environment[Home.Variable] = _room.Home.Data;
        return Process.Start(start)!;
    }

    private async Task<Said> Run(string? input, params string[] words)
    {
        using var program = Start(words);
        var (output, error) = (program.StandardOutput.ReadToEndAsync(), program.StandardError.ReadToEndAsync());
        if (input is not null)
            await program.StandardInput.WriteAsync(input);
        program.StandardInput.Close();
        await program.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return new Said(program.ExitCode, await output, await error);
    }

    [Fact]
    public async Task Names_in_all_alphabets_go_through_pipes()
    {
        string file = _room.File("日本 é 🎉.txt");
        _room.Folder("To");
        var said = await Run(file + "\n", "copy", "--files-from", "-", "-o", "To", "--json");
        Assert.True(said.Code == 0, said.ToString());
        Assert.Equal(_room["To/日本 é 🎉.txt"], said.Row.GetProperty("output").GetString());
        Assert.Contains("日本 é", said.Out); // and not as \u65e5
    }

    [Fact]
    public async Task It_never_waits_for_an_answer_in_a_script()
    {
        _room.File("a.txt", "new");
        _room.File("To/a.txt", "old");
        var said = await Run(null, "copy", "a.txt", "-o", "To");
        Assert.Equal(3, said.Code);
        Assert.Equal("old", _room.Text("To/a.txt"));
    }

    [Fact]
    public async Task Version_help_and_mistakes()
    {
        Assert.StartsWith("oddexplorer 0.", (await Run(null, "--version")).Out);
        Assert.Contains("oddexplorer copy report.pdf -o Backup", (await Run(null, "copy", "--help")).Out);
        Assert.Equal(2, (await Run(null, "copi")).Code);
        Assert.Contains("rename-many", (await Run(null, "completions", "powershell")).Out);
    }

    [Fact]
    public async Task Relative_names_and_a_reader_that_stops_early()
    {
        for (int i = 0; i < 200; i++)
            _room.File($"f{i:000}.txt", "");
        Assert.Equal([_room["g.txt"]], (await Run(null, "rename", "f000.txt", "g.txt")).Lines);
        using var program = Start("list");
        Assert.NotNull(await program.StandardOutput.ReadLineAsync());
        program.StandardOutput.Close(); // as "| head -1"
        await program.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("go-on")]
    [InlineData("undo")]
    public async Task What_was_cut_off_is_finished_or_taken_back(string what)
    {
        const int files = 1500;
        for (int i = 0; i < files; i++)
            _room.File($"From/{i}.txt", i.ToString());
        _room.Folder("To");
        using (var program = Start("copy", "From", "-o", "To"))
        {
            while (!program.HasExited && !(_room.Has("To/From") && _room.Names("To/From").Length > 5))
                await Task.Delay(1);
            program.Kill(); // as when the power goes
            await program.WaitForExitAsync();
            if (_room.Has("To/From") && _room.Names("To/From").Length == files)
                return; // this computer was too fast
        }

        // The system can take a moment until it lets go of the files of a program that was ended.
        var list = await _room.Do("unfinished", "--json");
        for (int i = 0; i < 50 && list.Lines.Length == 0; i++)
        {
            await Task.Delay(100);
            list = await _room.Do("unfinished", "--json");
        }

        var row = list.Row;
        Assert.Equal((1, "copy"), (row.GetProperty("number").GetInt32(), row.GetProperty("step").GetString()));
        await _room.Do("unfinished", what);
        Assert.Contains("Nothing was cut off", (await _room.Do("unfinished")).Error);
        Assert.Equal(files, _room.Names("From").Length);
        if (what == "undo")
            Assert.False(_room.Has("To/From"));
        else
            Assert.All(Enumerable.Range(0, files), i => Assert.Equal(i.ToString(), _room.Text($"To/From/{i}.txt")));
    }

    [Fact]
    public async Task A_stop_from_outside_ends_with_130()
    {
        if (OperatingSystem.IsWindows())
            return; // there is no way to press Ctrl+C for another program without a console on the screen
        await using (var file = File.Create(_room["big.bin"]))
            for (int i = 0; i < 400; i++)
                await file.WriteAsync(new byte[1 << 20]);
        _room.Folder("To");
        using var program = Start("copy", "big.bin", "-o", "To", "--check", "on");
        while (!program.HasExited && _room.Names("To").Length == 0)
            await Task.Delay(2);
        if (!program.HasExited)
            kill(program.Id, 2);
        await program.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (program.ExitCode == 0)
            return; // it was done already
        Assert.Equal(130, program.ExitCode);
        // Where a drive copies in no time it can be there, but then all of it.
        Assert.All(_room.Names("To"), name => Assert.Equal(("big.bin", 400L << 20), (name, new FileInfo(_room["To/" + name]).Length)));
    }

    [DllImport("libc")]
    private static extern int kill(int process, int signal);
}
