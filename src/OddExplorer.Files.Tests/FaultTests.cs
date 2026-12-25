using System.Diagnostics;
using System.Text;

namespace OddExplorer.Files.Tests;

public class FaultTests
{
    /// <summary>Contents that must survive, each only once in the world at the start.</summary>
    private static List<string> Contents(Bench bench) => [.. bench.Temp.Tree().Where(f => !f.Key.StartsWith("_journal") && !f.Key.EndsWith(".trashinfo") && !f.Key.Contains("oddexplorer-part") && !f.Key.EndsWith('/')).Select(f => f.Value)];

    /// <summary>One of each kind of work, small, with everything that can be interesting in it.</summary>
    private sealed record Scene(string Name, Action<Bench> Make, Func<Bench, Job> Work, string[] MayGo);

    private static readonly Scene[] Scenes =
    [
        new("copy that replaces", b => { b.Temp.File("from/a", "A"); b.Temp.File("from/d/b", "B"); b.Temp.File("from/d/e/c", "C"); b.Temp.File("to/a", "old a"); b.Temp.File("to/d/b", "old b"); },
            b => b.Jobs.Copy([b.Temp["from/a"], b.Temp["from/d"]], b.Temp["to"], new JobOptions(Choice.Replace)), []),
        new("copy to a drive without a trash", b => { b.Drive("to"); b.Temp.File("from/a", "A"); b.Temp.File("from/d/b", "B"); b.Temp.File("from/d/c", "C"); b.Temp.File("to/a", "old a"); b.Temp.File("to/d/b", "old b"); },
            b => b.Jobs.Copy([b.Temp["from/a"], b.Temp["from/d"]], b.Temp["to"], new JobOptions(Choice.Replace)), ["old a", "old b"]),
        new("move to another drive", b => { b.Drive("to"); b.Temp.File("from/a", "A"); b.Temp.File("from/d/b", "B"); b.Temp.File("from/n/f/g", "G"); b.Temp.File("to/a", "old a"); b.Temp.File("to/d/b", "old b"); },
            b => b.Jobs.Move([b.Temp["from/a"], b.Temp["from/d"], b.Temp["from/n"]], b.Temp["to"], new JobOptions(Choice.Replace)), ["old a", "old b"]),
        new("move from a drive back home", b => { b.Drive("from"); b.Temp.File("from/a", "A"); b.Temp.File("from/n/f/g", "G"); b.Temp.File("to/a", "old a"); },
            b => b.Jobs.Move([b.Temp["from/a"], b.Temp["from/n"]], b.Temp["to"], new JobOptions(Choice.Replace)), []),
        new("move inside a drive", b => { b.Temp.File("from/a", "A"); b.Temp.File("from/d/b", "B"); b.Temp.File("from/d/c", "C"); b.Temp.File("to/a", "old a"); b.Temp.File("to/d/b", "old b"); },
            b => b.Jobs.Move([b.Temp["from/a"], b.Temp["from/d"]], b.Temp["to"], new JobOptions(Choice.Replace)), []),
        new("rename in circles", b => { foreach (string n in new[] { "a", "b", "c", "d" }) b.Temp.File("x/" + n, n.ToUpperInvariant()); },
            b => b.Jobs.RenameMany([(b.Temp["x/a"], "b"), (b.Temp["x/b"], "c"), (b.Temp["x/c"], "a"), (b.Temp["x/d"], "e")]), []),
        new("delete", b => { b.Temp.File("x/a", "A"); b.Temp.File("x/d/b", "B"); },
            b => b.Jobs.Delete([b.Temp["x/a"], b.Temp["x/d"]]), []),
        new("new file", b => b.Temp.File("x/a", "A"), b => b.Jobs.NewFile(b.Temp["x"], "a", "N"u8.ToArray()), ["N"]),
    ];

    public static TheoryData<int> Numbers => [.. Enumerable.Range(0, Scenes.Length)];

    private static readonly int Every = Environment.GetEnvironmentVariable("ODDEXPLORER_ROUNDS") is { } text && int.Parse(text) > 1 ? 1 : 3;

    private static void Safe(Bench bench, Scene scene, List<string> before, string where)
    {
        var now = Contents(bench);
        foreach (string content in before) Assert.True(now.Contains(content) || scene.MayGo.Contains(content) && now.Contains(content.Replace("old ", "").ToUpperInvariant()), $"{where}: \"{content}\" is lost");
        foreach (string content in now) Assert.True(before.Contains(content) || scene.MayGo.Contains(content), $"{where}: a half file \"{content}\"");
    }

