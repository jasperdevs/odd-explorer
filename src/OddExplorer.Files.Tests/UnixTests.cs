using System.Diagnostics;

namespace OddExplorer.Files.Tests;

/// <summary>What only Linux and macOS have. These run on GitHub Actions.</summary>
public class UnixTests
{
    private static void Only() { if (OperatingSystem.IsWindows()) Assert.Skip("Not on Windows"); }

    private static (int Code, string Text) Call(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        string text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rights_dates_and_extra_attributes_come_along(bool otherDrive)
    {
        Only();
        using var bench = new Bench();
        var temp = bench.Temp;
        var when = new DateTime(2019, 8, 7, 6, 5, 4, DateTimeKind.Utc).AddTicks(1_234_500);
        string file = temp.File("from/script.sh", "echo", when), folder = temp.Folder("from/private");
        bool withExtra = OperatingSystem.IsMacOS()
            ? Call("xattr", "-w", "org.oddexplorer.note", "important", file).Code == 0
            : Call("python3", "-c", "import os,sys; os.setxattr(sys.argv[1], 'user.note', b'important')", file).Code == 0;
        File.SetUnixFileMode(file, (UnixFileMode)0x1ED);   // 755
        File.SetLastWriteTimeUtc(file, when);
        Directory.SetLastWriteTimeUtc(folder, when);
        File.SetUnixFileMode(folder, (UnixFileMode)0x1C0);   // 700
        string to = otherDrive ? bench.Drive("to") : temp.Folder("to");
        bench.Fine(bench.Jobs.Copy([temp["from"]], to));
        string copy = temp["to/from/script.sh"];
        Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(copy));
        Assert.Equal((UnixFileMode)0x1C0, File.GetUnixFileMode(temp["to/from/private"]));
        Assert.Equal(when, File.GetLastWriteTimeUtc(copy));
        Assert.Equal(when, Directory.GetLastWriteTimeUtc(temp["to/from/private"]));
        if (!withExtra) return;
        string text = OperatingSystem.IsMacOS() ? Call("xattr", "-p", "org.oddexplorer.note", copy).Text
            : Call("python3", "-c", "import os,sys; print(os.getxattr(sys.argv[1], 'user.note').decode())", copy).Text;
        Assert.Equal("important", text.Trim());
    }

    [Fact]
    public void Links_keep_their_text_also_broken_and_relative_ones()
    {
        Only();
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/target", "t");
        File.CreateSymbolicLink(temp["from/relative"], "target");
        File.CreateSymbolicLink(temp["from/broken"], "../nowhere/at all");
        File.CreateSymbolicLink(temp["from/self"], "self");
        bench.Fine(bench.Jobs.Copy([temp["from"]], temp.Folder("to")));
        bench.Fine(bench.Jobs.Move([temp["to/from"]], bench.Drive("drive")));
        foreach (var (name, text) in new[] { ("relative", "target"), ("broken", "../nowhere/at all"), ("self", "self") })
            Assert.Equal(text, new FileInfo(temp["drive/from/" + name]).LinkTarget);
        Assert.False(temp.Has("to/from"));
        Assert.True((Folder.Get(temp["from/broken"])!.Value.Flags & EntryFlags.BrokenLink) != 0);
        // For good: only the links go.
        bench.Fine(bench.Jobs.Delete([temp["from/relative"]], true), _ => Choice.Continue);
        Assert.Equal("t", temp.Text("from/target"));
    }

    [Fact(Timeout = 30_000)]
    public async Task Pipes_are_told_and_nobody_waits_for_them()
    {
        Only();
        using var bench = new Bench();
        bench.Temp.File("from/a", "a");
        if (Call("mkfifo", bench.Temp["from/pipe"]).Code != 0) Assert.Skip("No mkfifo here");
        var job = await Task.Run(() => bench.Run(bench.Jobs.Copy([bench.Temp["from"]], bench.Temp.Folder("to"))));
        Assert.Equal(ProblemKind.Special, Assert.Single(job.Problems).Kind);
        Assert.Equal(["a"], bench.Temp.Names("to/from"));
        // Inside a drive it is only a name.
        bench.Fine(bench.Jobs.Move([bench.Temp["from"]], bench.Temp["to"]), _ => Choice.Merge);
        Assert.Contains("pipe", bench.Temp.Names("to/from"));
    }

    [Fact]
    public void Files_of_the_kernel_that_say_they_are_empty()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Linux only");
        using var bench = new Bench();
        bench.Run(bench.Jobs.Copy(["/proc/version"], bench.Temp.Folder("to")));
        Assert.Equal(File.ReadAllText("/proc/version"), bench.Temp.Text("to/version"));
    }

    /// <summary>A drive of 3 MB that is really full. Only where root is free to have, on GitHub Actions.</summary>
    [Fact]
    public void A_real_drive_that_gets_full()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") Assert.Skip("Only on GitHub Actions");
        using var bench = new Bench();
        var temp = bench.Temp;
        string small = temp.Folder("small");
        if (Call("sudo", "-n", "mount", "-t", "tmpfs", "-o", "size=3m,mode=777", "tmpfs", small).Code != 0) Assert.Skip("No right to mount");
        try
        {
            for (int i = 0; i < 6; i++) temp.File("from/" + i, new byte[900_000 + i]);
            var job = bench.Run(bench.Jobs.Move([temp["from"]], small), _ => bench.Asked.Count == 1 ? Choice.Continue : Choice.Skip, forAll: true);
            int arrived = temp.Names("small/from").Length;
            Assert.InRange(arrived, 1, 3);
            Assert.Equal(6 - arrived, temp.Names("from").Length);
            Assert.All(job.Problems, p => Assert.Equal(ProblemKind.NoSpace, p.Kind));
            Assert.All(temp.Names("small/from"), n => Assert.Equal(900_000 + int.Parse(n), new FileInfo(temp["small/from/" + n]).Length));
        }
        finally { Call("sudo", "-n", "umount", small); }
    }

    /// <summary>GitHub's Linux machines have a second drive in memory, which is a real one: renames across it fail as they do with a stick.</summary>
    [Fact]
    public void Moves_to_a_real_other_drive_and_back()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) Assert.Skip("Needs /dev/shm");
        using var other = new Temp("/dev/shm/oddexplorer-files-tests");
        using var bench = new Bench();
        if (Disk.Real.Look(other.Root)!.Value.Volume == Disk.Real.Look(bench.Temp.Root)!.Value.Volume) Assert.Skip("One drive");
        for (int i = 0; i < 50; i++) bench.Temp.File($"from/{i % 5}/{i}", "content " + i);
        var before = bench.Temp.Tree("from");
        bench.Fine(bench.Jobs.Move([bench.Temp["from"]], other.Root));
        Assert.False(bench.Temp.Has("from"));
        Assert.Equal(before, other.Tree("from"));
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(before, bench.Temp.Tree("from"));
        Assert.Empty(other.Names());
    }
}
