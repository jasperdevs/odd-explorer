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
        /// <summary>What the thread behind the jobs may do before it is held, and with what result.</summary>
        public Func<string, string, (bool May, DiskException? Fault)>? Before;
        public readonly ManualResetEventSlim IsHeld = new();

        public Scene()
        {
            for (int i = 0; i < Count; i++) Temp.File($"from/d/{i}", Content(i));
            Temp.Folder("to"); Temp.Folder("else");
            Bench.Drive("drive");
            Bench.Jobs.Ready.Wait();
            Bench.Disk.Fault = (step, path) =>
            {
                if (Thread.CurrentThread.Name != "Files behind" || _gate.IsSet) return null;
                if (Before?.Invoke(step, path) is { May: true } before) return before.Fault;
                IsHeld.Set();
                _gate.Wait();
                return Bench.Disk.IsCut ? new DiskException(ProblemKind.NoAccess, 5, path) : null;
            };
        }

        public void Copy() => Bench.Run(Bench.Jobs.Copy([.. Enumerable.Range(0, Count).Select(i => Temp[$"from/d/{i}"])], Temp["to"]), waits: false);
        public void Do(Job? job) => Assert.Equal(JobState.Done, Bench.Run(job!, _ => Choice.Continue, waits: false).State);
        public void Flush() => _gate.Set();

        /// <param name="next">What goes wrong at the next start.</param>
        public void EndOfPower(Func<string, string, DiskException?>? next = null)
        {
            Bench.Disk.IsCut = true;
            _gate.Set();
            Bench.Jobs.DisposeAsync().AsTask().Wait();
            Bench.Disk.LosePower();
            Assert.True(Bench.Disk.Torn >= Count, $"only {Bench.Disk.Torn}");
            Bench.Disk.Fault = next;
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

    /// <summary>
    /// One folder stands for its drive when all of it is waited for. When that gets another name in this moment, or is taken back, the disk has refused nothing, and no copy
    /// is a wrong one: none is made again, and nobody is told that one may not be complete.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_folder_that_goes_while_its_drive_is_waited_for_makes_no_copy_a_wrong_one(bool isNextStart)
    {
        using var scene = new Scene();
        var (bench, temp) = (scene.Bench, scene.Temp);
        bench.Disk.RealFlush = true;
        int moved = 0, again = 0;
        var old = isNextStart ? bench.Jobs : null;
        DiskException? Move(string step, string path)
        {
            if (Thread.CurrentThread.Name != "Files behind") return null;
            if (step == "create") Interlocked.Increment(ref again);
            if (step != "settle all" || path != temp["to/d"] || Interlocked.Exchange(ref moved, 1) != 0) return null;
            SpinWait.SpinUntil(() => bench.Jobs != old);
            bench.Jobs.Ready.Wait();
            bench.Jobs.Rename(temp["to/d"], "e").Completion.Wait();
            return null;
        }
        scene.Before = (step, path) => (!isNextStart, isNextStart ? null : Move(step, path));
        var job = bench.Run(bench.Jobs.Copy([temp["from/d"]], temp["to"]), waits: false);
        if (isNextStart)
        {
            // The app dies before anything was written out, and the power stays.
            scene.IsHeld.Wait();
            bench.Disk.IsCut = true;
            scene.Flush();
            bench.Jobs.DisposeAsync().AsTask().Wait();
            bench.Disk.Fault = Move;
            bench.Restart();
        }
        bench.Quiet();
        Assert.Equal((1, 0), (moved, again));
        Assert.Empty(job.Problems);
        Assert.DoesNotContain(bench.Jobs.All, j => j.IsReport);
        for (int i = 0; i < Count; i++) Assert.Equal(Content(i), temp.Text($"to/e/{i}"));
        Assert.Empty(Directory.GetFiles(temp["_journal"], "*.late"));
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
    [InlineData("the copy into the trash and back")]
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
            case "the copy into the trash and back": s.Do(jobs.Delete([temp["to"]])); s.Do(jobs.Undo()); break;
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
        bool copies = true;
        s.Bench.Disk.Fault = (step, path) => step == "look" && copies && Thread.CurrentThread.Name != "Files behind" && Path.GetDirectoryName(path) == s.Temp["to"] && File.Exists(path) && (hidden.TryAdd(path, true) || true)
            ? new DiskException(ProblemKind.Gone, 2, path) : others(step, path);
        s.Copy();
        copies = false;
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

    /// <summary>
    /// The copy of a folder takes the place of an older one, which goes to the trash. In there is a file that looks as if it were the torn copy: the same name and date, and it
    /// begins like the original. It is the person's, and must not be mended.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public void What_made_room_for_a_copy_is_not_taken_for_it(bool wrong)
    {
        using var s = new Scene();
        var when = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        for (int i = 0; i < Count; i++)
        {
            File.SetLastWriteTimeUtc(s.Temp[$"from/d/{i}"], when);
            s.Temp.File($"to/d/{i}", Content(i)[..1000], when);
        }
        if (wrong) s.Before = (step, path) => (step != "create", step == "flush content" ? new DiskException(ProblemKind.WriteError, 1117, path) : null);
        s.Bench.Run(s.Bench.Jobs.Copy([s.Temp["from/d"]], s.Temp["to"]), _ => Choice.Replace, waits: false);
        if (wrong) Assert.True(Fair.Wait(Task.Run(() => s.IsHeld.Wait(60_000)), 60));
        s.EndOfPower();
        s.AllWhole(2);
        var trash = s.Temp.Tree("_trash/files/d");
        for (int i = 0; i < Count; i++) Assert.Equal(Content(i)[..1000], trash[$"{i}"]);
        Assert.DoesNotContain(s.Bench.Jobs.All, j => j.IsReport);
    }

    /// <summary>
    /// The disk says that it could not take a copy, and the app dies before it has written that down. The next time the disk says that all is well. How the copy is found: by its
    /// number, or by its path alone.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public void What_the_disk_said_once_is_not_lost(bool hasNumber)
    {
        using var bench = new Bench(patience: 200);
        var temp = bench.Temp;
        temp.File("from/a", "the text"); temp.Folder("to");
        if (!hasNumber) bench.Disk.Ids[temp["to/a"]] = 0;
        bench.Jobs.Ready.Wait();
        using var known = new ManualResetEventSlim();
        bench.Disk.FaultBehind = (step, path) =>
        {
            if (step != "flush content") return null;
            bench.Disk.IsCut = true;
            known.Set();
            return new DiskException(ProblemKind.WriteError, 5, path);
        };
        bench.Run(bench.Jobs.Copy([temp["from/a"]], temp["to"]), waits: false);
        Assert.True(Fair.Wait(Task.Run(() => known.Wait(60_000)), 60));
        bench.Jobs.DisposeAsync().AsTask().Wait();
        Assert.False(bench.Disk.IsSafe(temp["to/a"]));
        bench.Disk.FaultBehind = null;
        bench.Restart();
        Assert.Equal("the text", temp.Text("to/a"));
        Assert.True(bench.Disk.IsSafe(temp["to/a"]));
        Assert.DoesNotContain(bench.Jobs.All, j => j.IsReport);
        Assert.Empty(Directory.GetFiles(temp["_journal"], "*.late"));
    }

    /// <summary>Somebody writes into the copy and puts its date back, and then the disk cannot be read. That is work, and nothing may take its place.</summary>
    [Fact]
    public void What_somebody_wrote_with_the_old_date_stays()
    {
        using var bench = new Bench(patience: 200);
        var temp = bench.Temp;
        temp.File("from/a", "the text"); temp.Folder("to");
        bench.Jobs.Ready.Wait();
        bench.Disk.FaultBehind = (step, path) => step == "flush content" ? new DiskException(ProblemKind.Locked, 5, path) : null;
        bench.Run(bench.Jobs.Copy([temp["from/a"]], temp["to"]), waits: false);
        bench.Jobs.DisposeAsync().AsTask().Wait();
        var date = File.GetLastWriteTimeUtc(temp["to/a"]);
        using (var file = new FileStream(temp["to/a"], FileMode.Open, FileAccess.Write)) file.Write("MY WORKS"u8);
        File.SetLastWriteTimeUtc(temp["to/a"], date);
        bench.Disk.FaultBehind = (step, path) => step == "read back" ? new DiskException(ProblemKind.ReadError, 23, path) : null;
        bench.Restart();
        Assert.Equal(("MY WORKS", "the text"), (temp.Text("to/a"), temp.Text("from/a")));
        Assert.Equal((ProblemKind.MayBeTorn, temp["to/a"]), Assert.Single(Assert.Single(bench.Jobs.All, j => j.IsReport).Problems) is { } told ? (told.Kind, told.Path) : default);
    }

    /// <summary>The same while the app runs: a container that is encrypted is opened right after it was copied to a stick. Reading back finds something else than what was copied.</summary>
    [Fact]
    public void What_is_written_before_it_is_read_back_stays()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string stick = bench.Drive("stick");
        temp.File("from/a", "the text");
        bench.Jobs.Ready.Wait();
        using var goes = new ManualResetEventSlim();
        using var ending = new Ending(goes.Set);
        bench.Disk.FaultBehind = (step, path) => { if (step == "flush content") goes.Wait(); return null; };
        var job = bench.Run(bench.Jobs.Copy([temp["from/a"]], stick), waits: false);
        string copy = temp["stick/a"];
        var date = File.GetLastWriteTimeUtc(copy);
        using (var file = new FileStream(copy, FileMode.Open, FileAccess.Write)) file.Write("MY WORKS"u8);
        File.SetLastWriteTimeUtc(copy, date);
        goes.Set();
        bench.Quiet();
        Assert.Equal("MY WORKS", temp.Text("stick/a"));
        Assert.Equal((ProblemKind.MayBeTorn, copy), Assert.Single(job.Problems) is { } told ? (told.Kind, told.Path) : default);
    }

    /// <summary>One job replaces a file, and then copies the new one: the original of that is not what it was when the job began.</summary>
    [Fact]
    public void A_copy_of_what_the_same_job_has_replaced_is_mended()
    {
        using var bench = new Bench(patience: 50);
        var temp = bench.Temp;
        string text = new('x', 3000);
        temp.File("from/b", text); temp.File("to/b", "old", new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        bench.Jobs.Ready.Wait();
        bench.Disk.FaultBehind = (step, path) => step == "flush content" ? new DiskException(ProblemKind.Locked, 5, path) : null;
        bench.Run(bench.Jobs.Copy([temp["from/b"], temp["to/b"]], temp["to"]), q => q.SourcePath == temp["to/b"] ? Choice.KeepBoth : Choice.Replace, waits: false);
        bench.Quiet();
        Assert.Equal((text, text), (temp.Text("to/b"), temp.Text("to/b (2)")));
        for (int i = 0; i < 4; i++)
        {
            bench.Jobs.DisposeAsync().AsTask().Wait();
            bench.Disk.LosePower();
            if (temp.Text("to/b (2)") != text) break;   // some had arrived
        }
        Assert.NotEqual(text, temp.Text("to/b (2)"));
        bench.Disk.FaultBehind = null;
        bench.Restart();
        Assert.Equal((text, text), (temp.Text("to/b"), temp.Text("to/b (2)")));
        Assert.DoesNotContain(bench.Jobs.All, j => j.IsReport);
    }

    /// <summary>
    /// A stick is pulled out while the last of it is written: that is said. Or after the app was closed, and nobody knows whether all had arrived. The diary waits for
    /// the stick, however often the app is started without it.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_copy_on_a_drive_that_was_pulled_out_is_looked_at_when_it_is_back(bool whileItWrites)
    {
        using var bench = new Bench(patience: 50);
        var temp = bench.Temp;
        string text = new('x', 3000);
        temp.File("from/b", text);
        bench.Drive("to");
        var drive = bench.Disk.Drives[0];
        bench.Jobs.Ready.Wait();
        bench.Disk.FaultBehind = (step, path) =>
        {
            if (!whileItWrites) return step == "flush content" ? new DiskException(ProblemKind.Locked, 32, path) : null;
            if (step != "settle all" && step != "flush content") return null;
            drive.Gone = true;
            return new DiskException(ProblemKind.DriveGone, 1167, path);
        };
        var job = bench.Run(bench.Jobs.Copy([temp["from/b"]], temp["to"]));
        bench.Quiet();
        Assert.Equal(whileItWrites ? [ProblemKind.DriveGone] : [], job.Problems.Select(p => p.Kind));
        bench.Jobs.DisposeAsync().AsTask().Wait();
        drive.Gone = true;
        bench.Disk.FaultBehind = null;
        // Half of it never arrived.
        var date = File.GetLastWriteTimeUtc(temp["to/b"]);
        using (var file = new FileStream(temp["to/b"], FileMode.Open)) { file.Position = 1000; file.Write(new byte[2000]); }
        File.SetLastWriteTimeUtc(temp["to/b"], date);
        bench.Restart();
        Assert.Single(Directory.GetFiles(temp["_journal"], "*.late"));
        drive.Gone = false;
        bench.Restart();
        Assert.Equal(text, temp.Text("to/b"));
        Assert.Empty(Directory.GetFiles(temp["_journal"], "*.late"));
    }

    /// <summary>The app is closed before a copy on another drive was read back. The next start does it, and lets everybody else go first.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void What_was_not_read_back_yet_is_read_back_at_the_next_start(bool isBusy)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string stick = bench.Drive("stick");
        temp.File("from/a", "the text"); temp.File("from/b", "more"); temp.File("x", "x"); temp.Folder("to");
        bench.Jobs.Ready.Wait();
        using var known = new ManualResetEventSlim();
        // It says that it has them, but it does not.
        bench.Disk.Spoil = (path, _, data) => { if (path.Contains(".a.")) Array.Clear(data); };
        bench.Disk.FaultBehind = (step, path) => { if (step == "read back") { known.Set(); bench.Disk.IsCut = true; } return null; };
        bench.Run(bench.Jobs.Copy([temp["from/a"], temp["from/b"]], stick), waits: false);
        Assert.True(Fair.Wait(Task.Run(() => known.Wait(60_000)), 60));
        bench.Jobs.DisposeAsync().AsTask().Wait();
        (bench.Disk.Spoil, bench.Disk.FaultBehind) = (null, null);
        if (isBusy)
        {
            // Somebody copies and deletes at once: that is not held up.
            bench.Disk.IsCut = false;
            using var goes = new ManualResetEventSlim();
            using var ending = new Ending(goes.Set);
            bench.Disk.FaultBehind = (step, path) => { if (step == "read back" && !goes.IsSet) goes.Wait(200); return null; };
            bench.Reopen();
            bench.Run(bench.Jobs.Copy([temp["x"]], temp["to"]), waits: false);
            Assert.Equal(JobState.Done, bench.Run(bench.Jobs.Delete([temp["x"]]), waits: false).State);
            goes.Set();
            bench.Quiet();
        }
        else bench.Restart();
        Assert.Equal(("the text", "more"), (temp.Text("stick/a"), temp.Text("stick/b")));
        Assert.DoesNotContain(bench.Jobs.All, j => j.IsReport);
        Assert.Empty(Directory.GetFiles(temp["_journal"], "*.late"));
    }

    /// <summary>
    /// A copy of a copy, and both are torn. The date of the one in the middle is right, but it is no original to mend from: that is the first one. When that is gone, both are told.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_copy_of_a_torn_copy_is_not_mended_from_it(bool hasFirst)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string text = new('x', 4000);
        temp.File("from/a", text); temp.Folder("to"); temp.Folder("then");
        bench.Jobs.Ready.Wait();
        bench.Disk.FaultBehind = (step, path) => step == "flush content" ? new DiskException(ProblemKind.Locked, 5, path) : null;
        bench.Run(bench.Jobs.Copy([temp["from/a"]], temp["to"]), waits: false);
        // The second job is cut off after its last file: its diary is a .job, and these come first at a start.
        bench.Run(bench.Jobs.Copy([temp["to/a"]], temp["then"]), waits: false);
        long date = File.GetLastWriteTimeUtc(temp["from/a"]).Ticks;
        bench.Jobs.DisposeAsync().AsTask().Wait();
        foreach (string file in Directory.GetFiles(temp["_journal"], "*.late").Order(StringComparer.Ordinal).Skip(1)) File.Move(file, Path.ChangeExtension(file, ".job"));
        // The end of the first is gone, and all of the second.
        void Tear(string path, int whole)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write)) { file.Position = whole; file.Write(new byte[text.Length - whole]); }
            File.SetLastWriteTimeUtc(path, new DateTime(date, DateTimeKind.Utc));
        }
        Tear(temp["to/a"], 1024); Tear(temp["then/a"], 0);
        if (!hasFirst) File.Delete(temp["from/a"]);
        bench.Disk.FaultBehind = null;
        bench.Disk.MoreBoots();
        bench.Restart();
        bench.Quiet();
        if (hasFirst)
        {
            Assert.Equal((text, text), (temp.Text("to/a"), temp.Text("then/a")));
            Assert.DoesNotContain(bench.Jobs.All, j => j.IsReport);
            return;
        }
        var told = bench.Jobs.All.Where(j => j.IsReport).SelectMany(j => j.Problems).ToList();
        Assert.All(told, p => Assert.Equal(ProblemKind.MayBeTorn, p.Kind));
        Assert.Equal(new[] { temp["then/a"], temp["to/a"] }.Order(), told.Select(p => p.Path).Order());
        Assert.Equal((text[..1024] + new string('\0', 2976), new string('\0', 4000)), (temp.Text("to/a"), temp.Text("then/a")));
    }

    /// <summary>
    /// Two versions of a text, saved within a second, and the longer one begins like the shorter one. The longer one was moved away, and the shorter one is just being moved to
    /// where that came from when the power goes away. It is whole, and not a torn copy of the other.
    /// </summary>
    [Fact]
    public void A_moved_file_is_not_taken_for_a_torn_copy_of_another()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string stick = bench.Drive("stick");
        var date = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        temp.Folder("other"); temp.File("stick/a", "one, two"); temp.File("home/a", "one");
        File.SetLastWriteTimeUtc(temp["stick/a"], date.AddMilliseconds(500)); File.SetLastWriteTimeUtc(temp["home/a"], date);
        bench.Jobs.Ready.Wait();
        bench.Run(bench.Jobs.Move([temp["stick/a"]], temp["other"]));
        bench.Run(bench.Jobs.Move([temp["home/a"]], stick));
        // Back again, and that is cut off at its very end.
        bench.Disk.Fault = (step, path) => { if (step == "delete" && path == temp["stick/a"]) { bench.Disk.CutAt = bench.Disk.StepCount + 1; bench.Disk.CutAfter = true; } return null; };
        bench.Run(bench.Jobs.Undo(), waits: false);
        bench.Disk.Fault = null;
        bench.Disk.LosePower();
        bench.Restart();
        Assert.Equal(("one", "one, two"), (temp.Text("home/a"), temp.Text("other/a")));
    }

    /// <summary>Windows mostly gives a file that takes the name of one that is just gone the date of creation of that one. It is the same file all the same.</summary>
    [Fact]
    public void A_copy_that_takes_the_name_of_a_file_that_is_just_gone_is_mended()
    {
        using var s = new Scene();
        for (int i = 0; i < Count; i++)
        {
            string old = s.Temp.File($"to/x{i}", "old");
            File.SetCreationTimeUtc(old, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        s.Copy();
        for (int i = 0; i < Count; i++)
        {
            File.Delete(s.Temp[$"to/x{i}"]);
            s.Do(s.Bench.Jobs.Rename(s.Temp[$"to/{i}"], $"x{i}"));
        }
        s.EndOfPower();
        for (int i = 0; i < Count; i++) Assert.Equal(Content(i), s.Temp.Text($"to/x{i}"));
        Assert.DoesNotContain(s.Bench.Jobs.All, j => j.IsReport);
    }

    /// <summary>Somebody deletes the copy and makes a file that begins the same, with the same date. Linux may give it the number that the copy had.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void Another_file_with_the_number_of_the_copy_is_not_taken_for_it(bool moved)
    {
        using var s = new Scene();
        s.Bench.Disk.NumbersComeBack = true;
        s.Copy();
        if (moved) s.Do(s.Bench.Jobs.Rename(s.Temp["to"], "there"));
        for (int i = 0; i < Count; i++)
        {
            string path = s.Temp[moved ? $"there/{i}" : $"to/{i}"];
            var copy = s.Bench.Disk.Look(path)!.Value;
            File.Delete(path);
            File.WriteAllText(path, Content(i)[..1000]);
            File.SetLastWriteTimeUtc(path, new DateTime(copy.Modified, DateTimeKind.Utc));
            // Windows gives a new file the date of creation of one that had its name just before, and a Mac never lets that be later than the date. These two never give a number again.
            if (!OperatingSystem.IsLinux()) File.SetCreationTimeUtc(path, DateTime.UtcNow);
            s.Bench.Disk.Ids[path] = copy.Id;
        }
        s.Bench.Disk.IsCut = true;
        s.Flush();
        s.Bench.Jobs.DisposeAsync().AsTask().Wait();
        s.Bench.Disk.MoreBoots();
        s.Bench.Disk.Fault = null;
        s.Bench.Restart();
        s.Bench.Quiet();
        for (int i = 0; i < Count; i++) Assert.Equal(Content(i)[..1000], s.Temp.Text(moved ? $"there/{i}" : $"to/{i}"));
        Assert.DoesNotContain(s.Bench.Jobs.All, j => j.IsReport);
    }

    /// <summary>A server that gives no numbers: what is in the place of the copy is mended, but nothing is deleted, and what was moved is only told.</summary>
    [Theory, InlineData("stays"), InlineData("moved"), InlineData("no room")]
    public void Without_numbers_nothing_is_deleted(string what)
    {
        using var s = new Scene();
        for (int i = 0; i < Count; i++) foreach (string folder in new[] { "to", "there" }) s.Bench.Disk.Ids[s.Temp[$"{folder}/{i}"]] = 0;
        s.Copy();
        if (what == "moved") s.Do(s.Bench.Jobs.Rename(s.Temp["to"], "there"));
        s.EndOfPower(what == "no room" ? (step, path) => step == "create" ? new DiskException(ProblemKind.NoSpace, 112, path) : null : null);
        if (what == "stays") { s.AllWhole(2); return; }
        var tree = s.Temp.Tree();
        var report = Assert.Single(s.Bench.Jobs.All, j => j.IsReport);
        string to = what == "moved" ? "there" : "to";
        for (int i = 0; i < Count; i++)
        {
            Assert.True(tree.ContainsKey($"{to}/{i}"));
            Assert.Equal(tree[$"{to}/{i}"] != Content(i), report.Problems.Any(p => p.Kind == ProblemKind.MayBeTorn && p.Path == s.Temp[$"{to}/{i}"]));
        }
    }

    /// <summary>
    /// The disk could not take the copy, or another program keeps it from us. Then the original does not go, whatever way: who deletes it believes in the copy. When the copy has
    /// been made again it goes, and one that is only locked holds nobody up twice.
    /// </summary>
    [Theory]
    [InlineData("trash", true)]
    [InlineData("for good", true)]
    [InlineData("its folder", true)]
    [InlineData("replace", true)]
    [InlineData("renamed", true)]
    [InlineData("trash", false)]
    [InlineData("for good", false)]
    public void An_original_stays_while_its_copy_is_not_safe(string way, bool wrong)
    {
        using var bench = new Bench(patience: 200);
        var temp = bench.Temp;
        temp.File("from/d/a", "the text"); temp.Folder("to"); temp.File("else/a", "other");
        bench.Jobs.Ready.Wait();
        bool fails = true;
        using var stays = new ManualResetEventSlim();
        bench.Disk.FaultBehind = (step, path) =>
        {
            if (step == "create") stays.Wait();   // it is to be made again, but that takes a while
            return step == "flush content" && fails ? new DiskException(wrong ? ProblemKind.WriteError : ProblemKind.Locked, 5, path) : null;
        };
        using var ending = new Ending(stays.Set);
        bench.Run(bench.Jobs.Copy([temp["from/d/a"]], temp["to"]), waits: false);
        string at = "from/d/a";
        if (way == "renamed") { bench.Run(bench.Jobs.Rename(temp["from/d/a"], "b"), waits: false); at = "from/d/b"; }
        Job Go() => bench.Run(way switch
        {
            "for good" => bench.Jobs.Delete([temp[at]], true),
            "its folder" => bench.Jobs.Delete([temp["from/d"]]),
            "replace" => bench.Jobs.Copy([temp["else/a"]], temp["from/d"], new JobOptions(Choice.Replace)),
            _ => bench.Jobs.Delete([temp[at]]),
        }, _ => Choice.Continue, waits: false);
        var job = Go();
        Assert.Equal((JobState.DoneWithProblems, ProblemKind.CopyNotSafe), (job.State, Assert.Single(job.Problems).Kind));
        Assert.Equal("the text", temp.Text(at));
        fails = false;
        stays.Set();
        bench.Quiet();
        Assert.Equal(JobState.Done, Go().State);
        Assert.Equal("the text", temp.Text("to/a"));
        Assert.True(bench.Disk.IsSafe(temp["to/a"]) || !wrong);
    }

    /// <summary>Another program has had the copy for itself for so long that nobody waits for it any more. Its original still does not go without another try, and not without a word.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void An_original_stays_after_its_copy_was_given_up(bool isFree)
    {
        using var bench = new Bench(patience: 100);
        var temp = bench.Temp;
        temp.File("from/a", "the text"); temp.Folder("to");
        bench.Jobs.Ready.Wait();
        bool isLocked = true;
        bench.Disk.Fault = bench.Disk.FaultBehind = (step, path) => step == "flush content" && isLocked ? new DiskException(ProblemKind.Locked, 5, path) : null;
        bench.Run(bench.Jobs.Copy([temp["from/a"]], temp["to"]), waits: false);
        bench.Quiet();
        bench.Run(bench.Jobs.Rename(temp["from/a"], "b"), waits: false);
        isLocked = !isFree;
        Job Go() => bench.Run(bench.Jobs.Delete([temp["from/b"]], true), _ => Choice.Continue, waits: false);
        var job = Go();
        if (isFree) { Assert.Equal(JobState.Done, job.State); Assert.True(bench.Disk.IsSafe(temp["to/a"])); return; }
        Assert.Equal((JobState.DoneWithProblems, ProblemKind.CopyNotSafe), (job.State, Assert.Single(job.Problems).Kind));
        Assert.Equal("the text", temp.Text("from/b"));
        Assert.Equal(JobState.Done, Go().State);
    }

    /// <summary>The disk could not take a copy. Whatever happens to it before it is made again, it is made again, or somebody is told.</summary>
    [Theory, InlineData("renamed"), InlineData("closed"), InlineData("closed at once"), InlineData("closed, and then the power"), InlineData("ejected"), InlineData("the original is gone")]
    public void A_wrong_copy_is_not_forgotten(string what)
    {
        using var bench = new Bench(patience: 200);
        var temp = bench.Temp;
        string stick = bench.Drive("stick");
        temp.File("from/a", "the text"); temp.File("from/b", "more");
        bench.Jobs.Ready.Wait();
        using var goes = new ManualResetEventSlim();
        using var known = new ManualResetEventSlim();
        bench.Disk.FaultBehind = (step, path) =>
        {
            if (step == "create") { known.Set(); goes.Wait(); if (what.StartsWith("closed") || what == "ejected") return new DiskException(ProblemKind.Locked, 5, path); }
            if (step == "flush content" && what == "the original is gone") { known.Set(); goes.Wait(); }
            // "At once": one is known to be wrong, and the other is still waited for.
            if (step == "flush content" && what == "closed at once" && path.EndsWith("b")) { known.Set(); return new DiskException(ProblemKind.Locked, 5, path); }
            return step == "flush content" ? new DiskException(ProblemKind.WriteError, 5, path) : null;
        };
        using var ending = new Ending(goes.Set);
        var copy = bench.Run(bench.Jobs.Copy([temp["from/a"], temp["from/b"]], stick), waits: false);
        string at = "stick/a";
        // It is just being made again.
        if (what == "renamed") { Assert.True(Fair.Wait(Task.Run(() => known.Wait(60_000)), 60)); bench.Run(bench.Jobs.Rename(temp["stick/a"], "x"), waits: false); at = "stick/x"; }
        if (what == "the original is gone") { Assert.True(Fair.Wait(Task.Run(() => known.Wait(60_000)), 60)); File.Delete(temp["from/a"]); }
        if (what == "ejected")
        {
            Assert.True(Fair.Wait(Task.Run(() => known.Wait(60_000)), 60));
            var gone = bench.Jobs.LetGo(stick);
            goes.Set();
            Assert.True(Fair.Wait(gone, 30));
            bench.Quiet();
            Assert.Contains(copy.Problems, p => p.Kind is ProblemKind.MayBeTorn or ProblemKind.CheckFailed);
            return;
        }
        if (what.StartsWith("closed"))
        {
            Assert.True(Fair.Wait(Task.Run(() => known.Wait(60_000)), 60));
            var end = bench.Jobs.DisposeAsync().AsTask();
            // It is in the middle of something, so it is quiet only when the closing has begun. Before that the copy would rightly go, and be told.
            Assert.True(Fair.Wait(Task.Run(() => { while (!bench.Jobs.Behind.IsQuiet) Thread.Sleep(5); }), 30));
            goes.Set();
            Assert.True(Fair.Wait(end, 30));
            if (what.EndsWith("power")) bench.Disk.LosePower();
        }
        bench.Disk.FaultBehind = null;
        goes.Set();
        if (what.StartsWith("closed")) bench.Restart();
        bench.Quiet();
        if (what == "the original is gone")
        {
            Assert.Equal((ProblemKind.MayBeTorn, temp["stick/a"]), copy.Problems.Select(p => (p.Kind, p.Path)).First());
            Assert.Equal("the text", temp.Text("stick/a"));
            // The window may have been closed before anybody saw that.
            bench.Restart();
            Assert.Equal((ProblemKind.MayBeTorn, temp["stick/a"]), Assert.Single(Assert.Single(bench.Jobs.All, j => j.IsReport).Problems) is { } told ? (told.Kind, told.Path) : default);
            return;
        }
        Assert.Equal("the text", temp.Text(at));
        Assert.True(bench.Disk.IsSafe(temp[at]));
        Assert.DoesNotContain(bench.Jobs.All, j => j.IsReport);
        temp.NoLeftovers();
        Assert.Empty(Directory.GetFiles(temp["_journal"], "*.late"));
    }

    /// <summary>The drive says that it could not write the copies. They are to be made again, and the power goes away before that. The diary must not have called them safe.</summary>
    [Fact]
    public void A_copy_that_was_to_be_made_again_is_mended()
    {
        using var s = new Scene();
        s.Before = (step, path) => (step != "create", step == "flush content" ? new DiskException(ProblemKind.WriteError, 1117, path) : null);
        s.Copy();
        Assert.True(Fair.Wait(Task.Run(() => s.IsHeld.Wait(60_000)), 60));
        s.EndOfPower();
        s.AllWhole(2);
        s.Temp.NoLeftovers();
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
        // On a busy computer it takes a while until the job is there. Then it has to stay there.
        void Answer() => job.Question?.Answer(what == "replaced" ? Choice.Replace : Choice.Continue);
        for (var clock = Fair.Start(); job.State != JobState.Securing && !job.IsFinished && clock.Seconds < 20; Thread.Sleep(1)) Answer();
        for (var clock = Fair.Start(); clock.Seconds < 0.3; Thread.Sleep(1)) Answer();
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
