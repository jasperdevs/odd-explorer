namespace OddExplorer.Files.Tests;

/// <summary>
/// A copy has its name before the disk has its content. Here something else happens in those seconds, to the original or to the copy, and then the power
/// goes away: every copy must be whole afterwards, or the person is told which one may not be.
/// </summary>
public class TornTests
{
    private const int Count = 6;
    private static string Content(int i) => new((char)('a' + i), 3000 + i * 700);

    /// <summary>Six files in from/d are copied to "to", and nothing reaches the disk by itself until the end of the power.</summary>
    private sealed class Scene : IDisposable
    {
        public readonly Bench Bench = new();
        private readonly ManualResetEventSlim _gate = new();
        public Temp Temp => Bench.Temp;

        public Scene()
        {
            for (int i = 0; i < Count; i++) Temp.File($"from/d/{i}", Content(i));
            Temp.Folder("to"); Temp.Folder("else");
            Bench.Drive("drive");
            Bench.Jobs.Ready.Wait();
            Bench.Disk.Fault = (_, path) =>
            {
                if (Thread.CurrentThread.Name != "Files behind" || _gate.IsSet) return null;
                _gate.Wait();
                return Bench.Disk.IsCut ? new DiskException(ProblemKind.NoAccess, 5, path) : null;
            };
        }

        public void Copy() => Bench.Run(Bench.Jobs.Copy([.. Enumerable.Range(0, Count).Select(i => Temp[$"from/d/{i}"])], Temp["to"]), waits: false);
        public void Do(Job? job) => Assert.Equal(JobState.Done, Bench.Run(job!, _ => Choice.Continue, waits: false).State);
        public void Flush() => _gate.Set();

        public void EndOfPower()
        {
            Bench.Disk.IsCut = true;
            _gate.Set();
            Bench.Jobs.DisposeAsync().AsTask().Wait();
            Bench.Disk.LosePower();
            Assert.True(Bench.Disk.Torn >= Count, $"only {Bench.Disk.Torn}");
            Bench.Disk.Fault = null;
            Bench.Restart();
            Bench.Quiet();
        }

        /// <summary>Everything that is still somewhere, by content.</summary>
        public void AllWhole(int each)
        {
            var now = Temp.Tree().Where(f => !f.Key.StartsWith('_') && !f.Key.EndsWith('/')).ToList();
            for (int i = 0; i < Count; i++) Assert.True(now.Count(f => f.Value == Content(i)) == each, $"{i}: {string.Join(", ", now.Select(f => $"{f.Key} {f.Value.Length} {f.Value.Count(c => c == 0)}"))}");
        }

        public void Dispose() { _gate.Set(); Bench.Dispose(); _gate.Dispose(); }
    }

    /// <summary>Whatever happens in a test, nobody waits for ever.</summary>
    private sealed class Ending(Action what) : IDisposable { public void Dispose() => what(); }

