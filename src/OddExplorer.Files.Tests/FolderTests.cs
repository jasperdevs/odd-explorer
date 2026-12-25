using System.Diagnostics;

namespace OddExplorer.Files.Tests;

public class FolderTests
{
    private static List<Entry> Read(string path) { var all = new List<Entry>(); Folder.Read(path, all.AddRange); return all; }

    [Fact]
    public void Reads_names_sizes_dates_and_flags()
    {
        using var temp = new Temp();
        var when = new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        temp.File("a.txt", "hello", when);
        temp.File("empty", "");
        temp.Folder("sub");
        temp.File("sub/inside", "x");
        temp.File(".hidden", "x");
        if (OperatingSystem.IsWindows()) File.SetAttributes(temp[".hidden"], FileAttributes.Hidden | FileAttributes.System);
        File.SetAttributes(temp["empty"], FileAttributes.ReadOnly);
        var all = Read(temp.Root).ToDictionary(e => e.Name);
        Assert.Equal([".hidden", "a.txt", "empty", "sub"], all.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(5, all["a.txt"].Size);
        Assert.Equal(when.Ticks, all["a.txt"].ModifiedTicksUtc);
        Assert.InRange(all["a.txt"].CreatedTicksUtc, when.Ticks, DateTime.UtcNow.Ticks + TimeSpan.TicksPerMinute);
        Assert.Equal(EntryFlags.None, all["a.txt"].Flags);
        Assert.Equal((-1L, EntryFlags.Folder), (all["sub"].Size, all["sub"].Flags));
        Assert.True((all[".hidden"].Flags & EntryFlags.Hidden) != 0);
        Assert.Equal(EntryFlags.ReadOnly, all["empty"].Flags);
        foreach (var entry in all.Values) Assert.Equal(entry, Folder.Get(Path.Combine(temp.Root, entry.Name)));
        File.SetAttributes(temp["empty"], FileAttributes.Normal);
    }

    [Fact]
    public void Says_why_a_folder_cannot_be_read()
    {
        using var temp = new Temp();
        string file = temp.File("file");
        Assert.Null(Folder.Check(temp.Root));
        Assert.Equal(FolderProblem.Gone, Folder.Check(temp["nothing"]));
        Assert.Equal(FolderProblem.NotAFolder, Folder.Check(file));
        Assert.Equal(FolderProblem.Gone, Assert.Throws<FolderException>(() => Read(temp["nothing"])).Reason);
        Assert.Null(Folder.Get(temp["nothing/below"]));
        Assert.Throws<ArgumentException>(() => Folder.Get("relative"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(FolderProblem.NoAccess, Folder.Check(@"C:\System Volume Information"));
            string free = Enumerable.Range('F', 20).Select(c => (char)c + @":\").First(d => !Directory.GetLogicalDrives().Contains(d));
            Assert.Equal(FolderProblem.Gone, Folder.Check(free + "x"));
            Assert.Null(Folder.Check(@"C:\"));
            Assert.True(Folder.Get(@"C:\") is { IsFolder: true });
        }
        else if (Environment.UserName != "root")
        {
            File.SetUnixFileMode(temp.Folder("shut"), UnixFileMode.None);
            Assert.Equal(FolderProblem.NoAccess, Folder.Check(temp["shut"]));
        }
    }

    [Fact]
    public void The_first_portion_of_a_large_folder_comes_quickly()
    {
        using var temp = new Temp();
        for (int i = 0; i < 5_000; i++) File.Create(Path.Combine(temp.Root, "file" + i)).Dispose();
        var clock = Stopwatch.StartNew();
        double first = 0; int count = 0, portions = 0;
        Folder.Read(temp.Root, part => { if (portions++ == 0) first = clock.Elapsed.TotalMilliseconds; count += part.Count; });
        TestContext.Current.TestOutputHelper!.WriteLine($"first after {first:0.0} ms, all 5,000 after {clock.Elapsed.TotalMilliseconds:0} ms in {portions} portions");
        Assert.Equal(5_000, count);
        Assert.True(portions >= 3);
        Assert.Throws<OperationCanceledException>(() => Folder.Read(temp.Root, _ => { }, new CancellationToken(true)));
    }

    [Fact]
    public void Odd_names_and_long_paths_are_seen()
    {
        using var temp = new Temp();
        string deep = temp.Root;
        for (int i = 0; i < 6; i++) deep = Path.Combine(deep, new string((char)('a' + i), 60));
        Directory.CreateDirectory(Paths.Raw(deep));
        string[] names = OperatingSystem.IsWindows() ? ["dot.", "space ", "CON", "nul.txt", "\uD83D\uDE00.txt", "\uD800half", "שלום.txt", " x"] : ["dot.", "space ", "line\nbreak", "\uD83D\uDE00.txt", "שלום.txt", " x", "back\\slash", "a:b?"];
        if (OperatingSystem.IsMacOS()) names = [.. names.Where(n => n != "a:b?")];
        foreach (string name in names) File.WriteAllText(Paths.Raw(Path.Combine(deep, name)), name.Length.ToString());
        Assert.Equal(names.Order(StringComparer.Ordinal), Read(deep).Select(e => e.Name).Order(StringComparer.Ordinal));
        foreach (string name in names) Assert.Equal(name, Folder.Get(Paths.Join(deep, name))?.Name);
    }

    [Fact]
    public void Links_are_shown_as_links_and_broken_ones_as_broken()
    {
        using var temp = new Temp();
        temp.Folder("real"); temp.File("real/x");
        if (!Links.Folder(temp["link"], temp["real"]) || !Links.Folder(temp["broken"], temp["missing"])) Assert.Skip("No links here");
        var all = Read(temp.Root).ToDictionary(e => e.Name, e => e.Flags);
        Assert.Equal(EntryFlags.Folder | EntryFlags.Link, all["link"]);
        Assert.True((all["broken"] & (EntryFlags.Link | EntryFlags.BrokenLink)) == (EntryFlags.Link | EntryFlags.BrokenLink));
        Assert.Single(Read(temp["link"]));
        Assert.Null(Folder.Check(temp["link"]));
        Assert.Equal(FolderProblem.Gone, Folder.Check(temp["broken"]));
    }

    /// <summary>These letters are a pattern for Windows, which then answers with another file.</summary>
    [Fact]
    public void A_name_is_never_a_pattern()
    {
        using var temp = new Temp();
        temp.File("Mueller.txt", "x"); temp.File("a"); temp.Folder("folder");
        foreach (string name in new[] { "M??ller.txt", "*", "Muell*", "Mueller.*", "Mueller.tx?", "Mueller<txt", "<", "Mueller\"txt", ">", "fold?r", "*.*", "folder/*" }) Assert.Null(Folder.Get(temp[name]));
        Assert.Equal("Mueller.txt", Folder.Get(temp["Mueller.txt"])!.Value.Name);
        if (OperatingSystem.IsWindows()) return;
        temp.File("M??ller.txt", "it may be a real name here");
        Assert.Equal("M??ller.txt", Folder.Get(temp["M??ller.txt"])!.Value.Name);
    }

    [Fact]
    public void Linux_names_that_are_no_text_can_be_reached()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Linux only");
        using var bench = new Bench();
        var disk = Disk.Real;
        string odd = Libc.Text([(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'.', (byte)'t']);
        Assert.Equal([(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'.', (byte)'t', 0], Libc.Bytes(odd));
        using (var part = disk.Create(bench.Temp["from/../" + odd].Replace("from/../", ""), null, true)) { part.Write(0, "caf"u8); part.Keep(); }
        Assert.Contains(Read(bench.Temp.Root), e => e.Name == odd);
        bench.Temp.Folder("to");
        bench.Fine(bench.Jobs.Copy([bench.Temp[odd]], bench.Temp["to"]));
        bench.Fine(bench.Jobs.Rename(bench.Temp["to/" + odd], "plain.txt"));
        Assert.Equal("caf", bench.Temp.Text("to/plain.txt"));
        bench.Restart();
        bench.Fine(bench.Jobs.Undo());
        bench.Fine(bench.Jobs.Undo());
        Assert.Empty(bench.Temp.Names("to"));
        bench.Fine(bench.Jobs.Delete([bench.Temp[odd]]));
        Assert.Contains(bench.Trash.List(), t => t.From == bench.Temp[odd]);
    }
}

internal static class Links
{
    /// <summary>A link to a folder that this account may make: a junction on Windows. false: not possible here.</summary>
    public static bool Folder(string path, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(path, target); return true; }
        return Junction.Make(path, target);
    }

    /// <summary>On Windows only with developer mode or administrator rights.</summary>
    public static bool Symbolic(string path, string target, bool folder)
    {
        try { return Disk.Real.MakeLink(target, path, folder); } catch (DiskException) { return false; }
    }
}

internal static unsafe class Junction
{
    public static bool Make(string path, string target)
    {
        Directory.CreateDirectory(path);
        string real = @"\??\" + target;
        byte[] data = new byte[8 + 8 + real.Length * 2 + 2 + target.Length * 2 + 2];
        BitConverter.TryWriteBytes(data, Win.TagMountPoint);
        BitConverter.TryWriteBytes(data.AsSpan(4), (ushort)(data.Length - 8));
        BitConverter.TryWriteBytes(data.AsSpan(10), (ushort)(real.Length * 2));
        BitConverter.TryWriteBytes(data.AsSpan(12), (ushort)(real.Length * 2 + 2));
        BitConverter.TryWriteBytes(data.AsSpan(14), (ushort)(target.Length * 2));
        System.Text.Encoding.Unicode.GetBytes(real).CopyTo(data, 16);
        System.Text.Encoding.Unicode.GetBytes(target).CopyTo(data, 16 + real.Length * 2 + 2);
        using var file = Win.CreateFile(Paths.Raw(path), Win.GenericWrite, Win.ShareAll, 0, Win.OpenExisting, Win.BackupSemantics | Win.OpenReparsePoint, 0);
        fixed (byte* p = data) return Win.DeviceIoControl(file, 0x900A4, p, (uint)data.Length, null, 0, out _, 0);
    }
}

public class WatcherTests
{
    private sealed class Listener(string path) : IDisposable
    {
        public readonly List<FolderChanges> All = [];
        private FolderWatcher? _watcher;
        public Listener Start() { _watcher = new FolderWatcher(path, c => { lock (All) All.Add(c); }); return this; }
        public void Until(Func<List<FolderChanges>, bool> true_, int seconds = 10)
        {
            var clock = Fair.Start();
            while (true)
            {
                lock (All) if (true_(All)) return;
                if (clock.Seconds > seconds) { lock (All) Assert.Fail("Not told: " + string.Join("\n", All.Select(c => $"{c.ReadAgain} -{string.Join(",", c.Removed)} +{string.Join(",", c.AddedOrChanged.Select(e => e.Name))} ~{string.Join(",", c.Renamed)} {c.FolderIsGone}"))); }
                Thread.Sleep(10);
            }
        }
        public void Clear() { lock (All) All.Clear(); }
        public void Dispose() => _watcher?.Dispose();
    }

    /// <summary>"Eject", and something else still uses the drive: it stays, and so must everybody who watches folders on it.</summary>
    [Fact]
    public void Goes_on_watching_when_the_drive_stays()
    {
        using var temp = new Temp();
        temp.Folder("drive/in"); temp.Folder("else");
        using var inside = new Listener(temp["drive/in"]).Start();
        using var outside = new Listener(temp["else"]).Start();
        Assert.False(FolderWatcher.LetGoFor(temp["drive"], () => { temp.File("drive/in/meanwhile"); Thread.Sleep(300); return false; }));
        inside.Until(all => all.Any(c => c.ReadAgain));
        inside.Clear();
        temp.File("drive/in/later");
        inside.Until(all => all.Any(c => c.AddedOrChanged.Any(e => e.Name == "later")));
        lock (outside.All) Assert.Empty(outside.All);
        inside.Clear();
        // Also when ejecting ends in an error.
        Assert.Throws<IOException>(() => FolderWatcher.LetGoFor(temp["drive"], () => throw new IOException()));
        inside.Until(all => all.Any(c => c.ReadAgain));
        // One that is out is let go of for good.
        inside.Clear();
        Assert.True(FolderWatcher.LetGoFor(temp["drive"], () => true));
        temp.File("drive/in/last");
        Thread.Sleep(400);
        lock (inside.All) Assert.Empty(inside.All);
    }

    [Fact]
    public void Tells_what_is_new_changed_renamed_and_gone()
    {
        using var temp = new Temp();
        temp.File("old");
        using var listener = new Listener(temp.Root).Start();
        temp.File("new", "12345");
        listener.Until(all => all.Any(c => c.AddedOrChanged.Any(e => e.Name == "new" && e.Size == 5)));
        listener.Clear();
        File.Move(temp["old"], temp["older"]);
        listener.Until(all => all.Any(c => c.Renamed.Any(r => r.Old == "old" && r.New.Name == "older")) || !OperatingSystem.IsWindows() && all.Any(c => c.AddedOrChanged.Any(e => e.Name == "older")));
        listener.Clear();
        File.Delete(temp["new"]);
        listener.Until(all => all.Any(c => c.Removed.Contains("new")));
        Directory.Delete(temp.Root, true);
        listener.Until(all => all.Any(c => c.FolderIsGone), 20);
    }

    /// <summary>With files in it, these are reported, and then the folder is looked at. When it is empty no system says anything for certain.</summary>
    [Theory, InlineData("deleted"), InlineData("renamed"), InlineData("with its parent"), InlineData("just emptied")]
    public void An_empty_folder_that_goes_away_is_told_soon(string how)
    {
        using var temp = new Temp();
        temp.Folder("parent/empty");
        if (how == "just emptied") temp.File("parent/empty/last");
        using var listener = new Listener(temp["parent/empty"]).Start();
        Thread.Sleep(1200);   // the first look is over
        if (how == "just emptied") { File.Delete(temp["parent/empty/last"]); listener.Until(all => all.Any(c => c.Removed.Contains("last"))); }
        if (how == "renamed") Directory.Move(temp["parent/empty"], temp["parent/other"]);
        else Directory.Delete(temp[how == "with its parent" ? "parent" : "parent/empty"], true);
        listener.Until(all => all.Any(c => c.FolderIsGone), 3);
    }

    /// <summary>A download or a log: it stays open, or is opened for each piece. What is told must follow, and end with the last size while it is still open.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_file_that_grows_is_told_to_its_last_size(bool staysOpen)
    {
        using var temp = new Temp();
        temp.File("log", "start");
        using var listener = new Listener(temp.Root).Start();
        long Told(List<FolderChanges> all) => all.SelectMany(c => c.AddedOrChanged).Where(e => e.Name == "log").Select(e => e.Size).LastOrDefault(-1);
        FileStream Open() => new(temp["log"], FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 1);
        long size = 5;
        FileStream? file = null;
        for (int i = 1; i <= 10; i++)
        {
            file ??= Open();
            file.Write(new byte[1000 * i]);
            file.Flush();
            size += 1000 * i;
            if (!staysOpen) { file.Dispose(); file = null; }
            Thread.Sleep(250);
        }
        listener.Until(all => Told(all) == size, 8);
        // More than one step on the way was seen, not only the end.
        lock (listener.All) Assert.True(listener.All.Count > 1);
        file?.Dispose();
        listener.Clear();
        Thread.Sleep(4500);
        // Nothing happens any more, so nothing new is told: only what closing it changed.
        lock (listener.All) Assert.All(listener.All, c => Assert.All(c.AddedOrChanged, e => Assert.Equal(size, e.Size)));
        lock (listener.All) Assert.InRange(listener.All.Count, 0, 2);
    }

    /// <summary>A log that rests for long and then grows again, while the program has it open all the time.</summary>
    [Fact]
    public void A_file_that_has_rested_and_grows_again_is_told()
    {
        using var temp = new Temp();
        temp.File("log", "start");
        for (int i = 0; i < 100; i++) temp.File("other " + i, "x", new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        using var file = new FileStream(temp["log"], FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 1);
        using var listener = new Listener(temp.Root).Start();
        for (int i = 1; i <= 2; i++)
        {
            Thread.Sleep(7000);
            listener.Clear();
            file.Write(new byte[1000]);
            long size = 5 + 1000 * i;
            listener.Until(all => all.Any(c => c.AddedOrChanged.Any(e => e.Name == "log" && e.Size == size)), 12);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void A_name_that_only_got_capitals_is_there_once(bool byJob)
    {
        using var bench = new Bench();
        string folder = bench.Temp.Folder("d");
        bench.Temp.File("d/all of them.csv", "1"); bench.Temp.File("d/other", "2");
        bench.Jobs.Ready.Wait();
        using var listener = new Listener(folder).Start();
        if (byJob) bench.Fine(bench.Jobs.Rename(bench.Temp["d/all of them.csv"], "ALL OF THEM.csv"));
        else File.Move(bench.Temp["d/all of them.csv"], bench.Temp["d/ALL OF THEM.csv"]);
        // What a window would show that follows what it is told.
        List<string> Shown(List<FolderChanges> all)
        {
            var names = new HashSet<string> { "all of them.csv", "other" };
            foreach (var one in all)
            {
                names.ExceptWith(one.Removed); names.ExceptWith(one.Renamed.Select(r => r.Old));
                names.UnionWith(one.Renamed.Select(r => r.New.Name)); names.UnionWith(one.AddedOrChanged.Select(e => e.Name));
            }
            return [.. names.Order(StringComparer.Ordinal)];
        }
        listener.Until(all => Shown(all).SequenceEqual(["ALL OF THEM.csv", "other"]));
        Thread.Sleep(400);   // and nothing brings the old name back
        lock (listener.All) Assert.Equal(["ALL OF THEM.csv", "other"], Shown(listener.All));
    }

    [Fact]
    public void A_mac_tells_how_a_name_is_really_written()
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("macOS only");
        using var temp = new Temp();
        temp.File("Some Name.txt");
        Directory.CreateSymbolicLink(temp["Link"], temp["nowhere"]);
        Assert.Equal("Some Name.txt", Disk.Real.Spelling(temp["Some Name.txt"]));
        Assert.Equal("Link", Disk.Real.Spelling(temp["Link"]));
        Assert.Null(Disk.Real.Spelling(temp["not there"]));
        if (!Disk.Real.Facts(temp.Root).CapitalsCount) Assert.Equal("Some Name.txt", Disk.Real.Spelling(temp["SOME NAME.txt"]));
    }

    [Fact]
    public void Thousands_of_changes_are_a_few_calls_and_all_are_told()
    {
        using var temp = new Temp();
        using var listener = new Listener(temp.Root).Start();
        Parallel.For(0, 4_000, i => File.Create(Path.Combine(temp.Root, "file" + i)).Dispose());
        listener.Until(all => all.Any(c => c.ReadAgain) || all.SelectMany(c => c.AddedOrChanged.Select(e => e.Name)).Distinct().Count() == 4_000, 30);
        lock (listener.All) Assert.InRange(listener.All.Count, 1, 150);
    }

    [Fact]
    public void Our_own_half_copies_are_not_told()
    {
        using var bench = new Bench();
        string to = bench.Temp.Folder("to");
        for (int i = 0; i < 50; i++) bench.Temp.File("from/" + i, "x" + i);
        using var listener = new Listener(to).Start();
        bench.Fine(bench.Jobs.Copy([.. Enumerable.Range(0, 50).Select(i => bench.Temp["from/" + i])], to));
        listener.Until(all => all.SelectMany(c => c.AddedOrChanged.Select(e => e.Name).Concat(c.Renamed.Select(r => r.New.Name))).Distinct().Count() >= 50);
        lock (listener.All) Assert.DoesNotContain(listener.All, c => c.AddedOrChanged.Any(e => e.Name.Contains("oddexplorer")) || c.Renamed.Any(r => r.Old.Contains("oddexplorer")));
    }
}
