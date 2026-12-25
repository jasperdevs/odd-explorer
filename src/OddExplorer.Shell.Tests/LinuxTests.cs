namespace OddExplorer.Shell.Tests;

/// <summary>The parts of the Linux code that are only files and texts. They run everywhere.</summary>
public class LinuxTests
{
    [Fact]
    public void CommandsAreReadAsTheSpecificationSays()
    {
        string[] paths = ["/a b/ü.txt", "/c"];
        Assert.Equal(["app", "--x", "/a b/ü.txt", "/c"], KeyFile.Command("app --x %F", paths));
        Assert.Equal(["app", "file:///a%20b/%C3%BC.txt"], KeyFile.Command("app %u %i %c", paths));
        Assert.Equal(["/opt/My App/run", "50%", "a\"b", ""], KeyFile.Command("\"/opt/My App/run\" 50%% \"a\\\"b\" \"\"", paths));
        Assert.Equal(["t", "-s", "128", "/in", "/out"], KeyFile.Command("t -s %s %i %o", [], new Dictionary<char, string> { ['s'] = "128", ['i'] = "/in", ['o'] = "/out" }));
        Assert.Empty(KeyFile.Command("", paths));
    }

    [Fact]
    public void IconsAreFoundInTheThemeAndItsParents()
    {
        using var files = new TestFiles();
        files.Text(Path.Combine("Mine", "index.theme"), "[Icon Theme]\nName=Mine\nInherits=Parent\nDirectories=16,48,any\n[16]\nSize=16\nType=Fixed\n[48]\nSize=48\n[any]\nSize=128\nMinSize=64\nMaxSize=512\nType=Scalable\n");
        files.Text(Path.Combine("Parent", "index.theme"), "[Icon Theme]\nDirectories=32\n[32]\nSize=32\nType=Threshold\nThreshold=2\n");
        files.Text(Path.Combine("hicolor", "index.theme"), "[Icon Theme]\nDirectories=32\n[32]\nSize=32\n");
        string Make(string theme, string part, string name) => files.Text(Path.Combine(theme, part, name));
        string small = Make("Mine", "16", "folder.png"), middle = Make("Mine", "48", "folder.png"), large = Make("Mine", "any", "folder.svg");
        string inherited = Make("Parent", "32", "text-plain.png"), last = Make("hicolor", "32", "app.png");
        var theme = new IconTheme("Mine", [Path.Combine(files.Folder, "nowhere"), files.Folder]);
        Assert.Equal(small, theme.Find(["folder"], 16));
        Assert.Equal(middle, theme.Find(["folder"], 47));
        Assert.Equal(middle, theme.Find(["folder"], 32));
        Assert.Equal(large, theme.Find(["folder"], 256));
        Assert.Equal(inherited, theme.Find(["text-plain"], 34));
        // The theme the user chose wins, even with a less fitting name.
        Assert.Equal(middle, theme.Find(["text-plain", "folder"], 48));
        Assert.Equal(last, theme.Find(["app"], 64));
        Assert.Equal(last, theme.Find([last], 64));
        Assert.Null(theme.Find(["not-there-at-all"], 16));
    }

    [Fact]
    public async Task ScriptsBecomeEntries()
    {
        using var files = new TestFiles();
        string scripts = Path.Combine(files.Folder, "scripts"), output = Path.Combine(files.Folder, "out.txt");
        string script = files.Text(Path.Combine("scripts", "Say it"), $"#!/bin/sh\nprintf '%s|%s|%s' \"$1\" \"$NAUTILUS_SCRIPT_SELECTED_FILE_PATHS\" \"$PWD\" > '{output}.new'\nmv '{output}.new' '{output}'\n");
        files.Text(Path.Combine("scripts", "More", "Inside"));
        files.Text(Path.Combine("scripts", ".hidden"));
        if (!OperatingSystem.IsWindows())
            foreach (string file in Directory.GetFiles(scripts, "*", SearchOption.AllDirectories)) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string chosen = files.Text("a b.txt");
        var entries = LinuxMenu.Scripts(scripts, "NAUTILUS", [chosen], files.Folder);
        Assert.Equal(["More", "Say it"], entries.Select(entry => entry.Text));
        Assert.Equal(["Inside"], entries[0].Children.Select(child => child.Text));
        if (OperatingSystem.IsWindows()) return;
        entries[1].Invoke(0, 0, 0);
        for (int i = 0; i < 50 && !File.Exists(output); i++) await Task.Delay(100);
        string[] said = File.ReadAllText(output).Split('|');
        Assert.Equal(("a b.txt", chosen + "\n"), (said[0], said[1]));
        Assert.EndsWith(files.Folder, said[2]);
    }

    [Fact]
    public void PicturesAreMadeSmallerAndNotesAreRead()
    {
        byte[] bgra = new byte[4 * 2 * 4];
        for (int i = 0; i < bgra.Length; i++) bgra[i] = (byte)(i / 4 % 4 < 2 ? 255 : 0);
        var small = LinuxPictures.Shrink(new Pixels(4, 2, bgra), 2);
        Assert.Equal((2, 1), (small.Width, small.Height));
        Assert.Equal([255, 255, 255, 255, 0, 0, 0, 0], small.Bgra);

        using var files = new TestFiles();
        byte[] png = File.ReadAllBytes(files.PngPicture("a.png", 4, 4));
        byte[] note = [0, 0, 0, 16, .. "tEXt"u8, .. "Thumb::MTime\0123"u8, 0, 0, 0, 0];
        string path = files.Write("b.png", [.. png[..33], .. note, .. png[33..]]);
        Assert.Equal("123", LinuxPictures.NoteIn(path, "Thumb::MTime"));
        Assert.Null(LinuxPictures.NoteIn(path, "Thumb::URI"));
        Assert.Null(LinuxPictures.NoteIn(Path.Combine(files.Folder, "a.png"), "Thumb::MTime"));
    }

    [Fact]
    public void ThumbnailsAreSharedWithOtherFileManagers()
    {
        // Writes into the user's own folder for thumbnails.
        Assert.SkipUnless(OperatingSystem.IsLinux() && TestFiles.OnDesktop, TestFiles.DesktopOnly);
        using var files = new TestFiles();
        string path = files.PngPicture("shared ü.png", 600, 300);
        Assert.NotNull(FilePictures.Thumbnail(path, 100, false, default));
        Assert.NotNull(FilePictures.Thumbnail(path, 100, onlyCached: true, default));
        // A changed file has no thumbnail any longer.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-3));
        Assert.Null(FilePictures.Thumbnail(path, 100, onlyCached: true, default));
    }

    [Fact]
    public void AppsAreFoundOnLinux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && TestFiles.OnDesktop, TestFiles.DesktopOnly);
        using var files = new TestFiles();
        // Whatever is installed there, or nothing: it must only not break.
        Assert.All(OpenWith.For(files.Text("a.txt")), app => Assert.NotEmpty(app.Name));
        Assert.Equal("inode/directory", Glib.KindOf(files.Folder, true));
        Assert.Equal("image/png", Glib.KindOf("/x/a.png", false));
    }
}
