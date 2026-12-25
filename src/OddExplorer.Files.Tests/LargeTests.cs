using System.Diagnostics;

namespace OddExplorer.Files.Tests;

public class LargeTests
{
    /// <summary>1,500 by default, 100,000 with ODDEXPLORER_ROUNDS=2 or more.</summary>
    [Fact]
    public void Very_many_files()
    {
        int count = RandomTests.Rounds > 1 ? 100_000 : 1_500;
        using var bench = new Bench();
        var temp = bench.Temp;
        for (int d = 0; d < 20; d++) temp.Folder("from/" + d);
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => { if (i % 50 != 0) File.WriteAllText(temp[$"from/{i % 20}/{i}"], "x" + i); else File.Create(temp[$"from/{i % 20}/{i}"]).Dispose(); });
        string said = "";
        void Time(string what, Job job) { var clock = Stopwatch.StartNew(); bench.Fine(Wait(job)); said += $"{what} {clock.Elapsed.TotalSeconds:0.0} s, "; }
        Job Wait(Job job) { job.Completion.Wait(600_000); return job; }
        var before = temp.Tree("from");
        Time("copied", bench.Jobs.Copy([temp["from"]], temp.Folder("to")));
        Assert.Equal(before, temp.Tree("to/from"));
        Time("moved to another drive", bench.Jobs.Move([temp["to/from"]], bench.Drive("drive")));
        Assert.Equal(before, temp.Tree("drive/from"));
        Assert.False(temp.Has("to/from"));
        Time("moved back", bench.Jobs.Undo()!);
        Time("copy to the trash", bench.Jobs.Undo()!);
        Assert.Empty(temp.Names("to"));
        Assert.Equal(before, temp.Tree("from"));
        TestContext.Current.TestOutputHelper!.WriteLine($"{count:N0} files: {said}");
    }
}
