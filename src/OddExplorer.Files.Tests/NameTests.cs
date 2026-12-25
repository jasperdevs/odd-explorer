namespace OddExplorer.Files.Tests;

public class NameTests
{
    [Fact]
    public void Says_what_is_wrong_with_a_name()
    {
        using var temp = new Temp();
        temp.File("there.txt");
        NameProblem? Check(string name, string? itself = null) => Names.Check(temp.Root, name, itself: itself);
        Assert.Null(Check("fine.txt"));
        Assert.Null(Check("שלום \uD83D\uDE00.txt"));
        Assert.Equal(NameProblem.Empty, Check(""));
        Assert.Equal(NameProblem.Empty, Check("  "));
        Assert.Equal(NameProblem.Reserved, Check(".."));
        Assert.Equal(NameProblem.Letters, Check("a/b"));
        Assert.Equal(NameProblem.TooLong, Check(new string('a', 256)));
        Assert.Null(Check(new string('a', 255)));
        Assert.Equal(NameProblem.Exists, Check("there.txt"));
        Assert.Null(Names.Check(temp.Root, "there.txt", ignoreExisting: true));
        Assert.Null(Check("there.txt", itself: "there.txt"));
        Assert.Null(Check("THERE.txt", itself: temp["there.txt"]));
        if (OperatingSystem.IsWindows())
        {
            foreach (string name in new[] { "a\\b", "a:b", "a*b", "a?b", "a\"b", "a<b", "a>b", "a|b", "a\tb" }) Assert.Equal(NameProblem.Letters, Check(name));
            foreach (string name in new[] { "CON", "nul", "com1.txt", "Lpt9", "AUX.a.b", "COM¹" }) Assert.Equal(NameProblem.Reserved, Check(name));
            foreach (string name in new[] { "a.", "a ", "a.txt." }) Assert.Equal(NameProblem.EndsWithDotOrSpace, Check(name));
            foreach (string name in new[] { "console", "com10", "COM", "nulls.txt" }) Assert.Null(Check(name));
            Assert.Equal(NameProblem.Exists, Check("THERE.TXT"));
        }
        if (OperatingSystem.IsLinux()) { Assert.Null(Check("a:b\nc\\d.")); Assert.Equal(NameProblem.TooLong, Check(new string('é', 128))); }
    }

    [Theory]
    [InlineData("Name.txt", false, "Name (2).txt")]
    [InlineData("archive.tar.gz", false, "archive (2).tar.gz")]
    [InlineData("v1.2", true, "v1.2 (2)")]
    [InlineData(".gitignore", false, ".gitignore (2)")]
    [InlineData("no extension", false, "no extension (2)")]
    [InlineData("Name (2).txt", false, "Name (3).txt")]
    [InlineData("Report (2019).pdf", false, "Report (2019) (2).pdf")]
    [InlineData("Dr. Smith", false, "Dr. Smith (2)")]
    public void Finds_a_free_name(string name, bool folder, string expected)
    {
        using var temp = new Temp();
        Assert.Equal(name, Names.Free(temp.Root, name, folder));
        if (folder) temp.Folder(name); else temp.File(name);
        Assert.Equal(expected, Names.Free(temp.Root, name, folder));
    }

    [Fact]
    public void A_free_name_still_fits_and_many_are_quick()
    {
        using var temp = new Temp();
        string name = new string('a', 249) + "\uD83D\uDE00.txt"[..2] + ".txt";
        if (OperatingSystem.IsWindows()) { temp.File(name); string free = Names.Free(temp.Root, name, false); Assert.True(free.Length <= 255 && free.EndsWith(" (2).txt") && !char.IsHighSurrogate(free[^9])); }
        temp.File("x.txt");
        for (int i = 2; i < 300; i++) temp.File($"x ({i}).txt");
        Assert.Equal("x (300).txt", Names.Free(temp.Root, "x.txt", false));
    }

    [Fact]
    public void Knows_when_two_paths_are_one_place()
    {
        using var temp = new Temp();
        temp.File("a.txt"); temp.File("b.txt");
        bool capitals = !File.Exists(temp["A.TXT"]);
        Assert.True(Names.AreSame(temp["a.txt"], temp["x/../a.txt"]));
        Assert.False(Names.AreSame(temp["a.txt"], temp["b.txt"]));
        Assert.Equal(!capitals, Names.AreSame(temp["a.txt"], temp["A.TXT"]));
        Assert.Equal(!capitals, Names.AreSame(temp["none"], temp["NONE"]));
    }

