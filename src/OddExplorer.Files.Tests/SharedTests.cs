using System.Diagnostics;
using System.Text;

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

    /// <summary>As a command asks: what the other has done up to now counts.</summary>
    private static UndoStep? Undone(FileJobs jobs) { jobs.LookNow(); return jobs.NextUndo; }
    private static Job? Back(FileJobs jobs) { jobs.LookNow(); return jobs.Undo(); }
    private static Job? Again(FileJobs jobs) { jobs.LookNow(); return jobs.Redo(); }
    private static UndoStep? Redone(FileJobs jobs) { jobs.LookNow(); return jobs.NextRedo; }

    private static string Story(Bench bench) => string.Join("\n", Files(bench, "").Select(Path.GetFileName)) + "\n" + bench.Disk.Trail();

    private static string[] Files(Bench bench, string ending) => [.. Directory.GetFiles(bench.Temp["_journal"]).Where(f => f.Contains(ending))];

    [Fact]
    public void Each_sees_at_once_what_the_other_did()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("a", "A");
        bench.Jobs.Ready.Wait();   // before that nobody has looked into the folder
        for (int i = 0; i < 20; i++)
        {
            bench.Fine(other.Jobs.Rename(temp["a"], "b"));
            var next = Undone(bench.Jobs);
            Assert.True(next is { Kind: JobKind.Rename, Count: 1, FirstName: "a" }, $"Round {i}: {next}\n{Story(bench)}");
            Assert.Null(Redone(bench.Jobs));
            bench.Fine(Back(bench.Jobs));
            Assert.Null(Undone(other.Jobs));
            Assert.NotNull(Redone(other.Jobs));
            bench.Fine(Again(other.Jobs));
            Assert.Null(Redone(bench.Jobs));
            Assert.True(temp.Has("b"));
            bench.Fine(Back(bench.Jobs));
            // Something new in one ends what the other could do again.
            bench.Fine(other.Jobs.NewFile(temp.Root, "new"));
            Assert.Null(Redone(bench.Jobs));
            Assert.Null(Again(bench.Jobs));
            bench.Fine(Back(bench.Jobs));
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
        // Not over yet: the step waits. It is held all the time, because a diary that nobody holds is sorted out at once.
        bench.Jobs.Ready.Wait();
        using (var held = new FileStream(diary, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1))
        {
            held.Write(Encoding.UTF8.GetBytes(text));
            held.Flush();
            Assert.Null(Undone(bench.Jobs));
            held.Write(Encoding.UTF8.GetBytes(Journal.Encode("E")));
            held.Flush();
            Assert.NotNull(Undone(bench.Jobs));
            bench.Fine(Back(bench.Jobs));
        }
        Assert.Equal("A", temp.Text("a"));
    }

    /// <summary>
    /// The other app has saved its step, and its diary is still there: for some milliseconds, or longer when it is killed just then. The step does not
    /// count yet, but the one before it is not the last one either. Undo waits.
    /// </summary>
    [Theory, InlineData(false), InlineData(true)]
    public void Nobody_takes_the_step_before_one_that_was_just_saved(bool redo)
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("0", "A");
        for (int i = 0; i < 2; i++) bench.Fine(other.Jobs.Rename(temp[$"{i}"], $"{i + 1}"));
        if (redo) for (int i = 0; i < 2; i++) bench.Fine(Back(other.Jobs));
        string[] name = Path.GetFileNameWithoutExtension(Files(bench, ".step").Order().Last()).Split('-');
        string diary = temp[$"_journal/{name[0]}-{name[1]}-other.job"];
        Job mine;
        bench.Jobs.Ready.Wait();
        using (var held = new FileStream(diary, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1))
        {
            held.Write(Encoding.UTF8.GetBytes(Journal.Encode("H", "1", "Rename", "Rename", "0", "639000000000000000", "")));
            held.Flush();
            mine = (redo ? Again(bench.Jobs) : Back(bench.Jobs))!;
            Thread.Sleep(100);
            Assert.False(mine.IsFinished);
            held.Write(Encoding.UTF8.GetBytes(Journal.Encode("E")));
            held.Flush();
            bench.Fine(mine);
        }
        Assert.Equal("A", temp.Text("1"));
        bench.Fine(redo ? Again(bench.Jobs) : Back(bench.Jobs));
        Assert.Equal("A", temp.Text(redo ? "2" : "0"));
    }

    /// <summary>At the start an app looks a little longer after one that is at work, which may have died just now. The list is right all that time.</summary>
    [Fact]
    public void While_it_starts_the_list_is_right_already()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("0", "A");
        bench.Fine(other.Jobs.Rename(temp["0"], "1"));
        string diary = temp["_journal/0639000000000000000-somebodyxx-else.job"];
        File.WriteAllText(diary, Journal.Encode("H", "1", "Rename", "Rename", "0", "639000000000000000", ""));
        using var held = new FileStream(diary, FileMode.Open, FileAccess.Write, FileShare.Read);
        var late = bench.Open();
        for (var clock = Fair.Start(); late.NextUndo == null; Thread.Sleep(1)) Assert.True(clock.Seconds < 30);
        for (int i = 1; i < 30; i++)
        {
            bench.Fine(other.Jobs.Rename(temp[$"{i}"], $"{i + 1}"));
            Assert.Equal($"{i}", Undone(late)?.FirstName);
        }
        late.DisposeAsync().AsTask().Wait();
    }

    /// <summary>Six steps, taken in turn by both before the first one is done: each waits for the newer ones of the other, and nobody waits in a circle.</summary>
    [Fact]
    public void Steps_that_both_took_in_turn_wait_in_one_row()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        for (int i = 0; i < 6; i++) temp.File($"{i}/0", "A");
        for (int i = 0; i < 6; i++) bench.Fine(bench.Jobs.Rename(temp[$"{i}/0"], "1"));
        using var go = new ManualResetEventSlim();
        // The last one stands still until all six are taken.
        bench.Disk.Fault = (name, path) => { if (path.Contains($"{Path.DirectorySeparatorChar}5{Path.DirectorySeparatorChar}")) go.Wait(); return null; };
        foreach (string what in new[] { "undo", "redo" })
        {
            go.Reset();
            if (what == "redo") bench.Disk.Fault = (name, path) => { if (path.Contains($"{Path.DirectorySeparatorChar}0{Path.DirectorySeparatorChar}")) go.Wait(); return null; };
            var jobs = new List<Job>();
            for (int i = 0; i < 6; i++)
            {
                var one = i % 2 == 0 ? bench.Jobs : other.Jobs;
                jobs.Add((what == "undo" ? Back(one) : Again(one))!);
                // The job takes it, a moment later.
                for (var clock = Fair.Start(); Files(bench, ".step@").Length <= i; Thread.Sleep(1)) Assert.True(clock.Seconds < 20, Story(bench));
            }
            Assert.Equal(6, Files(bench, ".step@").Length);
            Assert.Equal(2, Files(bench, ".step@").Select(f => f.Split('@')[1]).Distinct().Count());
            Thread.Sleep(100);
            Assert.All(jobs, j => Assert.False(j.IsFinished));
            go.Set();
            foreach (var job in jobs) bench.Fine(job);
            for (int i = 0; i < 6; i++) Assert.Equal("A", temp.Text($"{i}/{(what == "undo" ? 0 : 1)}"));
        }
    }

    /// <summary>
    /// The other app dies with the last step in hand, and nothing of it is done. The window waits already, with the step before that one. It must not
    /// go on with it then: the file still has the name from the last step, and Undo and Redo would get into a wrong order.
    /// </summary>
    [Theory, InlineData(false), InlineData(true)]
    public void When_the_other_app_dies_its_step_is_the_last_one_again(bool redo)
    {
        using var bench = new Bench();
        var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("0", "A");
        for (int i = 0; i < 3; i++) bench.Fine(bench.Jobs.Rename(temp[$"{i}"], $"{i + 1}"));
        if (redo) for (int i = 0; i < 3; i++) bench.Fine(Back(bench.Jobs));
        using var go = new ManualResetEventSlim();
        using var here = new ManualResetEventSlim();
        other.Disk.Fault = (name, _) => { here.Set(); go.Wait(); other.Disk.IsCut = true; return new DiskException(ProblemKind.NoAccess, 5, ""); };
        Job Next(FileJobs jobs) => (redo ? Again(jobs) : Back(jobs))!;
        Next(other.Jobs);
        here.Wait();
        var mine = Next(bench.Jobs);
        Thread.Sleep(50);
        Assert.False(mine.IsFinished);
        go.Set();
        other.Dispose();
        bench.Fine(mine);
        Assert.Equal("A", temp.Text(redo ? "1" : "2"));
        for (int i = 0; i < 2; i++) bench.Fine(Next(bench.Jobs));
        Assert.Equal("A", temp.Text(redo ? "3" : "0"));
        Assert.Null(redo ? bench.Jobs.NextRedo : bench.Jobs.NextUndo);
    }

    /// <summary>
    /// A virus scanner has the file of a step open for longer than an app is patient, just when the step is done (or given back). The other app
    /// waits for that step, so its name must go in the end.
    /// </summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_step_that_cannot_be_put_away_at_once_stops_nobody_for_ever(bool givenBack)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a", "A"); temp.File("d/x", "X"); temp.Folder("e");
        bench.Fine(bench.Jobs.Rename(temp["a"], "b"));
        bench.Fine(bench.Jobs.Move([temp["d/x"]], temp["e"]));
        bool isHeld = false;
        var other = new FileJobs(new FileJobsOptions { JournalFolder = temp["_journal"], Trash = bench.Trash, Disk = bench.Disk, BeforeShelf = () => { if (Volatile.Read(ref isHeld)) throw new IOException("Held."); } });
        other.Ready.Wait();
        temp.File("d/x", "in the way");
        var newer = Back(other)!;
        while (newer.Question == null) Thread.Sleep(1);
        var older = Back(bench.Jobs)!;
        Volatile.Write(ref isHeld, true);
        newer.Question.Answer(givenBack ? Choice.Skip : Choice.KeepBoth);
        newer.Completion.Wait();
        Thread.Sleep(300);
        Assert.False(older.IsFinished);
        Volatile.Write(ref isHeld, false);
        bench.Fine(older);
        Assert.Equal("A", temp.Text("a"));
        Assert.Empty(Files(bench, "@"));
        for (var clock = Fair.Start(); Files(bench, ".job").Length > 0; Thread.Sleep(10)) Assert.True(clock.Seconds < 30, Story(bench));
        Assert.Equal(givenBack ? JobKind.Move : null, bench.Jobs.NextUndo?.Kind);
        other.DisposeAsync().AsTask().Wait();
    }

    /// <summary>
    /// Undo is pressed three times here while another app is doing the last step again. What comes of that is the last one then: the first press is for that one, and the two
    /// behind it move up. Otherwise one step in the middle is left out, and the next one finds files that are somewhere else.
    /// </summary>
    [Fact]
    public void Presses_move_up_together_when_another_app_puts_a_newer_step_back()
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        using var go = new ManualResetEventSlim();
        using var here = new ManualResetEventSlim();
        var temp = bench.Temp;
        temp.File("0", "A");
        for (int i = 0; i < 5; i++) bench.Fine(bench.Jobs.Rename(temp[$"{i}"], $"{i + 1}"));
        bench.Fine(Back(other.Jobs));
        Assert.Equal("3", Undone(bench.Jobs)?.FirstName);
        other.Disk.Fault = (step, _) => { if (step == "rename") { here.Set(); go.Wait(TimeSpan.FromSeconds(60)); } return null; };
        var again = Again(other.Jobs)!;
        here.Wait();
        var presses = Enumerable.Range(0, 3).Select(_ => bench.Jobs.Undo()!).ToList();
        Assert.False(presses[0].Completion.Wait(200));
        go.Set();
        bench.Fine(again);
        foreach (var press in presses) bench.Fine(press);
        Assert.Equal(["4", "3", "2"], presses.Select(p => p.TakenBack?.FirstName));
        Assert.Equal("A", temp.Text("2"));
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
            // Each press is for what that app knows as the last one. Only one can have it, and the other does nothing.
            void All(bool back, string at)
            {
                for (int turn = 0; (back ? Undone(bench.Jobs) : Redone(bench.Jobs)) != null; turn++)
                {
                    Assert.True(turn < 30, Story(bench));
                    var jobs = new System.Collections.Concurrent.ConcurrentBag<Job>();
                    Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => { var one = i % 2 == 0 ? bench.Jobs : other.Jobs; if ((back ? one.Undo() : one.Redo()) is { } job) jobs.Add(job); });
                    foreach (var job in jobs) bench.Fine(job);
                    Assert.Equal(jobs.Count(j => !j.FoundNothing), jobs.Count(j => j.TakenBack != null));
                    other.Jobs.LookNow();
                }
                Assert.Equal("A", temp.Text(at));
            }
            All(true, "0");
            All(false, "12");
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
        for (var clock = Fair.Start(); Volatile.Read(ref told) == 0; Thread.Sleep(5)) Assert.True(clock.Seconds < 10, "Nobody told the window.");
        Assert.NotNull(bench.Jobs.NextUndo);
        Thread.Sleep(300);
        // The best of ten: in the others this thread may have had to wait for its turn.
        double best = Enumerable.Range(0, 10).Min(turn => { var ask = Stopwatch.StartNew(); for (int i = 0; i < 100; i++) _ = bench.Jobs.NextUndo; return ask.Elapsed.TotalMilliseconds; });
        Assert.True(best < 100, $"{best} ms for 100 looks");
        TestContext.Current.TestOutputHelper!.WriteLine($"100 looks at NextUndo: {best:0.0} ms");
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
        var asks = Back(other.Jobs)!;
        while (asks.Question == null) Thread.Sleep(1);
        var older = Back(bench.Jobs)!;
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
        bench.Fine(Back(other.Jobs));
        Assert.False(temp.Has("new"));
        File.Delete(temp["from/a"]);
        bench.Fine(Back(bench.Jobs));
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
                        Assert.True(Fair.Wait(job.Completion, 20), $"{job.Kind} is {job.State} at {job.CurrentPath}: {string.Join("\n", Files(bench, ""))}");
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
            All(() => Back(other.Jobs), first, "undone");
            All(() => Again(bench.Jobs), last, "done again");
            All(() => Back(bench.Jobs), first, "undone again");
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
        bench.Fine(Back(bench.Jobs));
        Assert.Empty(temp.Names("to"));
    }

    /// <summary>The window shows a step, and another app was faster: it has taken that one, or done something after it. Nothing else is taken back then, because nobody has asked for that.</summary>
    [Theory, InlineData("taken"), InlineData("something new"), InlineData("not shown yet")]
    public void Only_what_was_shown_is_taken_back(string what)
    {
        using var bench = new Bench();
        using var other = new Other(bench);
        var temp = bench.Temp;
        temp.File("0", "A");
        bench.Fine(bench.Jobs.Rename(temp["0"], "1"));
        bench.Fine(bench.Jobs.Rename(temp["1"], "2"));
        other.Jobs.LookNow();
        // The window has not heard of the other one yet, as when its disk is busy: it asks for nothing here.
        bench.Fine(what == "taken" ? other.Jobs.Undo() : other.Jobs.NewFolder(temp.Root, "new"));
        if (what == "not shown yet") bench.Jobs.LookNow();
        var job = bench.Fine(bench.Jobs.Undo());
        Assert.Equal((what != "not shown yet", what == "not shown yet", what == "not shown yet"), (job.FoundNothing, job.HasChanged, job.TakenBack != null));
        Assert.Equal("A", temp.Text(what == "taken" ? "1" : "2"));
        Assert.Equal(what == "something new", temp.Has("new"));
        // Now it knows, and the next press is for that.
        Assert.Equal(what == "something new" ? JobKind.New : JobKind.Rename, bench.Jobs.NextUndo?.Kind);
        while (Back(bench.Jobs) is { } next) bench.Fine(next);
        Assert.Equal("A", temp.Text("0"));
    }

    private sealed class Ending(ManualResetEventSlim goes) : IDisposable { public void Dispose() => goes.Set(); }

    /// <summary>
    /// A disk that is busy for a long time, or a server that hangs, and the journal folder is on it. Somebody stands there with everything in hand, and still the window
    /// gets its answers at once.
    /// </summary>
    [Fact]
    public void Nothing_that_the_window_calls_waits_for_the_journal_folder()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        using var hangs = new ManualResetEventSlim();
        using var goes = new ManualResetEventSlim(true);
        temp.File("a", "A"); temp.File("torn", "half"); temp.File("other", "B");
        bench.Jobs.Ready.Wait();
        File.WriteAllText(temp["_journal/1-abc.report"], Journal.Encode("MayBeTorn", temp["torn"]));
        var jobs = new FileJobs(new FileJobsOptions
        {
            JournalFolder = temp["_journal"], Trash = bench.Trash, Disk = bench.Disk,
            BeforeShelf = () => { if (!goes.IsSet) { hangs.Set(); goes.Wait(); } },
        });
        using var ending = new Ending(goes);
        jobs.Ready.Wait();
        for (int i = 0; i < 3; i++) bench.Fine(jobs.Rename(temp[i == 0 ? "a" : $"{i}"], $"{i + 1}"));
        bench.Fine(jobs.Undo());
        jobs.Changed += () => { _ = jobs.NextUndo; };
        var report = Assert.Single(jobs.All, j => j.IsReport);
        goes.Reset();
        var first = jobs.NewFile(temp.Root, "new");
        Assert.True(Fair.Wait(Task.Run(() => hangs.Wait(30_000)), 30));

        double longest = 0;
        string slow = "";
        T AtOnce<T>(string what, Func<T> call)
        {
            // It hangs until the end of this test, so who waits for it does not come back at all.
            var one = Task.Run(() => { var clock = Stopwatch.StartNew(); var answer = call(); return (Answer: answer, clock.Elapsed.TotalMilliseconds); });
            Assert.True(Fair.Wait(one, 10), $"{what} waits for the disk.");
            if (one.Result.TotalMilliseconds > longest) (longest, slow) = (one.Result.TotalMilliseconds, what);
            return one.Result.Answer;
        }
        Assert.Equal("1", AtOnce("NextUndo", () => jobs.NextUndo)?.FirstName);
        Assert.Equal("2", AtOnce("NextRedo", () => jobs.NextRedo)?.FirstName);
        Assert.Empty(AtOnce("Interrupted", () => jobs.Interrupted));
        AtOnce("Forget", () => { report.Forget(); return 0; });
        Assert.DoesNotContain(report, AtOnce("All", () => jobs.All));
        AtOnce("ForgetFinished", () => { jobs.ForgetFinished(); return 0; });
        var undo = AtOnce("Undo", jobs.Undo)!;
        // It is not offered a second time, though nobody has taken it yet.
        Assert.Equal("a", AtOnce("NextUndo", () => jobs.NextUndo)?.FirstName);
        var second = AtOnce("Undo", jobs.Undo)!;
        Assert.Null(AtOnce("NextUndo", () => jobs.NextUndo));
        Assert.Null(AtOnce("Undo", jobs.Undo));
        var redo = AtOnce("Redo", jobs.Redo)!;
        var copy = AtOnce("Copy", () => jobs.Copy([temp["other"]], temp["to"]));
        var canceled = AtOnce("Delete", () => jobs.Delete([temp["other"]]));
        AtOnce("Cancel", () => { canceled.Cancel(); return 0; });
        AtOnce("Restore", () => jobs.Restore([new TrashedItem(temp["_trash/files/x"], null, DateTime.MinValue, new Entry("x", 1, 0, 0, default))]));
        AtOnce("LetGo", () => jobs.LetGo(temp["to"]));
        Assert.All([first, undo, second, redo], j => Assert.False(j.IsFinished));
        TestContext.Current.TestOutputHelper!.WriteLine($"The longest was {slow}: {longest:0.0} ms");

        goes.Set();
        foreach (var job in new[] { first, undo, second, redo }) bench.Fine(job);
        Assert.Equal("A", temp.Text("1"));   // both are back, and the last one of them is done again
        for (var clock = Fair.Start(); File.Exists(temp["_journal/1-abc.report"]); Thread.Sleep(5)) Assert.True(clock.Seconds < 30);
        goes.Reset(); hangs.Reset();
        var last = jobs.NewFile(temp.Root, "last");
        Assert.True(Fair.Wait(Task.Run(() => hangs.Wait(30_000)), 30));
        var end = AtOnce("DisposeAsync", () => jobs.DisposeAsync().AsTask());
        Assert.False(end.IsCompleted);
        goes.Set();
        Assert.True(Fair.Wait(end, 60));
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
        bench.Fine(Back(bench.Jobs));
        Assert.False(temp.Has("a"));
        bench.Fine(Back(other.Jobs));
        Assert.Equal(("A", "B"), (temp.Text("a"), temp.Text("b")));
        Assert.Null(Undone(bench.Jobs));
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
                if (what == "redo") bench.Fine(Back(bench.Jobs));
            }
            string where = $"{what}, killed {(after ? "after" : "before")} step {cut}";
            using (var other = new Other(bench))
            {
                other.Disk.StepCount = 0; other.Disk.CutAfter = after; other.Disk.CutAt = cut;
                Job? job = null;
                try { job = what switch { "undo" => Back(other.Jobs), "redo" => Again(other.Jobs), _ => other.Jobs.Interrupted[0].Continue() }; } catch (Exception) when (other.Disk.IsCut) { }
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
            var clock = Fair.Start();
            while (Files(bench, "@").Length + Files(bench, ".job").Length > 0) { _ = bench.Jobs.NextUndo; Assert.True(clock.Seconds < 30, $"{where}: still there: {string.Join(", ", Files(bench, ""))}"); Thread.Sleep(10); }
            temp.NoLeftovers();
            bench.Jobs.LookNow();
            Assert.True(bench.Jobs.Interrupted.Count <= (what == "continue" ? 1 : 0), where);
            foreach (var one in bench.Jobs.Interrupted) Good(one.Continue(), "continue");
            if (what == "redo" && bench.Jobs.NextRedo != null) { while (Again(bench.Jobs) is { } again) Good(again, "redo"); Assert.True(last.SequenceEqual(bench.Tree()), where + ", done again"); }
            for (int i = 0; bench.Jobs.NextUndo is { Kind: not JobKind.Rename }; i++) { Assert.True(i < 3, where + " never ends"); Good(Back(bench.Jobs), "undo"); }
            Assert.True(renamed.SequenceEqual(bench.Tree()), $"{where}: {string.Join(" | ", bench.Tree())}");
            // The older step below it is still there, and only once.
            bench.Fine(Back(bench.Jobs));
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
        Assert.Empty(bench.Fine(Back(bench.Jobs)).Sources);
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
        bench.Disk.CutAt = 15;
        bench.Run(bench.Jobs.Copy([bench.Temp["from"]], bench.Temp["to"]));
        bench.Jobs.DisposeAsync().AsTask().Wait();
        (bench.Disk.IsCut, bench.Disk.CutAt) = (false, 0);
        string diary = Assert.Single(Directory.GetFiles(bench.Temp["_journal"], "*.job"));

        // One that is really at work is left alone, and nobody waits long for it.
        using (new FileStream(diary, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            bench.Jobs = bench.Open();
            Assert.True(Fair.Wait(bench.Jobs.Ready, 10));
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
