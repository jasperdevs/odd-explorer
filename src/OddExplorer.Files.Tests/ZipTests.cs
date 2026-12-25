using System.IO.Compression;
using System.Text;

namespace OddExplorer.Files.Tests;

public class ZipTests
{
    private static readonly DateTime When = new(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    /// <summary>A zip as another program would write it.</summary>
    private static string Make(Temp temp, string path, params (string Name, string Text)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(temp[path])!);
        using var archive = new ZipArchive(File.Create(temp[path]), ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            var entry = archive.CreateEntry(name);
            entry.LastWriteTime = When.ToLocalTime();
            using var to = entry.Open();
            to.Write(Encoding.UTF8.GetBytes(text));
        }
        return temp[path];
    }

    private static SortedDictionary<string, string> Read(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries) using (var reader = new StreamReader(entry.Open())) all.Add(entry.FullName, reader.ReadToEnd());
        return all;
    }

    [Fact]
    public void Packs_and_unpacks_the_same()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("x/notes.txt", new string('n', 300_000), When); temp.File("x/d/in/ü שלום.txt", "deep"); temp.File("x/d/empty file", ""); temp.Folder("x/d/empty"); temp.File("x/photo.jpg", new string('p', 5000)); temp.File("y/notes.txt", "another one");
        var large = new byte[(3 << 20) + 17];
        new Random(1).NextBytes(large);
        temp.File("x/large.bin", large);
        var before = bench.Tree();
        var pack = bench.Jobs.Compress([temp["x/notes.txt"], temp["x/d"], temp["x/photo.jpg"], temp["x/large.bin"], temp["y/notes.txt"]], temp["x"], "all.zip");
        bench.Fine(pack);
        Assert.Equal([temp["x/all.zip"]], pack.Results);
        Assert.Equal((JobKind.Compress, pack.Bytes, pack.Items), (pack.Kind, pack.BytesDone, pack.ItemsDone));
        Assert.True(new FileInfo(temp["x/all.zip"]).Length < large.Length + 20_000);
        Assert.Equal(["d/", "d/empty file", "d/empty/", "d/in/", "d/in/ü שלום.txt", "large.bin", "notes (2).txt", "notes.txt", "photo.jpg"], Read(temp["x/all.zip"]).Keys);

        // Into a folder of its own, because there is more than one thing in it. And twice.
        var unpack = bench.Jobs.Extract([temp["x/all.zip"]]);
        bench.Fine(unpack);
        Assert.Equal([temp["x/all"]], unpack.Results);
        Assert.Equal((JobKind.Extract, unpack.Bytes, unpack.Items), (unpack.Kind, unpack.BytesDone, unpack.ItemsDone));
        Assert.Equal(temp.Tree("x/d"), temp.Tree("x/all/d"));
        Assert.Equal("another one", temp.Text("x/all/notes (2).txt"));
        Assert.Equal(large, File.ReadAllBytes(temp["x/all/large.bin"]));
        Assert.Equal(When, File.GetLastWriteTimeUtc(temp["x/all/notes.txt"]), TimeSpan.FromSeconds(2));
        bench.Fine(bench.Jobs.Extract([temp["x/all.zip"]], temp.Folder("else")));
        bench.Fine(bench.Jobs.Extract([temp["x/all.zip"]]));
        Assert.True(temp.Has("x/all (2)/d/empty"));
        Assert.Empty(bench.Asked);
        temp.NoLeftovers();

        // A taken name.
        bench.Fine(bench.Jobs.Compress([temp["x/d"]], temp["x"], "all.zip"));
        Assert.True(temp.Has("x/all (2).zip"));

        bench.Restart();
        for (int i = 0; i < 5; i++) bench.Fine(bench.Jobs.Undo());
        Directory.Delete(temp["else"]);
        Assert.Equal(before, bench.Tree());
        for (int i = 0; i < 2; i++) bench.Fine(bench.Jobs.Redo());
        Assert.Equal(temp.Tree("x/d"), temp.Tree("x/all/d"));
    }

    [Fact]
    public void One_thing_in_it_gets_no_folder_around_it()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        Make(temp, "a/one.zip", ("letter.txt", "dear"), ("__MACOSX/._letter.txt", "junk"));
        Make(temp, "a/two.zip", ("project/a", "A"), ("project/b/c", "C"));
        Make(temp, "a/three.v1.zip", ("a", "A"), ("b", "B"));
        temp.File("a/letter.txt", "mine");
        bench.Fine(bench.Jobs.Extract([temp["a/one.zip"], temp["a/two.zip"], temp["a/three.v1.zip"]]));
        Assert.Equal(["letter (2).txt", "letter.txt", "one.zip", "project", "three.v1", "three.v1.zip", "two.zip"], temp.Names("a"));
        Assert.Equal(("dear", "mine", "C", "B"), (temp.Text("a/letter (2).txt"), temp.Text("a/letter.txt"), temp.Text("a/project/b/c"), temp.Text("a/three.v1/b")));
    }

    [Fact]
    public void Nothing_in_it_leads_out_of_the_folder()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        Make(temp, "a/b/bad.zip", ("../../out", "evil"), ("/absolute", "1"), (@"..\..\out2", "evil"), (@"C:\Windows\x", "2"), ("good/../../out3", "evil"), ("in/./fine", "3"), (@"old\way", "4"));
        var job = bench.Run(bench.Jobs.Extract([temp["a/b/bad.zip"]]));
        Assert.Equal(3, job.Problems.Count);
        Assert.All(job.Problems, p => Assert.Equal(ProblemKind.NameNotAllowed, p.Kind));
        Assert.Equal(["bad", "bad.zip"], temp.Names("a/b"));
        Assert.Equal(["b"], temp.Names("a"));
        Assert.Equal(("1", "3", "4"), (temp.Text("a/b/bad/absolute"), temp.Text("a/b/bad/in/fine"), temp.Text("a/b/bad/old/way")));
        Assert.Equal("2", temp.Text(OperatingSystem.IsWindows() ? "a/b/bad/C_/Windows/x" : OperatingSystem.IsMacOS() ? "a/b/bad/C_/Windows/x" : "a/b/bad/C:/Windows/x"));
    }

    [Fact]
    public void Names_that_this_drive_does_not_take_are_changed()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows is the one with the rules");
        using var bench = new Bench();
        var temp = bench.Temp;
        Make(temp, "n.zip", ("what?.txt", "1"), ("con", "2"), ("end.", "3"), ("A", "4"), ("a", "5"), ("Dir/x", "6"), ("dir/y", "7"));
        bench.Fine(bench.Jobs.Extract([temp["n.zip"]]));
        Assert.Equal(["A", "a (2)", "Dir", "end_", "what_.txt", "_con"], temp.Names("n").Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(["x", "y"], temp.Names("n/Dir"));
    }

    [Fact]
    public void Links_come_last_and_stay_inside()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Links in archives are for the others");
        using var bench = new Bench();
        var temp = bench.Temp;
        string outside = temp.Folder("outside");
        using (var archive = new ZipArchive(File.Create(temp["l.zip"]), ZipArchiveMode.Create))
        {
            void Add(string name, string text, int mode) { var entry = archive.CreateEntry(name); entry.ExternalAttributes = mode << 16; using var to = entry.Open(); to.Write(Encoding.UTF8.GetBytes(text)); }
            Add("d/trap", outside, 0xA1FF); Add("d/trap/evil", "x", 0x81A4); Add("d/up", "../../..", 0xA1FF); Add("d/real", "text", 0x81ED); Add("d/good", "real", 0xA1FF);
        }
        var job = bench.Run(bench.Jobs.Extract([temp["l.zip"]]));
        Assert.Equal(2, job.Problems.Count);
        Assert.Empty(temp.Names("outside"));
        Assert.Equal("text", temp.Text("d/good"));
        Assert.Equal("real", File.ResolveLinkTarget(temp["d/good"], false)!.Name);
        Assert.True((File.GetUnixFileMode(temp["d/real"]) & UnixFileMode.UserExecute) != 0);
        // And back into one.
        bench.Fine(bench.Jobs.Compress([temp["d"]], temp.Root, "again.zip"));
        Directory.CreateDirectory(temp["to"]);
        bench.Fine(bench.Jobs.Extract([temp["again.zip"]], temp["to"]));
        Assert.Equal("real", File.ResolveLinkTarget(temp["to/d/good"], false)!.Name);
    }

    [Fact]
    public void Damaged_and_locked_ones_are_told_and_the_rest_comes()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        // Not packed, so that a changed letter is only seen by the check number.
        using (var archive = new ZipArchive(File.Create(temp["d.zip"]), ZipArchiveMode.Create))
            foreach (string name in new[] { "good", "bad", "secret" })
                using (var to = archive.CreateEntry(name, CompressionLevel.NoCompression).Open()) to.Write(Encoding.UTF8.GetBytes("text of " + name));
        byte[] bytes = File.ReadAllBytes(temp["d.zip"]);
        int at = bytes.AsSpan().IndexOf("text of bad"u8);
        bytes[at] ^= 1;
        // The mark of a password, in both places.
        for (int i = 0; i < bytes.Length - 4; i++)
            if (bytes.AsSpan(i, 4).SequenceEqual("PK\x03\x04"u8) && bytes.AsSpan(i + 30, 6).SequenceEqual("secret"u8)) bytes[i + 6] |= 1;
            else if (bytes.AsSpan(i, 4).SequenceEqual("PK\x01\x02"u8) && bytes.AsSpan(i + 46, 6).SequenceEqual("secret"u8)) bytes[i + 8] |= 1;
        File.WriteAllBytes(temp["d.zip"], bytes);
        var job = bench.Run(bench.Jobs.Extract([temp["d.zip"]]));
        Assert.Equal([(temp["d.zip/bad"], ProblemKind.Damaged), (temp["d.zip/secret"], ProblemKind.NeedsPassword)], job.Problems.Select(p => (p.Path, p.Kind)));
        Assert.Equal(["good"], temp.Names("d"));

        // No zip at all, and one that was cut off.
        temp.File("no.zip", "hello"); File.WriteAllBytes(temp["cut.zip"], bytes[..^30]);
        job = bench.Run(bench.Jobs.Extract([temp["no.zip"], temp["cut.zip"], temp["gone.zip"]]));
        Assert.Equal([ProblemKind.Damaged, ProblemKind.Damaged, ProblemKind.Gone], job.Problems.Select(p => p.Kind));
        Assert.Equal(["cut.zip", "d", "d.zip", "no.zip"], temp.Names("").Where(n => n[0] != '_'));
        temp.NoLeftovers();
    }

    [Fact]
    public void Packing_tells_what_it_could_not_read()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        temp.File("x/a", "A"); temp.File("x/b", "B"); temp.File("x/c", "C");
        bench.Disk.Fault = (step, path) => step == "open" && path.EndsWith('b') ? new DiskException(ProblemKind.NoAccess, 5, path) : null;
        var job = bench.Run(bench.Jobs.Compress([temp["x"]], temp.Root, "x.zip"));
        Assert.Equal((temp["x/b"], ProblemKind.NoAccess), (Assert.Single(job.Problems).Path, job.Problems[0].Kind));
        Assert.Equal(["x/", "x/a", "x/c"], Read(temp["x.zip"]).Keys);
        // Damage on the way to the disk, in the content of "a", which begins behind its head: the file never gets its name.
        bench.Disk.Fault = null;
        byte[] good = File.ReadAllBytes(temp["x.zip"]);
        int head = good.AsSpan().IndexOf("x/a"u8) - 30, at = head + 30 + 3 + BitConverter.ToUInt16(good, head + 28);
        bench.Disk.Spoil = (_, offset, data) => { if (at >= offset && at < offset + data.Length) data[at - offset] ^= 0x10; };
        job = bench.Run(bench.Jobs.Compress([temp["x"]], temp.Root, "y.zip"));
        Assert.Equal(ProblemKind.CheckFailed, Assert.Single(job.Problems).Kind);
        Assert.False(temp.Has("y.zip"));
        temp.NoLeftovers();
        bench.Disk.Spoil = null;
        bench.Fine(job.Retry());
        Assert.Equal(4, Read(temp["y.zip"]).Count);
    }

    [Fact]
    public void Cancel_leaves_nothing_behind()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        for (int i = 0; i < 20; i++) temp.File("x/" + i, new string('x', 1000 + i));
        bench.Fine(bench.Jobs.Compress([temp["x"]], temp.Root, "x.zip"));
        var before = bench.Tree();
        foreach (bool packs in new[] { true, false })
        {
            Job? job = null;
            using var known = new ManualResetEventSlim();
            int count = 0;
            bench.Disk.Fault = (step, path) => { if (step == (packs ? "open" : "create") && ++count == 10) { known.Wait(); job!.Cancel(); } return null; };
            job = packs ? bench.Jobs.Compress([temp["x"]], temp.Root, "y.zip") : bench.Jobs.Extract([temp["x.zip"]]);
            known.Set();
            bench.Run(job);
            bench.Disk.Fault = null;
            Assert.Equal(JobState.Canceled, job.State);
            Assert.Equal(before, bench.Tree());
            temp.NoLeftovers();
        }
    }

    /// <summary>Some things out of an archive come as if they were copied out of a folder, and names that are taken are asked about.</summary>
    [Fact]
    public void Some_of_it_comes_like_a_copy()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string zip = Make(temp, "x.zip", ("top", "T"), ("d/a", "A"), ("d/b/c", "C"), ("d/b/e/f", "F"), ("dd/no", "no"));
        temp.File("to/a", "mine"); temp.File("to/b/c", "mine too"); temp.File("to/b/own", "own");
        var before = bench.Tree();
        var job = bench.Fine(bench.Jobs.Extract(zip, ["d/a", "d/b"], temp["to"]), q => q.Kind == QuestionKind.Exists ? Choice.Replace : Choice.Merge);
        Assert.Equal((job.Bytes, job.Items), (job.BytesDone, job.ItemsDone));
        Assert.NotEmpty(bench.Asked);
        Assert.Equal(["a", "b"], temp.Names("to"));
        Assert.Equal(("A", "C", "F", "own"), (temp.Text("to/a"), temp.Text("to/b/c"), temp.Text("to/b/e/f"), temp.Text("to/b/own")));
        temp.NoLeftovers();
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(before, bench.Tree());
        bench.Fine(bench.Jobs.Redo());
        Assert.Equal(("A", "C", "F", "own"), (temp.Text("to/a"), temp.Text("to/b/c"), temp.Text("to/b/e/f"), temp.Text("to/b/own")));
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(before, bench.Tree());

        // Taken back in the middle: what is there stays as it was.
        int count = 0;
        using var known = new ManualResetEventSlim();
        Job? cut = null;
        bench.Disk.Fault = (step, _) => { if (step == "create" && ++count == 2) { known.Wait(); cut!.Cancel(); } return null; };
        cut = bench.Jobs.Extract(zip, ["d", "top"], temp["to"]);
        known.Set();
        bench.Run(cut);
        bench.Disk.Fault = null;
        Assert.Equal(JobState.Canceled, cut.State);
        Assert.Equal(before, bench.Tree());
        temp.NoLeftovers();
        Assert.Equal(ProblemKind.Gone, Assert.Single(bench.Run(bench.Jobs.Extract(zip, ["nothing"], temp["to"])).Problems).Kind);
    }

    /// <summary>Two pieces of code unpack: the job, and the one that gives another program a file for a moment. Neither may be the careless one.</summary>
    [Fact]
    public void The_quick_way_out_has_the_same_rules()
    {
        using var temp = new Temp();
        string zip = Make(temp, "in/x.zip", ("a/f/1", "one"), ("b/f/2", "two"), ("a/con", "3"), ("a/../../../evil", "x"), ("a/B/x", "4"), ("a/b/y", "5"));
        var made = ZipFolder.Unpack(zip, ["a/f", "b/f", "a/con", "a", "nothing"], temp.Folder("in/out"));
        Assert.Null(made[4]);
        Assert.Equal(("one", "two", "3"), (File.ReadAllText(made[0] + "/1"), File.ReadAllText(made[1] + "/2"), File.ReadAllText(made[2]!)));
        Assert.All(made.Take(4), m => Assert.Equal(temp["in/out"], Path.GetDirectoryName(m)));
        Assert.Equal(["in"], temp.Names("").Where(n => n[0] != '_'));
        Assert.Equal(["out", "x.zip"], temp.Names("in"));
        if (OperatingSystem.IsWindows()) Assert.Equal(["x", "y"], Directory.GetFiles(made[3] + "/B").Select(Path.GetFileName).Order());

        // Damage, and a size that is not true.
        using (var archive = new ZipArchive(File.Create(temp["d.zip"]), ZipArchiveMode.Create))
            foreach (string name in new[] { "bad", "bomb" }) using (var to = archive.CreateEntry(name, CompressionLevel.NoCompression).Open()) to.Write(Encoding.UTF8.GetBytes("text of " + name));
        byte[] bytes = File.ReadAllBytes(temp["d.zip"]);
        bytes[bytes.AsSpan().IndexOf("text of bad"u8)] ^= 1;
        for (int i = 0; i < bytes.Length - 50; i++) if (bytes.AsSpan(i, 4).SequenceEqual("PK\x01\x02"u8) && bytes.AsSpan(i + 46, 4).SequenceEqual("bomb"u8)) bytes[i + 24] = 5;
        File.WriteAllBytes(temp["d.zip"], bytes);
        foreach (string name in new[] { "bad", "bomb" })
        {
            Assert.Equal(ProblemKind.Damaged, Assert.Throws<DiskException>(() => ZipFolder.Unpack(temp["d.zip"], [name], temp.Folder("d"))).Kind);
            Assert.Empty(temp.Names("d"));
        }
    }

    /// <summary>The old packed bytes stay as they are, also what this library does not understand, and nothing is lost when something goes wrong.</summary>
    [Fact]
    public void Adds_to_one_that_is_there()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string zip = Make(temp, "z.zip", ("a.txt", "old a"), ("D/b", "old b"), ("D/c", "old c"), ("gone", new string('g', 40_000)), ("last", "old last"));
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update)) archive.Comment = "a note";
        // Something in front, as in a file that unpacks itself: its numbers count from the beginning of the file.
        temp.File("x/a.txt", "new a", When); temp.File("x/d/b", "new b", When); temp.File("x/d/e/f", "F", When); temp.File("x/gone", "small", When); temp.File("x/new", new string('n', 9000), When);
        byte[] before = File.ReadAllBytes(zip);
        string[] sources = [temp["x/a.txt"], temp["x/d"], temp["x/gone"], temp["x/new"]];
        var job = bench.Fine(bench.Jobs.AddToZip(sources, zip), q => q.Kind == QuestionKind.FolderExists ? Choice.Merge : Path.GetFileName(q.SourcePath) == "b" ? Choice.KeepBoth : Choice.Replace);
        Assert.Equal((JobKind.AddToZip, job.Bytes, job.Items), (job.Kind, job.BytesDone, job.ItemsDone));
        Assert.Equal([zip], job.Results);
        Assert.Equal(4, bench.Asked.Count);
        var now = Read(zip);
        Assert.Equal(["D/b", "D/b (2)", "D/c", "D/e/", "D/e/f", "a.txt", "gone", "last", "new"], now.Keys);
        Assert.Equal(("old b", "new b", "old c", "F", "new a", "small", "old last"), (now["D/b"], now["D/b (2)"], now["D/c"], now["D/e/f"], now["a.txt"], now["gone"], now["last"]));
        using (var archive = ZipFile.OpenRead(zip)) Assert.Equal("a note", archive.Comment);
        Assert.True(new FileInfo(zip).Length < 1500, "What was replaced takes no room");
        temp.NoLeftovers();
        bench.Restart();
        bench.Fine(bench.Jobs.Undo());
        Assert.Equal(before, File.ReadAllBytes(zip));

        // One that cannot be read leaves the old one in it. Damage on the way, or a cancel, leaves all of it.
        bench.Disk.Fault = (step, path) => step == "open" && path == temp["x/a.txt"] ? new DiskException(ProblemKind.NoAccess, 5, path) : null;
        job = bench.Run(bench.Jobs.AddToZip([temp["x/a.txt"], temp["x/new"]], zip, new JobOptions(Choice.Replace)));
        Assert.Equal(ProblemKind.NoAccess, Assert.Single(job.Problems).Kind);
        Assert.Equal("old a", Read(zip)["a.txt"]);
        bench.Fine(bench.Jobs.Undo());
        bench.Disk.Fault = null;
        string[] wanted = [.. bench.Run(bench.Jobs.AddToZip(sources, zip, new JobOptions(Choice.Replace))).Results.SelectMany(Read).Select(f => f.Key + f.Value)];
        bench.Fine(bench.Jobs.Undo());
        // Any damaged byte is found, or it was in a place that is written over later.
        int found = 0;
        for (int at = 0; at < 1100; at += 9)
        {
            int until = at;
            bench.Disk.Spoil = (_, _, data) => { if (until >= 0 && until < data.Length) data[until] ^= 0x10; until -= data.Length; };
            job = bench.Run(bench.Jobs.AddToZip(sources, zip, new JobOptions(Choice.Replace)));
            bench.Disk.Spoil = null;
            if (job.State == JobState.Done) { Assert.True(wanted.SequenceEqual(Read(zip).Select(f => f.Key + f.Value)), $"byte {at}"); bench.Fine(bench.Jobs.Undo()); }
            else { found++; Assert.Equal(ProblemKind.CheckFailed, Assert.Single(job.Problems).Kind); }
            Assert.True(before.SequenceEqual(File.ReadAllBytes(zip)), $"byte {at}");
        }
        Assert.InRange(found, 60, 122);
        using (var known = new ManualResetEventSlim())
        {
            bench.Disk.Fault = (step, _) => { if (step == "write") { known.Wait(); job.Cancel(); } return null; };
            job = bench.Jobs.AddToZip(sources, zip, new JobOptions(Choice.Replace));
            known.Set();
            Assert.Equal(JobState.Canceled, bench.Run(job).State);
            bench.Disk.Fault = null;
        }
        Assert.Equal(before, File.ReadAllBytes(zip));
        temp.NoLeftovers();
        // Not into itself, not into what is no archive.
        temp.File("no.zip", "hello");
        Assert.Equal(ProblemKind.Damaged, Assert.Single(bench.Run(bench.Jobs.AddToZip(sources, temp["no.zip"])).Problems).Kind);
        Assert.Equal(ProblemKind.IntoItself, Assert.Single(bench.Run(bench.Jobs.AddToZip([zip], zip)).Problems).Kind);
        Assert.Equal(("hello", before.Length), (temp.Text("no.zip"), (int)new FileInfo(zip).Length));
        // An empty one, and more files than the short form can count.
        using (new ZipArchive(File.Create(temp["e.zip"]), ZipArchiveMode.Create)) { }
        bench.Fine(bench.Jobs.AddToZip([temp["x/new"]], temp["e.zip"]));
        Assert.Equal(["new"], Read(temp["e.zip"]).Keys);
        using (var many = new ZipArchive(File.Create(temp["m.zip"]), ZipArchiveMode.Create)) for (int i = 0; i < 66_000; i++) many.CreateEntry("f/" + i, CompressionLevel.NoCompression);
        bench.Fine(bench.Jobs.AddToZip([temp["x/new"]], temp["m.zip"]));
        using (var many = ZipFile.OpenRead(temp["m.zip"])) Assert.Equal((66_001, 9000L), (many.Entries.Count, many.GetEntry("new")!.Length));
    }

    /// <summary>Behind 4 GB a place needs the long form, which other long numbers may share.</summary>
    [Fact]
    public void Places_behind_4_GB()
    {
        using var temp = new Temp();
        Make(temp, "x.zip", ("name", "text"));
        ZipDirectory.One one;
        using (var source = Disk.Real.Open(temp["x.zip"])) one = ZipDirectory.Read(source).Files[0];
        var far = one.MovedTo(5L << 30);
        Assert.Equal(one.Raw.Length + 12, far.Raw.Length);
        Assert.Equal(5L << 30, BitConverter.ToInt64(far.Raw, 46 + 4 + 4));
        Assert.Equal(6L << 30, BitConverter.ToInt64(far.MovedTo(6L << 30).Raw, 46 + 4 + 4));
        // With a long size there already.
        byte[] raw = [.. far.Raw];
        raw.AsSpan(24, 4).Fill(255);
        Assert.Throws<InvalidDataException>(() => new ZipDirectory.One(raw, 1).MovedTo(2));
    }

    /// <summary>Killed at any step, before it or right after it: the archive and the files are whole, nothing half made is left, and it can go on or be taken back.</summary>
    [Theory, InlineData("pack", false), InlineData("unpack", false), InlineData("add", false), InlineData("add", true)]
    public void May_be_killed_at_any_step(string what, bool noTrash)
    {
        bool packs = what == "pack";
        void Prepare(Bench bench)
        {
            var temp = bench.Temp;
            temp.File("x/a", "A", When); temp.File("x/d/b", "B", When); temp.File("x/d/e/c", "C", When);
            if (noTrash) bench.Drive("to");
            if (what == "add") Make(temp, "to/x.zip", ("a", "old a"), ("d/z", "Z")); else temp.File("to/x.zip", "older");
            if (what == "unpack") { Make(temp, "x.zip", ("a", "A"), ("d/b", "B"), ("d/e/c", "C")); Make(temp, "y.zip", ("y", "Y")); temp.File("to/y", "older"); }
        }
        Job Go(Bench bench) => packs ? bench.Jobs.Compress([bench.Temp["x"]], bench.Temp["to"], "x.zip")
            : what == "add" ? bench.Jobs.AddToZip([bench.Temp["x/a"], bench.Temp["x/d"]], bench.Temp["to/x.zip"], new JobOptions(Choice.Replace)) : bench.Jobs.Extract([bench.Temp["x.zip"], bench.Temp["y.zip"]], bench.Temp["to"]);
        string Show(Bench bench) => string.Join(" | ", bench.Tree().Select(f => f.Key + "=" + (f.Key == "to/x (2).zip" || what == "add" && f.Key == "to/x.zip" ? string.Join(",", Read(bench.Temp[f.Key])) : f.Value)));
        string first, last;
        int steps;
        using (var bench = new Bench())
        {
            Prepare(bench);
            bench.Jobs.Ready.Wait();
            first = Show(bench);
            bench.Disk.StepCount = 0;
            bench.Fine(Go(bench));
            steps = bench.Disk.StepCount;
            last = Show(bench);
        }
        Assert.NotEqual(first, last);
        Parallel.For(0, steps * 4, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
        {
            using var bench = new Bench();
            Prepare(bench);
            bench.Jobs.Ready.Wait();
            bench.Disk.StepCount = 0;
            bench.Disk.CutAfter = n % 2 == 1;
            bench.Disk.CutAt = 1 + n / 4;
            bench.Run(Go(bench));
            bool goesOn = n % 4 < 2;
            string where = $"killed {(n % 2 == 1 ? "after" : "before")} step {1 + n / 4} of {steps}, {(goesOn ? "goes on" : "taken back")}: {bench.Disk.Trail().Split('\n')[^1]}";
            bench.Restart();
            bench.Temp.NoLeftovers();
            if (bench.Jobs.Interrupted is [var cut, ..])
            {
                if (goesOn) { bench.Run(cut.Continue(), q => q.Kind == QuestionKind.FolderExists ? Choice.Merge : Choice.Replace); Assert.True(last == Show(bench), $"{where}\n{Show(bench)}\ninstead of\n{last}"); }
                else if (cut.Undo() is { } undo) bench.Run(undo);
            }
            // Without a trash the old one is gone for good once the new one is there: that was agreed to.
            if (noTrash) { if (bench.Jobs.NextUndo != null) bench.Run(bench.Jobs.Undo()!); Assert.True(first == Show(bench) || last == Show(bench), $"{where}\n{Show(bench)}"); return; }
            while (bench.Jobs.NextUndo != null) bench.Fine(bench.Jobs.Undo());
            Assert.True(first == Show(bench), $"{where}\n{Show(bench)}\ninstead of\n{first}");
            bench.Temp.NoLeftovers();
        });
    }

    /// <summary>Windows and Mac ask before something from the internet is run. That must not end because it was in an archive.</summary>
    [Fact]
    public void What_came_from_the_internet_still_says_so()
    {
        using var bench = new Bench();
        var temp = bench.Temp;
        string zip = Make(temp, "web.zip", ("setup.exe", "x"));
        byte[] note = OperatingSystem.IsMacOS() ? "0081;5f000000;Safari;"u8.ToArray() : "[ZoneTransfer]\r\nZoneId=3\r\n"u8.ToArray();
        Disk.Real.MarkOrigin(zip, note);
        if (Disk.Real.Origin(zip) == null) Assert.Skip("Nothing keeps such a note here");
        bench.Fine(bench.Jobs.Extract([zip]));
        Assert.Equal(note, Disk.Real.Origin(temp["setup.exe"]));
        Assert.Equal(When, File.GetLastWriteTimeUtc(temp["setup.exe"]), TimeSpan.FromSeconds(2));
    }

    /// <summary>Old programs wrote names in the letters of their system, and some write UTF-8 and do not say so.</summary>
    [Fact]
    public void Names_without_a_note_about_their_letters()
    {
        Assert.Equal("ü שלום", Zip.NameEncoding.GetString(Encoding.UTF8.GetBytes("ü שלום")));
        string old = Zip.NameEncoding.GetString([(byte)'a', 0x81]);
        Assert.Equal(2, old.Length);
        Assert.DoesNotContain('\uFFFD', old);
    }

    [Fact]
    public void The_check_number_is_the_right_one()
    {
        var crc = new Crc32();
        crc.Add("1234"u8); crc.Add("56789"u8);
        Assert.Equal(0xCBF43926u, crc.Value);
        crc = new Crc32(); crc.Add("123456789"u8);
        Assert.Equal(0xCBF43926u, crc.Value);
    }
}
