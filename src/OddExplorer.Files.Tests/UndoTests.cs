namespace OddExplorer.Files.Tests;

public class UndoTests
{
    private static IReadOnlyList<TrashedItem> InTrash(Bench bench, params string[] names) => [.. names.Select(n => bench.Trash.List().Single(t => t.From == bench.Temp[n]))];

    [Fact]
    public void Things_are_put_back_from_the_trash_and_go_there_again()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("d/a", "A"); temp.File("d/e/b", "B"); temp.File("c", "C"); temp.File("x", "X");
        var first = bench.Tree();
        bench.Fine(bench.Jobs.Delete([temp["d/a"]]));
        bench.Fine(bench.Jobs.Delete([temp["d"], temp["c"]]));
        temp.File("c", "another");
        var changed = bench.Tree();
        // What was in the folder comes last in the list, and still finds its folder.
        var job = bench.Fine(bench.Jobs.Restore([.. InTrash(bench, "d/a", "d", "c")]));
        Assert.Equal(JobKind.Restore, job.Kind);
        Assert.Equal([temp["c (2)"], temp["d"], temp["d/a"]], job.Results.Order());
        Assert.Equal(("A", "B", "C", "another"), (temp.Text("d/a"), temp.Text("d/e/b"), temp.Text("c (2)"), temp.Text("c")));
        Assert.Equal((JobKind.Restore, 3), (bench.Jobs.NextUndo!.Kind, bench.Jobs.NextUndo.Count));
        bench.Restart();
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(changed, bench.Tree());
        Assert.Equal(3, bench.Trash.List().Count);
        bench.Restart();
        bench.Fine(bench.Jobs.Redo());
        Assert.Equal("C", temp.Text("c (2)"));
        bench.Fine(bench.Jobs.Undo());
        // The deletions below it know where their things are now.
        File.Delete(temp["c"]);
        bench.Fine(bench.Jobs.Undo());
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(first, bench.Tree());
        Assert.Null(bench.Jobs.NextUndo);
        bench.Fine(bench.Jobs.Redo());
        bench.Fine(bench.Jobs.Redo());
        Assert.Equal(["x"], bench.Tree().Keys);
    }

    [Fact]
    public void A_deletion_whose_things_were_put_back_needs_no_undo_any_more()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a", "A"); temp.File("b", "B"); temp.File("c", "C");
        bench.Fine(bench.Jobs.Rename(temp["c"], "d"));
        bench.Fine(bench.Jobs.Delete([temp["a"], temp["b"]]));
        bench.Fine(bench.Jobs.Restore(InTrash(bench, "a")));
        File.WriteAllText(temp["a"], "changed since");
        // Putting back cannot be undone any more, and says why.
        var job = bench.Run(bench.Jobs.Undo()!);
        Assert.Equal(ProblemKind.Changed, Assert.Single(job.Problems).Kind);
        Assert.Equal("changed since", temp.Text("a"));
        // The deletion brings back only what is still in the trash, and has nothing to say about the other.
        Assert.Equal(JobKind.Delete, bench.Jobs.NextUndo!.Kind);
        bench.Restart();
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(("changed since", "B"), (temp.Text("a"), temp.Text("b")));

        // And when nothing is left to do in it, it goes.
        bench.Fine(bench.Jobs.Delete([temp["b"]]));
        bench.Fine(bench.Jobs.Restore(InTrash(bench, "b")));
        File.WriteAllText(temp["b"], "changed too");
        bench.Run(bench.Jobs.Undo()!);
        Assert.Equal(JobKind.Rename, bench.Jobs.NextUndo!.Kind);
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal("C", temp.Text("c"));
    }

    [Fact]
    public void The_same_name_may_go_to_the_trash_and_come_back_twice()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a", "A");
        for (int i = 0; i < 2; i++)
        {
            bench.Fine(bench.Jobs.Delete([temp["a"]]));
            bench.Fine(bench.Jobs.Restore(InTrash(bench, "a")));
        }
        for (int i = 0; i < 4; i++) { bench.Fine(bench.Jobs.Undo()); Assert.Equal(i % 2 == 1, temp.Has("a")); }
        Assert.Null(bench.Jobs.NextUndo);
        for (int i = 0; i < 4; i++) { bench.Fine(bench.Jobs.Redo()); Assert.Equal(i % 2 == 1, temp.Has("a")); }
        Assert.Equal("A", temp.Text("a"));
    }

    [Fact]
    public void Putting_back_says_what_it_cannot_do()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a", "A"); temp.File("b", "B"); temp.File("c", "C");
        bench.Trash.Put(temp["a"]);   // by another program, so that no step knows it
        bench.Fine(bench.Jobs.Delete([temp["b"], temp["c"]]));
        var items = InTrash(bench, "a", "b", "c");
        bench.Trash.Remove(items[1]);
        var job = bench.Run(bench.Jobs.Restore([items[0] with { From = null }, items[1], items[2]]));
        Assert.Equal(JobState.DoneWithProblems, job.State);
        Assert.Equal([ProblemKind.NotInTrash, ProblemKind.PlaceUnknown], job.Problems.Select(p => p.Kind).Order());
        Assert.Equal("C", temp.Text("c"));
        Assert.Equal([temp["c"]], job.Results);
        Assert.True(File.Exists(items[0].Path));
    }

    [Fact]
    public void Undo_after_the_trash_was_emptied()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("x", "X"); temp.File("a", "A"); temp.File("b", "B"); temp.File("new/r", "new"); temp.File("to/r", "old");
        bench.Fine(bench.Jobs.Rename(temp["x"], "y"));
        bench.Fine(bench.Jobs.Copy([temp["new/r"]], temp["to"], new JobOptions(Choice.Replace)));
        bench.Fine(bench.Jobs.Delete([temp["a"], temp["b"]]));
        bench.Trash.Remove(InTrash(bench, "a")[0]);
        // One is gone for good; that is no reason to keep the other one in the trash.
        var job = bench.Run(bench.Jobs.Undo()!);
        var problem = Assert.Single(job.Problems);
        Assert.Equal((ProblemKind.NotInTrash, temp["a"]), (problem.Kind, problem.Path));
        Assert.Equal("B", temp.Text("b"));
        bench.Trash.Empty();
        // The old file cannot come back, so the new one stays. The next Undo is about the step before it.
        job = bench.Run(bench.Jobs.Undo()!);
        Assert.Equal((ProblemKind.NotInTrash, temp["to/r"]), (job.Problems[0].Kind, job.Problems[0].Path));
        Assert.Equal("new", temp.Text("to/r"));
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal("X", temp.Text("x"));
        Assert.Null(bench.Jobs.NextUndo);
    }

    [Fact]
    public void Another_file_that_got_the_same_name_in_the_trash_is_not_taken_for_the_old_one()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("a", "A", new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)); temp.File("d/a", "other", new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        bench.Fine(bench.Jobs.Delete([temp["a"]]));
        bench.Trash.Empty();
        var other = bench.Trash.Put(temp["d/a"])!;   // by another program
        var job = bench.Run(bench.Jobs.Undo()!);
        Assert.Equal(ProblemKind.NotInTrash, Assert.Single(job.Problems).Kind);
        Assert.False(temp.Has("a"));
        Assert.True(File.Exists(other.Path));
    }

    [Fact]
    public void Undo_of_a_cut_deletion_for_good_does_not_touch_older_work()
    {
        for (int cut = 1; cut < 60; cut++)
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            temp.File("x", "X"); temp.File("a", "A"); temp.File("d/b", "B"); temp.File("d/c", "C");
            bench.Fine(bench.Jobs.Copy([temp["x"]], temp.Folder("to")));
            bench.Disk.StepCount = 0; bench.Disk.CutAt = cut;
            bench.Run(bench.Jobs.Delete([temp["a"], temp["d"]], true), _ => Choice.Continue);
            if (!bench.Disk.IsCut) return;
            bench.Restart();
            bool isGone = !temp.Has("a") || !temp.Has("d/b") || !temp.Has("d/c");
            // The last steps only put the diary away: then it had finished, and all of it is gone.
            bool hadFinished = bench.Jobs.Interrupted.Count == 0 && !temp.Has("a") && !temp.Has("d");
            if (isGone && !hadFinished) Assert.True(Assert.Single(bench.Jobs.Interrupted).HasFinal);
            foreach (var one in bench.Jobs.Interrupted) Assert.Null(one.Undo());
            Assert.Empty(bench.Jobs.Interrupted);
            Assert.Equal("X", temp.Text("to/x"));
            Assert.Equal(JobKind.Copy, bench.Jobs.NextUndo!.Kind);
            bench.Fine(bench.Jobs.Undo());
            Assert.False(temp.Has("to/x"));
        }
        Assert.Fail("It never came to the end");
    }

    [Theory, InlineData("duplicate"), InlineData("keep both"), InlineData("file")]
    public void A_cut_copy_with_a_new_name_goes_on_under_that_name(string what)
    {
        for (int cut = 1; cut < 120; cut += 2)
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            for (int i = 0; i < 4; i++) temp.File("d/" + i, "content " + i);
            temp.File("d/e/f", "F"); temp.File("a", "A"); temp.File("b", "B"); temp.File("to/d/old", "old"); temp.File("to/a", "old a");
            bench.Jobs.Ready.Wait();
            bench.Disk.StepCount = 0; bench.Disk.CutAt = cut;
            bench.Run(what switch
            {
                "duplicate" => bench.Jobs.Duplicate([temp["d"]]),
                "file" => bench.Jobs.Copy([temp["a"], temp["b"]], temp["to"], new JobOptions(Choice.KeepBoth)),
                _ => bench.Jobs.Copy([temp["d"]], temp["to"], new JobOptions(Choice.KeepBoth)),
            });
            if (!bench.Disk.IsCut) return;
            bench.Restart();
            if (bench.Jobs.Interrupted.Count == 0) continue;
            bench.Run(bench.Jobs.Interrupted[0].Continue(), _ => Choice.KeepBoth);
            if (what == "file") { Assert.Equal(["a", "a (2)", "b", "d"], temp.Names("to")); Assert.Equal("A", temp.Text("to/a (2)")); }
            else
            {
                string folder = what == "duplicate" ? "" : "to/";
                Assert.Equal(temp.Tree("d"), temp.Tree(folder + "d (2)"));
                Assert.False(temp.Has(folder + "d (3)"));
            }
            for (int i = 0; bench.Jobs.NextUndo != null; i++) { Assert.True(i < 3); bench.Fine(bench.Jobs.Undo()); }
            Assert.Equal(["a", "d"], temp.Names("to"));
            Assert.False(temp.Has("d (2)"));
            temp.NoLeftovers();
        }
        Assert.Fail("It never came to the end");
    }

    /// <summary>A trash that does not tell where things were, as on a Mac.</summary>
    private sealed class SilentTrash(ITrash trash) : ITrash
    {
        public TrashedItem? Put(string path) => trash.Put(path);
        public void Restore(TrashedItem item, string to) => trash.Restore(item, to);
        public IReadOnlyList<TrashedItem> List() => [.. trash.List().Select(t => t with { From = null, DeletedUtc = DateTime.MinValue })];
        public void Remove(TrashedItem item) => trash.Remove(item);
        public void Empty() => trash.Empty();
        public bool Works(string path) => trash.Works(path);
    }

    [Fact]
    public void The_steps_for_undo_know_where_things_in_the_trash_were()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        var trash = new SilentTrash(bench.Trash);
        var options = new FileJobsOptions { JournalFolder = temp["_other"], Trash = trash, Disk = bench.Disk };
        temp.File("d/a", "A"); temp.File("b", "B");
        var jobs = new FileJobs(options);
        bench.Fine(jobs.Delete([temp["d/a"]]));
        jobs.DisposeAsync().AsTask().Wait();
        trash.Put(temp["b"]);   // by another program
        jobs = new FileJobs(options);
        jobs.Ready.Wait();
        var all = jobs.InTrash().OrderBy(t => t.Entry.Name).ToList();
        Assert.Equal([temp["d/a"], null], all.Select(t => t.From));
        Assert.True(all[0].DeletedUtc > DateTime.UtcNow.AddMinutes(-5));
        // Also with what ITrash itself says.
        var job = bench.Run(jobs.Restore(trash.List()));
        Assert.Equal(ProblemKind.PlaceUnknown, Assert.Single(job.Problems).Kind);
        Assert.Equal("A", temp.Text("d/a"));
        jobs.DisposeAsync().AsTask().Wait();
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Going_on_does_not_take_a_new_file_that_has_an_old_name(bool forever)
    {
        for (int cut = 1; cut < 60; cut++)
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            bench.Jobs.Ready.Wait();
            temp.File("a", "A"); temp.File("b", "B");
            bench.Disk.StepCount = 0; bench.Disk.CutAt = cut;
            bench.Run(bench.Jobs.Delete([temp["a"], temp["b"]], forever), _ => Choice.Continue);
            bench.Restart();
            bool between = !temp.Has("a") && temp.Has("b") && bench.Jobs.Interrupted.Count > 0;
            if (between)
            {
                temp.File("a", "somebody made a new one");
                bench.Run(bench.Jobs.Interrupted[0].Continue(), _ => Choice.Continue);
                Assert.Equal("somebody made a new one", temp.Text("a"));
                Assert.False(temp.Has("b"));
                return;
            }
        }
        Assert.Fail("It never stopped between the two");
    }

    [Fact]
    public void Undo_and_redo_of_everything_also_after_a_restart()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string drive = bench.Drive("drive");
        temp.File("a.txt", "a"); temp.File("b.txt", "b"); temp.File("dir/x.txt", "x"); temp.File("dir/sub/y.txt", "y"); temp.File("into/b.txt", "old b"); temp.File("into/dir/z.txt", "z");
        var states = new List<SortedDictionary<string, string>> { bench.Tree() };
        void Do(Func<Job> work, Func<Question, Choice>? answer = null) { bench.Fine(work(), answer); states.Add(bench.Tree()); Assert.NotEqual(states[^2], states[^1]); }
        Choice Yes(Question q) => q.Kind == QuestionKind.FolderExists ? Choice.Merge : Choice.Replace;
        Do(() => bench.Jobs.Copy([temp["a.txt"], temp["dir"]], temp.Folder("copies")));
        states[0] = bench.Tree(); states[0].Keys.Where(k => k.StartsWith("copies/") && k != "copies/").ToList().ForEach(k => states[0].Remove(k));
        Do(() => bench.Jobs.Move([temp["b.txt"], temp["dir"]], temp["into"]), Yes);                 // replaces b.txt, merges dir
        Do(() => bench.Jobs.Rename(temp["a.txt"], "A.TXT"));
        Do(() => bench.Jobs.RenameMany([(temp["into/dir/x.txt"], "z.txt"), (temp["into/dir/z.txt"], "x.txt")]));
        Do(() => bench.Jobs.Move([temp["into"]], drive));                                            // to another drive
        Do(() => bench.Jobs.NewFolder(temp.Root, "new"));
        Do(() => bench.Jobs.Copy([temp["drive/into/b.txt"]], temp["new"]));
        Do(() => bench.Jobs.Delete([temp["new"], temp["copies"]]));
        for (int round = 0; round < 2; round++)
        {
            for (int i = states.Count - 2; i >= 0; i--)
            {
                if (i % 2 == round) bench.Restart();
                bench.Fine(bench.Jobs.Undo());
                Assert.Equal(states[i], bench.Tree());
            }
            Assert.Null(bench.Jobs.NextUndo);
            Assert.Null(bench.Jobs.Undo());
            for (int i = 1; i < states.Count; i++)
            {
                if (i % 2 == round) bench.Restart();
                bench.Fine(bench.Jobs.Redo());
                Assert.Equal(states[i], bench.Tree());
            }
            Assert.Null(bench.Jobs.NextRedo);
        }
        Assert.True(bench.Jobs.NextUndo is { Kind: JobKind.Delete, Count: 2, FirstName: "new", Folder: not null }, $"{bench.Jobs.NextUndo}");
        temp.NoLeftovers();
    }

    [Fact]
    public void A_copy_that_was_changed_since_is_not_taken_back()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("from/a", "a"); temp.File("from/b", "b");
        bench.Fine(bench.Jobs.Copy([temp["from"]], temp.Folder("to")));
        temp.File("to/from/new work", "hours of it");
        var before = bench.Tree();
        var job = bench.Run(bench.Jobs.Undo()!);
        Assert.Equal((JobState.DoneWithProblems, ProblemKind.Changed), (job.State, Assert.Single(job.Problems).Kind));
        Assert.Equal(before, bench.Tree());
        Assert.Null(bench.Jobs.NextUndo);   // it will never be safe again, so it does not stand in the way

        bench.Fine(bench.Jobs.Copy([temp["from/a"]], temp["to"]));
        temp.File("to/a", "longer now");
        Assert.Equal(ProblemKind.Changed, Assert.Single(bench.Run(bench.Jobs.Undo()!).Problems).Kind);
        Assert.Equal("longer now", temp.Text("to/a"));
        // What the system drops into a folder is no change of the person.
        bench.Fine(bench.Jobs.Copy([temp["from"]], temp.Folder("to2")));
        temp.File("to2/from/Thumbs.db", "x");
        bench.Fine(bench.Jobs.Undo());
        Assert.False(temp.Has("to2/from"));
    }

    [Fact]
    public void Taking_a_move_back_asks_when_something_is_in_the_way()
    {
        foreach (var choice in new[] { Choice.KeepBoth, Choice.Skip, Choice.Replace })
        {
            using var bench = new Bench();
            var temp = bench.Temp;
            temp.File("a", "mine");
            bench.Fine(bench.Jobs.Move([temp["a"]], temp.Folder("to")));
            temp.File("a", "another");
            bench.Fine(bench.Jobs.Undo(), q => { Assert.Equal(QuestionKind.Exists, q.Kind); return choice; });
            Assert.Equal(choice == Choice.Replace ? "mine" : "another", temp.Text("a"));
            if (choice == Choice.KeepBoth) Assert.Equal("mine", temp.Text("a (2)"));
            if (choice == Choice.Skip) Assert.Equal("mine", temp.Text("to/a"));
            if (choice == Choice.Replace) Assert.Equal("another", File.ReadAllText(Assert.Single(bench.Trash.List()).Path));
        }
    }

    [Fact]
    public void New_work_ends_redo_and_fifty_steps_are_kept()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        for (int i = 0; i < 55; i++) bench.Fine(bench.Jobs.NewFolder(temp.Root, "n" + i));
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal("n54", bench.Jobs.NextRedo!.FirstName);
        bench.Fine(bench.Jobs.NewFolder(temp.Root, "other"));
        Assert.Null(bench.Jobs.NextRedo);
        bench.Restart();
        int steps = 0;
        while (bench.Jobs.Undo() is { } job) { bench.Fine(job); steps++; }
        Assert.Equal(50, steps);
        Assert.Equal(5, temp.Names().Count(n => n.StartsWith('n')));
    }

    [Fact]
    public void Renames_many_with_swaps_circles_chains_and_capitals()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        for (int i = 0; i < 400; i++) temp.File($"chain/{i:000}", i.ToString());
        bench.Fine(bench.Jobs.RenameMany([.. Enumerable.Range(0, 400).Select(i => (temp[$"chain/{i:000}"], $"{i + 1:000}"))]));
        for (int i = 0; i < 400; i++) Assert.Equal(i.ToString(), temp.Text($"chain/{i + 1:000}"));
        bench.Fine(bench.Jobs.RenameMany([.. Enumerable.Range(1, 400).Select(i => (temp[$"chain/{i:000}"], $"{i % 400 + 1:000}"))]));   // one large circle
        for (int i = 1; i <= 400; i++) Assert.Equal((i - 1).ToString(), temp.Text($"chain/{i % 400 + 1:000}"));
        bench.Fine(bench.Jobs.Undo());
        for (int i = 0; i < 400; i++) Assert.Equal(i.ToString(), temp.Text($"chain/{i + 1:000}"));
        temp.File("x/a", "a"); temp.File("x/b", "b"); temp.File("x/c.txt", "c"); temp.File("x/d", "d");
        bench.Fine(bench.Jobs.RenameMany([(temp["x/a"], "b"), (temp["x/b"], "a"), (temp["x/c.txt"], "C.TXT")]));
        Assert.Equal(("b", "a"), (temp.Text("x/a"), temp.Text("x/b")));
        Assert.Contains("C.TXT", temp.Names("x"));
        // One name is taken: that one stays, with all that wait for it; nothing hides under a strange name.
        var job = bench.Run(bench.Jobs.RenameMany([(temp["x/a"], "d"), (temp["x/b"], "a")]));
        Assert.Equal(2, job.Problems.Count(p => p.Kind == ProblemKind.Exists));
        Assert.Equal(("b", "a", "d"), (temp.Text("x/a"), temp.Text("x/b"), temp.Text("x/d")));
        // A folder and what is in it.
        temp.File("f/g", "g");
        bench.Fine(bench.Jobs.RenameMany([(temp["f"], "F2"), (temp["f/g"], "h")]));
        Assert.Equal("g", temp.Text("F2/h"));
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal("g", temp.Text("f/g"));
        temp.NoLeftovers();
    }

    [Fact]
    public void Undo_on_a_drive_without_a_trash_asks_before_it_deletes()
    {
        using var bench = new Bench();
        string drive = bench.Drive("drive");
        string a = bench.Temp.File("a", "a");
        bench.Fine(bench.Jobs.Copy([a], drive));
        var job = bench.Run(bench.Jobs.Undo()!, q => { Assert.Equal(QuestionKind.CannotTrash, q.Kind); return Choice.Skip; });
        Assert.True(bench.Temp.Has("drive/a"));
        // An empty trash means that a deletion cannot be taken back, and it says so.
        bench.Fine(bench.Jobs.Delete([a]));
        bench.Trash.Empty();
        var gone = bench.Run(bench.Jobs.Undo()!);
        Assert.Equal(ProblemKind.NotInTrash, Assert.Single(gone.Problems).Kind);
        Assert.Null(gone.TakenBack);
    }

    [Fact]
    public void A_replaced_file_on_a_drive_without_a_trash_is_told_as_final()
    {
        using var bench = new Bench();
        string drive = bench.Drive("drive");
        string a = bench.Temp.File("a", "new"), b = bench.Temp.File("b", "b");
        bench.Temp.File("drive/a", "old");
        bench.Fine(bench.Jobs.Copy([a, b], drive), _ => Choice.Replace);
        var job = bench.Run(bench.Jobs.Undo()!, _ => Choice.Continue);
        Assert.Contains(job.Problems, p => p.Kind == ProblemKind.CannotTrash && p.IsNote);
        Assert.False(bench.Temp.Has("drive/b"));
    }

    /// <summary>"No" to a part of an Undo, or a name that is taken: what was not taken back can still be, later and after a restart.</summary>
    [Theory, InlineData("delete"), InlineData("move"), InlineData("other drive"), InlineData("other drive, folder"), InlineData("rename"), InlineData("copy without trash")]
    public void What_an_undo_left_out_can_still_be_undone(string what)
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string drive = bench.Drive("drive");
        temp.File("d/a", "old a"); temp.File("d/b", "old b"); temp.Folder("to");
        string[] both = [temp["d/a"], temp["d/b"]];
        bench.Fine(what switch
        {
            "delete" => bench.Jobs.Delete(both),
            "move" => bench.Jobs.Move(both, temp["to"]),
            "other drive" => bench.Jobs.Move(both, drive),
            "other drive, folder" => bench.Jobs.Move([temp["d"]], drive),
            "rename" => bench.Jobs.RenameMany([(both[0], "x"), (both[1], "y")]),
            _ => bench.Jobs.Copy(both, drive),
        });
        string clash = "";
        if (what != "copy without trash") temp.File(clash = "d/a", "new a");
        Choice No(Question q) => q.Kind == QuestionKind.FolderExists ? Choice.Merge : Choice.Skip;

        // Nobody can answer a question: nothing of "a" may be touched, and it is not forgotten.
        for (int i = 0; i < 3; i++)
        {
            var step = bench.Jobs.NextUndo;
            var job = bench.Run(bench.Jobs.Undo()!, No);
            // The first time "b" came back, after that nothing did.
            Assert.Equal(i == 0 && clash != "" ? step : null, job.TakenBack);
            if (clash != "") Assert.Equal(("new a", "old b"), (temp.Text("d/a"), temp.Text("d/b"))); else Assert.Equal(["a", "b"], temp.Names("drive"));
            if (i == 1) bench.Restart();
            Assert.NotNull(bench.Jobs.NextUndo);
        }
        if (clash != "") File.Delete(temp[clash]);
        var offered = bench.Jobs.NextUndo;
        var last = bench.Fine(bench.Jobs.Undo(), q => { Assert.Equal(QuestionKind.CannotTrash, q.Kind); return Choice.Continue; });
        Assert.Equal(offered, last.TakenBack);
        Assert.Equal(("old a", "old b"), (temp.Text("d/a"), temp.Text("d/b")));
        Assert.Empty(temp.Names("drive"));
        Assert.Null(bench.Jobs.NextUndo);
        Assert.Empty(bench.Trash.List());
        temp.NoLeftovers();
    }

    /// <summary>Who answers without a person has to know when "replace" would cost something else than the old file.</summary>
    [Fact]
    public void A_question_says_whether_the_name_is_ours_and_whether_the_kinds_differ()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        Question Ask(Job job) { Question? asked = null; bench.Run(job, q => { asked = q; return Choice.Skip; }); Assert.NotNull(asked); return asked; }
        void Is(Question q, QuestionKind kind, bool ours, bool differ) => Assert.Equal((kind, ours, differ), (q.Kind, q.IsOurs, q.KindsDiffer));
        temp.File("one/a", "1"); temp.File("two/a", "2"); temp.File("three/f/x", "3"); temp.File("four/f/x", "4"); temp.File("five/f", "a file");
        temp.File("to/a", "old"); temp.File("to/f/x", "old"); temp.Folder("empty"); temp.Folder("empty2");
        Is(Ask(bench.Jobs.Copy([temp["one/a"]], temp["to"])), QuestionKind.Exists, false, false);
        Is(Ask(bench.Jobs.Copy([temp["three/f"]], temp["to"])), QuestionKind.FolderExists, false, false);
        Is(Ask(bench.Jobs.Copy([temp["one/a"], temp["two/a"]], temp["empty"])), QuestionKind.Exists, true, false);
        Is(Ask(bench.Jobs.Copy([temp["three/f"], temp["four/f"]], temp["empty"])), QuestionKind.FolderExists, true, false);
        Is(Ask(bench.Jobs.Copy([temp["five/f"]], temp["to"])), QuestionKind.Exists, false, true);
        Is(Ask(bench.Jobs.Copy([temp["three/f"], temp["five/f"]], temp["empty2"])), QuestionKind.Exists, true, true);
        temp.File("to2/f", "a file");
        Is(Ask(bench.Jobs.Move([temp["three/f"]], temp["to2"])), QuestionKind.Exists, false, true);
        temp.Folder("to3");
        if (Links.Folder(temp["to3/f"], temp["to"]))
        {
            Is(Ask(bench.Jobs.Copy([temp["three/f"]], temp["to3"])), QuestionKind.Exists, false, true);
            Is(Ask(bench.Jobs.Copy([temp["five/f"]], temp["to3"])), QuestionKind.Exists, false, true);
            Is(Ask(bench.Jobs.Copy([temp["to3/f"]], temp["to"])), QuestionKind.Exists, false, true);
            Is(Ask(bench.Jobs.Copy([temp["to3/f"]], temp["to2"])), QuestionKind.Exists, false, true);
        }
        // In Undo, and in both directions.
        bench.Fine(bench.Jobs.Delete([temp["one/a"]]));
        temp.Folder("one/a");
        Is(Ask(bench.Jobs.Undo()!), QuestionKind.Exists, false, true);
    }
}