    [Theory]
    [InlineData("nothing")]
    [InlineData("another name")]
    [InlineData("two other names")]
    [InlineData("another folder")]
    [InlineData("another drive")]
    [InlineData("its folder to another drive")]
    [InlineData("the folder has another name")]
    [InlineData("another name and back")]
    [InlineData("a new file with the old name")]
    [InlineData("the copy has another name")]
    [InlineData("the folder of the copy has another name")]
    [InlineData("both have another name")]
    public void A_torn_copy_is_mended_from_where_its_original_is_now(string what)
    {
        using var s = new Scene();
        s.Copy();
        var jobs = s.Bench.Jobs;
        var temp = s.Temp;
        void Each(Func<int, Job?> work) { for (int i = 0; i < Count; i++) s.Do(work(i)); }
        switch (what)
        {
            case "another name": Each(i => jobs.Rename(temp[$"from/d/{i}"], $"x{i}")); break;
            case "two other names": Each(i => jobs.Rename(temp[$"from/d/{i}"], $"x{i}")); s.Do(jobs.Rename(temp["from/d"], "e")); Each(i => jobs.Move([temp[$"from/e/x{i}"]], temp["else"])); break;
            case "another folder": Each(i => jobs.Move([temp[$"from/d/{i}"]], temp["else"])); break;
            case "another drive": Each(i => jobs.Move([temp[$"from/d/{i}"]], temp["drive"])); break;
            case "its folder to another drive": s.Do(jobs.Move([temp["from/d"]], temp["drive"])); break;
            case "the folder has another name": s.Do(jobs.Rename(temp["from/d"], "e")); break;
            case "another name and back": s.Do(jobs.Rename(temp["from/d"], "e")); s.Do(jobs.Undo()); break;
            case "a new file with the old name": Each(i => jobs.Rename(temp[$"from/d/{i}"], $"x{i}")); for (int i = 0; i < Count; i++) temp.File($"from/d/{i}", "new", new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)); break;
            case "the copy has another name": Each(i => jobs.Rename(temp[$"to/{i}"], $"x{i}")); break;
            case "the folder of the copy has another name": s.Do(jobs.Rename(temp["to"], "there")); break;
            case "both have another name": s.Do(jobs.Rename(temp["to"], "there")); s.Do(jobs.Rename(temp["from/d"], "e")); break;
        }
        s.EndOfPower();
        s.AllWhole(2);
        Assert.DoesNotContain(s.Bench.Jobs.All, j => j.IsReport);
    }

    /// <summary>A copy has got its name, and then the drive does not answer for a moment. It is told, but the file is there: it has to get to the disk, and Undo has to know of it.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_copy_that_could_not_be_looked_at_is_not_forgotten(bool power)
    {
        using var s = new Scene();
        var others = s.Bench.Disk.Fault!;
        var hidden = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        s.Bench.Disk.Fault = (step, path) => step == "look" && Thread.CurrentThread.Name != "Files behind" && Path.GetDirectoryName(path) == s.Temp["to"] && File.Exists(path) && hidden.TryAdd(path, true)
            ? new DiskException(ProblemKind.Gone, 2, path) : others(step, path);
        s.Copy();
        Assert.Equal(Count, hidden.Count);
        var job = s.Bench.Jobs.All[^1];
        Assert.Equal((JobState.DoneWithProblems, Count), (job.State, job.Problems.Count));
        Assert.True(job.IsChecking);
        if (power) s.EndOfPower(); else { s.Flush(); s.Bench.Quiet(); }
        s.AllWhole(2);
        s.Bench.Fine(s.Bench.Jobs.Undo());
        s.AllWhole(1);
        Assert.Empty(s.Temp.Names("to"));
    }

    /// <summary>Another program did it, and nobody knows where the original is. The copy stays, and the person is told until somebody has seen it.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_copy_that_cannot_be_mended_stays_and_is_told(bool gone)
    {
        using var s = new Scene();
        s.Copy();
        for (int i = 0; i < Count; i++) if (gone) File.Delete(s.Temp[$"from/d/{i}"]); else File.Move(s.Temp[$"from/d/{i}"], s.Temp[$"else/y{i}"]);
        s.EndOfPower();
        var tree = s.Temp.Tree();
        string[] torn = [.. Enumerable.Range(0, Count).Where(i => tree[$"to/{i}"] != Content(i)).Select(i => s.Temp[$"to/{i}"])];
        Assert.InRange(torn.Length, 3, Count - 1);   // one or two had arrived, and nothing is said about those
        void IsTold(string[] paths)
        {
            var job = Assert.Single(s.Bench.Jobs.All);
            Assert.True(job is { IsReport: true, State: JobState.DoneWithProblems, IsFinished: true });
            Assert.Equal(paths, job.Problems.Select(p => p.Path).Order());
            Assert.All(job.Problems, p => Assert.Equal(ProblemKind.MayBeTorn, p.Kind));
            Assert.Same(job, job.Retry());
        }
        IsTold(torn);
        s.Bench.Restart();
        IsTold(torn);
        File.Delete(torn[0]);   // the person has looked, and has begun to clear up
        s.Bench.Restart();
        IsTold(torn[1..]);
        s.Bench.Jobs.All[0].Forget();
        Assert.Empty(s.Bench.Jobs.All);
        s.Bench.Restart();
        Assert.Empty(s.Bench.Jobs.All);
        Assert.Empty(Directory.GetFiles(s.Temp["_journal"], "*.report"));
        foreach (string path in torn[1..]) Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData("trash")]
    [InlineData("trash together")]
    [InlineData("for good")]
    [InlineData("the folder")]
    [InlineData("after another name")]
    [InlineData("the copy has another name")]
    [InlineData("replaced")]
    public void An_original_goes_only_when_its_copy_is_on_the_disk(string what)
    {
        using var s = new Scene();
        s.Copy();
        var jobs = s.Bench.Jobs;
        var temp = s.Temp;
        string[] all = [.. Enumerable.Range(0, Count).Select(i => temp[$"from/d/{i}"])];
        if (what == "after another name") { s.Do(jobs.Rename(temp["from/d"], "e")); all = [.. all.Select(p => p.Replace($"{Path.DirectorySeparatorChar}d{Path.DirectorySeparatorChar}", $"{Path.DirectorySeparatorChar}e{Path.DirectorySeparatorChar}"))]; }
        if (what == "the copy has another name") s.Do(jobs.Rename(temp["to"], "there"));
        if (what == "replaced") temp.File("else/d", "new");
        var job = what switch
        {
            "trash" => jobs.Delete([all[0]]),
            "trash together" => jobs.Delete(all),
            "the folder" => jobs.Delete([temp["from/d"]]),
            "replaced" => jobs.Move([temp["else/d"]], temp["from"]),
            _ => jobs.Delete(all, true),
        };
        for (var clock = Fair.Start(); clock.Seconds < 0.3; Thread.Sleep(1)) job.Question?.Answer(what == "replaced" ? Choice.Replace : Choice.Continue);
        Assert.Equal(JobState.Securing, job.State);
        Assert.All(all, p => Assert.True(File.Exists(p)));
        s.Flush();
        s.Do(job);
        s.Bench.Quiet();
        Assert.Equal(0, s.Bench.Disk.LooseFiles);
        for (int i = 0; i < Count; i++) Assert.Equal(Content(i), temp.Text($"{(what == "the copy has another name" ? "there" : "to")}/{i}"));
    }

    /// <summary>The job still copies other files. What it has done already is not on the disk, and nobody but the job knows of it.</summary>
    [Fact]
    public void An_original_waits_for_a_job_that_is_still_running()
    {
        var go = new ManualResetEventSlim();
        var here = new ManualResetEventSlim();
        using var s = new Scene();
        using var end = new Ending(go.Set);
        var temp = s.Temp;
        temp.File("from/large", new byte[9 << 20]);
        var wait = s.Bench.Disk.Fault!;
        s.Bench.Disk.Fault = (step, path) => { if (step == "write" && path.Contains("large")) { here.Set(); go.Wait(); } return wait(step, path); };
        var copy = s.Bench.Jobs.Copy([temp["from/d"], temp["from/large"]], temp["to"]);
        here.Wait();
        Assert.True(temp.Has("to/d/0"));
        var delete = s.Bench.Jobs.Delete([temp["from/d/0"]], true);
        for (var clock = Fair.Start(); clock.Seconds < 0.3; Thread.Sleep(1)) delete.Question?.Answer(Choice.Continue);
        Assert.True(temp.Has("from/d/0") && !delete.IsFinished);
        s.Flush();
        s.Do(delete);
        Assert.False(copy.IsFinished);
        Assert.Equal(1, s.Bench.Disk.LooseFiles);   // the large one
        Assert.Equal(Content(0), temp.Text("to/d/0"));
        go.Set();
        s.Bench.Run(copy);
    }

    /// <summary>Another file gets another name meanwhile. That is no reason to wait for a long copy of something else.</summary>
    [Fact]
    public void What_was_not_copied_waits_for_nothing()
    {
        using var s = new Scene();
        var jobs = s.Bench.Jobs;
        s.Copy();
        for (int i = 0; i < 3; i++) s.Temp.File($"else/{i}", "x");
        s.Do(jobs.Rename(s.Temp["else/0"], "a"));
        s.Do(jobs.Move([s.Temp["else/1"]], s.Temp["from"]));
        s.Do(jobs.Delete([s.Temp["else/a"], s.Temp["from/1"]]));
        s.Do(jobs.Delete([s.Temp["else/2"]], true));
        // A folder that an original was moved into is another matter.
        s.Do(jobs.Move([s.Temp["from/d/0"]], s.Temp["else"]));
        s.Do(jobs.Rename(s.Temp["else"], "other"));
        var job = jobs.Delete([s.Temp["other"]]);
        Assert.False(job.Completion.Wait(300));
        Assert.True(s.Temp.Has("other/0"));
        s.Flush();
        s.Do(job);
    }

    /// <summary>A command has copied, and is not done with the disk. The window deletes the original, and cannot wait for a job that it does not have: it writes the copy itself.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void An_original_waits_for_the_copy_of_another_app(bool renamed)
    {
        using var s = new Scene();
        var temp = s.Temp;
        var other = s.Bench.Open();
        other.Ready.Wait();
        s.Bench.Run(other.Copy([temp["from/d/0"], temp["from/d/1"]], temp["to"]), waits: false);
        if (renamed) s.Do(s.Bench.Jobs.Rename(temp["from/d/0"], "x"));
        Assert.Equal(2, s.Bench.Disk.LooseFiles);
        s.Do(s.Bench.Jobs.Delete([temp[renamed ? "from/d/x" : "from/d/0"]], true));
        Assert.Equal(1, s.Bench.Disk.LooseFiles);
        s.Flush();
        other.DisposeAsync().AsTask().Wait();
    }
}
