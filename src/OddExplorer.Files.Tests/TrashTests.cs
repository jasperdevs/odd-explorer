using System.Diagnostics;
using System.Text;

namespace OddExplorer.Files.Tests;

public class TrashTests
{
    [Fact]
    public void Things_go_to_the_trash_and_come_back()
    {
        using var temp = new Temp();
        Round(new FreedesktopTrash(Disk.Real, temp["trash"], true), temp, false);
        Assert.Empty(temp.Names("trash/files"));
        Assert.Empty(temp.Names("trash/info"));
    }

    [Fact]
    public void The_notes_are_as_the_specification_wants_them()
    {
        using var temp = new Temp();
        var trash = new FreedesktopTrash(Disk.Real, temp["trash"], true);
        string file = temp.File("odd % ü name.txt");
        var item = trash.Put(file)!;
        string[] note = File.ReadAllLines(temp["trash/info/odd % ü name.txt.trashinfo"]);
        Assert.Equal("[Trash Info]", note[0]);
        Assert.StartsWith("Path=", note[1]);
        Assert.Contains("odd%20%25%20%C3%BC%20name.txt", note[1]);
        Assert.Matches(@"^DeletionDate=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d$", note[2]);
        Assert.Equal(file, FreedesktopTrash.Decode(FreedesktopTrash.Encode(file)));
        Assert.Equal(file, Assert.Single(trash.List()).From);
        // The trash itself never goes into the trash.
        Assert.False(trash.Works(temp["trash"]));
        Assert.False(trash.Works(item.Path));
        Assert.False(trash.Works(temp.Root));
    }

    [Fact]
    public void Reads_the_notes_of_the_recycle_bin()
    {
        var when = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        byte[] Note(long version, string path)
        {
            byte[] text = Encoding.Unicode.GetBytes(path + "\0");
            byte[] all = [.. BitConverter.GetBytes(version), .. BitConverter.GetBytes(1234L), .. BitConverter.GetBytes(when.ToFileTimeUtc()), .. version == 2 ? BitConverter.GetBytes(path.Length + 1) : [], .. text];
            if (version == 1) Array.Resize(ref all, 544);
            return all;
        }
        foreach (long version in new[] { 1L, 2L }) Assert.Equal((@"C:\Some\שלום.txt", when, 1234L), RecycleBin.ReadNote(Note(version, @"C:\Some\שלום.txt")));
        Assert.Null(RecycleBin.ReadNote([]));
        Assert.Null(RecycleBin.ReadNote(new byte[100]));
        Assert.Null(RecycleBin.ReadNote(Note(2, "x")[..20]));
    }

