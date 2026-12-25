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
        void Fine(Job? job) { Assert.True(job!.Completion.Wait(60_000)); Assert.True(job.State == JobState.Done, $"{job.Kind}: {job.State} {job.Question} {string.Join("; ", job.Problems)}"); }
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
}
