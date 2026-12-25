using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace OddExplorer.Engine.Tests;

/// <summary>The command line `oddex`, alone and through the running engine's pipe.</summary>
public class PipeAndCommandTests
{
    private static (int Exit, string Out, string Err) Run(TempFolder data, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int exit = CommandLine.Run(["--data", data.Path, .. args], output, error);
        return (exit, output.ToString(), error.ToString());
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();

    private static TempFolder Tree()
    {
        var tree = new TempFolder("tree");
        tree.File("docs/report 2024.txt", new string('x', 300));
        tree.File("docs/report draft.txt", new string('x', 100));
        tree.File("pics/photo.jpg", new string('x', 5000));
        tree.File("pics/copy of photo.jpg", new string('x', 5000));
        tree.File("status", "a file with the name of a command");
        return tree;
    }

    [Fact]
    public void Works_alone_on_the_saved_index()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();

        Assert.Equal(1, Run(data, "roots").Exit);
        (int exit, string text, string err) = Run(data, "index");
        Assert.Equal(2, exit);
        Assert.Contains("roots add", err);

        (exit, text, err) = Run(data, "roots", "add", tree.Path);
        Assert.Equal(0, exit);
        Assert.Contains("5 files", text);
        Assert.Equal(2, Run(data, "roots", "add", tree.Sub("nope")).Exit);
        Assert.Equal([tree.Path], Lines(Run(data, "roots").Out));

        // Plain search: paths, best first, one per line.
        (exit, text, err) = Run(data, "report");
        Assert.Equal(0, exit);
        Assert.Equal("", err);
        Assert.Equal([tree.Sub("docs", "report 2024.txt"), tree.Sub("docs", "report draft.txt")], Lines(text).Order());
        Assert.Equal([tree.Sub("docs", "report draft.txt")], Lines(Run(data, "report", "draft").Out));
        Assert.Equal([tree.Sub("docs", "report draft.txt")], Lines(Run(data, "report draft").Out)); // quoted in the shell: a phrase
        Assert.Equal([tree.Sub("docs", "report 2024.txt")], Lines(Run(data, "report", "-draft").Out));
        Assert.Equal(2, Lines(Run(data, "kind:picture").Out).Length);
        Assert.Equal(2, Lines(Run(data, "*.jpg").Out).Length);

        (exit, text, err) = Run(data, "nothinglikethis");
        Assert.Equal(1, exit);
        Assert.Equal("", text);

        Assert.Single(Lines(Run(data, "--limit", "1", "ext:txt").Out));
        Assert.Equal("2", Run(data, "--count", "ext:txt").Out.Trim());
        Assert.Equal(1, Run(data, "--count", "nothinglikethis").Exit);
        Assert.Equal("0", Run(data, "--count", "nothinglikethis").Out.Trim());
        Assert.Equal(tree.Sub("docs", "report 2024.txt") + "\0" + tree.Sub("docs", "report draft.txt") + "\0", Run(data, "-0", "--sort", "name", "report").Out);
        Assert.Equal(["report draft.txt", "report 2024.txt"], Lines(Run(data, "--sort", "size", "report").Out).Select(Path.GetFileName));
        Assert.Equal(["report 2024.txt", "report draft.txt"], Lines(Run(data, "--sort", "size", "--desc", "report").Out).Select(Path.GetFileName));

        using (JsonDocument json = JsonDocument.Parse(Run(data, "--json", "--sort", "name", "report").Out))
        {
            JsonElement first = json.RootElement[0];
            Assert.Equal(2, json.RootElement.GetArrayLength());
            Assert.Equal(tree.Sub("docs", "report 2024.txt"), first.GetProperty("path").GetString());
            Assert.Equal("report 2024.txt", first.GetProperty("name").GetString());
            Assert.Equal(300, first.GetProperty("size").GetInt64());
            Assert.Equal("document", first.GetProperty("kind").GetString());
            Assert.False(first.GetProperty("isFolder").GetBoolean());
        }
        Assert.Equal("[]", Run(data, "--json", "nothinglikethis").Out.Trim());

        // A word that is also a command: after two dashes it is a search.
        Assert.Equal([tree.Sub("status")], Lines(Run(data, "--", "status").Out));
        (exit, text, err) = Run(data, "status");
        Assert.Equal(0, exit);
        Assert.Contains("5 files, 3 folders", text);
        Assert.Contains(tree.Path, text);
        Assert.Contains(data.Path, text);
        using (JsonDocument json = JsonDocument.Parse(Run(data, "status", "--json").Out))
            Assert.Equal(5, json.RootElement.GetProperty("files").GetInt32());

        // Biggest files and duplicates.
        string[] big = Lines(Run(data, "big", "--limit", "3").Out);
        Assert.Equal(3, big.Length);
        Assert.StartsWith("5000\t", big[0]);
        Assert.Equal("300\t" + tree.Sub("docs", "report 2024.txt"), big[2]);
        Assert.Equal(["300\t" + tree.Sub("docs", "report 2024.txt"), "100\t" + tree.Sub("docs", "report draft.txt")], Lines(Run(data, "big", tree.Sub("docs")).Out));
        Assert.Equal(2, Run(data, "big", tree.Sub("nope")).Exit);

        (exit, text, err) = Run(data, "dupes", tree.Path);
        Assert.Equal(0, exit);
        Assert.Equal(["2 x 5000 bytes", "  " + tree.Sub("pics", "copy of photo.jpg"), "  " + tree.Sub("pics", "photo.jpg")], Lines(text));
        Assert.Equal(1, Run(data, "dupes", tree.Sub("docs")).Exit);
        Assert.Equal(2, Run(data, "dupes").Exit);
        using (JsonDocument json = JsonDocument.Parse(Run(data, "dupes", "--json", tree.Path).Out))
            Assert.Equal(5000, json.RootElement[0].GetProperty("wasted").GetInt64());

        // Catching up finds what was added since.
        tree.File("docs/added later.txt");
        Assert.Equal(1, Run(data, "added later").Exit);
        (exit, text, err) = Run(data, "index");
        Assert.Equal(0, exit);
        Assert.Contains("6 files", text);
        Assert.Equal(0, Run(data, "added later").Exit);

        Assert.Equal(0, Run(data, "roots", "remove", tree.Path).Exit);
        Assert.Equal(2, Run(data, "roots", "remove", tree.Path).Exit);
        Assert.Equal(1, Run(data, "report").Exit);
    }