    [Fact]
    public void The_shell_never_gets_a_name_that_it_would_change()
    {
        foreach (string good in new[] { @"C:\a\b.txt", @"C:\.git", @"C:\a b\c d", @"C:\COM\console.txt" }) Assert.True(RecycleBin.IsPlain(good), good);
        foreach (string bad in new[] { @"C:\", @"C:\a.", @"C:\a \b", @"C:\ a", @"C:\nul", @"C:\x\com1.txt", @"\\server\share\x", @"C:\" + new string('a', 250) }) Assert.False(RecycleBin.IsPlain(bad), bad);
    }

    /// <summary>The real one of this computer: only where nobody lives, on GitHub Actions.</summary>
    [Fact]
    public void The_real_trash_of_the_system()
    {
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_TRASH") != "1") Assert.Skip("Only with ODDEXPLORER_TEST_TRASH=1, never on a computer that somebody uses");
        using var temp = AtHome();
        Round(Trash.System, temp, OperatingSystem.IsMacOS());
        Assert.False(Trash.System.Works(OperatingSystem.IsWindows() ? @"C:\" : "/"));
        if (OperatingSystem.IsWindows()) Assert.False(Trash.System.Works(temp.File("odd.")));

        // And with jobs: delete, replace, undo, redo.
        var jobs = new FileJobs(new FileJobsOptions { JournalFolder = temp["journal"] });
        void Fine(Job? job) { Assert.True(Fair.Wait(job!.Completion, 60)); Assert.True(job.State == JobState.Done, $"{job.Kind}: {job.State} {job.Question} {string.Join("; ", job.Problems)}"); }
        temp.File("a", "new a"); temp.File("to/a", "old a"); temp.File("d/x/y", "y");
        Fine(jobs.Copy([temp["a"]], temp["to"], new JobOptions(Choice.Replace)));
        Fine(jobs.Delete([temp["d"], temp["a"]]));
        Assert.False(temp.Has("d") || temp.Has("a"));
        Fine(jobs.Undo());
        Fine(jobs.Redo());
        Fine(jobs.Undo());
        Fine(jobs.Undo());
        Assert.Equal(("new a", "old a", "y"), (temp.Text("a"), temp.Text("to/a"), temp.Text("d/x/y")));
        Fine(jobs.Redo());
        Assert.Equal("new a", temp.Text("to/a"));

        // Put back by hand, taken back, and the old deletion still works after it.
        temp.File("p/q", "q"); temp.File("p/r", "r");
        Fine(jobs.Delete([temp["p/q"], temp["p/r"]]));
        if (!OperatingSystem.IsMacOS())   // there nobody may look into the trash without being asked
        {
            var mine = Trash.System.List().Where(t => t.From == temp["p/q"]).ToList();
            Directory.Delete(temp["p"]);
            var back = jobs.Restore([Assert.Single(mine)]);
            Fine(back);
            Assert.Equal(("q", temp["p/q"]), (temp.Text("p/q"), Assert.Single(back.Results)));
            Fine(jobs.Undo());
            Assert.False(temp.Has("p/q"));
        }
        Fine(jobs.Undo());
        Assert.Equal(("q", "r"), (temp.Text("p/q"), temp.Text("p/r")));
        jobs.DisposeAsync().AsTask().Wait();
    }

    /// <summary>
    /// Many small files, as when 2,000 are copied and that is undone. The shell gets them together, and still each one is known by itself: one that is
    /// in use is told alone, and what was taken away before "Cancel" comes back.
    /// </summary>
    [Fact]
    public void The_real_trash_takes_many_at_once()
    {
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_TEST_TRASH") != "1") Assert.Skip("Only with ODDEXPLORER_TEST_TRASH=1, never on a computer that somebody uses");
        int count = OperatingSystem.IsMacOS() ? 200 : 2000;
        using var temp = AtHome();
        var jobs = new FileJobs(new FileJobsOptions { JournalFolder = temp["journal"] });
        jobs.Ready.Wait();
        Job Run(string what, Job? job)
        {
            var clock = Stopwatch.StartNew();
            Assert.True(Fair.Wait(job!.Completion, 200), $"{what}: {job.State} {job.Question}");
            TestContext.Current.TestOutputHelper!.WriteLine($"{count:N0} files, {what}: {clock.Elapsed.TotalSeconds:0.0} s");
            return job;
        }
        void Fine(string what, Job? job) { Run(what, job); Assert.True(job!.State == JobState.Done, $"{what}: {string.Join("; ", job.Problems.Take(5))}"); }
        for (int i = 0; i < count; i++) temp.File($"from/{i}", "text " + i);
        string[] all = [.. temp.Names("from").Select(n => temp["from/" + n])];
        temp.Folder("to");
        Fine("copied", jobs.Copy(all, temp["to"]));
        var since = Stopwatch.StartNew();
        Fine("copy undone", jobs.Undo());
        if (OperatingSystem.IsWindows()) Assert.True(since.Elapsed.TotalSeconds < 30, $"{since.Elapsed.TotalSeconds:0} s");
        Assert.Empty(temp.Names("to"));
        Fine("copied again", jobs.Redo());
        Assert.Equal(temp.Tree("from"), temp.Tree("to"));

        if (OperatingSystem.IsWindows())
        {
            Job delete;
            using (new FileStream(temp["to/700"], FileMode.Open, FileAccess.Read, FileShare.None)) delete = Run("deleted, but one", jobs.Delete([.. all.Select(f => temp["to/" + Path.GetFileName(f)])]));
            Assert.Equal((temp["to/700"], ProblemKind.Locked), (Assert.Single(delete.Problems).Path, delete.Problems[0].Kind));
            Assert.Equal(["700"], temp.Names("to"));
        }
        else Fine("deleted", jobs.Delete([.. all.Select(f => temp["to/" + Path.GetFileName(f)])]));
        Fine("deletion undone", jobs.Undo());
        Assert.Equal(temp.Tree("from"), temp.Tree("to"));

        var cut = jobs.Delete([.. all.Select(f => temp["to/" + Path.GetFileName(f)])]);
        while (cut.ItemsDone < count / 10 && !cut.IsFinished) Thread.Sleep(1);
        cut.Cancel();
        Run("canceled", cut);
        Assert.Equal(JobState.Canceled, cut.State);
        Assert.InRange(temp.Names("to").Length, 1, count - 1);
        Fine("what was deleted before that, undone", jobs.Undo());
        Assert.Equal(temp.Tree("from"), temp.Tree("to"));
        jobs.DisposeAsync().AsTask().Wait();
    }

    /// <summary>Gives the same as the shell of Windows does: one that does not go stops the others for a moment, and is left alone.</summary>
    private sealed class Together(ITrash trash) : ITrash
    {
        public readonly List<string> Alone = [];
        public readonly HashSet<string> Refuses = [];
        public TrashedItem? Put(string path) { Alone.Add(Path.GetFileName(path)); return Refuses.Contains(Path.GetFileName(path)) ? null : trash.Put(path); }
        public void PutAll(IReadOnlyList<string> paths, Func<int, bool> ready, Action<int, TrashedItem> went)
        {
            for (int n = 0; n < paths.Count; n++)
                if (ready(n) && !Refuses.Contains(Path.GetFileName(paths[n])) && trash.Put(paths[n]) is { } item) went(n, item);
        }
        public void Restore(TrashedItem item, string to) => trash.Restore(item, to);
        public IReadOnlyList<TrashedItem> List() => trash.List();
        public void Remove(TrashedItem item) => trash.Remove(item);
        public void Empty() => trash.Empty();
        public bool Works(string path) => trash.Works(path);
    }

    [Fact]
    public void Many_go_together_and_only_the_others_are_asked_about()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        var trash = new Together(bench.Trash);
        var jobs = new FileJobs(new FileJobsOptions { JournalFolder = temp["_journal"], Trash = trash, Disk = bench.Disk });
        for (int i = 0; i < 10; i++) temp.File($"from/{i}", "text " + i);
        string[] all = [.. Enumerable.Range(0, 10).Select(i => temp[$"from/{i}"])];
        temp.Folder("to");

        // Undo of a copy: one of the ten was changed since, so nothing goes at all.
        bench.Fine(jobs.Copy(all, temp["to"]));
        var before = temp.Tree("to");
        temp.File("to/7", "my own work");
        Assert.Equal(temp["to/7"], Assert.Single(bench.Run(jobs.Undo()!).Problems, p => p.Kind == ProblemKind.Changed).Path);
        Assert.Equal(10, temp.Names("to").Length);
        Directory.Delete(temp["to"], true); temp.Folder("to");

        bench.Fine(jobs.Copy(all, temp["to"]));
        bench.Fine(jobs.Undo());
        Assert.Empty(temp.Names("to"));
        Assert.Empty(trash.Alone);
        bench.Fine(jobs.Redo());
        Assert.Equal(before, temp.Tree("to"));

        // One is changed in the very moment in which the others go.
        bool changed = false;
        bench.Disk.Fault = (step, path) => { if (step == "rename" && !changed && Path.GetFileName(path) == "9") { changed = true; File.WriteAllText(temp["to/4"], "my own work"); } return null; };
        var undo = bench.Run(jobs.Undo()!);
        bench.Disk.Fault = null;
        Assert.True(changed);
        Assert.Equal((temp["to/4"], ProblemKind.Changed), (Assert.Single(undo.Problems).Path, undo.Problems[0].Kind));
        Assert.Equal(["4"], temp.Names("to"));
        Assert.Equal("my own work", temp.Text("to/4"));

        // Delete: one is refused and somebody is asked, for that one alone.
        trash.Refuses.Add("3");
        bench.Fine(jobs.Delete(all), q => { Assert.Equal((QuestionKind.CannotTrash, all[3], 0), (q.Kind, q.SourcePath, q.MoreLikeThis)); return Choice.Skip; });
        Assert.Equal(["3"], trash.Alone);
        Assert.Equal(["3"], temp.Names("from"));
        bench.Fine(jobs.Undo());
        Assert.Equal(10, temp.Names("from").Length);

        // Canceled in the middle: what went is known, and what did not is left to do.
        trash.Refuses.Clear();
        Job? cut = null;
        using var known = new ManualResetEventSlim();
        bench.Disk.Fault = (step, path) => { if (step == "rename" && Path.GetFileName(path) == "5" && path.Contains("from")) { known.Wait(); cut!.Cancel(); } return null; };
        cut = jobs.Delete(all);
        known.Set();
        bench.Run(cut);
        bench.Disk.Fault = null;
        Assert.Equal(JobState.Canceled, cut.State);
        Assert.Equal(["6", "7", "8", "9"], temp.Names("from"));
        bench.Fine(cut.Retry());
        Assert.Empty(temp.Names("from"));
        bench.Fine(jobs.Undo());
        bench.Fine(jobs.Undo());
        Assert.Equal("text 5", temp.Text("from/5"));
        Assert.Equal(10, temp.Names("from").Length);
        jobs.DisposeAsync().AsTask().Wait();
    }

    /// <summary>The temp folder can be on another drive, or be left out by the system.</summary>
    private static Temp AtHome() => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "oddexplorer-trash-test"));

    private static void Round(ITrash trash, Temp temp, bool cannotLook)
    {
        var when = new DateTime(2022, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        temp.File("same.txt", "one", when); temp.File("d/same.txt", "two"); temp.File("folder [1]/sub/ü 'x' & y.txt", "three"); temp.File("read only", "four"); temp.File(".hidden", "five");
        File.SetAttributes(temp["read only"], FileAttributes.ReadOnly);
        var tree = temp.Tree();
        string[] names = ["same.txt", "d/same.txt", "folder [1]", "read only", ".hidden"];
        var items = new List<TrashedItem>();
        foreach (string name in names)
        {
            Assert.True(trash.Works(temp[name]), name);
            var item = trash.Put(temp[name]);
            Assert.True(item != null, name);
            Assert.False(temp.Has(name));
            Assert.Equal((temp[name], Path.GetFileName(temp[name])), (item!.From, item.Entry.Name));
            Assert.NotNull(Disk.Real.Look(item.Path));
            items.Add(item);
        }
        if (!cannotLook)
        {
            var list = trash.List();
            foreach (string name in names)
            {
                var found = Assert.Single(list, t => t.From == temp[name]);
                Assert.InRange(found.DeletedUtc, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));
                Assert.Equal(items.Single(i => i.From == temp[name]).Path, found.Path, ignoreCase: true);
            }
        }
        // Never over something that is there by now.
        temp.File("same.txt", "somebody else's");
        Assert.Throws<DiskException>(() => trash.Restore(items[0], temp["same.txt"]));
        Assert.Equal("somebody else's", temp.Text("same.txt"));
        File.Delete(temp["same.txt"]);
        for (int i = 0; i < names.Length; i++) trash.Restore(items[i], temp[names[i]]);
        var back = temp.Tree();
        foreach (var (name, content) in tree) Assert.Equal(content, back[name]);
        Assert.Equal(when, File.GetLastWriteTimeUtc(temp["same.txt"]));
        Assert.Equal(EntryFlags.ReadOnly, Folder.Get(temp["read only"])!.Value.Flags);
        if (!cannotLook) Assert.DoesNotContain(trash.List(), t => names.Any(n => t.From == temp[n]));
        // For good.
        var last = trash.Put(temp["folder [1]"])!;
        trash.Remove(last);
        Assert.Null(Disk.Real.Look(last.Path));
        Assert.Equal(ProblemKind.Gone, Assert.Throws<DiskException>(() => trash.Put(temp["nothing"])).Kind);
    }

    /// <summary>A stick that somebody has prepared. Its own trash is there, and what its notes say is not to be trusted.</summary>
    [Fact]
    public void A_note_on_another_drive_never_leads_out_of_it()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string stick = bench.Drive("stick"), mine = "stick/.Trash-" + Me;
        temp.File("home/autostart/there", "x"); temp.Folder("stick/in"); temp.Folder(mine + "/info");
        void Note(string name, string path) { temp.File($"{mine}/files/{name}", "evil"); temp.File($"{mine}/info/{name}.trashinfo", $"[Trash Info]\nPath={path}\nDeletionDate=2024-01-02T03:04:05\n"); }
        string outside = FreedesktopTrash.Encode(temp["home/autostart"].Replace(Paths.Separator, '/'));
        Note("good", "in/good%20name"); Note("new", "gone/deep/new");
        Note("absolute", outside + "/absolute"); Note("slash", "/" + outside + "/slash"); Note("dots", "in/../../home/autostart/dots"); Note("empty", "");
        bool links = Links.Folder(temp["stick/link"], temp["home/autostart"]);
        if (links) { Note("link", "link/link"); Note("deep", "link/a/b/deep"); Links.Folder(temp["stick/inside"], temp["stick/in"]); Note("inside", "inside/fine"); }

        var trash = new FreedesktopTrash(bench.Disk, temp["_trash"], false, [stick], Me);
        var list = trash.List().ToDictionary(t => Path.GetFileName(t.Path), t => t.From);
        Assert.Equal(links ? 9 : 6, list.Count);
        Assert.Equal(temp["stick/in/good name"], list["good"]);
        Assert.Equal(temp["stick/gone/deep/new"], list["new"]);
        foreach (string bad in new[] { "absolute", "slash", "dots", "empty", "link", "deep" }) if (list.ContainsKey(bad)) Assert.True(list[bad] == null, $"{bad}: {list[bad]}");
        if (links) Assert.Equal(temp["stick/inside/fine"], list["inside"]);

        // And with a job: the honest ones come back, the others say that nobody knows where to.
        bench.Jobs.DisposeAsync().AsTask().Wait();
        bench.Trash = trash;
        bench.Jobs = bench.Open();
        var job = bench.Run(bench.Jobs.Restore(trash.List()));
        Assert.All(job.Problems, p => Assert.Equal(ProblemKind.PlaceUnknown, p.Kind));
        Assert.Equal(links ? 6 : 4, job.Problems.Count);
        Assert.Equal("evil", temp.Text("stick/gone/deep/new"));
        Assert.Equal(["there"], temp.Names("home/autostart"));
    }

