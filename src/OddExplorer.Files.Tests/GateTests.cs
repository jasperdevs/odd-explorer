using System.Runtime.InteropServices;

namespace OddExplorer.Files.Tests;

/// <summary>Renewal.Remove: the one gate through which every copy goes that is deleted, or replaced by a new one. Whatever is in it that the original does not have stays.</summary>
public class GateTests
{
    private static readonly Disk Real = Disk.Real;

    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW")] private static extern bool CreateHardLink(string path, string file, nint security);
    [DllImport("libc", CharSet = CharSet.Ansi)] private static extern int link(string file, string path);
    private static void Link(string file, string path) => Assert.True(OperatingSystem.IsWindows() ? CreateHardLink(path, file, 0) : link(file, path) == 0);

    private static bool Remove(Temp temp, Info? there = null)
    {
        using var original = Real.Open(temp["original"]);
        return Renewal.Remove(Real, original, temp["copy"], there ?? Real.Look(temp["copy"])!.Value, () => { });
    }

    [Theory]
    [InlineData("0123456789", "0123456789", true)]
    [InlineData("0123456789", "", true)]
    [InlineData("0123456789", "01234", true)]
    [InlineData("0123456789", "__________", true)]
    [InlineData("0123456789", "0123______", true)]
    [InlineData("0123456789", "___3_5____", true)]
    [InlineData("0123456789", "____", true)]
    [InlineData("0123456789", "012345678X", false)]
    [InlineData("0123456789", "X", false)]
    [InlineData("0123456789", "_________X", false)]
    [InlineData("0123456789", "0123456789_", false)]
    [InlineData("0123456789", "0123456789X", false)]
    [InlineData("", "_", false)]
    [InlineData("", "", true)]
    [InlineData("01____6789", "01X___6789", false)]
    public void Only_what_the_original_has_goes(string original, string copy, bool goes)
    {
        using var temp = new Temp();
        temp.File("original", original.Replace('_', '\0')); temp.File("copy", copy.Replace('_', '\0'));
        Assert.Equal(goes, Remove(temp));
        Assert.Equal(!goes, File.Exists(temp["copy"]));
        if (!goes) Assert.Equal(copy.Replace('_', '\0'), temp.Text("copy"));
        Assert.Equal(original.Replace('_', '\0'), temp.Text("original"));
    }

    /// <summary>One byte somewhere in a large file, at the ends of what is read at once too.</summary>
    [Theory, InlineData(0), InlineData(65535), InlineData(65536), InlineData(131071), InlineData(200000), InlineData(262143)]
    public void One_byte_is_enough_to_stay(int at)
    {
        using var temp = new Temp();
        byte[] data = new byte[262144];
        new Random(5).NextBytes(data);
        data[at] = 7;
        temp.File("original", data);
        byte[] copy = [.. data];
        Array.Clear(copy, 1000, 100_000);
        copy[at] = 8;
        temp.File("copy", copy);
        Assert.False(Remove(temp));
        Assert.Equal(copy, File.ReadAllBytes(temp["copy"]));
        copy[at] = 0;
        temp.File("copy", copy);
        Assert.True(Remove(temp));
    }

    /// <summary>By its content it could go, but it is not the file that was seen: a shorter version of a text, say.</summary>
    [Fact]
    public void Another_file_than_the_one_that_was_seen_stays()
    {
        using var temp = new Temp();
        temp.File("original", "one, two"); temp.File("copy", "one, two");
        var there = Real.Look(temp["copy"])!.Value;
        File.Delete(temp["copy"]);
        temp.File("copy", "one");
        Assert.False(Remove(temp, there));
        Assert.Equal("one", temp.Text("copy"));
        // One file with two names is no copy.
        File.Delete(temp["copy"]);
        Link(temp["original"], temp["copy"]);
        Assert.False(Remove(temp));
        Assert.True(File.Exists(temp["copy"]));
    }

    /// <summary>Somebody writes after the content was read, and before the file is gone.</summary>
    [Fact]
    public void Nobody_gets_in_between()
    {
        using var temp = new Temp();
        temp.File("original", "the text"); temp.File("copy", "the text");
        var date = File.GetLastWriteTimeUtc(temp["copy"]);
        bool wrote = false;
        void Write()
        {
            Thread.Sleep(20);   // the clock of a system can have steps of some ms
            using (var file = new FileStream(temp["copy"], FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) file.Write("MY WORKS"u8);
            File.SetLastWriteTimeUtc(temp["copy"], date);
            wrote = true;
        }
        bool Go() => Real.DeleteWhen(temp["copy"], file => { byte[] all = new byte[8]; file.Read(0, all); if (OperatingSystem.IsWindows()) Assert.ThrowsAny<IOException>(Write); else Write(); return true; });
        if (OperatingSystem.IsWindows()) { Assert.True(Go()); Assert.False(wrote); return; }
        Assert.Equal(ProblemKind.Changed, Assert.Throws<DiskException>(() => { Go(); }).Kind);
        Assert.Equal("MY WORKS", temp.Text("copy"));
    }

    /// <summary>Somebody has it open for writing: Windows says so. Elsewhere nobody can know, but what was written shows.</summary>
    [Fact]
    public void What_is_open_for_writing_stays()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new Temp();
        temp.File("original", "the text"); temp.File("copy", "the text");
        using (new FileStream(temp["copy"], FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) Assert.Equal(ProblemKind.Locked, Assert.Throws<DiskException>(() => { Remove(temp); }).Kind);
        Assert.Equal("the text", temp.Text("copy"));
        Assert.True(Remove(temp));
    }

    /// <summary>One writes all the time, and one deletes. What was written and closed is never gone.</summary>
    [Fact]
    public void What_was_written_is_never_gone()
    {
        if (!OperatingSystem.IsWindows()) return;   // there one write in the last microseconds can be lost: FILES-NOTES, Known limits
        using var temp = new Temp();
        temp.File("original", new string('x', 100_000));
        int gone = 0, stayed = 0;
        for (int round = 0; round < 150; round++)
        {
            temp.File("copy", new string('x', 100_000));
            var date = File.GetLastWriteTimeUtc(temp["copy"]);
            var there = Real.Look(temp["copy"])!.Value;
            bool wrote = false;
            using var both = new Barrier(2);
            var writer = Task.Run(() =>
            {
                both.SignalAndWait();
                Thread.SpinWait(round * 300);
                try
                {
                    using (var file = new FileStream(temp["copy"], FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { file.Position = round * 600; file.Write("MINE"u8); }
                    wrote = true;
                    File.SetLastWriteTimeUtc(temp["copy"], date);
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            });
            both.SignalAndWait();
            bool went = false;
            try { went = Remove(temp, there); } catch (DiskException) { }
            writer.Wait();
            Assert.False(went && wrote, $"round {round}");
            Assert.Equal(!went, File.Exists(temp["copy"]));
            if (wrote) Assert.Contains("MINE", temp.Text("copy"));
            if (went) gone++; else stayed++;
        }
        Assert.True(gone > 0, $"{gone} gone, {stayed} stayed");
    }
}
