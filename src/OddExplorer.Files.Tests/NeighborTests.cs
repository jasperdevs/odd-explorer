using System.Diagnostics;

namespace OddExplorer.Files.Tests;

/// <summary>Other programs use a copy from the moment on in which it has its name, though we still have work with it behind the job.</summary>
public class NeighborTests
{
    /// <summary>Opens a file as most programs do, or only for itself, reads all of it and lets go.</summary>
    private static void Use(string path, FileShare share, long size)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, share, 1);
        Assert.Equal(size, file.Length);
        byte[] data = new byte[65536];
        // Of a large one only a little, so that it is opened often.
        for (int i = 0, got; i < 4 && (got = file.Read(data)) > 0; i++) Assert.False(data.AsSpan(0, got).ContainsAnyExcept((byte)7));
    }

    [Theory]
    [InlineData(1500, 5000, 3)]
    [InlineData(3, 60 << 20, 1)]
    public void Nobody_is_refused_a_copy(int count, int size, int programs)
    {
        using var b = new Bench();
        b.Disk.RealFlush = true;
        byte[] data = new byte[size];
        Array.Fill(data, (byte)7);
        for (int i = 0; i < count; i++) b.Temp.File($"from/{i}", data);
        string to = b.Drive("stick"), folder = Paths.Join(to, "from");   // another drive, so that all are read back too
        var refused = new List<string>();
        int uses = 0;
        long longest = 0;
        bool over = false;
        var neighbors = Enumerable.Range(0, programs).Select(n => Task.Factory.StartNew(() =>
        {
            for (int round = 0; !Volatile.Read(ref over); round++)
                for (int i = n; i < count && !Volatile.Read(ref over); i += programs)
                {
                    string path = Paths.Join(folder, i.ToString());
                    if (!File.Exists(path)) continue;
                    var clock = Stopwatch.StartNew();
                    try { Use(path, (round + i) % 2 == 0 ? FileShare.Read : FileShare.None, size); Interlocked.Increment(ref uses); if (clock.ElapsedMilliseconds > longest) longest = clock.ElapsedMilliseconds; }
                    catch (IOException e) { lock (refused) refused.Add($"{path}: {e.Message}"); }
                }
        }, TaskCreationOptions.LongRunning)).ToArray();
        var job = b.Run(b.Jobs.Copy([b.Temp["from"]], to));
        Volatile.Write(ref over, true);
        Task.WaitAll(neighbors);
        Assert.True(job.State == JobState.Done, string.Join("; ", job.Problems));
        // Without us, with files that .NET had copied, Windows refused 3 to 6 openings of 130,000 on the owner's PC: a virus scanner looks at new files too.
        // Before we asked Windows for this it were 12 to 22 with the small files and 44 to 128 with the large ones.
        Assert.True(refused.Count <= 3 + count / 300, $"{refused.Count} of {refused.Count + uses}: {refused.FirstOrDefault()}");
        Assert.True(uses > count, $"only {uses}");
        Assert.Equal(0, b.Disk.LooseFiles);
        b.Temp.NoLeftovers();
        TestContext.Current.TestOutputHelper?.WriteLine($"{uses} uses, the slowest took {longest} ms");
    }

    /// <summary>A document that is opened at once and stays open, and a program that keeps a file for itself for a moment.</summary>
    [Fact]
    public void What_is_open_elsewhere_reaches_the_disk_too_and_is_checked()
    {
        using var b = new Bench();
        b.Disk.RealFlush = true;
        b.Temp.File("from/document", "one");
        b.Temp.File("from/kept", "two");
        string to = b.Drive("stick"), folder = Paths.Join(to, "from");
        FileStream? document = null, kept = null;
        var checkedOnes = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        b.Disk.OnRead = (path, _) => { if (path.StartsWith(folder)) checkedOnes[Paths.Name(path)] = true; };
        b.Disk.Fault = (step, path) =>
        {
            // After both have their names and before they are flushed.
            if (step == "flush content" && document == null)
            {
                document = new FileStream(Paths.Join(folder, "document"), FileMode.Open, FileAccess.Read, FileShare.Read);
                kept = new FileStream(Paths.Join(folder, "kept"), FileMode.Open, FileAccess.Read, FileShare.None);
            }
            return null;
        };
        var job = b.Run(b.Jobs.Copy([b.Temp["from"]], to), waits: false);
        Thread.Sleep(400);
        if (OperatingSystem.IsWindows()) Assert.True(job.IsChecking);
        kept?.Dispose();
        b.Quiet();
        document?.Dispose();
        Assert.True(job.State == JobState.Done && job.Problems.Count == 0, string.Join("; ", job.Problems));
        Assert.Equal(0, b.Disk.LooseFiles);
        Assert.Equal(["document", "kept"], checkedOnes.Keys.Order());
    }

    /// <summary>What a person does with a copy at once: another name for it or for its folder, and away with it.</summary>
    [Fact]
    public void A_copy_can_be_renamed_and_deleted_at_once()
    {
        using var b = new Bench();
        b.Disk.RealFlush = true;
        b.Temp.File("from/deep/large", new byte[30 << 20]);
        for (int i = 0; i < 20; i++) b.Temp.File($"from/deep/{i}", "small");
        string to = b.Drive("stick");
        // A virus scanner looks at new files too, and Windows refuses then, now and then, also without us (1 of 80 with files that .NET had copied).
        int refused = 0;
        void Do(Action what)
        {
            for (int i = 0; ; i++) try { what(); return; } catch (IOException) when (i < 100) { if (i == 0) refused++; Thread.Sleep(10); }
        }
        for (int round = 0; round < 24; round++)
        {
            b.Run(b.Jobs.Copy([b.Temp["from"]], to), waits: false);
            Thread.Sleep(round % 12 * 5);
            string at = Paths.Join(to, "from"), deep = Paths.Join(at, "deep"), other = Paths.Join(to, "other");
            Do(() => File.Move(Paths.Join(deep, "large"), Paths.Join(deep, "larger")));
            Do(() => File.Move(Paths.Join(deep, "3"), Paths.Join(deep, "three")));
            Do(() => Directory.Move(deep, Paths.Join(at, "deeper")));
            Do(() => Directory.Move(at, other));
            Do(() => File.Delete(Path.Combine(other, "deeper", "larger")));
            Assert.False(File.Exists(Path.Combine(other, "deeper", "larger")));
            Do(() => Directory.Delete(other, true));
            Assert.False(Directory.Exists(other));
            b.Quiet();
        }
        Assert.True(refused <= 3, $"{refused} times refused");
    }

    /// <summary>Linux and the Mac do not start a program while anybody has it open for writing ("text file busy").</summary>
    [Fact]
    public void A_program_can_be_started_as_soon_as_it_is_copied()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has this in the test above");
        using var b = new Bench();
        b.Disk.RealFlush = true;
        // A Mac does not run copies of its own programs, so there it is a script. Linux keeps to the rule for both.
        bool script = OperatingSystem.IsMacOS();
        int count = script ? 50 : 150;
        Directory.CreateDirectory(b.Temp["from"]);
        for (int i = 0; i < count; i++)
        {
            string path = b.Temp[$"from/{i}"];
            if (!script) { File.Copy("/bin/sleep", path); continue; }
            File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(path, (UnixFileMode)0x1C0);
        }
        Start(b.Temp["from/0"]);   // if this fails it is not because of us
        string to = b.Drive("stick");
        var starter = Task.Factory.StartNew(() =>
        {
            for (int i = 0; i < count; i++)
            {
                string path = Path.Combine(to, "from", i.ToString());
                while (!File.Exists(path)) Thread.Sleep(0);
                Start(path);
            }
        }, TaskCreationOptions.LongRunning);
        b.Fine(b.Jobs.Copy([b.Temp["from"]], to));
        Assert.True(Fair.Wait(starter, 60));

        static void Start(string path)
        {
            using var run = Process.Start(new ProcessStartInfo(path, "0") { UseShellExecute = false })!;
            run.WaitForExit();
            Assert.Equal(0, run.ExitCode);
        }
    }
}