    [Fact]
    public void Paths_keep_what_dotnet_would_clean_away()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"C:\a\b.", Paths.Full(@"C:\a\b."));
            Assert.Equal(@"C:\a \b", Paths.Full(@"C:/a /./x/..//b\"));
            Assert.Equal(@"C:\", Paths.Full(@"C:\.."));
            Assert.Equal(@"\\server\share\x", Paths.Full(@"\\?\UNC\server\share\x"));
            Assert.Equal(@"C:\x", Paths.Full(@"\\?\C:\x"));
            Assert.Equal(@"\\?\UNC\server\share\x", Paths.Raw(@"\\server\share\x"));
            Assert.Equal(@"\\server\share", Paths.Parent(@"\\server\share\x"));
            Assert.Null(Paths.Parent(@"\\server\share"));
            Assert.Equal(@"C:\", Paths.Parent(@"C:\x"));
            Assert.Equal("x", Paths.Name(@"C:\x"));
            foreach (string bad in new[] { "C:x", "C:", @"\x", "x", @"\\server", "a\0b" }) Assert.Throws<ArgumentException>(() => Paths.Full(bad));
        }
        else
        {
            Assert.Equal("/a/b.", Paths.Full("/a//./x/../b."));
            Assert.Equal("/", Paths.Parent("/x"));
            Assert.Throws<ArgumentException>(() => Paths.Full("x"));
        }
        Assert.True(Paths.IsInside(Paths.Join(Path.GetTempPath(), "a"), Path.GetTempPath()));
        string token = Parts.NewToken();
        Assert.Equal(token, Parts.Token(Parts.Name("Report.v1-2.pdf", token, 17, Parts.PartEnd)));
        Assert.Null(Parts.Token(".x.oddexplorer-part"));
        Assert.Null(Parts.Token("report-part"));
    }
}

public class RenameRuleTests
{
    private static string Apply(RenameRules rules, string name, int index = 0, bool folder = false) =>
        rules.Apply(new Entry(name, folder ? -1 : 1, new DateTime(2024, 5, 6, 12, 0, 0, DateTimeKind.Utc).Ticks, 0, folder ? EntryFlags.Folder : 0), index);

    [Fact]
    public void Each_rule_does_its_part()
    {
        Assert.Equal("photo.JPG", Apply(new() { Find = "IMG", Replace = "photo" }, "img.JPG"));
        Assert.Equal("img.JPG", Apply(new() { Find = "IMG", Replace = "photo", MatchCapitals = true }, "img.JPG"));
        Assert.Equal("a$1b.txt", Apply(new() { Find = ".", Replace = "$1" }, "a.b.txt"));
        Assert.Equal("2-1.txt", Apply(new() { Find = @"(\d)-(\d)", Replace = "$2-$1", UseRegex = true }, "1-2.txt"));
        Assert.Equal("x a y.txt", Apply(new() { Before = "x ", After = " y" }, "a.txt"));
        Assert.Equal("a 012.txt", Apply(new() { Number = true, NumberStart = 10, NumberStep = 2, NumberDigits = 3 }, "a.txt", 1));
        Assert.Equal("Trip 1.txt", Apply(new() { Number = true, DropOldName = true, Before = "Trip" }, "a.txt"));
        Assert.Equal("2024-05-06 a.txt", Apply(new() { DateFormat = "yyyy-MM-dd" }, "a.txt"));
        Assert.Equal("Hello World.TXT", Apply(new() { Capitals = Capitals.Title }, "hello WORLD.TXT"));
        Assert.Equal("Hello world.txt", Apply(new() { Capitals = Capitals.Sentence }, "HELLO wORLD.txt"));
        Assert.Equal("\uD83D\uDE00c.txt", Apply(new() { RemoveFrom = 1, RemoveCount = 2 }, "\uD83D\uDE00abc.txt"));
        Assert.Equal("ab.txt", Apply(new() { RemoveCount = 1, RemoveFromEnd = true }, "ab\uD83D\uDE00.txt"));
        Assert.Equal("a.jpg", Apply(new() { Extension = ExtensionRule.Change, NewExtension = ".jpg" }, "a.txt"));
        Assert.Equal("a.txt", Apply(new() { Extension = ExtensionRule.Lower }, "a.TXT"));
        Assert.Equal("v1.2x", Apply(new() { After = "x" }, "v1.2", folder: true));
        Assert.Equal("a.txt", Apply(new() { Find = "(", UseRegex = true }, "a.txt"));
        Assert.NotNull(new RenameRules { Find = "(", UseRegex = true }.Mistake);
        Assert.Null(new RenameRules { Find = "(" }.Mistake);
    }

    [Fact]
    public void The_preview_marks_what_does_not_work()
    {
        using var temp = new Temp();
        foreach (string name in new[] { "a1.txt", "a2.txt", "b.txt", "c.txt" }) temp.File(name);
        (string, Entry) File(string name) => (temp[name], Folder.Get(temp[name])!.Value);
        var same = new RenameRules { Find = @"\d", UseRegex = true }.Preview([File("a1.txt"), File("a2.txt")]);
        Assert.All(same, p => Assert.True(p.IsDuplicate && p.NewName == "a.txt"));
        var taken = new RenameRules { Find = "a1", Replace = "c" }.Preview([File("a1.txt"), File("b.txt")]);
        Assert.Equal(NameProblem.Exists, taken[0].Problem);
        Assert.True(!taken[1].IsChanged && taken[1].Works);
        // The name of a file that gets another one itself is free.
        var chain = new RenameRules { Find = "a1", Replace = "b" }.Preview([File("a1.txt"), File("b.txt")]);
        Assert.True(chain[0].IsDuplicate);
        var bad = new RenameRules { Find = "a", Replace = "/" }.Preview([File("a1.txt")]);
        Assert.Equal(NameProblem.Letters, bad[0].Problem);
    }
}

public class PlaceTests
{
    [Fact]
    public void Knows_the_folders_and_drives_of_this_computer()
    {
        var places = Places.Standard();
        Assert.Contains(places, p => p.Kind == PlaceKind.Home && Folder.Check(p.Path) == null);
        Assert.Contains(places, p => p.Kind == PlaceKind.Trash);
        Assert.All(places.Where(p => p.Kind != PlaceKind.Trash), p => Assert.NotNull(Folder.Get(p.Path)));
        var drives = Places.Drives();
        foreach (var d in drives) TestContext.Current.TestOutputHelper!.WriteLine($"{d.Path} {d.Kind} {d.Format} ready {d.IsReady} eject {d.CanEject}");
        Assert.Contains(drives, d => d.IsReady && d.Total > 0 && d.Free > 0 && d.Free <= d.Total && !d.CanEject);
        Assert.All(Places.Cloud(), p => Assert.Null(Folder.Check(p.Path)));
        Places.Network();
        Action nothing = () => { };
        Places.Changed += nothing;
        Places.Changed -= nothing;
    }

    [Fact]
    public void Reads_the_settings_files_of_linux()
    {
        var found = Places.UserDirs(["# comment", "XDG_DOWNLOAD_DIR=\"$HOME/My \\\"Down\\\"\"", "XDG_MUSIC_DIR=\"/data/music/\"", "XDG_BAD=\"relative\""], "/home/ann");
        Assert.Equal("/home/ann/My \"Down\"", found["XDG_DOWNLOAD_DIR"]);
        Assert.Equal("/data/music", found["XDG_MUSIC_DIR"]);
        Assert.False(found.ContainsKey("XDG_BAD"));
        var mount = LinuxMounts.Parse(@"98 29 8:17 / /media/ann/MY\040STICK rw,nosuid shared:50 - vfat /dev/sdb1 rw,uid=1000")!;
        Assert.Equal(("/media/ann/MY STICK", "vfat", "/dev/sdb1", "8:17", false), (mount.Path, mount.Type, mount.Device, mount.DeviceNumber, mount.IsBind));
        Assert.True(Places.IsShown("/media/ann/MY STICK", "vfat"));
        Assert.False(Places.IsShown("/boot/efi", "vfat"));
        Assert.False(Places.IsShown("/proc", "proc"));
        Assert.False(Places.IsShown("/snap/core/1", "squashfs"));
    }
}
