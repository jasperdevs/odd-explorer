namespace OddExplorer.Files.Tests;

/// <summary>How a job ends: what Cancel leaves, what was counted, and what is said while the system still works.</summary>
public class EndTests
{
    /// <summary>A job says that it is over, and hands over what is still to do right after that. The app can be closed in between: nothing breaks, and the diary stays for the next start.</summary>
    [Fact]
    public void A_job_may_hand_over_its_end_while_the_app_is_closed()
    {
        using var bench = new Bench();
        bench.Jobs.Ready.Wait();
        for (int round = 0; round < 100; round++)
        {
            using var behind = new Behind(bench.Jobs);
            using var begin = new Barrier(3);
            var jobs = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                begin.SignalAndWait();
                for (int i = 0; i < 300; i++) { var late = new Late(null, null); behind.TakeInHand(late, [("a", "b")]); behind.Add(late, i % 2 == 0); }
            })).ToArray();
            begin.SignalAndWait();
            Thread.SpinWait(round * 200);
            behind.Dispose();
            Task.WaitAll(jobs);
        }
        // One that comes after that.
        bench.Temp.File("a", "text"); bench.Temp.Folder("to");
        var closed = new Behind(bench.Jobs);
        closed.Dispose();
        var job = bench.Run(bench.Jobs.Copy([bench.Temp["a"]], bench.Temp["to"]));
        var journal = new Journal(bench.Temp["_journal"], JobKind.Copy, JobKind.Copy, false, [new Item(bench.Temp["a"], bench.Temp["to"])], null);
        string diary = journal.Path;
        closed.Add(new Late(job, journal), true);
        Assert.True(File.Exists(diary));
        using (new FileStream(diary, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }   // nobody holds it any more
        Assert.False(job.IsChecking);
        File.Delete(diary);
    }

    /// <summary>The question about "x" comes before anything was copied, though the folders are made already.</summary>
    [Fact]
    public void Cancel_leaves_no_empty_folder_that_the_job_has_made()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/F/1", "1"); temp.File("from/F/G/H/2", "2"); temp.Folder("from/E"); temp.Folder("to/M/old"); temp.File("from/M/N/3", "3"); temp.File("from/x", "new"); temp.File("to/x", "old");
        var job = bench.Run(bench.Jobs.Copy([temp["from/E"], temp["from/F"], temp["from/M"], temp["from/x"]], temp["to"]), q => q.Kind == QuestionKind.FolderExists ? Choice.Merge : Choice.Cancel);
        Assert.Equal(JobState.Canceled, job.State);
        // E is empty at home too, so it is done.
        Assert.Equal(["to/", "to/E/", "to/M/", "to/M/old/", "to/x"], temp.Tree().Keys.Where(k => k.StartsWith("to")).Order(StringComparer.Ordinal));
        Assert.Equal("old", temp.Text("to/x"));
        Assert.Equal((1, 1), (job.DoneCount, job.DoneFolders));
        // The rest can still be done, and all of it be taken back.
        bench.Fine(job.Retry(), q => q.Kind == QuestionKind.FolderExists ? Choice.Merge : Choice.KeepBoth);
        Assert.Equal(("1", "2", "3"), (temp.Text("to/F/1"), temp.Text("to/F/G/H/2"), temp.Text("to/M/N/3")));
        while (bench.Jobs.NextUndo != null) bench.Fine(bench.Jobs.Undo());
        Assert.Equal(["to/", "to/M/", "to/M/old/", "to/x"], temp.Tree().Keys.Where(k => k.StartsWith("to")).Order(StringComparer.Ordinal));
    }

    /// <summary>Somebody puts something into the new folder while the question is open. It stays, and so does the folder.</summary>
    [Fact]
    public void Cancel_leaves_a_new_folder_that_somebody_uses()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/F/G/1", "1"); temp.File("from/x", "new"); temp.File("to/x", "old");
        var job = bench.Run(bench.Jobs.Copy([temp["from/F"], temp["from/x"]], temp["to"]), _ => { temp.File("to/F/mine", "mine"); return Choice.Cancel; });
        Assert.Equal(JobState.Canceled, job.State);
        Assert.Equal(["to/", "to/F/", "to/F/mine", "to/x"], temp.Tree().Keys.Where(k => k.StartsWith("to")).Order(StringComparer.Ordinal));
        Assert.Equal("mine", temp.Text("to/F/mine"));
    }

    [Theory, InlineData("copy"), InlineData("move"), InlineData("drive"), InlineData("delete"), InlineData("for good"), InlineData("rename")]
    public void The_job_and_its_undo_count_the_same(string what)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string drive = bench.Drive("drive");
        for (int i = 0; i < 4; i++) temp.File($"from/{i}", $"{i}");
        temp.File("from/d/a", "a"); temp.File("from/d/e/b", "b"); temp.Folder("from/f"); temp.File("from/m/new", "m"); temp.File("to/m/old", "o"); temp.File("drive/m/old", "o");
        foreach (string to in new[] { "to", "drive" }) { temp.File($"{to}/0", "taken"); temp.File($"{to}/1", "taken"); }
        string[] all = [.. new[] { "0", "1", "2", "3", "d", "f", "m" }.Select(n => temp["from/" + n])];
        var job = what switch
        {
            "copy" => bench.Jobs.Copy(all, temp["to"]),
            "move" => bench.Jobs.Move(all, temp["to"]),
            "drive" => bench.Jobs.Move(all, drive),
            "delete" => bench.Jobs.Delete(all),
            "for good" => bench.Jobs.Delete(all, true),
            _ => bench.Jobs.RenameMany([.. all.Select(p => (p, "x" + Path.GetFileName(p)))]),
        };
        // Two of the seven are left out.
        bench.Run(job, q => q.Kind == QuestionKind.FolderExists ? Choice.Merge : q.Kind == QuestionKind.Exists ? Choice.Skip : Choice.Continue);
        Assert.Equal(JobState.Done, job.State);
        bool asks = what is "copy" or "move" or "drive";
        var (count, folders, first) = (asks ? 5 : 7, 3, asks ? "2" : "0");
        Assert.Equal((count, folders), (job.DoneCount, job.DoneFolders));
        if (what == "for good") return;
        for (int i = 0; i < 2; i++)
        {
            // Another app reads it from the file.
            if (i == 1) bench.Restart();
            var step = bench.Jobs.NextUndo!;
            Assert.Equal((count, folders, first), (step.Count, step.Folders, step.FirstName));
            var undo = bench.Run(bench.Jobs.Undo()!, _ => Choice.Merge);
            Assert.Equal((count, folders), (undo.DoneCount, undo.DoneFolders));
            Assert.Equal((count, folders), (undo.TakenBack!.Count, undo.TakenBack.Folders));
            Assert.Equal((count, folders), (bench.Jobs.NextRedo!.Count, bench.Jobs.NextRedo.Folders));
            bench.Run(bench.Jobs.Redo()!, _ => Choice.Merge);
        }
    }

    /// <summary>One file fails: it is not among what was done.</summary>
    [Fact]
    public void What_failed_is_not_counted()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string[] all = [temp.File("from/0", "0"), temp.File("from/1", "1"), temp.File("from/2", "2")];
        temp.Folder("to");
        bench.Disk.Fault = (step, path) => step == "open" && path == all[0] ? new DiskException(ProblemKind.NoAccess, 5, path) : null;
        var job = bench.Run(bench.Jobs.Copy(all, temp["to"]));
        Assert.Equal((JobState.DoneWithProblems, 2, 0), (job.State, job.DoneCount, job.DoneFolders));
        Assert.Equal((2, "1"), (bench.Jobs.NextUndo!.Count, bench.Jobs.NextUndo.FirstName));
    }

    /// <summary>A large file that replaces another one has to be on the disk first. That is not all left for the end, where nobody could cancel it, and it is said.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_large_file_says_what_it_still_does_and_can_be_canceled(bool replaces)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        byte[] data = new byte[150 << 20];
        Array.Fill(data, (byte)7);
        // From another drive: one that can clone would have nothing to write.
        bench.Drive("from");
        temp.File("from/large", data);
        temp.Folder("to");
        if (replaces) temp.File("to/large", "old");
        string? cancelAt = null;
        int portions = 0;
        Job? job = null;
        var said = new System.Collections.Concurrent.ConcurrentDictionary<string, JobState>();
        bench.Disk.Fault = (step, path) =>
        {
            if (Thread.CurrentThread.Name == "Files behind" || !path.Contains("large")) return null;
            SpinWait.SpinUntil(() => job != null);   // on a quick computer the copy is done before the test has the job in its hand
            if (step == "write out") Interlocked.Increment(ref portions);
            if (step is "copy look" or "settle" && path.Contains("oddexplorer-part")) said[step] = job.State;
            if (step == cancelAt) { job.Cancel(); Assert.True(job.IsStopping); }
            return null;
        };
        Job Start() { job = null; return job = bench.Jobs.Copy([temp["from/large"]], temp["to"], new JobOptions(Choice.Replace)); }
        bench.Fine(Start());
        if (replaces) { Assert.Equal(JobState.Finishing, said["settle"]); Assert.InRange(portions, 1, 3); }
        else { Assert.Equal(0, portions); if (said.ContainsKey("copy look")) Assert.Equal(JobState.Finishing, said["copy look"]); }
        if (!replaces) return;
        cancelAt = "write out";
        bench.Run(Start());
        Assert.Equal((JobState.Canceled, false), (job!.State, job.IsStopping));
        Assert.Equal(data.Length, new FileInfo(temp["to/large"]).Length);
        temp.NoLeftovers();
    }
}
