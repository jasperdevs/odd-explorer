using System.Diagnostics;
using System.Text;

namespace OddExplorer.Files.Tests;

/// <summary>
/// Each kind of work is done again and again, and every time another single step of it goes wrong. The classes run side by side.
/// Every third step by default, ODDEXPLORER_ROUNDS=2 or more takes all of them.
/// </summary>
public abstract class StepTests
{
    /// <summary>Contents that must survive, each only once in the world at the start.</summary>
    private protected static List<string> Contents(Bench bench) => [.. bench.Temp.Tree().Where(f => !f.Key.StartsWith("_journal") && !f.Key.EndsWith(".trashinfo") && !f.Key.Contains("oddexplorer-part") && !f.Key.EndsWith('/')).Select(f => f.Value)];

    /// <summary>One of each kind of work, small, with everything that can be interesting in it.</summary>
    internal sealed record Scene(string Name, Action<Bench> Make, Func<Bench, Job> Work, string[] MayGo, Choice Again = Choice.Replace);

    private protected static readonly Scene[] Scenes =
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
        new("copy over the same file", b => { var at = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc); b.Temp.File("from/a", "A", at); b.Temp.File("to/a", "A", at); b.Temp.File("from/b", "B"); },
            b => b.Jobs.Copy([b.Temp["from/a"], b.Temp["from/b"]], b.Temp["to"], new JobOptions(Choice.Replace)), []),
        new("move over the same file", b => { var at = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc); b.Drive("from"); b.Temp.File("from/a", "A", at); b.Temp.File("to/a", "A", at); b.Temp.File("from/b", "B"); },
            b => b.Jobs.Move([b.Temp["from/a"], b.Temp["from/b"]], b.Temp["to"], new JobOptions(Choice.Replace)), []),
        new("put back", b => { b.Temp.File("x/a", "A"); b.Temp.File("x/d/b", "B"); b.Temp.File("x/c", "C"); foreach (string n in new[] { "x/a", "x/d", "x/c" }) b.Trash.Put(b.Temp[n]); Directory.Delete(b.Temp["x"]); b.Temp.File("x/c", "new c"); },
            b => b.Jobs.Restore([.. new[] { "a", "c", "d" }.Select(n => new TrashedItem(b.Temp["_trash/files/" + n], b.Temp["x/" + n], default, default))]), []),
        new("two of one name", b => { b.Drive("to"); b.Temp.File("x/a", "A"); b.Temp.File("y/a", "B"); b.Temp.File("to/a", "old a"); },
            b => b.Jobs.Move([b.Temp["x/a"], b.Temp["y/a"]], b.Temp["to"], new JobOptions(Choice.KeepBoth)), [], Choice.KeepBoth),
        new("arrive", b => { b.Temp.File("to/.h/a", "A"); b.Temp.File("to/.h/d/b", "B"); b.Temp.File("to/.h/d/e/c", "C"); b.Temp.File("to/.h/n/g", "G"); b.Temp.File("to/a", "old a"); b.Temp.File("to/d/b", "old b"); },
            b => b.Jobs.Arrive([b.Temp["to/.h/a"], b.Temp["to/.h/d"], b.Temp["to/.h/n"]], b.Temp["to"], new JobOptions(Choice.Replace)), []),
        new("new file", b => b.Temp.File("x/a", "A"), b => b.Jobs.NewFile(b.Temp["x"], "a", "N"u8.ToArray()), ["N"]),
    ];

    public static TheoryData<int> Numbers => [.. Enumerable.Range(0, Scenes.Length)];

    private protected static readonly int Every = Environment.GetEnvironmentVariable("ODDEXPLORER_ROUNDS") is { } text && int.Parse(text) > 1 ? 1 : 3;

    private protected static void Safe(Bench bench, Scene scene, List<string> before, string where)
    {
        var now = Contents(bench);
        foreach (string content in before) Assert.True(now.Contains(content) || scene.MayGo.Contains(content) && now.Contains(content.Replace("old ", "").ToUpperInvariant()), $"{where}: \"{content}\" is lost");
        foreach (string content in now) Assert.True(before.Contains(content) || scene.MayGo.Contains(content), $"{where}: a half file \"{content}\"");
    }

    private protected static void Each(Scene scene, int start, Action<Bench, List<string>, SortedDictionary<string, string>, SortedDictionary<string, string>, int> round)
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
        Parallel.For(0, (steps + Every - 1) / Every, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
        {
            int step = 1 + n * Every + start % Every;   // other steps for each kind of trouble
            using var bench = new Bench();
            scene.Make(bench);
            bench.Jobs.Ready.Wait();
            bench.Disk.StepCount = 0;
            round(bench, Contents(bench), first, last, step);
        });
    }

    /// <summary>As somebody who presses Undo until nothing is left. Each press has to bring that nearer.</summary>
    private protected static string UndoAll(Bench bench, string where)
    {
        string story = "";
        for (int i = 0; bench.Jobs.NextUndo is { } next; i++)
        {
            // A "no" would leave it for the next time, for ever.
            var job = bench.Run(bench.Jobs.Undo()!, q => q.Kind == QuestionKind.Exists ? Choice.KeepBoth : Choice.Continue);
            story += $"\n  {next.Kind} {next.FirstName}: {job.State} {string.Join("; ", job.Problems.Select(p => p.Kind + " " + Path.GetFileName(p.Path)))}";
            Assert.True(i < 6, $"{where}: Undo never ends with {next}: {string.Join("; ", job.Problems)} {Show(bench.Tree())}");
        }
        return story;
    }

    private protected static string Show(SortedDictionary<string, string> tree) => string.Join(" | ", tree.Select(f => f.Key + "=" + f.Value));
    /// <summary>Without what is still in the hidden folder of "arrive": nobody promises to put it back there.</summary>
    private protected static bool Same(SortedDictionary<string, string> a, SortedDictionary<string, string> b) => a.Where(IsSeen).SequenceEqual(b.Where(IsSeen));
    private static bool IsSeen(KeyValuePair<string, string> file) => !file.Key.Contains("/.h/");
}

