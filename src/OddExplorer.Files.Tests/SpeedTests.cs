using System.Diagnostics;

namespace OddExplorer.Files.Tests;

/// <summary>Numbers, not tests: only with ODDEXPLORER_SPEED=1, and best alone.</summary>
public class SpeedTests
{
    private static void Say(string text) => TestContext.Current.TestOutputHelper!.WriteLine(text);
    private static void Only() { if (Environment.GetEnvironmentVariable("ODDEXPLORER_SPEED") != "1") Assert.Skip("Only with ODDEXPLORER_SPEED=1"); }

    private static double Time(Action work) { var clock = Stopwatch.StartNew(); work(); return clock.Elapsed.TotalSeconds; }

    private static void Robocopy(string from, string to, string options)
    {
        var start = new ProcessStartInfo("robocopy") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        string[] all = [from, to, "/E", "/NFL", "/NDL", "/NP", .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        foreach (string a in all) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
    }

    [Fact]
    public void Large_file()
    {
        Only();
        using var bench = new Bench { Disk = { RealFlush = true } };
        var temp = bench.Temp;
        const long size = 600L << 20;
        temp.Folder("from");
        using (var file = File.Create(temp["from/big"])) { byte[] block = new byte[1 << 20]; var random = new Random(1); for (long i = 0; i < size; i += block.Length) { random.NextBytes(block); file.Write(block); } }
        string other = bench.Drive("drive");
        for (int round = 0; round < 2; round++)
        {
            string line = $"600 MB: File.Copy {Time(() => File.Copy(temp["from/big"], temp["plain"])):0.00} s"; File.Delete(temp["plain"]);
            line += $", robocopy {Time(() => Robocopy(temp["from"], temp["robo"], "")):0.00}"; Directory.Delete(temp["robo"], true);
            line += $", robocopy /J {Time(() => Robocopy(temp["from"], temp["robo"], "/J")):0.00}"; Directory.Delete(temp["robo"], true);
            line += $", ours same drive {Time(() => bench.Fine(bench.Jobs.Copy([temp["from/big"]], temp.Folder("ours")))):0.00}"; File.Delete(temp["ours/big"]);
            line += $", other drive, not checked {Time(() => bench.Fine(bench.Jobs.Copy([temp["from/big"]], other, new JobOptions(Verify: false)))):0.00}"; File.Delete(temp["drive/big"]);
            line += $", other drive, checked {Time(() => bench.Fine(bench.Jobs.Copy([temp["from/big"]], other))):0.00}"; File.Delete(temp["drive/big"]);
            Say(line);
        }
    }

    [Fact]
    public void Many_small_files()
    {
        Only();
        using var bench = new Bench { Disk = { RealFlush = true } };
        var temp = bench.Temp;
        byte[] data = new byte[4000];
        new Random(1).NextBytes(data);
        for (int d = 0; d < 100; d++) { temp.Folder("from/" + d); for (int i = 0; i < 100; i++) File.WriteAllBytes(temp[$"from/{d}/{i}.bin"], data); }
        string other = bench.Drive("drive");
        for (int round = 0; round < 2; round++)
        {
            string line = $"10,000 of 4 KB: File.Copy {Time(() => { foreach (string f in Directory.EnumerateFiles(temp["from"], "*", SearchOption.AllDirectories)) { string to = f.Replace(temp["from"], temp["plain"]); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(f, to); } }):0.0} s"; Directory.Delete(temp["plain"], true);
            line += $", robocopy {Time(() => Robocopy(temp["from"], temp["robo"], "")):0.0}"; Directory.Delete(temp["robo"], true);
            line += $", robocopy /MT:8 {Time(() => Robocopy(temp["from"], temp["robo"], "/MT:8")):0.0}"; Directory.Delete(temp["robo"], true);
            line += $", ours same drive {Time(() => bench.Fine(bench.Jobs.Copy([temp["from"]], temp.Folder("ours")))):0.0}"; Directory.Delete(temp["ours"], true);
            line += $", other drive, not checked {Time(() => bench.Fine(bench.Jobs.Copy([temp["from"]], other, new JobOptions(Verify: false)))):0.0}"; Directory.Delete(temp["drive/from"], true);
            line += $", other drive, checked {Time(() => bench.Fine(bench.Jobs.Copy([temp["from"]], other))):0.0}";
            line += $", deleted for good {Time(() => bench.Fine(bench.Jobs.Delete([temp["drive/from"]], true), _ => Choice.Continue)):0.0}";
            Say(line);
        }
        Say($"10,000 moved to another drive {Time(() => bench.Fine(bench.Jobs.Move([temp["from"]], other))):0.0} s, taken back {Time(() => bench.Fine(bench.Jobs.Undo())):0.0} s");
        Say($"rename 1,000: {Time(() => bench.Fine(bench.Jobs.RenameMany([.. Enumerable.Range(0, 10).SelectMany(d => Enumerable.Range(0, 100).Select(i => (temp[$"from/{d}/{i}.bin"], $"r{i}.bin")))]))):0.00} s");
    }
}
