using System.IO.Pipes;

namespace OddExplorer.Engine.Tests;

/// <summary>What other programs ask a running engine through its pipe. The command line itself is in OddExplorer.Commands.Tests.</summary>
public class PipeTests
{
    private static TempFolder Tree()
    {
        var tree = new TempFolder("tree");
        tree.File("docs/report 2024.txt", new string('x', 300));
        tree.File("docs/report draft.txt", new string('x', 100));
        tree.File("pics/photo.jpg", new string('x', 5000));
        tree.File("pics/copy of photo.jpg", new string('x', 5000));
        return tree;
    }

    private static readonly EngineRequest Report = new(AskFor.Search) { Query = "report", Options = new SearchOptions { Sort = SortBy.Name, Count = 100 } };

    private static List<EngineAnswer>? AskOver(SearchEngine engine, EngineRequest request)
    {
        var all = new List<EngineAnswer>();
        return PipeTalk.Ask(engine.PipeName, request, all.Add, TestContext.Current.CancellationToken) ? all : null;
    }

    [Fact]
    public async Task Answers_other_programs()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, new EngineOptions { BackgroundRefresh = false, BatchMilliseconds = 50 }, tree.Path);
        Assert.StartsWith("oddexplorer-", engine.PipeName);
        Assert.NotEqual(engine.PipeName, PipeTalk.NameFor(tree.Path));
        Assert.Null(AskOver(engine, Report)); // not serving yet

        engine.StartPipeServer();
        engine.StartPipeServer(); // twice does no harm
        var answer = AskOver(engine, Report)!;
        Assert.Equal(2, answer[0].Total);
        Assert.Equal([tree.Sub("docs", "report 2024.txt"), tree.Sub("docs", "report draft.txt")], answer.SelectMany(a => a.Rows ?? []).Select(r => r.Path));
        Assert.Equal(300, answer.SelectMany(a => a.Rows ?? []).First().Size);
        Assert.True(answer[^1].IsEnd);

        // What the watcher saw a moment ago is not in the saved file yet: only the live index knows it.
        tree.File("docs/just made.txt");
        await Wait.Until(() => engine.Search("just made").Total == 1, "the new file is in the live index");
        Assert.Equal(1, AskOver(engine, new(AskFor.Search) { Query = "just made" })![0].Total);

        var status = AskOver(engine, new(AskFor.Status))![0].Status!;
        Assert.Equal((5, data.Path), (status.Names.Files, status.DataFolder));
        Assert.True(Assert.Single(status.Names.Roots).Watching);
        Assert.Equal(5000, AskOver(engine, new(AskFor.LargestFiles) { Count = 1 })![0].Rows!.Single().Size);
        Assert.Equal([10000, 401], AskOver(engine, new(AskFor.Sizes) { Folder = tree.Path })![0].Sizes!.Select(s => s.Size).Where(s => s > 0));
        Assert.Equal(2, AskOver(engine, new(AskFor.Duplicates))!.Single(a => a.Groups is not null).Groups!.Single().Paths.Count);
        Assert.Equal(tree.Sub("nope"), AskOver(engine, new(AskFor.Sizes) { Folder = tree.Sub("nope") })!.Single().NotIndexed);
        Assert.NotNull(AskOver(engine, new(AskFor.LookAgain) { Full = true })![^2].Status);

        // Several at once, each on a thread of its own, as other programs are: askers that wait on the test's
        // shared threads would only show how busy those are.
        var all = new List<EngineAnswer>?[24];
        CancellationToken stop = TestContext.Current.CancellationToken;
        Thread[] askers = [.. all.Select((_, i) => new Thread(() =>
        {
            var parts = new List<EngineAnswer>();
            all[i] = PipeTalk.Ask(engine.PipeName, Report, parts.Add, stop) ? parts : null;
        }) { IsBackground = true })];
        foreach (Thread asker in askers) asker.Start();
        foreach (Thread asker in askers) Assert.True(asker.Join(TimeSpan.FromSeconds(60)));
        Assert.All(all, one => Assert.Equal(2, one![0].Total));

        engine.StopPipeServer();
        await Wait.Until(() => AskOver(engine, Report) is null, "the pipe is closed");
        engine.StartPipeServer();
        Assert.NotNull(AskOver(engine, Report));
        engine.Dispose();
        await Wait.Until(() => AskOver(engine, Report) is null, "the pipe is closed after Dispose");
    }

    [Fact]
    public async Task Nonsense_and_people_who_leave_disturb_nobody()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using SearchEngine engine = await EngineTests.Started(data, new EngineOptions { BackgroundRefresh = false }, tree.Path);
        engine.StartPipeServer();
        foreach (byte[] junk in (byte[][])[[5, 0, 0, 0, .. "hello"u8], [2, 0, 0, 0, .. "[]"u8], [4, 0, 0, 0, .. "null"u8], [0xFF, 0xFF, 0xFF, 0x7F] /* claims two gigabytes */])
        {
            using var pipe = new NamedPipeClientStream(".", engine.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            pipe.Write(junk);
            pipe.Flush();
            Assert.Equal(0, pipe.Read(new byte[16], 0, 16)); // closed without an answer
        }

        using (var silent = new NamedPipeClientStream(".", engine.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly))
            silent.Connect(2000); // connects and says nothing, then leaves
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => PipeTalk.Ask(engine.PipeName, Report, _ => { }, stop.Token));
        }

        Assert.NotNull(AskOver(engine, Report));
    }

    [Fact]
    public async Task The_saved_index_answers_when_no_app_runs()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        (await EngineTests.Started(data, new EngineOptions { BackgroundRefresh = false }, tree.Path)).Dispose();
        Assert.False(RunningEngine.Ask(data.Path, Report, _ => { }, TestContext.Current.CancellationToken));

        tree.File("docs/report late.txt");
        using SearchEngine saved = SearchEngine.OpenSaved(data.Path);
        await saved.WhenIdleAsync(TestContext.Current.CancellationToken);
        var answers = new List<EngineAnswer>();
        saved.Answer(Report, answers.Add, TestContext.Current.CancellationToken);
        Assert.Equal(2, answers[0].Total); // reads no folder by itself
        answers.Clear();
        saved.Answer(new(AskFor.LookAgain), answers.Add, TestContext.Current.CancellationToken);
        Assert.Equal(5, answers[^2].Status!.Names.Files);
    }

    [Fact]
    public async Task A_saved_index_reads_inside_files_when_asked()
    {
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        string picture = tree.File("docs/sign.png", "x"), letter = tree.File("docs/letter.txt", "the annual meeting");
        using (SearchEngine first = SearchEngine.OpenSaved(data.Path, new Reader()))
        {
            await first.WhenIdleAsync(TestContext.Current.CancellationToken);
            first.AddRoot(tree.Path);
            first.AddContentFolder(tree.Path);
            first.ContentEnabled = true;
            first.Answer(new(AskFor.LookAgain), _ => { }, TestContext.Current.CancellationToken);
            first.ReadInsideNow(TestContext.Current.CancellationToken);
            Assert.Equal([letter], Find(first, "annual"));
            Assert.Equal([picture], Find(first, "welcome"));
            Assert.Equal(0, first.ContentStatus.Pending);
        }

        // Without something that reads pictures, as in the command: new letters are read, and the picture stays known.
        string late = tree.File("docs/late.txt", "another annual report");
        File.Delete(letter);
        using SearchEngine again = SearchEngine.OpenSaved(data.Path);
        await again.WhenIdleAsync(TestContext.Current.CancellationToken);
        again.Answer(new(AskFor.LookAgain), _ => { }, TestContext.Current.CancellationToken);
        again.ReadInsideNow(TestContext.Current.CancellationToken);
        Assert.Equal([late], Find(again, "annual"));
        Assert.Equal([picture], Find(again, "welcome"));

        static IEnumerable<string> Find(SearchEngine engine, string words) => engine.Search(new SearchQuery { Content = words }).Rows.Select(row => row.Path);
    }

    [Fact]
    public void What_was_chosen_is_kept_when_the_file_is_held_for_a_moment()
    {
        // A virus scanner looks at a file that was just written. The choice made in that moment was lost.
        using var data = new TempFolder("data");
        using TempFolder tree = Tree();
        using (SearchEngine engine = SearchEngine.Open(data.Path))
        {
            engine.AddContentFolder(tree.Path);
            var scanner = new FileStream(data.Sub("engine.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            var leaves = new Thread(() => { Thread.Sleep(100); scanner.Dispose(); });
            leaves.Start();
            engine.ContentEnabled = true;
            leaves.Join();
        }
        using SearchEngine again = SearchEngine.Open(data.Path);
        Assert.True(again.ContentEnabled);
        Assert.Equal([tree.Path], again.ContentFolders);
    }

    private sealed class Reader : ITextInPictures
    {
        public bool CanRead(string extension) => extension == "png";
        public string? ReadText(string path, CancellationToken ct) => "welcome";
    }
}
