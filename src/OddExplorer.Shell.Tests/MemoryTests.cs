using System.Diagnostics;

namespace OddExplorer.Shell.Tests;

/// <summary>Alone: it counts memory and handles of the whole process, and the menu tests load other apps' extensions into it.</summary>
[CollectionDefinition("Alone", DisableParallelization = true)]
public class Alone;

[Collection("Alone")]
public class MemoryTests(ITestOutputHelper output)
{
    [Fact]
    public void ManyInARowDoNotGrowTheMemory()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || TestFiles.OnDesktop, "Linux needs gdk-pixbuf");
        using var files = new TestFiles();
        string[] pictures = [.. Enumerable.Range(0, 40).Select(i => files.PngPicture($"{i}.png", 400 + i, 300))];
        var watch = Stopwatch.StartNew();
        foreach (string path in pictures) Assert.NotNull(FilePictures.Thumbnail(path, 96, false, default));
        output.WriteLine($"new thumbnail: {watch.Elapsed.TotalMilliseconds / pictures.Length:F1} ms");
        // Warm up first, just like what is measured: what is loaded once is not a leak, and Linux keeps memory for each thread.
        int done = 0;
        Many(500, 3);
        var (memory, handles) = Now();
        done = 0;
        watch.Restart();
        // What leaks grows in every round. What the system only keeps for later use, as Linux does, stops growing.
        const int rounds = 4;
        long least = long.MaxValue;
        for (int round = 0; round < rounds; round++)
        {
            long before = Now().Item1;
            // As many as fit into a few seconds, on a computer that may be busy.
            Many(1500, 5);
            long grown = Now().Item1 - before;
            output.WriteLine($"round {round + 1}: {grown / 1024.0 / 1024:F1} MB more");
            least = Math.Min(least, grown);
        }

        output.WriteLine($"known thumbnail: {watch.Elapsed.TotalMilliseconds / done:F2} ms with 4 at a time ({done})");
        watch.Restart();
        for (int i = 0; i < 200; i++) FilePictures.Icon("/x/a.txt", false, 32);
        output.WriteLine($"icon: {watch.Elapsed.TotalMilliseconds / 200:F2} ms");
        var (memoryAfter, handlesAfter) = Now();
        output.WriteLine($"memory {memory / 1024 / 1024} -> {memoryAfter / 1024 / 1024} MB, handles {handles} -> {handlesAfter}");
        // 1,500 thumbnails that are never given back would be about 40 MB in each round.
        Assert.True(least < 5 * 1024 * 1024, "the memory grows in every round");
        Assert.True(memoryAfter - memory < 200 * 1024 * 1024, "the memory grows a lot");
        Assert.True(handlesAfter - handles < 200, "handles stay open");

        void Many(int count, int seconds)
        {
            var clock = Stopwatch.StartNew();
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (i, state) =>
            {
                if (clock.Elapsed.TotalSeconds > seconds) { state.Stop(); return; }
                Assert.NotNull(FilePictures.Thumbnail(pictures[i % 40], 96, false, default));
                Interlocked.Increment(ref done);
            });
        }

        static (long, int) Now()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var me = Process.GetCurrentProcess();
            // On Linux the private memory also counts what is only set aside: 64 MB for each new thread.
            return (OperatingSystem.IsLinux() ? me.WorkingSet64 : me.PrivateMemorySize64, me.HandleCount);
        }
    }
}