    [Fact]
    public void Mistakes_give_exit_code_2_and_help_is_there()
    {
        using var data = new TempFolder("data");
        Assert.Equal(2, Run(data).Exit);
        Assert.Contains("oddex", Run(data).Out);
        Assert.Equal(0, Run(data, "--help").Exit);
        Assert.Contains("--limit", Run(data, "--help").Out);
        (int exit, string text, string _) = Run(data, "--version");
        Assert.Equal(0, exit);
        Assert.Matches(@"^oddex \d+\.\d+", text);

        foreach (string[] bad in new string[][] { ["--limit"], ["--limit", "many", "x"], ["--limit", "0", "x"], ["--sort", "colour", "x"], ["--sort"], ["--json"],
                     ["roots", "add"], ["roots", "paint", "x"], ["index", "now"] })
        {
            (exit, text, string err) = Run(data, bad);
            Assert.True(exit == 2, string.Join(' ', bad));
            Assert.Contains("oddex", err);
        }
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(2, CommandLine.Run(["report", "--data"], output, error));
    }

    [Fact]
    public async Task Asks_the_running_engine_through_its_pipe()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        var options = new EngineOptions { BackgroundRefresh = false, BatchMilliseconds = 50 };
        using SearchEngine engine = await EngineTests.Started(data, options, tree.Path);
        Assert.StartsWith("oddexplorer-", engine.PipeName);
        Assert.NotEqual(engine.PipeName, PipeTalk.NameFor(tree.Path));
        Assert.False(PipeTalk.TryAsk(engine.PipeName, ["report"], out _, out _, out _)); // not serving yet

