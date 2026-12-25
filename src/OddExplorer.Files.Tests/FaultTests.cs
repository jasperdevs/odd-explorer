using System.Diagnostics;
using System.Text;

namespace OddExplorer.Files.Tests;

public class FaultTests
{
    [Fact]
    public void A_full_drive_keeps_what_fits_and_asks()
    {
        using var bench = new Bench();
        string stick = bench.Drive("stick", free: 2_500_000);
        for (int i = 0; i < 5; i++) bench.Temp.File("from/" + i, new byte[1_000_000 + i]);
        var job = bench.Run(bench.Jobs.Copy([bench.Temp["from"]], stick), q => { Assert.Equal(QuestionKind.NoSpace, q.Kind); return bench.Asked.Count == 1 ? Choice.Continue : Choice.Skip; }, forAll: true);
        Assert.Equal(2_500_010, bench.Asked.First().Bytes);
        Assert.Equal(2, bench.Asked.Count);
        Assert.Equal(3, job.Problems.Count(p => p.Kind == ProblemKind.NoSpace));
        Assert.Equal(2, bench.Temp.Names("stick/from").Length);
        bench.Temp.NoLeftovers();
        bench.Disk.Drives[0].Free = 1L << 30;
        bench.Fine(job.Retry());
        Assert.Equal(bench.Temp.Tree("from"), bench.Temp.Tree("stick/from"));
        // Room is made while the question is open.
        bench.Disk.Drives[0].Free = 100;
        bench.Fine(bench.Jobs.Copy([bench.Temp["from/1"]], stick), q => { if (bench.Asked.Count == 4) bench.Disk.Drives[0].Free = 1L << 30; return Choice.Continue; });
        Assert.Equal(1_000_001, new FileInfo(bench.Temp["stick/1"]).Length);
        bench.Disk.Drives[0].LargestFile = 1_000_002;
        job = bench.Run(bench.Jobs.Move([bench.Temp["from/2"], bench.Temp["from/3"]], stick));
        Assert.Equal((bench.Temp["from/3"], ProblemKind.TooLargeForDrive), (job.Problems.Single().Path, job.Problems.Single().Kind));
        Assert.False(bench.Temp.Has("from/2"));
    }

    [Fact]
    public void Locked_files_are_told_with_the_program_and_can_be_tried_again()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Only Windows locks files");
        using var bench = new Bench();
        string drive = bench.Drive("drive");
        string a = bench.Temp.File("a", "a"); bench.Temp.File("b", "b"); bench.Temp.File("drive/b", "old b");
        Job copy, move, delete, replace;
        using (new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(bench.Temp["drive/b"], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            copy = bench.Run(bench.Jobs.Copy([a], bench.Temp.Folder("to")));
            move = bench.Run(bench.Jobs.Move([a], drive));
            delete = bench.Run(bench.Jobs.Delete([a]));
            replace = bench.Run(bench.Jobs.Copy([bench.Temp["b"]], drive, new JobOptions(Choice.Replace)));
        }
        foreach (var job in new[] { copy, move, delete, replace })
        {
            var problem = Assert.Single(job.Problems);
            Assert.Equal(ProblemKind.Locked, problem.Kind);
            Assert.False(string.IsNullOrEmpty(problem.LockedBy), job.Kind.ToString());
        }
        TestContext.Current.TestOutputHelper!.WriteLine("Locked by " + copy.Problems[0].LockedBy);
        Assert.Equal(("a", "old b"), (bench.Temp.Text("a"), bench.Temp.Text("drive/b")));
        bench.Temp.NoLeftovers();
        bench.Fine(copy.Retry());
        bench.Fine(replace.Retry());
        bench.Fine(move.Retry());
        Assert.Equal(("a", "b", "a", false), (bench.Temp.Text("to/a"), bench.Temp.Text("drive/b"), bench.Temp.Text("drive/a"), bench.Temp.Has("a")));
    }

    [Fact]
    public void Files_without_access_are_told_and_the_rest_goes_on()
    {
        using var bench = new Bench();
        for (int i = 0; i < 20; i++) bench.Temp.File("from/" + i, "x" + i);
        bench.Disk.Fault = (step, path) => step == "open" && path.EndsWith("7") ? new DiskException(ProblemKind.NoAccess, 5, path) : null;
        var job = bench.Run(bench.Jobs.Move([bench.Temp["from"]], bench.Drive("to")));
        Assert.Equal(["7", "17"], job.Problems.Select(p => Path.GetFileName(p.Path)).OrderBy(n => n.Length));
        Assert.Equal(["17", "7"], bench.Temp.Names("from"));
        Assert.Equal(18, bench.Temp.Names("to/from").Length);
        bench.Disk.Fault = null;
        bench.Fine(job.Retry());
        Assert.False(bench.Temp.Has("from"));
        Assert.Equal(20, bench.Temp.Names("to/from").Length);
        bench.Fine(bench.Jobs.Undo());
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(20, bench.Temp.Names("from").Length);
    }

