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