        engine.StartPipeServer();
        engine.StartPipeServer(); // twice does no harm
        Assert.True(PipeTalk.TryAsk(engine.PipeName, ["--sort", "name", "report"], out int exit, out string text, out string err));
        Assert.Equal(0, exit);
        Assert.Equal([tree.Sub("docs", "report 2024.txt"), tree.Sub("docs", "report draft.txt")], Lines(text));
        Assert.Equal("", err);

        // What the watcher saw a moment ago is not in the saved file yet: only the live index knows it.
        tree.File("docs/just made.txt");
        await Wait.Until(() => engine.Search("just made").Total == 1, "the new file is in the live index");
        Assert.Equal([tree.Sub("docs", "just made.txt")], Lines(Run(data, "just made").Out));
        Assert.Equal(1, Run(data, "--offline", "just made").Exit);

        Assert.Contains("6 files", Run(data, "status").Out);
        Assert.Contains("(watched)", Run(data, "status").Out);
        Assert.Equal(1, Run(data, "nothinglikethis").Exit);
        Assert.Equal(2, Run(data, "--limit", "x", "report").Exit);
        Assert.StartsWith("5000\t", Run(data, "big").Out);

        // Several at once.
        int[] exits = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Run(data, "report").Exit)));
        Assert.All(exits, e => Assert.Equal(0, e));

        // Nonsense on the pipe is dropped and the next caller is served.
        using (var junk = new NamedPipeClientStream(".", engine.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly))
        {
            junk.Connect(2000);
            junk.Write([5, 0, 0, 0, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o']);
            junk.Flush();
            Assert.Equal(0, junk.Read(new byte[16], 0, 16)); // closed without an answer
        }
        using (var silent = new NamedPipeClientStream(".", engine.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly))
        {
            silent.Connect(2000); // connects and says nothing, then leaves
        }
        using (var huge = new NamedPipeClientStream(".", engine.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly))
        {
            huge.Connect(2000);
            huge.Write([0xFF, 0xFF, 0xFF, 0x7F]); // claims two gigabytes
            huge.Flush();
            Assert.Equal(0, huge.Read(new byte[16], 0, 16));
        }
        Assert.Equal(0, Run(data, "report").Exit);

        engine.StopPipeServer();
        await Wait.Until(() => !PipeTalk.TryAsk(engine.PipeName, ["report"], out _, out _, out _), "the pipe is closed");
        engine.StartPipeServer();
        Assert.True(PipeTalk.TryAsk(engine.PipeName, ["report"], out exit, out _, out _));
        Assert.Equal(0, exit);
        engine.Dispose();
        await Wait.Until(() => !PipeTalk.TryAsk(engine.PipeName, ["report"], out _, out _, out _), "the pipe is closed after Dispose");
    }

    [Fact]
    public void The_real_program_starts_and_prints()
    {
        string program = Path.Combine(AppContext.BaseDirectory, "oddex.dll");
        Assert.True(File.Exists(program), program + " was not built next to the tests");
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        Assert.Equal(0, Run(data, "roots", "add", tree.Path).Exit);

        (int exit, string text) = Start(program, "--data", data.Path, "--sort", "name", "report");
        Assert.Equal(0, exit);
        Assert.Equal([tree.Sub("docs", "report 2024.txt"), tree.Sub("docs", "report draft.txt")], Lines(text));
        Assert.Equal(1, Start(program, "--data", data.Path, "nothinglikethis").Exit);
        Assert.Equal(2, Start(program, "--data", data.Path, "--limit", "x").Exit);
        Assert.StartsWith("oddex ", Start(program, "--version").Out);
    }

    // Hidden: no window may open on the screen of whoever runs the tests.
    private static (int Exit, string Out) Start(string program, params string[] args)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        info.ArgumentList.Add(program);
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using Process process = Process.Start(info)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(true);
            Assert.Fail("oddex did not finish");
        }
        _ = error.Result;
        return (process.ExitCode, output);
    }
}