    [Fact]
    public void Damage_on_the_way_is_found_and_never_gets_the_name()
    {
        using var bench = new Bench();
        string drive = bench.Drive("drive");
        string a = bench.Temp.File("a", new string('a', 50_000)), large = bench.Temp.File("large", new byte[6 << 20]);
        var spoiled = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        bench.Disk.Spoil = (path, _, data) => { if (spoiled.TryAdd(Path.GetFileName(path).Split('.')[1], true)) data.AsSpan(data.Length / 2).Clear(); };
        bench.Fine(bench.Jobs.Copy([a, large], drive));   // something is missing, and the second try is good
        Assert.Equal(2, spoiled.Count);
        Assert.Equal(bench.Temp.Text("a"), bench.Temp.Text("drive/a"));
        bench.Fine(bench.Jobs.Undo(), _ => Choice.Continue);
        bench.Disk.Spoil = (_, _, data) => data[data.Length / 2] ^= 4;
        var job = bench.Run(bench.Jobs.Move([a, large], drive));
        Assert.Equal([ProblemKind.CheckFailed, ProblemKind.CheckFailed], job.Problems.Select(p => p.Kind));
        Assert.True(bench.Temp.Has("a") && bench.Temp.Has("large"));
        Assert.Empty(bench.Temp.Names("drive"));
        // A copy has its name first, and is checked behind the job. When something is missing each time, the wrong one goes, and Undo does not look for it.
        void Lacks(string path, long offset, byte[] data) => data.AsSpan(data.Length / 2).Clear();
        a = bench.Temp.File("a", new string('a', 50_000)); large = bench.Temp.File("large", [.. Enumerable.Repeat((byte)5, 6 << 20)]);
        bench.Disk.Spoil = Lacks;
        job = bench.Run(bench.Jobs.Copy([a, large], drive));
        Assert.Equal([ProblemKind.CheckFailed, ProblemKind.CheckFailed], job.Problems.Select(p => p.Kind));
        Assert.Empty(bench.Temp.Names("drive"));
        Assert.Null(bench.Jobs.NextUndo);
        bench.Temp.File("from/a", "A"); bench.Temp.File("from/b", new string('b', 5000));
        bench.Disk.Spoil = (path, _, data) => { if (path.Contains(".b.")) Lacks(path, 0, data); };
        job = bench.Run(bench.Jobs.Copy([bench.Temp["from"]], drive));
        Assert.Equal(bench.Temp["from/b"], Assert.Single(job.Problems).Path);
        Assert.Equal(["a"], bench.Temp.Names("drive/from"));
        bench.Disk.Spoil = null;
        bench.Fine(job.Retry());
        Assert.Equal(["a", "b"], bench.Temp.Names("drive/from"));
        bench.Fine(bench.Jobs.Undo(), _ => Choice.Continue);
        Assert.Equal(["a"], bench.Temp.Names("drive/from"));
        bench.Fine(bench.Jobs.Undo(), _ => Choice.Continue);
        Assert.Empty(bench.Temp.Names("drive"));
        bench.Disk.Spoil = (_, _, data) => data[data.Length / 2] ^= 4;
        // A move is always checked, a copy only when nobody said no.
        bench.Run(bench.Jobs.Move([a], drive, new JobOptions(Verify: false)));
        Assert.Empty(bench.Temp.Names("drive"));
        bench.Fine(bench.Jobs.Copy([a], drive, new JobOptions(Verify: false)));
        Assert.Single(bench.Temp.Names("drive"));
    }

    /// <summary>Other bytes than in the original could be somebody's work (GateTests): the copy stays, and is told. Trying again asks, and makes it right.</summary>
    [Fact]
    public void A_copy_with_other_bytes_is_told_and_stays()
    {
        using var bench = new Bench();
        string drive = bench.Drive("drive"), a = bench.Temp.File("a", new string('a', 50_000));
        bench.Disk.Spoil = (_, _, data) => data[data.Length / 2] ^= 4;
        var job = bench.Run(bench.Jobs.Copy([a], drive));
        Assert.Equal((JobState.DoneWithProblems, false), (job.State, job.IsChecking));
        Assert.Equal((ProblemKind.MayBeTorn, bench.Temp["drive/a"]), Assert.Single(job.Problems) is var told ? (told.Kind, told.Path) : default);
        Assert.NotEqual(bench.Temp.Text("a"), bench.Temp.Text("drive/a"));
        bench.Disk.Spoil = null;
        bench.Fine(job.Retry(), _ => Choice.Replace);
        Assert.Equal(bench.Temp.Text("a"), bench.Temp.Text("drive/a"));
    }

