namespace OddExplorer.Shell.Tests;

/// <summary>Who may do what: the steps people choose from, and what the disk of a real Linux makes of them.</summary>
public class PermissionsTests
{
    private static UnixFileMode Mode(string octal) => (UnixFileMode)Convert.ToInt32(octal, 8);
    private static string Text(UnixFileMode mode) => Convert.ToString((int)mode, 8);

    [Theory]
    [InlineData("644", false, Access.Write, Access.Read, Access.Read)]
    [InlineData("750", false, Access.Write, Access.Read, Access.Nothing)]
    [InlineData("1777", true, Access.Write, Access.Write, Access.Write)]
    [InlineData("2750", true, Access.Write, Access.Read, Access.Nothing)]
    // A folder that can be gone through but not looked into, one that lists names and no more, and a file for writing only.
    [InlineData("711", true, Access.Write, Access.Other, Access.Other)]
    [InlineData("744", true, Access.Write, Access.Other, Access.Other)]
    [InlineData("621", false, Access.Write, Access.Other, Access.Other)]
    public void ModesBecomeWords(string mode, bool isFolder, Access owner, Access group, Access others) =>
        Assert.Equal([owner, group, others], [Permissions.Of(Mode(mode), isFolder, Who.Owner), Permissions.Of(Mode(mode), isFolder, Who.Group), Permissions.Of(Mode(mode), isFolder, Who.Others)]);

    [Theory]
    [InlineData("644", false, Who.Others, Access.Nothing, "640")]
    [InlineData("644", false, Who.Group, Access.Write, "664")]
    // Whoever may do nothing with a program can't run it, and can again later.
    [InlineData("755", false, Who.Others, Access.Nothing, "750")]
    [InlineData("750", false, Who.Others, Access.Read, "755")]
    [InlineData("754", false, Who.Others, Access.Write, "756")]
    [InlineData("4755", false, Who.Group, Access.Nothing, "4705")]
    [InlineData("2755", true, Who.Others, Access.Write, "2757")]
    [InlineData("1777", true, Who.Others, Access.Read, "1775")]
    [InlineData("700", true, Who.Group, Access.Read, "750")]
    [InlineData("711", true, Who.Group, Access.Other, "711")]
    public void OnlyWhatIsChosenChanges(string mode, bool isFolder, Who who, Access access, string after) =>
        Assert.Equal(after, Text(Permissions.With(Mode(mode), isFolder, who, access)));

    [Theory]
    [InlineData("644", true, "755")]
    [InlineData("640", true, "750")]
    [InlineData("4600", true, "4700")]
    [InlineData("200", true, "300")]
    [InlineData("6755", false, "6644")]
    public void ProgramsRunForWhoeverMayReadThem(string mode, bool runs, string after) => Assert.Equal(after, Text(Permissions.WithProgram(Mode(mode), runs)));

    [Fact]
    public void NamesAreReadFromTheListOfTheSystem()
    {
        using var files = new TestFiles();
        string list = files.Text("passwd", "root:x:0:0:root:/root:/bin/sh\nbroken\n:x:7:\nada:x:1000:1000:Ada:/home/ada:/bin/sh\n");
        Assert.Equal(["root", "ada", null, null], [LinuxFiles.NameIn(list, 0), LinuxFiles.NameIn(list, 1000), LinuxFiles.NameIn(list, 7), LinuxFiles.NameIn(list, 5)]);
        Assert.Null(LinuxFiles.NameIn(Path.Combine(files.Folder, "gone"), 0));
    }

    [Fact]
    public void ARealDiskKeepsThem()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux");
        using var files = new TestFiles();
        var disk = Permissions.Files!;
        string path = files.Text("ünï code.sh"), link = Path.Combine(files.Folder, "link");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(path, Mode("644"));
        File.CreateSymbolicLink(link, path);
        var file = disk.Read(path)!;
        Assert.Equal(("644", false, false, 5L), (Text(file.Mode), file.IsFolder, file.IsLink, file.Size));
        Assert.Equal(Environment.UserName, disk.OwnerName(file.Owner!.Value));
        Assert.NotEmpty(disk.GroupName(file.Group!.Value));
        Assert.Equal("4000000000", disk.OwnerName(4_000_000_000));
        Assert.InRange((DateTime.UtcNow - file.OpenedUtc!.Value).TotalMinutes, -5, 60);
        Assert.True(disk.Read(files.Folder)!.IsFolder);
        Assert.Null(disk.Read(path + "gone"));
        Assert.Null(disk.WhyNot(file));