    private static void Each(Scene scene, int start, Action<Bench, List<string>, SortedDictionary<string, string>, SortedDictionary<string, string>, int> round)
    {
        SortedDictionary<string, string> first, last;
        int steps;
        using (var bench = new Bench())
        {
            scene.Make(bench);
            bench.Jobs.Ready.Wait();
            first = bench.Tree();
            bench.Disk.StepCount = 0;
            bench.Fine(scene.Work(bench));
            steps = bench.Disk.StepCount;
            last = bench.Tree();
        }
        Parallel.For(0, (steps + Every - 1) / Every, new ParallelOptions { MaxDegreeOfParallelism = 6 }, n =>
        {
            int step = 1 + n * Every + start % Every;
            using var bench = new Bench();
            scene.Make(bench);
            bench.Jobs.Ready.Wait();
            bench.Disk.StepCount = 0;
            round(bench, Contents(bench), first, last, step);
        });
    }

    [Theory, MemberData(nameof(Numbers))]
    public void Any_step_may_fail_once(int number)
    {
        var scene = Scenes[number];
        foreach (var kind in new[] { ProblemKind.NoAccess, ProblemKind.WriteError, ProblemKind.Locked })
            Each(scene, (int)kind, (bench, before, first, last, step) =>
            {
                string at = "";
                bench.Disk.Fault = (name, path) => { if (bench.Disk.StepCount != step || at != "") return null; at = name; return new DiskException(kind, 5, path); };
                var job = bench.Run(scene.Work(bench), _ => Choice.Skip);
                bench.Disk.Fault = null;
                string where = $"{scene.Name}, step {step} ({at}) says {kind}";
                Safe(bench, scene, before, where);
                bench.Temp.NoLeftovers();
                // Trying again brings it to the end, and Undo brings all of it back.
                if (job.State == JobState.DoneWithProblems && job.Problems.Any(p => !p.IsNote)) job = bench.Run(job.Retry(), _ => Choice.Replace);
                Safe(bench, scene, before, where + ", again");
                Assert.True(job.State is JobState.Done or JobState.DoneWithProblems, where);
                while (bench.Jobs.NextUndo != null) bench.Run(bench.Jobs.Undo()!, _ => Choice.Continue);
                Safe(bench, scene with { MayGo = [.. scene.MayGo] }, before, where + ", undone");
                bench.Temp.NoLeftovers();
            });
    }

    [Theory, MemberData(nameof(Numbers))]
    public void A_drive_may_be_pulled_out_at_any_step(int number)
    {
        var scene = Scenes[number];
        Each(scene, 0, (bench, before, first, last, step) =>
        {
            string at = "";
            var drive = bench.Disk.Drives.FirstOrDefault();
            if (drive == null) return;
            bench.Disk.Fault = (name, path) => { if (bench.Disk.StepCount >= step && at == "") { at = name; drive.Gone = true; return new DiskException(ProblemKind.DriveGone, 1167, path); } return null; };
            var job = bench.Run(scene.Work(bench), _ => Choice.Skip);
            bench.Disk.Fault = null;
            string where = $"{scene.Name}, drive gone at step {step} ({at})";
            Assert.True(job.IsFinished && (at == "" || job.Problems.Count > 0), where);
            drive.Gone = false;
            Safe(bench, scene, before, where);
            bench.Restart();
            Safe(bench, scene, before, where + ", restarted");
            bench.Temp.NoLeftovers();
        });
    }

    [Theory, MemberData(nameof(Numbers))]
    public void The_app_may_be_killed_at_any_step(int number)
    {
        var scene = Scenes[number];
        foreach (bool after in new[] { false, true })
            foreach (int answer in new[] { 0, 1, 2 })
                Each(scene, answer + (after ? 1 : 0), (bench, before, first, last, step) =>
                {
                    bench.Disk.CutAfter = after;
                    bench.Disk.CutAt = step;
                    bench.Run(scene.Work(bench));
                    string where = $"{scene.Name}, killed {(after ? "after" : "before")} step {step}";
                    Safe(bench, scene, before, where);
                    bench.Restart();
                    Safe(bench, scene, before, where + ", restarted");
                    bench.Temp.NoLeftovers();
                    var cut = bench.Jobs.Interrupted;
                    Assert.True(cut.Count <= 1, where);
                    if (cut.Count == 0) return;
                    if (answer == 0)
                    {
                        where += ", continued";
                        var job = bench.Run(cut[0].Continue(), _ => Choice.Replace);
                        Safe(bench, scene, before, where);
                        if (scene.Name != "new file") Assert.True(Same(last, bench.Tree()), $"{where}: {Show(bench.Tree())}\ninstead of {Show(last)}\n{string.Join("\n", job.Problems)}");
                    }
                    if (answer == 1) { where += ", undone"; if (cut[0].Undo() is { } undo) bench.Run(undo, _ => Choice.Continue); }
                    if (answer == 2) cut[0].Forget();
                    Safe(bench, scene, before, where);
                    if (answer == 1 && scene.MayGo.Length == 0) Assert.True(Same(first, bench.Tree()), $"{where}: {Show(bench.Tree())}\ninstead of {Show(first)}");
                    while (bench.Jobs.NextUndo != null) bench.Run(bench.Jobs.Undo()!, _ => Choice.Continue);
                    Safe(bench, scene, before, where + ", all undone");
                    if (scene.MayGo.Length == 0) Assert.True(Same(first, bench.Tree()), $"{where}, all undone: {Show(bench.Tree())}\ninstead of {Show(first)}");
                    bench.Temp.NoLeftovers();
                });
    }

