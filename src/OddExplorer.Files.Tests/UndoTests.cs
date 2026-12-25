namespace OddExplorer.Files.Tests;

public class UndoTests
{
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
        Assert.Equal(new UndoStep(JobKind.Delete, 2, "new"), bench.Jobs.NextUndo);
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
        Assert.Equal(ProblemKind.Gone, Assert.Single(bench.Run(bench.Jobs.Undo()!).Problems).Kind);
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
}
