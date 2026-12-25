using System.Diagnostics;

namespace OddExplorer.Files.Tests;

/// <summary>Two apps, or the window and a command, have one list of what can be undone. Here they are two FileJobs in one process; KillTests has real ones.</summary>
public class SharedTests
{
    /// <summary>The second app, on the same files, with a disk of its own so that it can be "killed" alone.</summary>
    private sealed class Other : IDisposable
    {
        public readonly FaultDisk Disk = new();
        public readonly FileJobs Jobs;
        public Other(Bench bench)
        {
            Disk.Drives.AddRange(bench.Disk.Drives);
            Jobs = new FileJobs(new FileJobsOptions { JournalFolder = bench.Temp["_journal"], Trash = new FreedesktopTrash(Disk, bench.Temp["_trash"], true), Disk = Disk, IsCut = () => Disk.IsCut, BeforeShelf = Disk.ShelfStep });
            Jobs.Ready.Wait();
        }
        public void Dispose() => Jobs.DisposeAsync().AsTask().Wait();
    }

    private static string[] Files(Bench bench, string ending) => [.. Directory.GetFiles(bench.Temp["_journal"]).Where(f => f.Contains(ending))];

    [Fact]
    public void Each_sees_at_once_what_the_other_did()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("a", "A");
        for (int i = 0; i < 20; i++)
        {
            bench.Fine(other.Jobs.Rename(temp["a"], "b"));
            Assert.Equal(new UndoStep(JobKind.Rename, 1, "a"), bench.Jobs.NextUndo);
            Assert.Null(bench.Jobs.NextRedo);
            bench.Fine(bench.Jobs.Undo());
            Assert.Null(other.Jobs.NextUndo);
            Assert.NotNull(other.Jobs.NextRedo);
            bench.Fine(other.Jobs.Redo());
            Assert.Null(bench.Jobs.NextRedo);
            Assert.True(temp.Has("b"));
            bench.Fine(bench.Jobs.Undo());
            // Something new in one ends what the other could do again.
            bench.Fine(other.Jobs.NewFile(temp.Root, "new"));
            Assert.Null(bench.Jobs.NextRedo);
            Assert.Null(bench.Jobs.Redo());
            bench.Fine(bench.Jobs.Undo());
        }
        Assert.Equal("A", temp.Text("a"));
    }

    /// <summary>A virus scanner looks at the diary of the other app just when that wants to delete it. What it says is over, so its step counts.</summary>
    [Fact]
    public void A_finished_diary_that_cannot_be_deleted_hides_nothing()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("a", "A");
        bench.Fine(other.Jobs.Rename(temp["a"], "b"));
        string step = Assert.Single(Directory.GetFiles(temp["_journal"], "*.step")), token = Path.GetFileNameWithoutExtension(step).Split('-')[1];
        string diary = temp[$"_journal/{Path.GetFileNameWithoutExtension(step).Split('-')[0]}-{token}-other.job"];
        string text = Journal.Encode("H", "1", "Rename", "Rename", "0", "639000000000000000", "") + Journal.Encode("W", temp["a"], "", "b");
        // Not over yet: the step waits.
        File.WriteAllText(diary, text);
        using (new FileStream(diary, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Null(bench.Jobs.NextUndo);
        File.WriteAllText(diary, text + Journal.Encode("E"));
        using (new FileStream(diary, FileMode.Open, FileAccess.Read, FileShare.Read)) { Assert.NotNull(bench.Jobs.NextUndo); bench.Fine(bench.Jobs.Undo()); }
        Assert.Equal("A", temp.Text("a"));
    }

    [Fact]
    public void Undo_in_both_at_once_goes_from_the_last_to_the_first()
    {
        for (int round = 0; round < 10; round++)
        {
            using var bench = new Bench();
            using var other = new Other(bench);
            var temp = bench.Temp;
            temp.File("0", "A");
            for (int i = 0; i < 12; i++) bench.Fine((i % 2 == 0 ? bench.Jobs : other.Jobs).Rename(temp[$"{i}"], $"{i + 1}"));
            var jobs = new System.Collections.Concurrent.ConcurrentBag<Job>();
            Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => { if ((i % 2 == 0 ? bench.Jobs : other.Jobs).Undo() is { } job) jobs.Add(job); });
            Assert.Equal(12, jobs.Count);
            foreach (var job in jobs) bench.Fine(job);
            Assert.Equal("A", temp.Text("0"));
            Assert.Null(bench.Jobs.NextUndo);
            Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => { if ((i % 2 == 0 ? bench.Jobs : other.Jobs).Redo() is { } job) { jobs.Add(job); } });
            foreach (var job in jobs) bench.Fine(job);
            Assert.Equal("A", temp.Text("12"));
        }
    }

    [Fact]
    public void The_window_is_told_and_asking_costs_next_to_nothing()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        bench.Temp.File("a", "A");
        int told = 0;
        bench.Jobs.Changed += () => Interlocked.Increment(ref told);
        Thread.Sleep(500);
        told = 0;
        bench.Fine(other.Jobs.Rename(bench.Temp["a"], "b"));
        // Without asking for NextUndo: that would look for itself.
        for (var clock = Stopwatch.StartNew(); Volatile.Read(ref told) == 0; Thread.Sleep(5)) Assert.True(clock.Elapsed.TotalSeconds < 10, "Nobody told the window.");
        Assert.NotNull(bench.Jobs.NextUndo);
        Thread.Sleep(300);
        var ask = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++) _ = bench.Jobs.NextUndo;
        Assert.True(ask.ElapsedMilliseconds < 1000, $"{ask.ElapsedMilliseconds} ms for 1,000 looks");
        TestContext.Current.TestOutputHelper!.WriteLine($"1,000 looks at NextUndo: {ask.Elapsed.TotalMilliseconds:0.0} ms");
    }

    [Fact]
    public void A_question_in_one_does_not_stop_the_other_but_older_steps_wait()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("a", "A"); temp.File("to/x", "X"); temp.File("from/a", "B");
        bench.Fine(bench.Jobs.Rename(temp["a"], "a1"));
        bench.Fine(bench.Jobs.Move([temp["from/a"]], temp["to"]));
        temp.File("from/a", "in the way");
        var asks = other.Jobs.Undo()!;
        while (asks.Question == null) Thread.Sleep(1);
        var older = bench.Jobs.Undo()!;
        // Something new does not wait for a person in another window.
        bench.Fine(bench.Jobs.NewFolder(temp.Root, "new"));
        Assert.False(older.Completion.Wait(300));
        Assert.Equal("A", temp.Text("a1"));
        asks.Question!.Answer(Choice.Skip);
        asks.Completion.Wait();
        bench.Fine(older);
        Assert.Equal("A", temp.Text("a"));
        // Skip means that it stays where it is, for now. What was in the way was not touched.
        Assert.Equal(("B", "in the way"), (temp.Text("to/a"), temp.Text("from/a")));
        bench.Fine(other.Jobs.Undo());
        Assert.False(temp.Has("new"));
        File.Delete(temp["from/a"]);
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal("B", temp.Text("from/a"));
        Assert.Null(bench.Jobs.NextUndo);
    }

    /// <summary>Two people who cannot agree: both undo and do again as fast as they can. In the end every step is there once, and all goes back to the start.</summary>
    [Fact]
    public void Both_undo_and_redo_wildly()
    {
        int seed = Environment.TickCount, jobs = 0;
        Parallel.For(0, 4 * Math.Min(RandomTests.Rounds, 40), new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            for (int i = 0; i < 6; i++) temp.File($"home/d{i % 3}/{i}", "content " + i);
            temp.File("home/a", "A"); temp.File("home/b", "B"); temp.Folder("other");
            string drive = bench.Drive("drive");
            using var other = new Other(bench);
            var first = bench.Tree();
            bench.Fine(bench.Jobs.RenameMany([(temp["home/a"], "b"), (temp["home/b"], "a")]));
            bench.Fine(other.Jobs.Move([temp["home/d0"]], drive));
            bench.Fine(bench.Jobs.Rename(temp["home/a"], "c"));
            bench.Fine(other.Jobs.Copy([temp["home/d1"]], temp["other"]));
            bench.Fine(bench.Jobs.Delete([temp["home/d2"], temp["home/c"]]));
            bench.Fine(other.Jobs.Move([temp["drive/d0/0"]], temp["other"]));
            var last = bench.Tree();
            void Swing(FileJobs mine, Random random)
            {
                for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 1500;)
                {
                    bool back = random.Next(2) == 0;
                    foreach (var job in Enumerable.Range(0, random.Next(1, 4)).Select(_ => back ? mine.Undo() : mine.Redo()).OfType<Job>().ToList())
                    {
                        Assert.True(job.Completion.Wait(20_000), $"{job.Kind} is {job.State} at {job.CurrentPath}: {string.Join("\n", Files(bench, ""))}");
                        Interlocked.Increment(ref jobs);
                        // It can have come between two that belong together. Then nothing was touched.
                        Assert.All(job.Problems, p => Assert.True(p.Kind is ProblemKind.Gone or ProblemKind.Changed or ProblemKind.NotInTrash or ProblemKind.Exists, p.ToString()));
                    }
                }
            }
            Task.WaitAll(Task.Run(() => Swing(bench.Jobs, new Random(seed + n))), Task.Run(() => Swing(other.Jobs, new Random(seed - n))));
            void All(Func<Job?> next, SortedDictionary<string, string> end, string where)
            {
                for (int i = 0; next() is { } job; i++) { Assert.True(i < 12, where + " never ends"); bench.Fine(job); }
                Assert.True(bench.Tree().SequenceEqual(end), $"{where}: {string.Join(" | ", bench.Tree().Keys)}\ninstead of {string.Join(" | ", end.Keys)}");
            }
            All(other.Jobs.Undo, first, "undone");
            All(bench.Jobs.Redo, last, "done again");
            All(bench.Jobs.Undo, first, "undone again");
            temp.NoLeftovers();
            Assert.Empty(Files(bench, "@"));
            Assert.Empty(Files(bench, ".job"));
        });
        TestContext.Current.TestOutputHelper!.WriteLine($"{jobs} steps back and forth");
    }

    [Fact]
    public void What_was_cut_off_is_answered_only_once()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        for (int i = 0; i < 4; i++) temp.File("d/" + i, "content " + i);
        bench.Jobs.Ready.Wait();
        bench.Disk.StepCount = 0; bench.Disk.CutAt = 12;
        bench.Run(bench.Jobs.Copy([temp["d"]], temp.Folder("to")));
        Assert.True(bench.Disk.IsCut);
        bench.Restart();
        using var other = new Other(bench);
        var here = Assert.Single(bench.Jobs.Interrupted);
        var there = Assert.Single(other.Jobs.Interrupted);
        bench.Fine(there.Continue());
        Assert.Throws<InvalidOperationException>(() => here.Continue());
        Assert.Throws<InvalidOperationException>(() => { here.Undo(); });
        Assert.Throws<InvalidOperationException>(here.Forget);
        Assert.Empty(bench.Jobs.Interrupted);
        Assert.Equal(temp.Tree("d"), temp.Tree("to/d"));
        bench.Fine(bench.Jobs.Undo());
        Assert.Empty(temp.Names("to"));
    }

    [Fact]
    public void Putting_back_in_one_is_known_to_the_deletion_of_the_other()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("a", "A"); temp.File("b", "B");
        bench.Fine(bench.Jobs.Delete([temp["a"], temp["b"]]));
        bench.Fine(other.Jobs.Restore([.. other.Jobs.InTrash().Where(t => t.Entry.Name == "a")]));
        bench.Fine(bench.Jobs.Undo());
        Assert.False(temp.Has("a"));
        bench.Fine(other.Jobs.Undo());
        Assert.Equal(("A", "B"), (temp.Text("a"), temp.Text("b")));
        Assert.Null(bench.Jobs.NextUndo);
    }

    /// <summary>One app dies at every single step of taking something back, also between the renames in the journal folder. The other one is open all the time.</summary>
    [Theory, InlineData("undo", false), InlineData("undo", true), InlineData("redo", false), InlineData("redo", true), InlineData("continue", false), InlineData("continue", true)]
    public void One_dies_at_any_step_and_the_other_goes_on(string what, bool after)
    {
        bool[] ended = [false];
        Parallel.For(1, 300, new ParallelOptions { MaxDegreeOfParallelism = 6 }, (cut, loop) =>
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            temp.File("a", "A"); temp.File("b", "B"); temp.File("d/1", "1"); temp.File("d/2", "2"); temp.File("old", "old");
            string to = bench.Drive("to");
            var first = bench.Tree();
            bench.Fine(bench.Jobs.Rename(temp["old"], "older"));
            var renamed = bench.Tree();
            Job Work(FileJobs jobs) => jobs.Move([temp["a"], temp["b"], temp["d"]], to);
            SortedDictionary<string, string> last;
            if (what == "continue")
            {
                bench.Disk.StepCount = 0; bench.Disk.CutAt = 30;
                bench.Run(Work(bench.Jobs));
                Assert.True(bench.Disk.IsCut);
                bench.Restart();
                Assert.Single(bench.Jobs.Interrupted);
                last = [];
            }
            else
            {
                bench.Fine(Work(bench.Jobs));
                last = bench.Tree();
                if (what == "redo") bench.Fine(bench.Jobs.Undo());
            }
            string where = $"{what}, killed {(after ? "after" : "before")} step {cut}";
            using (var other = new Other(bench))
            {
                other.Disk.StepCount = 0; other.Disk.CutAfter = after; other.Disk.CutAt = cut;
                Job? job = null;
                try { job = what switch { "undo" => other.Jobs.Undo(), "redo" => other.Jobs.Redo(), _ => other.Jobs.Interrupted[0].Continue() }; } catch (Exception) when (other.Disk.IsCut) { }
                if (job != null) bench.Run(job, _ => Choice.Replace);
                if (!other.Disk.IsCut) { ended[0] = true; loop.Stop(); return; }
            }
            string story = "";
            void Good(Job? one, string doing)
            {
                bench.Run(one!, _ => Choice.Replace);
                story += $"\n{doing}: {one!.State} {string.Join("; ", one.Problems.Select(p => p.Kind + " " + p.Path[temp.Root.Length..]))}\n  {string.Join(" | ", bench.Tree().Keys)}\n  {string.Join(" | ", Files(bench, "").Select(Path.GetFileName))}";
                Assert.True(one.State == JobState.Done, where + story);
            }
            // Closing the made up app frees its session, as the system does for a dead one. The first one notices by itself.
            var clock = Stopwatch.StartNew();
            while (Files(bench, "@").Length + Files(bench, ".job").Length > 0) { _ = bench.Jobs.NextUndo; Assert.True(clock.Elapsed.TotalSeconds < 30, $"{where}: still there: {string.Join(", ", Files(bench, ""))}"); Thread.Sleep(10); }
            temp.NoLeftovers();
            Assert.True(bench.Jobs.Interrupted.Count <= (what == "continue" ? 1 : 0), where);
            foreach (var one in bench.Jobs.Interrupted) Good(one.Continue(), "continue");
            if (what == "redo" && bench.Jobs.NextRedo != null) { while (bench.Jobs.Redo() is { } again) Good(again, "redo"); Assert.True(last.SequenceEqual(bench.Tree()), where + ", done again"); }
            for (int i = 0; bench.Jobs.NextUndo is { Kind: not JobKind.Rename }; i++) { Assert.True(i < 3, where + " never ends"); Good(bench.Jobs.Undo(), "undo"); }
            Assert.True(renamed.SequenceEqual(bench.Tree()), $"{where}: {string.Join(" | ", bench.Tree())}");
            // The older step below it is still there, and only once.
            bench.Fine(bench.Jobs.Undo());
            Assert.True(first.SequenceEqual(bench.Tree()), where + ", all undone");
            Assert.Null(bench.Jobs.NextUndo);
        });
        Assert.True(ended[0], "It never came to the end");
    }

    [Fact]
    public void A_job_knows_what_it_was_started_with()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a", "A"); temp.File("b", "B");
        Assert.Equal([temp["a"], temp["b"]], bench.Fine(bench.Jobs.Copy([temp["a"], temp["b"]], temp.Folder("to"))).Sources);
        Assert.Equal([temp["a"]], bench.Fine(bench.Jobs.Rename(temp["a"], "c")).Sources);
        Assert.Equal([temp["new"]], bench.Fine(bench.Jobs.NewFile(temp.Root, "new")).Sources);
        Assert.Empty(bench.Fine(bench.Jobs.Undo()).Sources);
    }

    /// <summary>After a kill the system still has the files of the dead app open for a moment. Who starts just then must not be told that nothing was cut off.</summary>
    [Fact]
    public void Who_starts_right_after_a_kill_sees_what_was_cut_off()
    {
        using var bench = new Bench();
        for (int i = 0; i < 5; i++) bench.Temp.File($"from/{i}", $"text {i}");
        bench.Temp.Folder("to");
        bench.Jobs.Ready.Wait();
        bench.Disk.StepCount = 0;
        bench.Disk.CutAt = 25;
        bench.Run(bench.Jobs.Copy([bench.Temp["from"]], bench.Temp["to"]));
        bench.Jobs.DisposeAsync().AsTask().Wait();
        (bench.Disk.IsCut, bench.Disk.CutAt) = (false, 0);
        string diary = Assert.Single(Directory.GetFiles(bench.Temp["_journal"], "*.job"));

        // One that is really at work is left alone, and nobody waits long for it.
        using (new FileStream(diary, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            bench.Jobs = bench.Open();
            Assert.True(bench.Jobs.Ready.Wait(10_000));
            Assert.Empty(bench.Jobs.Interrupted);
            Assert.True(File.Exists(diary));
            bench.Jobs.DisposeAsync().AsTask().Wait();
        }

        var held = new FileStream(diary, FileMode.Open, FileAccess.Write, FileShare.Read);
        bench.Jobs = bench.Open();
        Thread.Sleep(60);
        held.Dispose();
        bench.Jobs.Ready.Wait();
        Assert.Single(bench.Jobs.Interrupted);
        Assert.False(File.Exists(diary));
    }
}