    [Theory, MemberData(nameof(Numbers))]
    public void An_undo_may_be_killed_at_any_step(int number)
    {
        var scene = Scenes[number];
        int steps;
        using (var bench = new Bench())
        {
            scene.Make(bench);
            bench.Fine(scene.Work(bench));
            bench.Disk.StepCount = 0;
            bench.Run(bench.Jobs.Undo()!, _ => Choice.Continue);
            steps = bench.Disk.StepCount;
        }
        Parallel.For(0, steps * 2 / Every, new ParallelOptions { MaxDegreeOfParallelism = 6 }, n =>
        {
            int step = n * Every / 2 + 1;
            using var bench = new Bench();
            scene.Make(bench);
            var before = Contents(bench);
            var first = bench.Tree();
            bench.Fine(scene.Work(bench));
            bench.Disk.StepCount = 0;
            bench.Disk.CutAfter = n % 2 == 0;
            bench.Disk.CutAt = step;
            bench.Run(bench.Jobs.Undo()!, _ => Choice.Continue);
            string where = $"{scene.Name}, undo killed {(n % 2 == 0 ? "after" : "before")} step {step}";
            Safe(bench, scene, before, where);
            bench.Restart();
            Safe(bench, scene, before, where + ", restarted");
            bench.Temp.NoLeftovers();
            Assert.Empty(bench.Jobs.Interrupted);
            for (int i = 0; i < 5 && bench.Jobs.NextUndo != null; i++) bench.Run(bench.Jobs.Undo()!, _ => Choice.Continue);
            Safe(bench, scene, before, where + ", undone");
            if (scene.MayGo.Length == 0) Assert.True(Same(first, bench.Tree()), $"{where}, undone: {Show(bench.Tree())}\ninstead of {Show(first)}");
        });
    }

    private static string Show(SortedDictionary<string, string> tree) => string.Join(" | ", tree.Select(f => f.Key + "=" + f.Value));
    private static bool Same(SortedDictionary<string, string> a, SortedDictionary<string, string> b) => a.SequenceEqual(b);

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
        bench.Disk.Spoil = (path, _, data) => { if (spoiled.TryAdd(path, true)) data[^1] ^= 1; };
        bench.Fine(bench.Jobs.Copy([a, large], drive));   // the second try is good
        Assert.Equal(2, spoiled.Count);
        Assert.Equal(bench.Temp.Text("a"), bench.Temp.Text("drive/a"));
        bench.Fine(bench.Jobs.Delete([bench.Temp["drive/a"], bench.Temp["drive/large"]], true), _ => Choice.Continue);
        bench.Disk.Spoil = (_, _, data) => data[data.Length / 2] ^= 4;
        var job = bench.Run(bench.Jobs.Move([a, large], drive));
        Assert.Equal([ProblemKind.CheckFailed, ProblemKind.CheckFailed], job.Problems.Select(p => p.Kind));
        Assert.True(bench.Temp.Has("a") && bench.Temp.Has("large"));
        Assert.Empty(bench.Temp.Names("drive"));
        // A move is always checked, a copy only when nobody said no.
        bench.Run(bench.Jobs.Move([a], drive, new JobOptions(Verify: false)));
        Assert.Empty(bench.Temp.Names("drive"));
        bench.Fine(bench.Jobs.Copy([a], drive, new JobOptions(Verify: false)));
        Assert.Single(bench.Temp.Names("drive"));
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
            if (step != "flush folder" || done) return null;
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
        bench.Disk.Fault = (step, path) => { if (step == "flush" && !bench.Temp.Has("to/a")) bench.Temp.File("to/a", "somebody else's"); return null; };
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
        void Fine(Job job) { Assert.True(job.Completion.Wait(20_000)); Assert.True(job.State == JobState.Done, string.Join("; ", job.Problems)); }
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
        var files = Directory.GetFiles(bench.Temp["_journal"]).Order().ToArray();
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
}