    [Fact]
    public void The_trash_of_another_drive_is_only_used_when_it_is_really_ours()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string stick = bench.Drive("stick");
        FreedesktopTrash For(uint user) => new(bench.Disk, temp["_trash"], false, [stick], user);
        // New: made for us, and it works both ways.
        string file = temp.File("stick/d/a b", "text");
        var item = For(Me).Put(file)!;
        Assert.Equal(temp[$"stick/.Trash-{Me}/files/a b"], item.Path);
        Assert.Equal(file, Assert.Single(For(Me).List()).From);

        // The folder of somebody else, with our number on it.
        Directory.Move(temp[$"stick/.Trash-{Me}"], temp[$"stick/.Trash-{Me + 1}"]);
        Assert.Empty(For(Me + 1).List());
        temp.File("stick/c");
        Assert.False(For(Me + 1).Works(temp["stick/c"]));
        Assert.Null(For(Me + 1).Put(temp["stick/c"]));
        Assert.True(temp.Has("stick/c"));

        // A link in its place, or inside it: emptying the trash would empty the documents.
        temp.File("documents/precious", "mine"); temp.File("other/files/precious", "mine"); temp.Folder("other/info");
        if (!Links.Folder(temp[$"stick/.Trash-{Me}"], temp["other"])) return;
        Assert.Empty(For(Me).List());
        Assert.Null(For(Me).Put(temp["stick/c"]));
        For(Me).Empty();
        Assert.Equal("mine", temp.Text("other/files/precious"));
        Directory.Delete(temp[$"stick/.Trash-{Me}"]);
        temp.Folder($"stick/.Trash-{Me}/info");
        Links.Folder(temp[$"stick/.Trash-{Me}/files"], temp["documents"]);
        Assert.Empty(For(Me).List());
        Assert.Null(For(Me).Put(temp["stick/c"]));
        For(Me).Empty();
        Assert.Equal("mine", temp.Text("documents/precious"));
    }

    /// <summary>".Trash" of all users: only a real folder with the sticky bit, and in it only a real one of our own.</summary>
    [Fact]
    public void The_trash_that_all_users_share()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Not on Windows"); return; }
        using var bench = new Bench();
        var temp = bench.Temp;
        string stick = bench.Drive("stick");
        var trash = new FreedesktopTrash(bench.Disk, temp["_trash"], false, [stick], Me);
        string Put(string name) => trash.Put(temp.File("stick/" + name))!.Path;
        string shared = temp.Folder("stick/.Trash");
        Assert.Equal(temp[$"stick/.Trash-{Me}/files/a"], Put("a"));   // no sticky bit
        File.SetUnixFileMode(shared, (UnixFileMode)0x3FF);
        Assert.Equal(temp[$"stick/.Trash/{Me}/files/b"], Put("b"));
        Assert.Equal(2, trash.List().Count);
        Directory.Delete(temp[$"stick/.Trash/{Me}"], true);
        temp.File("documents/files/precious", "mine");
        Directory.CreateSymbolicLink(temp[$"stick/.Trash/{Me}"], temp["documents"]);
        Assert.Equal(temp[$"stick/.Trash-{Me}/files/c"], Put("c"));
        Assert.Equal(2, trash.List().Count);
        trash.Empty();
        Assert.Equal("mine", temp.Text("documents/files/precious"));
    }

    /// <summary>Windows does not tell us an owner in this way: there it is 0.</summary>
    private static uint Me => OperatingSystem.IsWindows() ? 0 : Libc.getuid();
}
