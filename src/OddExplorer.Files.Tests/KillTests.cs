using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace OddExplorer.Files.Tests;

/// <summary>A real process, really killed. (FaultTests ends the work at every single step, but inside one process.)</summary>
public class KillTests
{
    private const string Variable = "ODDEXPLORER_FILES_CHILD";

    /// <summary>The test program itself is the child: with this variable set it does one job and ends before any test starts.</summary>
    [ModuleInitializer]
    internal static void Child()
    {
        // Tests wait on many threads at once.
        ThreadPool.SetMinThreads(200, 200);
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } root) return;
        try
        {
            string J(string name) => Path.Combine(root, name);
            var disk = new FaultDisk();
            disk.Drives.Add(new FaultDisk.FakeDrive(J("drive"), 1000, long.MaxValue));
            var jobs = new FileJobs(new FileJobsOptions { JournalFolder = J("_journal"), Trash = new FreedesktopTrash(disk, J("_trash"), true), Disk = disk });
            jobs.Ready.Wait();
            Console.WriteLine("ready");
            var options = new JobOptions(Choice.Replace);
            jobs.Copy([J("from")], J("copy"), options).Completion.Wait();
            jobs.Move([J("from")], J("drive"), options).Completion.Wait();
            jobs.Move([J("drive/from".Replace('/', Path.DirectorySeparatorChar))], J("back"), options).Completion.Wait();
            jobs.Delete([J("copy")]).Completion.Wait();
            jobs.Undo()!.Completion.Wait();
            Console.WriteLine("done");
        }
        catch (Exception e) { Console.WriteLine(e); }
        Environment.Exit(0);
    }

    private const string Swings = "ODDEXPLORER_FILES_SWINGS";

    /// <summary>
    /// The other child: undoes and does again without end, until somebody kills it. A test of its own, because the way of the first child
    /// (before the program has really started) can make threads wait for each other for ever.
    /// </summary>
    [Fact]
    public void Child_that_undoes()
    {
        if (Environment.GetEnvironmentVariable(Swings) is not { Length: > 0 } root) { Assert.Skip("Only as a child of another test"); return; }
        var disk = new FaultDisk();
        disk.Drives.Add(new FaultDisk.FakeDrive(Path.Combine(root, "drive"), 1000, long.MaxValue));
        var jobs = new FileJobs(new FileJobsOptions { JournalFolder = Path.Combine(root, "_journal"), Trash = new FreedesktopTrash(disk, Path.Combine(root, "_trash"), true), Disk = disk, BeforeShelf = disk.ShelfStep });
        jobs.Ready.Wait();
        File.WriteAllText(Path.Combine(root, "_ready"), "");
        var random = new Random();
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 60;)
        {
            bool back = random.Next(2) == 0;
            var all = Enumerable.Range(0, random.Next(1, 4)).Select(_ => back ? jobs.Undo() : jobs.Redo()).ToList();
            foreach (var job in all)
            {
                var since = Fair.Start();
                while (job != null && !job.Completion.Wait(1))
                {
                    job.Question?.Answer(Choice.Continue);
                    if (since.Seconds < 5) continue;
                    File.WriteAllText(Path.Combine(root, "_slow"), $"{DateTime.Now:HH:mm:ss.fff} {string.Join(", ", all.Select(j => $"{j?.Kind} {j?.State} {j?.Step?.Name}"))}\n{disk.Trail()}");
                    since = Fair.Start();
                }
            }
        }
    }

    /// <summary>
    /// The window is open and a command beside it takes steps back, both at once, and the command is killed anywhere: with a step just
    /// claimed, in the middle of undoing, while it puts the diary away. The window goes on, and then every step can still be taken back.
    /// </summary>
    [Fact]
    public void A_command_may_be_killed_while_the_window_undoes_too()
    {
        int rounds = 8 * Math.Min(RandomTests.Rounds, 40), sorted = 0;
        double longest = 0;
        var gate = new Lock();
        Parallel.For(0, rounds, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
        {
            using var temp = new Temp();
            for (int i = 0; i < 12; i++) temp.File($"home/d{i % 3}/{i}", $"content {i} " + new string('x', i * 300));
            temp.File("home/a", "A"); temp.File("home/b", "B"); temp.Folder("drive"); temp.Folder("other");
            var disk = new FaultDisk();
            disk.Drives.Add(new FaultDisk.FakeDrive(temp["drive"], 1000, long.MaxValue));
            var trash = new FreedesktopTrash(disk, temp["_trash"], true);
            var window = new FileJobs(new FileJobsOptions { JournalFolder = temp["_journal"], Trash = trash, Disk = disk, BeforeShelf = disk.ShelfStep });
            int told = 0;
            window.Changed += () => Interlocked.Increment(ref told);
            string Standing(Job job) => $"{job.Kind} is {job.State}, step {job.Step?.Name}:\n{string.Join("\n", Directory.GetFiles(temp["_journal"]).Select(Path.GetFileName))}\nwindow:\n{disk.Trail()}\nchild: {(File.Exists(temp["_slow"]) ? File.ReadAllText(temp["_slow"]) : "")}";
            void Fine(Job job) { var since = Stopwatch.StartNew(); Assert.True(Fair.Wait(job.Completion, 20), Standing(job)); Assert.True(job.State == JobState.Done, string.Join("; ", job.Problems)); lock (gate) longest = Math.Max(longest, since.Elapsed.TotalSeconds); }
            SortedDictionary<string, string> Files() { var all = temp.Tree(); foreach (string key in all.Keys.Where(k => k.StartsWith("_")).ToList()) all.Remove(key); return all; }
            var first = Files();
            Fine(window.RenameMany([(temp["home/a"], "b"), (temp["home/b"], "a")]));
            Fine(window.Move([temp["home/d0"]], temp["drive"]));
            Fine(window.Rename(temp["home/a"], "c"));
            Fine(window.Copy([temp["home/d1"]], temp["other"]));
            Fine(window.Delete([temp["home/d2"], temp["home/c"]]));
            Fine(window.Move([temp["drive/d0/0"]], temp["other"]));
            var last = Files();
            int steps = Directory.GetFiles(temp["_journal"], "*.step").Length;
            Assert.Equal(6, steps);

            string program = Path.Combine(AppContext.BaseDirectory, "OddExplorer.Files.Tests" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            var start = new ProcessStartInfo(program, ["-method", "*.Child_that_undoes"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            start.Environment[Swings] = temp.Root;
            var random = new Random(n + Environment.TickCount);
            using (var child = Process.Start(start)!)
            {
                for (var starts = Fair.Start(); !temp.Has("_ready"); Thread.Sleep(5)) Assert.True(starts.Seconds < 60 && !child.HasExited, "The child does not start.");
                var clock = Stopwatch.StartNew();
                int until = random.Next(1200);
                while (clock.ElapsedMilliseconds < until)
                    if (n % 2 == 0) Thread.Sleep(5);
                    else if ((random.Next(2) == 0 ? window.Undo() : window.Redo()) is { } job) { var since = Fair.Start(); while (!job.Completion.Wait(1)) { job.Question?.Answer(Choice.Continue); Assert.True(since.Seconds < 20, Standing(job)); } }
                child.Kill();
                child.WaitForExit();
            }

            // Nobody restarts the window. It sees by itself that the other one is dead, and sorts it out.
            var wait = Fair.Start();
            string[] Waiting() => [.. Directory.GetFiles(temp["_journal"]).Select(f => Path.GetFileName(f)!).Where(f => f.Contains('@') || f.EndsWith(".job"))];
            if (Waiting().Length > 0) Interlocked.Increment(ref sorted);
            while (Waiting().Length > 0) { _ = window.NextUndo; Assert.True(wait.Seconds < 30, "Still there: " + string.Join(", ", Waiting())); Thread.Sleep(20); }
            Assert.Empty(window.Interrupted);
            temp.NoLeftovers();
            string Story() => string.Join(" | ", Files().Select(f => f.Key)) + "\n" + string.Join("\n", Directory.GetFiles(temp["_journal"]));
            void All(Func<Job?> next, SortedDictionary<string, string> end, string where)
            {
                // What the dead one had in hand is free now. That is on the disk a moment before the window knows it, so this asks for what is there, as a command does.
                for (int i = 0; ; i++) { window.LookNow(); if (next() is not { } job) break; Assert.True(i < 12, where + " never ends"); Fine(job); }
                Assert.True(Files().SequenceEqual(end), $"{where}: {Story()}\ninstead of {string.Join(" | ", end.Keys)}");
            }
            All(window.Undo, first, "undone");
            All(window.Redo, last, "done again");
            All(window.Undo, first, "undone again");
            Assert.True(told > 0);
            window.DisposeAsync().AsTask().Wait();
        });
        TestContext.Current.TestOutputHelper!.WriteLine($"{rounds} killed beside a window, {sorted} of them with something in hand, the longest job took {longest:N1} s");
    }

    [Fact]
    public void A_killed_app_loses_nothing()
    {
        int rounds = 12 * Math.Min(RandomTests.Rounds, 40), done = 0, cut = 0;
        Parallel.For(0, rounds, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
        {
            using var temp = new Temp();
            for (int i = 0; i < 60; i++) temp.File($"from/{i % 7}/{i}", $"content {i} " + new string('x', i * 500));
            temp.File("from/large", new byte[9 << 20]);
            temp.File("copy/from/1/1", "old 1"); temp.File("back/from/2/2", "old 2"); temp.Folder("drive");
            var before = temp.Tree().Where(f => !f.Key.EndsWith('/')).Select(f => f.Value).ToHashSet();

            string program = Path.Combine(AppContext.BaseDirectory, "OddExplorer.Files.Tests" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            start.Environment[Variable] = temp.Root;
            using (var child = Process.Start(start)!)
            {
                Assert.Equal("ready", child.StandardOutput.ReadLine());
                Thread.Sleep(new Random(n + Environment.TickCount).Next(1200));
                try { child.Kill(); } catch (InvalidOperationException) { }
                if (child.StandardOutput.ReadToEnd().Contains("done")) Interlocked.Increment(ref done);
                child.WaitForExit();
            }

            void Check(string where)
            {
                var now = temp.Tree().Where(f => !f.Key.StartsWith("_journal") && !f.Key.EndsWith(".trashinfo") && !f.Key.EndsWith('/') && !f.Key.Contains("oddexplorer-part")).ToList();
                foreach (string content in before) Assert.True(now.Any(f => f.Value == content), $"{where}: lost {content[..Math.Min(20, content.Length)]}");
                foreach (var (name, content) in now) Assert.True(before.Contains(content), $"{where}: {name} is not whole: {content.Length}");
            }

            Check("killed");
            var disk = new FaultDisk();
            disk.Drives.Add(new FaultDisk.FakeDrive(temp["drive"], 1000, long.MaxValue));
            var jobs = new FileJobs(new FileJobsOptions { JournalFolder = temp["_journal"], Trash = new FreedesktopTrash(disk, temp["_trash"], true), Disk = disk });
            jobs.Ready.Wait();
            Check("started again");
            temp.NoLeftovers();
            if (jobs.Interrupted.Count > 0)
            {
                Interlocked.Increment(ref cut);
                Assert.Single(jobs.Interrupted);
                var step = jobs.Interrupted[0];
                var job = n % 2 == 0 ? step.Continue() : step.Undo();
                while (job != null && !job.Completion.Wait(1)) job.Question?.Answer(job.Question.Kind == QuestionKind.FolderExists ? Choice.Merge : Choice.Replace);
                Check(n % 2 == 0 ? "continued" : "undone");
                if (n % 2 == 0) Assert.True(job!.State == JobState.Done, string.Join("; ", job.Problems));
            }
            temp.NoLeftovers();
            jobs.DisposeAsync().AsTask().Wait();
        });
        TestContext.Current.TestOutputHelper!.WriteLine($"{rounds} killed: {cut} in the middle of a job, {done} after the end");
    }
}