public class FailingStepTests : StepTests
{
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
                UndoAll(bench, where);
                Safe(bench, scene, before, where + ", undone");
                bench.Temp.NoLeftovers();
            });
    }
}

public class PulledDriveTests : StepTests
{
    [Theory, MemberData(nameof(Numbers))]
    public void A_drive_may_be_pulled_out_at_any_step(int number)
    {
        var scene = Scenes[number];
        Each(scene, 0, (bench, before, first, last, step) =>
        {
            string at = "";
            bool isBack = false;
            var drive = bench.Disk.Drives.FirstOrDefault();
            if (drive == null) return;
            bench.Disk.Fault = (name, path) => { if (bench.Disk.StepCount >= step && at == "") { at = name; isBack = name.StartsWith("read") || name == "look" && Thread.CurrentThread.Name == "Files behind" && bench.Disk.LooseFiles == 0; drive.Gone = true; return new DiskException(ProblemKind.DriveGone, 1167, path); } return null; };
            var job = bench.Run(scene.Work(bench), _ => Choice.Skip);
            bench.Disk.Fault = null;
            string where = $"{scene.Name}, drive gone at step {step} ({at})";
            drive.Gone = false;
            // All was written, the disk has said so, and only the reading back was left, which begins with a look at the file: then there is nothing to tell.
            Assert.True(job.IsFinished && (at == "" || job.Problems.Count > 0 || isBack && Same(last, bench.Tree())), where);
            Safe(bench, scene, before, where);
            bench.Restart();
            Safe(bench, scene, before, where + ", restarted");
            bench.Temp.NoLeftovers();
        });
    }
}

public class KilledBeforeStepTests : StepTests
{
    [Theory, MemberData(nameof(Numbers))]
    public void The_app_may_be_killed_at_any_step(int number) => Kill(Scenes[number], false);

