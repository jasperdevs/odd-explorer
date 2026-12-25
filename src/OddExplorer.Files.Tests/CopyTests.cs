using System.Text;

namespace OddExplorer.Files.Tests;

public class CopyTests
{
    /// <summary>Copies get their names before the disk has them, and the disk is waited for behind the job. So the power can go away in between, also when the job has ended.</summary>
    [Theory, InlineData(false, false), InlineData(true, false), InlineData(true, true)]
    public void Copies_survive_the_end_of_the_power(bool tree, bool otherDrive)
    {
        int steps = 0, torn = 0;
        for (int round = 0; round < 12; round++)
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            for (int i = 0; i < 40; i++) temp.File($"from/{i % 3}/{i}", new string((char)('a' + i % 26), 10 + i * 300));
            if (otherDrive) bench.Drive("to"); else temp.Folder("to");
            string[] sources = tree ? [temp["from"]] : [.. Enumerable.Range(0, 40).Select(i => temp[$"from/{i % 3}/{i}"])];
            bench.Jobs.Ready.Wait();
            bench.Disk.StepCount = 0;
            if (round > 0) bench.Disk.CutAt = steps * (round + 4) / 16;
            var job = bench.Run(bench.Jobs.Copy(sources, temp["to"]));
            if (round == 0) { steps = bench.Disk.StepCount; bench.Fine(job); bench.Disk.LosePower(); Assert.Equal(0, bench.Disk.Torn); continue; }   // all of it was waited for
            Assert.True(bench.Disk.IsCut);
            bench.Disk.LosePower();
            torn += bench.Disk.Torn;
            bench.Restart();
            temp.NoLeftovers();
            var was = temp.Tree().Where(f => f.Key.StartsWith("from/") && !f.Key.EndsWith('/')).ToDictionary(f => Path.GetFileName(f.Key), f => f.Value);
            foreach (var (path, content) in temp.Tree().Where(f => f.Key.StartsWith("to/") && !f.Key.EndsWith('/'))) Assert.True(was[Path.GetFileName(path)] == content, $"cut at {bench.Disk.CutAt}: {path} is not whole");
            // Nobody is asked anything, and nothing is missing.
            if (bench.Jobs.Interrupted.Count > 0) bench.Fine(bench.Jobs.Interrupted[0].Continue());
            Assert.Equal(40, temp.Tree().Count(f => f.Key.StartsWith("to/") && !f.Key.EndsWith('/') && was[Path.GetFileName(f.Key)] == f.Value));
            for (int i = 0; bench.Jobs.NextUndo is { } next; i++) { bench.Fine(bench.Jobs.Undo(), _ => Choice.Continue); Assert.True(i < 5, $"round {round}: Undo never ends with {next}\n{bench.Disk.Trail()}"); }
            Assert.DoesNotContain(temp.Tree(), f => f.Key.StartsWith("to/") && f.Key != "to/");
        }
        Assert.True(torn > 20, $"Only {torn}");
    }

    /// <summary>
    /// One job copies something out of the way and puts something else in its place. The first copy is not on the disk yet when its original goes, and
    /// without the original nobody could mend it after a power cut. On a drive without a trash it would be the last one there is.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public void What_a_job_replaces_goes_only_when_its_own_copy_is_on_the_disk(bool hasTrash)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        if (!hasTrash) bench.Drive("to");
        string old = new('o', 5000);
        string copy = hasTrash ? "to/e/x" : "to/d (2)", first = temp.File(hasTrash ? "to/d/e/x" : "to/d", old), second = temp.File("from/d", "new");
        bench.Jobs.Ready.Wait();
        // The power goes away as soon as the work behind the job begins.
        bench.Disk.CutAfter = true;
        bench.Disk.Fault = (_, _) => { if (Thread.CurrentThread.Name == "Files behind") bench.Disk.IsCut = true; return null; };
        bench.Run(bench.Jobs.Copy([hasTrash ? Path.GetDirectoryName(first)! : first, second], temp["to"], new JobOptions(Choice.Replace)), _ => Choice.Replace);
        bench.Disk.Fault = null;
        Assert.Equal((old, "new"), (temp.Text(copy), temp.Text("to/d")));
        bench.Disk.LosePower();
        bench.Restart();
        Assert.Equal((old, "new"), (temp.Text(copy), temp.Text("to/d")));
    }

    /// <summary>What a person does while a copy is still written and checked behind its job. None of it waits, except where a file could get lost.</summary>
    [Fact]
    public async Task The_work_behind_a_copy_is_in_nobodys_way()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string drive = bench.Drive("drive"), a = temp.File("a", new string('a', 9000)), b = temp.File("b", "b");
        var before = bench.Tree();
        var gates = new Dictionary<string, ManualResetEventSlim> { ["flush content"] = new(true), ["read back"] = new(true) };
        using var here = new SemaphoreSlim(0);
        bench.Disk.Fault = (step, _) => { if (gates.TryGetValue(step, out var gate) && !gate.IsSet) { here.Release(); gate.Wait(); } return null; };

        // Taken back while it is checked: the check just ends.
        gates["read back"].Reset();
        var job = bench.Run(bench.Jobs.Copy([a, b], drive), waits: false);
        Assert.Equal((JobState.Done, true, false), (job.State, job.IsChecking, job.Checked.IsCompleted));
        Assert.Equal("b", temp.Text("drive/b"));
        here.Wait();
        bench.Run(bench.Jobs.Undo()!, _ => Choice.Continue, waits: false);
        gates["read back"].Set();
        await job.Checked;
        Assert.Equal((JobState.Done, false), (job.State, job.IsChecking));
        Assert.Equal(before, bench.Tree());

        // Changed by a person meanwhile: it is theirs, also when it is not what was copied.
        gates["read back"].Reset();
        job = bench.Run(bench.Jobs.Copy([a, b], drive), waits: false);
        while (here.CurrentCount > 0) here.Wait();
        File.WriteAllText(temp["drive/a"], "mine"); File.WriteAllText(temp["drive/b"], "mine too");
        gates["read back"].Set();
        await job.Checked;
        Assert.Equal((JobState.Done, "mine", "mine too"), (job.State, temp.Text("drive/a"), temp.Text("drive/b")));
        File.Delete(temp["drive/a"]); File.Delete(temp["drive/b"]);

        // The original goes for good only when the copy is on the disk.
        gates["flush content"].Reset();
        bench.Run(bench.Jobs.Copy([b], drive), waits: false);
        var delete = bench.Jobs.Delete([b], true);
        while (delete.Question == null) Thread.Sleep(1);
        delete.Question!.Answer(Choice.Continue);
        Thread.Sleep(200);
        Assert.True(temp.Has("b") && !delete.IsFinished);
        gates["flush content"].Set();
        bench.Fine(delete);
        Assert.False(temp.Has("b"));

        // A drive that is about to be ejected: written, and not read any more.
        gates["flush content"].Reset();
        job = bench.Run(bench.Jobs.Copy([a], drive), waits: false);
        var free = bench.Jobs.LetGo(drive);
        Thread.Sleep(100);
        Assert.False(free.IsCompleted);
        gates["flush content"].Set();
        await free;
        await job.Checked;
        Assert.Equal(JobState.Done, job.State);
        File.Delete(temp["drive/a"]);

        // Closed in the middle: no question at the next start, and nothing is left of it.
        gates["flush content"].Reset();
        while (here.CurrentCount > 0) here.Wait();
        job = bench.Run(bench.Jobs.Copy([a], drive), waits: false);
        here.Wait();
        var close = bench.Jobs.DisposeAsync().AsTask();
        await Task.Delay(50);
        gates["flush content"].Set();
        await close;
        bench.Restart();
        Assert.Empty(bench.Jobs.Interrupted);
        Assert.Equal(temp.Text("a"), temp.Text("drive/a"));
        Assert.Empty(Directory.GetFiles(temp["_journal"], "*.late").Concat(Directory.GetFiles(temp["_journal"], "*.job")));
        bench.Fine(bench.Jobs.Undo(), _ => Choice.Continue);
        Assert.False(temp.Has("drive/a"));
    }

    /// <summary>What a mail program gave was written into a hidden folder of the target already. It is not copied a second time.</summary>
    [Fact]
    public void What_arrived_only_gets_its_name()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        var when = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        temp.File("to/.x/mail", "mail", when); temp.File("to/.x/taken", "new"); temp.File("to/.x/no", "not this"); temp.File("to/.x/d/in/deep", "deep"); temp.File("to/.x/m/one", "1"); temp.File("to/.x/m/two", "2");
        temp.File("to/taken", "old"); temp.File("to/no", "mine"); temp.File("to/m/one", "old 1");
        var before = bench.Tree();
        var id = Disk.Real.Look(temp["to/.x/mail"])!.Value;
        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        bench.Disk.Fault = (step, path) => { if (step is "open" or "create" or "clone") opened.Enqueue(path); return null; };
        var job = bench.Jobs.Arrive([.. new[] { "mail", "taken", "no", "d", "m" }.Select(n => temp["to/.x/" + n])], temp["to"]);
        bench.Fine(job, q => q.Kind == QuestionKind.FolderExists ? Choice.Merge : Path.GetFileName(q.SourcePath) switch { "taken" => Choice.KeepBoth, "no" => Choice.Skip, _ => Choice.Replace });
        bench.Disk.Fault = null;
        Assert.DoesNotContain(opened, path => path.EndsWith("mail") || path.EndsWith("deep"));   // the others are compared for the question
        Assert.Equal(JobKind.Copy, job.Kind);
        Assert.Equal(4, bench.Asked.Count);
        Assert.True(Disk.Real.Look(temp["to/mail"])!.Value.IsSameFile(id));
        Assert.Equal(("mail", when), (temp.Text("to/mail"), File.GetLastWriteTimeUtc(temp["to/mail"])));
        Assert.Equal(("old", "new", "mine", "deep", "1", "2"), (temp.Text("to/taken"), temp.Text("to/taken (2)"), temp.Text("to/no"), temp.Text("to/d/in/deep"), temp.Text("to/m/one"), temp.Text("to/m/two")));
        Assert.Equal(["no"], temp.Names("to/.x"));   // the caller's
        Directory.Delete(temp["to/.x"], true);
        var after = bench.Tree();

        // Undo takes them away and brings back what was replaced; the hidden folder is not missed. Also after a new start, and there and back.
        bench.Restart();
        Assert.Equal((JobKind.Copy, 4, "mail"), (bench.Jobs.NextUndo!.Kind, bench.Jobs.NextUndo.Count, bench.Jobs.NextUndo.FirstName));
        Assert.Equal(temp["to"], bench.Jobs.NextUndo.Folder);
        for (int i = 0; i < 2; i++)
        {
            bench.Fine(bench.Jobs.Undo());
            Assert.Equal(before.Where(f => !f.Key.Contains("/.x")), bench.Tree());
            bench.Fine(bench.Jobs.Redo());
            Assert.Equal(after, bench.Tree());
        }
        // One that was changed since stays, as with any copy.
        temp.File("to/mail", "with my notes");
        Assert.Equal(ProblemKind.Changed, Assert.Single(bench.Run(bench.Jobs.Undo()!).Problems).Kind);
        Assert.Equal("with my notes", temp.Text("to/mail"));
    }

    [Fact]
    public void What_arrived_on_another_drive_is_copied()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string drive = bench.Drive("drive");
        temp.File("x/a", "A"); temp.File("x/d/b", "B");
        bench.Fine(bench.Jobs.Arrive([temp["x/a"], temp["x/d"]], drive));
        Assert.Equal(("A", "B", "A"), (temp.Text("drive/a"), temp.Text("drive/d/b"), temp.Text("x/a")));
    }

    private static readonly DateTime When = new(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private static byte[] Noise(int size, int seed = 1) { var data = new byte[size]; new Random(seed).NextBytes(data); return data; }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copies_a_tree_exactly(bool otherDrive)
    {
        using var bench = new Bench();
        bench.Disk.RealFlush = true;
        var temp = bench.Temp;
        temp.File("from/a.txt", "hello", When);
        temp.File("from/empty", "");
        temp.File("from/.hidden", "h");
        temp.File("from/deep/er/b.bin", Noise(3_000_000), When.AddDays(1));
        temp.File("from/deep/er/large.bin", Noise(9_000_001), When.AddDays(2));
        temp.Folder("from/nothing in it");
        for (int i = 0; i < 300; i++) temp.File($"from/many/{i}.txt", "number " + i, When.AddMinutes(i));
        File.SetAttributes(temp["from/empty"], FileAttributes.ReadOnly);
        if (OperatingSystem.IsWindows()) File.SetAttributes(temp["from/.hidden"], FileAttributes.Hidden);
        else File.SetUnixFileMode(temp["from/a.txt"], (UnixFileMode)0x1E8);
        Directory.SetLastWriteTimeUtc(temp["from/deep"], When.AddYears(-1));
        Directory.SetLastWriteTimeUtc(temp["from/many"], When.AddYears(-2));
        string to = otherDrive ? bench.Drive("to") : temp.Folder("to");
        var before = temp.Tree("from");
        var job = bench.Fine(bench.Jobs.Copy([temp["from"]], to));
        Assert.Equal(before, temp.Tree("to/from"));
        Assert.Equal(before, temp.Tree("from"));
        foreach (string file in before.Keys)
        {
            var a = Folder.Get(temp["from/" + file.TrimEnd('/')])!.Value; var b = Folder.Get(temp["to/from/" + file.TrimEnd('/')])!.Value;
            Assert.Equal((file, a.ModifiedTicksUtc, a.Flags), (file, b.ModifiedTicksUtc, b.Flags));
            if (OperatingSystem.IsWindows() && !a.IsFolder) Assert.Equal(a.CreatedTicksUtc, b.CreatedTicksUtc);
        }
        if (!OperatingSystem.IsWindows()) Assert.Equal((UnixFileMode)0x1E8, File.GetUnixFileMode(temp["to/from/a.txt"]));
        Assert.Equal([temp["to/from"]], job.Results);
        Assert.Equal(job.Items, job.ItemsDone);
        Assert.Equal(before.Count + 1, job.Items);
        Assert.Equal((job.Bytes, 12_000_001 + 5 + 1 + before.Where(f => f.Key.StartsWith("many/")).Sum(f => (long)f.Value.Length)), (job.BytesDone, job.Bytes));
        temp.NoLeftovers();
        File.SetAttributes(temp["from/empty"], FileAttributes.Normal);
        File.SetAttributes(temp["to/from/empty"], FileAttributes.Normal);
    }

    [Fact]
    public void Keeps_streams_and_the_mark_from_the_internet()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only");
        using var bench = new Bench();
        string file = bench.Temp.File("a.txt", "content", When);
        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
        File.WriteAllBytes(file + ":notes", Noise(200_000));
        File.SetLastWriteTimeUtc(file, When);
        bench.Fine(bench.Jobs.Copy([file], bench.Temp.Folder("to")));
        string copy = bench.Temp["to/a.txt"];
        Assert.Equal("[ZoneTransfer]\r\nZoneId=3", File.ReadAllText(copy + ":Zone.Identifier"));
        Assert.Equal(Noise(200_000), File.ReadAllBytes(copy + ":notes"));
        Assert.Equal(When, File.GetLastWriteTimeUtc(copy));
    }

    [Fact]
    public void Says_so_when_a_drive_cannot_keep_a_stream_and_a_move_leaves_the_original()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only");
        using var bench = new Bench();
        string stick = bench.Drive("stick");
        bench.Disk.Drives[0].NoStreams = true;
        string file = bench.Temp.File("a.txt", "content");
        File.WriteAllText(file + ":notes", "important");
        var job = bench.Run(bench.Jobs.Copy([file], stick));
        Assert.True(Assert.Single(job.Problems) is { Kind: ProblemKind.LostParts, IsNote: true });
        File.Delete(bench.Temp["stick/a.txt"]);
        job = bench.Run(bench.Jobs.Move([file], stick));
        Assert.Equal(ProblemKind.LostParts, Assert.Single(job.Problems).Kind);
        Assert.Equal("important", File.ReadAllText(file + ":notes"));
        Assert.True(bench.Temp.Has("stick/a.txt"));
        // Trying again must not take the copy for the whole.
        bench.Run(job.Retry());
        Assert.Equal("important", File.ReadAllText(file + ":notes"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Files_with_holes_stay_small_and_over_4_GB_work(bool otherDrive)
    {
        if (OperatingSystem.IsMacOS()) Assert.Skip("Holes are made differently there");
        using var bench = new Bench();
        string file = bench.Temp["big.bin"];
        const long size = 5L << 30;
        using (var stream = File.Create(file))
        {
            if (OperatingSystem.IsWindows()) Sparse(stream.SafeFileHandle);
            stream.SetLength(size);
            foreach (long at in new[] { 0L, 3L << 30, size - 10 }) { stream.Position = at; stream.Write("0123456789"u8); }
        }
        string to = otherDrive ? bench.Drive("to") : bench.Temp.Folder("to");
        bench.Fine(bench.Jobs.Copy([file], to));
        string copy = bench.Temp["to/big.bin"];
        Assert.Equal(size, new FileInfo(copy).Length);
        using var back = File.OpenRead(copy);
        byte[] ten = new byte[10];
        foreach (long at in new[] { 0L, 3L << 30, size - 10 }) { back.Position = at; back.ReadExactly(ten); Assert.Equal("0123456789"u8.ToArray(), ten); }
        using var source = Disk.Real.Open(copy);
        Assert.True(source.Data()!.Sum(r => r.Length) < 1 << 20);
    }

    internal static unsafe void Sparse(Microsoft.Win32.SafeHandles.SafeFileHandle file) => Assert.True(Win.DeviceIoControl(file, 0x900C4, null, 0, null, 0, out _, 0));

    [Fact]
    public void Links_are_copied_as_links_and_circles_end()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("outside/precious.txt", "do not touch");
        temp.File("from/a.txt", "a");
        if (!Links.Folder(temp["from/up"], temp["from"]) || !Links.Folder(temp["from/out"], temp["outside"])) Assert.Skip("No links here");
        bench.Fine(bench.Jobs.Copy([temp["from"]], temp.Folder("to")));
        Assert.Equal(["a.txt", "out", "up"], temp.Names("to/from"));
        Assert.True(Folder.Get(temp["to/from/up"])!.Value.IsLink);
        Assert.Equal(Disk.Real.LinkText(temp["from/out"]), Disk.Real.LinkText(temp["to/from/out"]));
        // Deleting for good and moving to another drive take the links, never what they lead to.
        bench.Fine(bench.Jobs.Delete([temp["to/from"]], forever: true), _ => Choice.Continue);
        Assert.Empty(temp.Names("to"));
        bench.Fine(bench.Jobs.Move([temp["from"]], bench.Drive("drive")));
        Assert.False(temp.Has("from"));
        Assert.True(Folder.Get(temp["drive/from/out"])!.Value.IsLink);
        Assert.Equal("do not touch", temp.Text("outside/precious.txt"));
    }

    [Fact]
    public void A_folder_that_is_gone_is_told_as_gone()
    {
        using var bench = new Bench();
        string a = bench.Temp.File("a", "a");
        Assert.Equal(ProblemKind.Gone, Assert.Single(bench.Run(bench.Jobs.Copy([a], bench.Temp["nowhere"])).Problems).Kind);
        Assert.Equal(ProblemKind.Gone, Assert.Single(bench.Run(bench.Jobs.Copy([bench.Temp["none"]], bench.Temp.Root)).Problems).Kind);
        Assert.Equal(ProblemKind.Gone, Assert.Single(bench.Run(bench.Jobs.NewFile(bench.Temp["nowhere"], "x")).Problems).Kind);
        // Undo makes the folder again, when the thing was in it.
        bench.Temp.File("d/x", "x");
        bench.Fine(bench.Jobs.Move([bench.Temp["d/x"]], bench.Temp.Folder("to")));
        Directory.Delete(bench.Temp["d"]);
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal("x", bench.Temp.Text("d/x"));
    }

    [Fact]
    public void A_folder_never_goes_into_itself()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a/b/c.txt", "c");
        foreach (bool move in new[] { false, true })
            foreach (string to in new[] { temp["a"], temp["a/b"], OperatingSystem.IsLinux() ? temp["a/b"] : temp["A/B"] })
            {
                var job = bench.Run(move ? bench.Jobs.Move([temp["a"]], to) : bench.Jobs.Copy([temp["a"]], to));
                Assert.Equal(ProblemKind.IntoItself, Assert.Single(job.Problems).Kind);
            }
        if (Links.Folder(temp["side"], temp["a/b"]))
        {
            Assert.Equal(ProblemKind.IntoItself, Assert.Single(bench.Run(bench.Jobs.Copy([temp["a"]], temp["side"])).Problems).Kind);
            Assert.Equal(ProblemKind.IntoItself, Assert.Single(bench.Run(bench.Jobs.Move([temp["a"]], temp["side"])).Problems).Kind);
        }
        Assert.Equal(["b/", "b/c.txt"], temp.Tree("a").Keys);
    }

    [Fact]
    public void Onto_itself_a_copy_gets_a_new_name_and_a_move_does_nothing()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a.txt", "a"); temp.File("dir/x", "x");
        bench.Fine(bench.Jobs.Copy([temp["a.txt"], temp["dir"]], temp.Root));
        Assert.Equal("a", temp.Text("a (2).txt"));
        Assert.Equal("x", temp.Text("dir (2)/x"));
        var job = bench.Fine(bench.Jobs.Duplicate([temp["a (2).txt"]]));
        Assert.Equal([temp["a (3).txt"]], job.Results);
        var before = bench.Tree();
        bench.Fine(bench.Jobs.Move([temp["a.txt"], temp["dir"]], temp.Root));
        Assert.Equal(before, bench.Tree());
        if (Links.Folder(temp["alias"], temp["dir"]))
        {
            // The same folder under another name.
            bench.Fine(bench.Jobs.Move([temp["dir/x"]], temp["alias"]));
            Assert.Equal("x", temp.Text("dir/x"));
        }
    }

    public static TheoryData<bool, bool> Ways => new() { { false, false }, { false, true }, { true, false }, { true, true } };

    [Theory, MemberData(nameof(Ways))]
    public void Every_answer_to_a_file_that_is_there(bool move, bool otherDrive)
    {
        foreach (var choice in new[] { Choice.Replace, Choice.KeepBoth, Choice.Skip, Choice.ReplaceOlder, Choice.Cancel })
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            string to = otherDrive ? bench.Drive("to") : temp.Folder("to");
            string a = temp.File("from/a.txt", "new", When);
            temp.File("to/a.txt", "old!", choice == Choice.ReplaceOlder ? When.AddDays(1) : When.AddDays(-1));
            var before = bench.Tree();
            var job = move ? bench.Jobs.Move([a], to) : bench.Jobs.Copy([a], to);
            bench.Run(job, _ => choice);
            var question = Assert.Single(bench.Asked);
            Assert.Equal((QuestionKind.Exists, 3L, 4L, false, 0), (question.Kind, question.Source.Size, question.Target!.Value.Size, question.SameContent, question.MoreLikeThis));
            Assert.Equal((a, temp["to/a.txt"]), (question.SourcePath, question.TargetPath));
            Assert.Equal(choice == Choice.Cancel ? JobState.Canceled : JobState.Done, job.State);
            bool replaced = choice == Choice.Replace, both = choice == Choice.KeepBoth;
            Assert.Equal(replaced ? "new" : "old!", temp.Text("to/a.txt"));
            Assert.Equal(both, temp.Has("to/a (2).txt"));
            Assert.Equal(!move || !(replaced || both), temp.Has("from/a.txt"));
            // On a drive without a trash the old one is really gone; else it is in the trash.
            if (replaced && !otherDrive) Assert.Equal("old!", File.ReadAllText(Assert.Single(bench.Trash.List()).Path));
            temp.NoLeftovers();
            if (!replaced || !otherDrive)
            {
                while (bench.Jobs.NextUndo != null) bench.Fine(bench.Jobs.Undo(), _ => Choice.Continue);
                Assert.Equal(before, bench.Tree());
            }
        }
    }

    [Theory, MemberData(nameof(Ways))]
    public void Merging_folders_asks_for_each_file_and_do_it_for_all_works(bool move, bool otherDrive)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string to = otherDrive ? bench.Drive("to") : temp.Folder("to");
        for (int i = 0; i < 5; i++) { temp.File($"from/d/{i}", "new" + i); temp.File($"to/d/{i}", "old" + i); }
        temp.File("from/d/sub/only new", "n"); temp.File("to/d/only old", "o"); temp.File("from/d/x/y", "xy"); temp.File("to/d/x/z", "xz");
        var job = move ? bench.Jobs.Move([temp["from/d"]], to) : bench.Jobs.Copy([temp["from/d"]], to);
        var more = new List<(QuestionKind, int)>();
        bench.Run(job, q => { more.Add((q.Kind, q.MoreLikeThis)); return q.Kind == QuestionKind.FolderExists ? Choice.Merge : Choice.KeepBoth; }, forAll: true);
        Assert.Equal(JobState.Done, job.State);
        Assert.Equal([(QuestionKind.FolderExists, 1), (QuestionKind.Exists, 4)], more);
        Assert.Equal("new3", temp.Text("to/d/3 (2)"));
        Assert.Equal("old3", temp.Text("to/d/3"));
        Assert.Equal("xy", temp.Text("to/d/x/y"));
        Assert.Equal("n", temp.Text("to/d/sub/only new"));
        Assert.Equal(!move, temp.Has("from/d"));
        temp.NoLeftovers();
    }

    [Fact]
    public void Options_answer_in_advance()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/d/a", "new", When); temp.File("from/d/b", "new", When); temp.File("to/d/a", "old", When.AddDays(-1)); temp.File("to/d/b", "newer", When.AddDays(1));
        bench.Fine(bench.Jobs.Copy([temp["from/d"]], temp["to"], new JobOptions(Choice.Skip)));
        Assert.Equal(("old", "newer"), (temp.Text("to/d/a"), temp.Text("to/d/b")));
        bench.Fine(bench.Jobs.Copy([temp["from/d"]], temp["to"], new JobOptions(Choice.ReplaceOlder)));
        Assert.Equal(("new", "newer"), (temp.Text("to/d/a"), temp.Text("to/d/b")));
        bench.Fine(bench.Jobs.Copy([temp["from/d"]], temp["to"], new JobOptions(Choice.Replace)));
        Assert.Equal(("new", "new"), (temp.Text("to/d/a"), temp.Text("to/d/b")));
        bench.Fine(bench.Jobs.Copy([temp["from/d"]], temp["to"], new JobOptions(Choice.KeepBoth)));
        Assert.True(temp.Has("to/d (2)/a"));
    }

    [Fact]
    public void A_file_and_a_folder_with_one_name_never_mix()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/x", "a file"); temp.File("to/x/inside", "in a folder"); temp.File("from2/x/deep", "folder"); temp.File("to2/x", "file");
        // "Replace" in the options was meant for files by files: here it asks all the same.
        bench.Fine(bench.Jobs.Copy([temp["from/x"]], temp["to"], new JobOptions(Choice.Replace)), _ => Choice.KeepBoth);
        Assert.Equal("a file", temp.Text("to/x (2)"));
        bench.Fine(bench.Jobs.Move([temp["from2/x"]], temp["to2"], new JobOptions(Choice.Replace)), _ => Choice.Replace);
        Assert.Equal("folder", temp.Text("to2/x/deep"));
        Assert.Equal(2, bench.Asked.Count);
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal("file", temp.Text("to2/x"));
        Assert.Equal("folder", temp.Text("from2/x/deep"));
    }

    [Fact]
    public void Names_that_differ_only_in_capitals_are_never_merged_silently()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("Needs a source where capitals count");
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/a.txt", "small"); temp.File("from/A.txt", "LARGE");
        // The target pretends not to see capitals; the real one does, so only the question can be tested here.
        bench.Fine(bench.Jobs.Copy([temp["from"]], temp.Folder("to")));
        Assert.Equal(2, temp.Names("to/from").Length);
    }

    [Fact]
    public void In_a_windows_folder_where_capitals_count_the_copy_asks()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only");
        using var bench = new Bench();
        var temp = bench.Temp;
        if (!CaseSensitive(temp.Folder("from"))) Assert.Skip("This Windows cannot switch it on");
        foreach (string name in new[] { "a.txt", "A.txt" }) { using var part = Disk.Real.Create(temp["from/" + name], null, true); part.Write(0, Encoding.ASCII.GetBytes(name)); part.Keep(); }
        Assert.Equal(2, temp.Names("from").Length);
        var job = bench.Run(bench.Jobs.Copy([temp["from"]], temp.Folder("to"), new JobOptions(Choice.Replace)), q => q.Kind == QuestionKind.Exists ? Choice.KeepBoth : Choice.Cancel);
        Assert.Equal(JobState.Done, job.State);
        Assert.Single(bench.Asked);
        Assert.Equal(2, temp.Names("to/from").Length);
        Assert.Equal(["A.txt", "a.txt"], temp.Tree("to/from").Values.Order(StringComparer.Ordinal));
        bench.Fine(bench.Jobs.Undo());
        Assert.Empty(temp.Names("to"));
        bench.Run(bench.Jobs.Move([temp["from"]], bench.Drive("drive")), _ => Choice.Replace);
        Assert.Single(temp.Names("drive/from"));
    }

    private static unsafe bool CaseSensitive(string folder)
    {
        using var file = Win.CreateFile(Paths.Raw(folder), 0x100 | 0x80 | 2 | 4 | 0x40, Win.ShareAll, 0, Win.OpenExisting, Win.BackupSemantics, 0);
        uint on = 1;
        return !file.IsInvalid && Win.SetFileInformationByHandle(file, Win.CaseInfoClass, &on, 4);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Odd_names_and_long_paths_can_be_copied_moved_renamed_and_deleted(bool otherDrive)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string deep = "from/" + string.Join("/", Enumerable.Range(0, 6).Select(i => new string((char)('a' + i), 70)));
        string[] names = OperatingSystem.IsWindows() ? ["dot.", "dot", "space ", "CON", "nul.txt", "\uD83D\uDE00", "\uD800half", "שלום"] : ["dot.", "space ", "line\nbreak", "\uD83D\uDE00", "שלום", "tab\t"];
        foreach (string name in names) temp.File(deep + "/" + name, "is " + name.Length + name[0]);
        temp.Folder(deep + "/folder.");
        var before = temp.Tree("from");
        string to = otherDrive ? bench.Drive("to") : temp.Folder("to");
        bench.Fine(bench.Jobs.Copy([temp["from"]], to));
        Assert.Equal(before, temp.Tree("to/from"));
        bench.Fine(bench.Jobs.Delete([temp["to/from"]], true), _ => Choice.Continue);
        bench.Fine(bench.Jobs.Move([temp["from"]], to));
        Assert.Equal(before, temp.Tree("to/from"));
        Assert.False(temp.Has("from"));
        string odd = Path.Combine(temp["to"], deep.Replace('/', Path.DirectorySeparatorChar)) + Path.DirectorySeparatorChar + "dot.";
        bench.Fine(bench.Jobs.Rename(odd, "plain"));
        bench.Restart();
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(before, temp.Tree("to/from"));
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(before, temp.Tree("from"));
    }

    [Fact]
    public void Read_only_files_can_be_moved_and_deleted()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        foreach (string name in new[] { "a", "b" }) { temp.File("from/" + name, name); File.SetAttributes(temp["from/" + name], FileAttributes.ReadOnly); }
        bench.Fine(bench.Jobs.Move([temp["from"]], bench.Drive("to")));
        Assert.False(temp.Has("from"));
        Assert.Equal(EntryFlags.ReadOnly, Folder.Get(temp["to/from/a"])!.Value.Flags);
        bench.Fine(bench.Jobs.Delete([temp["to/from"]], true), _ => Choice.Continue);
        Assert.Empty(temp.Names("to"));
    }

    [Fact]
    public void Online_only_files_are_not_opened_without_a_yes()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only");
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/here", "here"); temp.File("from/cloud", "in the cloud");
        File.SetAttributes(temp["from/cloud"], FileAttributes.Offline);
        Assert.True((Folder.Get(temp["from/cloud"])!.Value.Flags & EntryFlags.OnlineOnly) != 0);
        bool opened = false;
        bench.Disk.Fault = (step, path) => { if (step == "open" && path.EndsWith("cloud")) opened = true; return null; };
        bench.Run(bench.Jobs.Copy([temp["from"]], temp.Folder("to")), q => { Assert.Equal((QuestionKind.OnlineOnly, 12L), (q.Kind, q.Bytes)); return Choice.Skip; });
        Assert.Equal(["here"], temp.Names("to/from"));
        Assert.False(opened);
        bench.Fine(bench.Jobs.Move([temp["from"]], temp.Folder("inside the drive")));   // a rename needs no download
        Assert.False(opened);
        bench.Fine(bench.Jobs.Copy([temp["inside the drive/from"]], temp.Folder("to2")), _ => Choice.Continue);
        Assert.Equal("in the cloud", temp.Text("to2/from/cloud"));
    }

    [Fact]
    public void Pause_resume_cancel_and_skip()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/1 large", Noise(20 << 20)); temp.File("from/2 large", Noise(20 << 20, 2)); temp.File("from/small", "s");
        bench.Disk.OnRead = (_, _) => Thread.Sleep(5);
        var job = bench.Jobs.Copy([temp["from"]], temp.Folder("to"));
        while (job.BytesDone < 2 << 20) Thread.Sleep(1);
        job.Pause();
        Assert.Equal(JobState.Paused, job.State);
        // What was just read is still written. On a busy computer that takes a while.
        long at;
        do { at = job.BytesDone; Thread.Sleep(300); } while (at != job.BytesDone);
        Assert.True(at < 10 << 20, $"Went on to {at:N0} bytes.");
        job.Resume();
        while (job.BytesDone < 22 << 20) Thread.Sleep(1);
        job.Cancel();
        bench.Run(job);
        Assert.Equal(JobState.Canceled, job.State);
        temp.NoLeftovers();
        Assert.Equal(1, temp.Names("to/from").Count(n => n.Contains("large")));
        bench.Disk.OnRead = null;
        // "Try again" after a cancel does the rest, without a question about what is there already.
        bench.Fine(job.Retry());
        Assert.Equal(temp.Tree("from"), temp.Tree("to/from"));

        bench.Disk.OnRead = (_, _) => Thread.Sleep(5);
        job = bench.Jobs.Copy([temp["from/1 large"], temp["from/small"]], temp.Folder("to2"));
        while (job.BytesDone < 1 << 20) Thread.Sleep(1);
        job.Skip();
        bench.Fine(job);
        Assert.Equal(["small"], temp.Names("to2"));
        temp.NoLeftovers();
    }

    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public void Replace_all_is_not_said_about_what_the_job_itself_has_brought(bool move, bool isTaken)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string stick = bench.Drive("stick");   // has no trash
        var at = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);   // size and date are the same: only the content tells them apart
        temp.File("x/a", "one", at); temp.File("y/a", "two", at);
        if (isTaken) temp.File("stick/a", "old");
        string[] sources = [temp["x/a"], temp["y/a"]];
        var job = move ? bench.Jobs.Move(sources, stick, new JobOptions(Choice.Replace)) : bench.Jobs.Copy(sources, stick, new JobOptions(Choice.Replace));
        bench.Fine(job, _ => Choice.KeepBoth);
        Assert.Equal((QuestionKind.Exists, temp["y/a"]), (Assert.Single(bench.Asked).Kind, bench.Asked.First().SourcePath));
        Assert.Equal(("one", "two"), (temp.Text("stick/a"), temp.Text("stick/a (2)")));
        Assert.Equal(!move, temp.Has("x/a"));

        // Whoever says yes to this very question gets it.
        temp.File("x/a", "one", at); temp.File("y/a", "two", at);
        job = bench.Run(move ? bench.Jobs.Move(sources, stick) : bench.Jobs.Copy(sources, stick), _ => Choice.Replace);
        Assert.Equal("two", temp.Text("stick/a"));
        if (move) Assert.Equal((JobState.DoneWithProblems, "one"), (job.State, temp.Text("x/a")));   // the only one that there is
        temp.NoLeftovers();
    }

    [Fact]
    public void An_original_stays_when_another_file_with_the_same_size_and_date_took_the_place_of_its_copy()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        var at = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        string stick = bench.Drive("stick");
        temp.File("x/a", "one", at); temp.File("x/b", "two", at); temp.File("other", "yes", at);
        int done = 0;
        bench.Disk.Fault = (name, path) =>
        {
            // The names are given, and the folder is about to be flushed: the last moment before the originals go.
            if (name is not ("flush folder" or "settle all") || !temp.Has("stick/a") || Interlocked.Exchange(ref done, 1) == 1) return null;
            File.Delete(temp["stick/a"]);
            File.Move(temp["other"], temp["stick/a"]);
            return null;
        };
        var job = bench.Run(bench.Jobs.Move([temp["x/a"], temp["x/b"]], stick));
        Assert.Equal(1, done);
        Assert.Equal(ProblemKind.Changed, Assert.Single(job.Problems).Kind);
        Assert.Equal(("one", "yes", "two"), (temp.Text("x/a"), temp.Text("stick/a"), temp.Text("stick/b")));
        Assert.False(temp.Has("x/b"));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void What_was_not_finished_when_the_app_was_closed_is_offered_at_the_next_start(bool move)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        for (int i = 0; i < 5; i++) temp.File("one/" + i, Noise(5 << 20));
        temp.File("two/w", "waiting"); temp.File("three/c", "canceled"); temp.File("bin/x", "X");
        string to = move ? bench.Drive("to") : temp.Folder("to");
        var one = temp.Tree("one");
        // On a slow computer the first one would be done before the others are there: it stands still in the middle until the app is being closed.
        using var closing = new ManualResetEventSlim();
        Job? first = null;
        bench.Disk.OnRead = (path, _) => { if (path.Contains("one") && Volatile.Read(ref first)?.BytesDone >= 8 << 20) closing.Wait(TimeSpan.FromSeconds(60)); };
        Job Work(string name) => move ? bench.Jobs.Move([temp[name]], to) : bench.Jobs.Copy([temp[name]], to);
        first = Work("one");
        while (first.BytesDone < 8 << 20) Thread.Sleep(1);
        Assert.False(first.IsFinished);
        var second = Work("two"); var third = Work("three");
        var asks = bench.Jobs.Delete([temp["bin"]], true);
        while (asks.Question == null) Thread.Sleep(1);
        third.Cancel();
        third.Completion.Wait();
        var clock = Fair.Start();
        var end = bench.Jobs.DisposeAsync();
        closing.Set();
        end.AsTask().Wait();
        Assert.InRange(clock.Seconds, 0, 3);
        Assert.All(new[] { first, second, third, asks }, j => Assert.Equal(JobState.Canceled, j.State));
        temp.NoLeftovers();
        bench.Disk.OnRead = null;

        bench.Restart();
        var kind = move ? JobKind.Move : JobKind.Copy;
        Assert.Equal([kind, JobKind.DeleteForever, kind], bench.Jobs.Interrupted.OrderBy(i => i.Sources[0] == temp["two"] ? 2 : i.Kind == JobKind.DeleteForever ? 1 : 0).Select(i => i.Kind));
        Assert.DoesNotContain(bench.Jobs.Interrupted, i => i.Sources.Contains(temp["three"]) || i.HasFinal);
        foreach (var cut in bench.Jobs.Interrupted)
        {
            var asked = bench.Asked.Count;
            bench.Fine(cut.Continue(), q => { Assert.Equal(QuestionKind.DeleteForever, q.Kind); return Choice.Continue; });
            Assert.Equal(cut.Kind == JobKind.DeleteForever ? 1 : 0, bench.Asked.Count - asked);   // nobody had said yes to that
        }
        Assert.Equal(one, temp.Tree("to/one"));
        Assert.Equal("waiting", temp.Text("to/two/w"));
        Assert.False(temp.Has("to/three") || temp.Has("bin"));
        Assert.Equal(!move, temp.Has("one") && temp.Has("two"));
        bench.Restart();
        Assert.Empty(bench.Jobs.Interrupted);
        // One Undo for each, whatever was done before and after.
        bench.Fine(bench.Jobs.Undo()); bench.Fine(bench.Jobs.Undo());
        Assert.Null(bench.Jobs.NextUndo);
        Assert.Equal(one, temp.Tree("one"));
        Assert.Empty(temp.Names("to"));
    }

    [Fact]
    public void Quick_jobs_do_not_wait_behind_a_long_copy_and_long_ones_on_one_drive_do()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("large", Noise(30 << 20)); temp.File("other", Noise(1000)); temp.File("quick", "q");
        using var goOn = new ManualResetEventSlim();
        int reads = 0;
        bench.Disk.OnRead = (path, _) => { if (path.EndsWith("large") && Interlocked.Increment(ref reads) > 3) goOn.Wait(60_000); };
        var slow = bench.Jobs.Copy([temp["large"]], temp.Folder("to"));
        while (slow.BytesDone == 0) Thread.Sleep(1);
        var behind = bench.Jobs.Copy([temp["other"]], temp["to"]);
        bench.Fine(bench.Jobs.Rename(temp["quick"], "quicker"));
        bench.Fine(bench.Jobs.NewFolder(temp.Root, "new"));
        bench.Fine(bench.Jobs.Move([temp["quicker"]], temp["new"]));
        bench.Fine(bench.Jobs.Delete([temp["new"]]));
        Assert.False(slow.IsFinished);
        Assert.Equal(JobState.Waiting, behind.State);
        string a = bench.Drive("a"), b = bench.Drive("b");
        temp.File("a/x", "x");
        bench.Fine(bench.Jobs.Copy([temp["a/x"]], b));   // two other drives
        Assert.False(slow.IsFinished);
        slow.Pause();
        goOn.Set();
        bench.Fine(behind);                               // who pauses lets others by
        slow.Resume();
        bench.Fine(slow);
        Assert.Equal(7, bench.Jobs.All.Count);
        bench.Jobs.ForgetFinished();
        Assert.Empty(bench.Jobs.All);
    }

    [Fact]
    public void Changed_is_told_at_most_ten_times_a_second()
    {
        using var bench = new Bench();
        int told = 0;
        bench.Jobs.Changed += () => Interlocked.Increment(ref told);
        for (int i = 0; i < 200; i++) bench.Temp.File("from/" + i, "x");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bench.Fine(bench.Jobs.Copy([bench.Temp["from"]], bench.Temp.Folder("to")));
        Thread.Sleep(250);
        Assert.InRange(told, 1, clock.ElapsedMilliseconds / 100 + 2);
    }

    [Fact]
    public void New_files_folders_and_links()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        Assert.Equal([temp["New folder"]], bench.Fine(bench.Jobs.NewFolder(temp.Root, "New folder")).Results);
        Assert.Equal([temp["New folder (2)"]], bench.Fine(bench.Jobs.NewFolder(temp.Root, "New folder")).Results);
        bench.Fine(bench.Jobs.NewFile(temp.Root, "a.txt", "content"u8.ToArray()));
        bench.Fine(bench.Jobs.NewFile(temp.Root, "a.txt"));
        Assert.Equal(("content", ""), (temp.Text("a.txt"), temp.Text("a (2).txt")));
        Assert.True((Folder.Get(temp["a.txt"])!.Value.Flags & EntryFlags.Hidden) == 0);
        Assert.Throws<ArgumentException>(() => bench.Jobs.NewFile(temp.Root, "../x"));
        Assert.Throws<ArgumentException>(() => bench.Jobs.Rename(temp["a.txt"], "sub/x"));
        if (OperatingSystem.IsWindows()) Assert.Equal(ProblemKind.NameNotAllowed, Assert.Single(bench.Run(bench.Jobs.NewFile(temp.Root, "a?")).Problems).Kind);
        var link = bench.Fine(bench.Jobs.Link([temp["a.txt"]], temp["New folder"]));
        string made = Assert.Single(link.Results);
        Assert.Equal(OperatingSystem.IsWindows() ? "a.txt.lnk" : "a.txt", Path.GetFileName(made));
        if (!OperatingSystem.IsWindows()) Assert.Equal(temp["a.txt"], new FileInfo(made).LinkTarget);
        else Assert.Contains("a.txt", Encoding.Unicode.GetString(File.ReadAllBytes(made)) + Encoding.Latin1.GetString(File.ReadAllBytes(made)));
        for (int i = 0; i < 5; i++) bench.Fine(bench.Jobs.Undo());
        Assert.Empty(bench.Tree());
        for (int i = 0; i < 5; i++) bench.Fine(bench.Jobs.Redo());
        Assert.Equal("content", temp.Text("a.txt"));
        temp.NoLeftovers();
    }
}