    [Fact]
    public void A_file_that_changes_during_the_copy()
    {
        using var bench = new Bench();
        string file = bench.Temp.File("log", new byte[5 << 20]);
        int times = 1;
        bench.Disk.OnRead = (_, offset) =>
        {
            if (offset != 1 << 20 || times-- <= 0) return;
            using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            stream.Write("more"u8);
        };
        bench.Fine(bench.Jobs.Copy([file], bench.Temp.Folder("to")));
        Assert.Equal(new FileInfo(file).Length, new FileInfo(bench.Temp["to/log"]).Length);
        times = int.MaxValue;
        var job = bench.Run(bench.Jobs.Copy([file], bench.Temp.Folder("to2")));
        Assert.Equal(ProblemKind.Changed, Assert.Single(job.Problems).Kind);
        Assert.Empty(bench.Temp.Names("to2"));
    }

    [Fact]
    public void An_original_that_changed_after_the_copy_stays()
    {
        using var bench = new Bench();
        string a = bench.Temp.File("from/a", "first"); bench.Temp.File("from/b", "b"); string c = bench.Temp.File("from/c", "c");
        string drive = bench.Drive("drive");
        bool done = false;
        bench.Disk.Fault = (step, path) =>
        {
            if (step is not ("flush folder" or "settle all") || done || !bench.Temp.Has("drive/from/c")) return null;   // all have their names, and no original is gone
            done = true;
            File.WriteAllText(a, "second");                       // somebody works on the original
            File.Delete(bench.Temp["drive/from/c"]);              // and somebody else on the copy
            bench.Temp.File("from/new", "came later");
            return null;
        };
        var job = bench.Run(bench.Jobs.Move([bench.Temp["from"]], drive));
        Assert.True(done);
        Assert.Equal([ProblemKind.Changed, ProblemKind.Changed], job.Problems.Select(p => p.Kind));
        Assert.Equal(["a", "c", "new"], bench.Temp.Names("from"));
        Assert.Equal("second", bench.Temp.Text("from/a"));
        Assert.Equal(["a", "b"], bench.Temp.Names("drive/from"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_name_that_is_taken_during_the_copy_is_never_written_over(bool otherDrive)
    {
        using var bench = new Bench();
        string a = bench.Temp.File("a", "mine");
        string to = otherDrive ? bench.Drive("to") : bench.Temp.Folder("to");
        bench.Disk.Fault = (step, path) => { if (step == "copy look" && !bench.Temp.Has("to/a")) bench.Temp.File("to/a", "somebody else's"); return null; };
        bench.Fine(bench.Jobs.Copy([a], to), _ => Choice.KeepBoth);
        Assert.Single(bench.Asked);
        Assert.Equal(("somebody else's", "mine"), (bench.Temp.Text("to/a"), bench.Temp.Text("to/a (2)")));
        // Agreed to replace one file, but another one stands there now.
        bench.Disk.Fault = null;
        bench.Asked.Clear();
        bench.Run(bench.Jobs.Copy([a], to), q =>
        {
            if (bench.Asked.Count > 1) { Assert.Equal(6, q.Target!.Value.Size); return Choice.Skip; }
            File.WriteAllText(bench.Temp["to/a"], "newest");
            return Choice.Replace;
        });
        Assert.Equal(2, bench.Asked.Count);
        Assert.Equal("newest", bench.Temp.Text("to/a"));
        bench.Temp.NoLeftovers();
    }

    [Fact]
    public void Work_goes_on_when_the_journal_cannot_be_written()
    {
        using var temp = new Temp();
        temp.File("journal", "a file, not a folder");
        var jobs = new FileJobs(new FileJobsOptions { JournalFolder = temp["journal"], Trash = new FreedesktopTrash(Disk.Real, temp["trash"], true) });
        jobs.Ready.Wait();
        temp.File("a", "a"); temp.File("to/a", "old");
        void Fine(Job job) { Assert.True(Fair.Wait(job.Completion, 20)); Assert.True(job.State == JobState.Done, string.Join("; ", job.Problems)); }
        Fine(jobs.Copy([temp["a"]], temp["to"], new JobOptions(Choice.Replace)));
        Fine(jobs.Delete([temp["a"]]));
        Fine(jobs.Undo()!);
        Fine(jobs.Undo()!);
        Assert.Equal(("a", "old"), (temp.Text("a"), temp.Text("to/a")));
        jobs.DisposeAsync().AsTask().Wait();
        temp.NoLeftovers();
    }

    [Fact]
    public void A_second_app_leaves_the_work_of_the_first_alone()
    {
        using var bench = new Bench();
        string large = bench.Temp.File("large", new byte[12 << 20]);
        using var go = new ManualResetEventSlim();
        bench.Disk.OnRead = (_, offset) => { if (offset > 5 << 20) go.Wait(); };
        var job = bench.Jobs.Copy([large], bench.Temp.Folder("to"));
        while (job.BytesDone < 4 << 20) Thread.Sleep(1);
        var second = bench.Open();
        second.Ready.Wait();
        Assert.Empty(second.Interrupted);
        Assert.Single(bench.Temp.Names("to"));
        go.Set();
        bench.Fine(job);
        second.DisposeAsync().AsTask().Wait();
        bench.Restart();
        Assert.Empty(bench.Jobs.Interrupted);
        bench.Fine(bench.Jobs.Undo());
        Assert.Empty(bench.Temp.Names("to"));
    }

    [Fact]
    public void A_journal_that_is_damaged_costs_nothing()
    {
        using var bench = new Bench();
        bench.Temp.File("a", "a");
        for (int i = 0; i < 6; i++) bench.Fine(bench.Jobs.Copy([bench.Temp["a"]], bench.Temp.Folder("to" + i)));
        bench.Jobs.DisposeAsync().AsTask().Wait();
        var files = Directory.GetFiles(bench.Temp["_journal"], "*.step").Order().ToArray();
        Assert.Equal(6, files.Length);
        File.WriteAllText(files[0], "");
        File.WriteAllBytes(files[1], [0, 1, 2, 255, 10, 13, 0]);
        byte[] half = File.ReadAllBytes(files[2]);
        File.WriteAllBytes(files[2], half[..(half.Length / 2)]);
        File.WriteAllText(files[3], File.ReadAllText(files[3]).Replace("to3", "to5"));
        File.WriteAllText(files[4][..^5] + ".job", Encoding.UTF8.GetString(half)[..60]);
        bench.Restart();
        var before = bench.Tree();
        while (bench.Jobs.NextUndo != null) bench.Run(bench.Jobs.Undo()!);
        Assert.Equal(before.Keys.Where(k => k is not ("to4/a" or "to5/a")), bench.Tree().Keys);
    }

    [Fact]
    public void Journal_lines_carry_any_name()
    {
        string[] fields = ["A", "tab\tline\nback\\slash \uD800 שלום", "", "\uD83D\uDE00\\0041"];
        string line = Journal.Encode(fields);
        Assert.Equal(1, line.Count(c => c == '\n'));
        Assert.Equal(fields, Journal.Decode(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(line.TrimEnd('\n')))));
        Assert.Null(Journal.Decode(line[..^3]));
        Assert.Null(Journal.Decode(line.Replace("0041", "0042").TrimEnd('\n')));
    }

    /// <summary>
    /// Two files swap their names, and the drive goes in the moment when one of them stands under a hidden name. The drive is back, and the folder around them gets another
    /// name before the next start: that finds the file there and gives it a real name again.
    /// </summary>
    [Fact]
    public void A_hidden_name_is_found_also_when_its_folder_has_another_name_since()
    {
        using var bench = new Bench();
        bench.Temp.File("d/a", "A"); bench.Temp.File("d/b", "B");
        bool went = false;
        bench.Disk.Fault = (step, path) =>
        {
            if (went || step != "rename to" || path.EndsWith(Parts.KeptEnd) || !bench.Temp.Names("d").Any(n => n.EndsWith(Parts.KeptEnd))) return null;
            went = true;
            return new DiskException(ProblemKind.DriveGone, 1167, path);
        };
        var job = bench.Run(bench.Jobs.RenameMany([(bench.Temp["d/a"], "b"), (bench.Temp["d/b"], "a")]));
        Assert.True(went);
        Assert.Equal(JobState.DoneWithProblems, job.State);
        bench.Fine(bench.Jobs.Rename(bench.Temp["d"], "e"));
        bench.Restart();
        bench.Temp.NoLeftovers();
        Assert.Equal(["A", "B"], bench.Temp.Names("e").Select(n => bench.Temp.Text("e/" + n)).Order());
    }
}