    internal static void Kill(Scene scene, bool after)
    {
        foreach (int answer in new[] { 0, 1, 2 })
            Each(scene, answer + (after ? 1 : 0), (bench, before, first, last, step) =>
            {
                bench.Disk.CutAfter = after;
                bench.Disk.CutAt = step;
                bench.Run(scene.Work(bench));
                bool power = (step + answer) % 2 == 0;
                string where = $"{scene.Name}, {(power ? "without power" : "killed")} {(after ? "after" : "before")} step {step}";
                Safe(bench, scene, before, where);
                if (power) bench.Disk.LosePower();
                bench.Restart();
                Safe(bench, scene, before, where + ", restarted");
                bench.Temp.NoLeftovers();
                var cut = bench.Jobs.Interrupted;
                Assert.True(cut.Count <= 1, where);
                if (cut.Count == 0) return;
                if (answer == 0)
                {
                    where += ", continued";
                    var job = bench.Run(cut[0].Continue(), q => q.Kind == QuestionKind.FolderExists ? Choice.Merge : scene.Again);
                    Safe(bench, scene, before, where);
                    if (scene.Name != "new file") Assert.True(Same(last, bench.Tree()), $"{where}: {Show(bench.Tree())}\ninstead of {Show(last)}\n{string.Join("\n", job.Problems)}");
                }
                if (answer == 1) { where += ", undone"; if (cut[0].Undo() is { } undo) bench.Run(undo, _ => Choice.Continue); }
                if (answer == 2) cut[0].Forget();
                Safe(bench, scene, before, where);
                if (answer == 1 && scene.MayGo.Length == 0) Assert.True(Same(first, bench.Tree()), $"{where}: {Show(bench.Tree())}\ninstead of {Show(first)}");
                string story = UndoAll(bench, where);
                Safe(bench, scene, before, where + ", all undone");
                if (scene.MayGo.Length == 0) Assert.True(Same(first, bench.Tree()), $"{where}, all undone: {Show(bench.Tree())}\ninstead of {Show(first)}{story}");
                bench.Temp.NoLeftovers();
            });
    }
}

public class KilledAfterStepTests : StepTests
{
    /// <summary>The step itself was done, but the app could not write down any more that it was.</summary>
    [Theory, MemberData(nameof(Numbers))]
    public void The_app_may_be_killed_right_after_any_step(int number) => KilledBeforeStepTests.Kill(Scenes[number], true);
}

public class KilledUndoTests : StepTests
{
    /// <summary>
    /// A folder goes back to another drive, which takes many steps. Killed anywhere, once or twice, or canceled, Undo and Redo must still both bring all
    /// of it: what the first try had carried and what the second did.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public void Going_back_between_drives_may_end_anywhere_and_still_goes_both_ways(bool undo)
    {
        void Make(Bench bench)
        {
            string drive = bench.Drive("drive");
            bench.Temp.File("home/d/1", "one"); bench.Temp.File("home/d/in/2", "two two"); bench.Temp.File("home/d/in/3", "three"); bench.Temp.Folder("home/d/empty"); bench.Temp.File("home/f", "four");
            bench.Fine(bench.Jobs.Move([bench.Temp["home/d"], bench.Temp["home/f"]], drive));
            if (!undo) bench.Fine(bench.Jobs.Undo());
        }
        Job? Go(Bench bench) => undo ? bench.Jobs.Undo() : bench.Jobs.Redo();
        SortedDictionary<string, string> home, away;
        int steps;
        using (var bench = new Bench())
        {
            Make(bench);
            var before = bench.Tree();
            bench.Disk.StepCount = 0;
            bench.Fine(Go(bench));
            steps = bench.Disk.StepCount;
            (home, away) = undo ? (bench.Tree(), before) : (before, bench.Tree());
        }
        int every = Every == 1 ? 1 : 5;
        Parallel.For(0, 6 * (steps / every), new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
        {
            bool homeFirst = n % 2 == 0, twice = n % 6 is 2 or 3, cancels = n % 6 >= 4;
            int step = 1 + n / 6 * every + n % every;
            using var bench = new Bench();
            Make(bench);
            string where = $"{(cancels ? "canceled" : "killed")} at {step}{(twice ? ", twice" : "")}, {(homeFirst ? "home first" : "away first")}";
            bench.Disk.CutAfter = n % 12 >= 6;
            bench.Disk.StepCount = 0;
            if (cancels)
            {
                Job? running = null;
                using var known = new ManualResetEventSlim();
                bench.Disk.Fault = (_, _) => { if (bench.Disk.StepCount == step) { known.Wait(); running!.Cancel(); } return null; };
                running = Go(bench)!;
                known.Set();
                bench.Run(running);
                bench.Disk.Fault = null;
            }
            else
            {
                bench.Disk.CutAt = step;
                if (Go(bench) is { } first) bench.Run(first);
                bench.Restart();
            }
            if (twice)
            {
                bench.Disk.StepCount = 0;
                bench.Disk.CutAt = 1 + step * 7 % steps;
                if (Go(bench) is { } second) bench.Run(second);
                bench.Restart();
            }
            Assert.Empty(bench.Jobs.Interrupted);
            bench.Temp.NoLeftovers();
            foreach (bool toHome in new[] { homeFirst, !homeFirst, homeFirst })
            {
                string story = "";
                for (int i = 0; (toHome ? bench.Jobs.Undo() : bench.Jobs.Redo()) is { } job; i++)
                {
                    Assert.True(i < 5, $"{where}: never ends");
                    bench.Run(job);
                    story += $"\n  {job.Kind} {job.State} {string.Join("; ", job.Problems)}";
                    Assert.True(job.State == JobState.Done, where + story);
                }
                var end = toHome ? home : away;
                Assert.True(Same(end, bench.Tree()), $"{where}, {(toHome ? "undone" : "done again")}: {Show(bench.Tree())}\ninstead of {Show(end)}{story}");
            }
        });
    }