        Assert.Null(Permissions.Change(disk, path, now => Permissions.WithProgram(now.Mode, true)));
        Assert.Equal("755", Text(disk.Read(path)!.Mode));
        // Neither the link nor what it leads to.
        Assert.True(disk.Read(link)!.IsLink);
        Assert.Equal(PermissionProblem.IsLink, Permissions.Change(disk, link, _ => Mode("600")));
        Assert.NotNull(disk.Set(link, Mode("600")));
        Assert.Equal("755", Text(disk.Read(path)!.Mode));
        Assert.Equal(PermissionProblem.Gone, Permissions.Change(disk, path + "gone", _ => Mode("600")));

        string shared = Directory.CreateDirectory(Path.Combine(files.Folder, "shared")).FullName;
        Assert.Null(disk.Set(shared, Mode("3755")));
        Assert.Null(Permissions.Change(disk, shared, now => Permissions.With(now.Mode, now.IsFolder, Who.Others, Access.Nothing)));
        Assert.Equal("3750", Text(disk.Read(shared)!.Mode));
        if (Environment.UserName != "root") Assert.Equal(PermissionProblem.NotOwner, disk.WhyNot(disk.Read("/etc/passwd")!));
    }

    [Fact]
    public void AWholeFolderIsCountedAndChanged()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux");
        using var files = new TestFiles();
        var disk = Permissions.Files!;
        string outside = files.Text("outside.txt"), root = Directory.CreateDirectory(Path.Combine(files.Folder, "root")).FullName;
        string deep = files.Text("root/a/b/deep.txt", "12345678"), run = files.Text("root/run.sh", "1234"), closed = files.Text("root/closed/in it.txt", "12");
        File.CreateSymbolicLink(Path.Combine(root, "link"), outside);
        Directory.CreateSymbolicLink(Path.Combine(root, "around"), root);
        foreach (var (path, mode) in (ReadOnlySpan<(string, string)>)[(outside, "644"), (deep, "644"), (run, "4755"), (closed, "600")]) Assert.Null(disk.Set(path, Mode(mode)));
        var count = Permissions.Count(disk, [root], withThem: false, null, default);
        // The links count as files, and what they lead to does not.
        Assert.Equal((5L, 3L, 0L), (count.Files, count.Folders, count.Closed));
        Assert.True(count.OnDisk >= 3 * 512);
        Assert.Equal(count, Permissions.Count(disk, [root, deep], withThem: false, null, default));
        if (Environment.UserName == "root") return;

        // Its owner has no way in, and gets one.
        Assert.Null(disk.Set(Path.GetDirectoryName(closed)!, Mode("0")));
        Assert.Equal(1, Permissions.Count(disk, [root], withThem: false, null, default).Closed);
        var chosen = new Dictionary<Who, Access> { [Who.Owner] = Access.Write, [Who.Group] = Access.Read, [Who.Others] = Access.Nothing };
        Assert.Equal(new InsideChange(6, 0, null, 0, 0), Permissions.ChangeInside(disk, root, chosen, null, default));
        Assert.Equal(["750", "640", "4750", "750", "640", "644"], new[] { Path.Combine(root, "a", "b"), deep, run, Path.GetDirectoryName(closed)!, closed, outside }.Select(path => Text(disk.Read(path)!.Mode)));
        // Nobody may look into it afterwards, its owner neither: what is in it has to come first.
        var nothing = new Dictionary<Who, Access> { [Who.Owner] = Access.Nothing, [Who.Group] = Access.Nothing };
        Assert.Equal(0, Permissions.ChangeInside(disk, root, nothing, null, default).NotDone);
        Assert.Null(disk.Set(Path.Combine(root, "a"), Mode("700")));
        Assert.Null(disk.Set(Path.Combine(root, "a", "b"), Mode("700")));
        Assert.Equal("0", Text(disk.Read(deep)!.Mode));
        foreach (string folder in (string[])["a", "a/b", "closed"]) Assert.Null(disk.Set(Path.Combine(root, folder), Mode("700")));
    }
}