    /// <summary>
    /// The first try is killed when a folder is half there or half gone, and the second one near its end, where it clears away what was written down
    /// about both: at each of the last steps. The test above only tries one second step for each first one.
    /// </summary>
    [Theory, InlineData("place"), InlineData("delete"), InlineData("delete folder")]
    public void The_second_try_may_be_killed_while_it_clears_up(string firstCut)
    {
        Bench Half()
        {
            var bench = new Bench();
            string drive = bench.Drive("drive");
            bench.Temp.File("home/d/1", "one"); bench.Temp.File("home/d/in/2", "two two"); bench.Temp.Folder("home/d/empty"); bench.Temp.File("home/f", "four");
            bench.Fine(bench.Jobs.Move([bench.Temp["home/d"], bench.Temp["home/f"]], drive));
            int seen = 0;
            bench.Disk.CutAfter = true;
            bench.Disk.Fault = (name, _) => { if (name == firstCut && Interlocked.Increment(ref seen) == 1) bench.Disk.IsCut = true; return null; };
            bench.Run(bench.Jobs.Undo()!);
            Assert.True(bench.Disk.IsCut);
            bench.Disk.Fault = null;
            bench.Restart();
            bench.Disk.StepCount = 0;
            return bench;
        }
        SortedDictionary<string, string> home, away;
        int steps;
        using (var bench = Half())
        {
            bench.Fine(bench.Jobs.Undo());
            steps = bench.Disk.StepCount;
            home = bench.Tree();
            while (bench.Jobs.Redo() is { } redo) bench.Fine(redo);
            away = bench.Tree();
            Assert.DoesNotContain("home/d/", away.Keys);
        }
        Parallel.For(0, Math.Min(steps, Every == 1 ? steps : 30), new ParallelOptions { MaxDegreeOfParallelism = 4 }, back =>
        {
            using var bench = Half();
            bench.Disk.CutAt = steps - back;
            if (bench.Jobs.Undo() is { } second) bench.Run(second);
            string where = $"{firstCut}, then killed after {steps - back} of {steps}: {bench.Disk.Trail().Split('\n')[^1].Trim()}";
            bench.Restart();
            foreach (bool toHome in new[] { true, false, true })
            {
                for (int i = 0; (toHome ? bench.Jobs.Undo() : bench.Jobs.Redo()) is { } job; i++)
                {
                    Assert.True(i < 5, $"{where}: never ends");
                    bench.Run(job);
                    Assert.True(job.State == JobState.Done, $"{where}: {job.Kind} {i} {job.State} {string.Join("; ", job.Problems)}");
                }
                var end = toHome ? home : away;
                Assert.True(Same(end, bench.Tree()), $"{where}, {(toHome ? "undone" : "done again")}: {Show(bench.Tree())}\ninstead of {Show(end)}");
            }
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
        Parallel.For(0, steps * 2 / Every, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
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
            if (bench.Jobs.Undo() is { } undo) bench.Run(undo, _ => Choice.Continue);   // null: killed while it took the step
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
}
