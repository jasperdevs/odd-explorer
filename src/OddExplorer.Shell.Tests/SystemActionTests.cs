using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OddExplorer.Shell.Tests;

/// <summary>What is offered, and what would be done. Nothing is printed, shared or put on the desktop here.</summary>
public class SystemActionTests
{
    [Fact]
    public void EveryDesktopHasItsOwnWay()
    {
        const string file = "/home/a/My sea.jpg", uri = "file:///home/a/My%20sea.jpg";
        Assert.Equal(["gsettings set org.gnome.desktop.background picture-uri " + uri, "gsettings set org.gnome.desktop.background picture-uri-dark " + uri], Steps("ubuntu", "gnome"));
        Assert.Equal(["plasma-apply-wallpaperimage " + file], Steps("kde"));
        Assert.Equal(["gsettings set org.cinnamon.desktop.background picture-uri " + uri], Steps("x-cinnamon"));
        Assert.Equal(["gsettings set org.mate.background picture-filename " + file], Steps("mate"));
        Assert.Empty(Steps("sway"));
        Assert.Empty(Steps());

        static IEnumerable<string> Steps(params string[] desktops) => LinuxActions.Background(desktops, file).Select(step => step.Program + " " + string.Join(' ', step.Arguments));
    }

    [Fact]
    public void ThePrinterIsTakenFromWhatLpstatSays()
    {
        Assert.Equal("Office_2", LinuxActions.Printer("system default destination: Office_2\n"));
        Assert.Equal("Büro", LinuxActions.Printer("Systemstandardzielort: Büro"));
        Assert.Null(LinuxActions.Printer("no system default destination\n"));
        Assert.Null(LinuxActions.Printer(null));
        Assert.True(LinuxActions.CanPrint("/a.PDF"));
        Assert.False(LinuxActions.CanPrint("/a.docx"));
    }

    [Fact]
    public void OnlyWhatFitsIsOffered()
    {
        Assert.False(SystemActions.CanPrint([]));
        Assert.False(SystemActions.CanShare([]));
        Assert.False(SystemActions.CanBeBackground("a.txt"));
        Assert.False(SystemActions.SetBackground(Path.Combine(Path.GetTempPath(), "not-there-at-all.png")));
        if (!OperatingSystem.IsWindows())
            return;
        Assert.True(SystemActions.CanBeBackground(@"C:\a.JPG"));
        // Only read from the registry: Windows itself prints texts, and nobody prints these.
        Assert.True(SystemActions.CanPrint([@"C:\a.txt", @"C:\b.txt"]));
        Assert.False(SystemActions.CanPrint([@"C:\a.odd-not-a-kind"]));
        Assert.False(SystemActions.CanPrint([@"C:\a.txt", @"C:\a.odd-not-a-kind"]));
        Assert.False(SystemActions.CanPrint([@"C:\a"]));
        Assert.False(SystemActions.CanPrint([.. Enumerable.Repeat(@"C:\a.txt", 16)]));
    }

    // New files

    [Fact]
    public void TemplatesAreTheFilesOfTheFolderForThem()
    {
        Assert.Equal("/home/a/Vorlagen", NewFiles.TemplatesIn(["# x", "XDG_TEMPLATES_DIR=\"$HOME/Vorlagen\""], "/home/a"));
        Assert.Equal("/data/T", NewFiles.TemplatesIn(["XDG_TEMPLATES_DIR=\"/data/T\""], "/home/a"));
        Assert.Equal("/home/a/Templates", NewFiles.TemplatesIn([], "/home/a"));
        // This is how it is turned off, and then the home folder must not be the menu.
        Assert.Null(NewFiles.TemplatesIn(["XDG_TEMPLATES_DIR=\"$HOME/\""], "/home/a"));

        using var files = new TestFiles();
        files.Text("Letter.odt", "inside");
        files.Text(".hidden");
        files.Text("Letter.odt~");
        files.Text(Path.Combine("More", "x.txt"));
        var kind = Assert.Single(NewFiles.InFolder(files.Folder));
        Assert.Equal(("Letter", ".odt", "Letter.odt", "inside"), (kind.Name, kind.Extension, kind.FileName, System.Text.Encoding.UTF8.GetString(kind.Content()!)));
        File.Delete(Path.Combine(files.Folder, "Letter.odt"));
        Assert.Null(kind.Content());
        Assert.Empty(NewFiles.InFolder(null));
        Assert.Empty(NewFiles.InFolder(Path.Combine(files.Folder, "nowhere")));
    }

    [DllImport("advapi32", CharSet = CharSet.Unicode)]
    private static extern int RegLoadAppKeyW(string file, out SafeRegistryHandle key, uint access, uint options, uint reserved);

    [Fact]
    public void WindowsAppsSayWhatANewFileBeginsWith()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var files = new TestFiles();
        string template = files.Text("empty.docx", "word");
        Assert.Equal(0, RegLoadAppKeyW(Path.Combine(files.Folder, "classes.hiv"), out var handle, 0xF003F, 0, 0));
        using (var classes = RegistryKey.FromHandle(handle))
        {
            Set("Word.12", "Word Document");
            Set(".docx", "Word.12");
            Set(@".docx\Word.8\ShellNew", null);
            Set(@".docx\Word.12\ShellNew", "empty.docx", "FileName");
            Set("Paint", "Bitmap");
            Set(".bmp", "Paint");
            Set(@".bmp\ShellNew", "", "NullFile");
            Set("Rich", "Rich Text");
            Set(".rtf", "Rich");
            Set(@".rtf\ShellNew", "{\\rtf1}", "Data");
            Set("Raw", "Raw");
            Set(".raw", "Raw");
            Set(@".raw\ShellNew", new byte[] { 1, 2 }, "Data");
            Set("Ask", "Asks first");
            Set(".ask", "Ask");
            Set(@".ask\ShellNew", "ask.exe", "Command");
            Set("Gone", "Template is gone");
            Set(".gone", "Gone");
            Set(@".gone\ShellNew", "not-there.x", "FileName");
            Set(".noname", "Nobody");
            Set(@".noname\ShellNew", "", "NullFile");
            Set("Text", "Text");
            Set(".txt", "Text");
            Set(@".txt\ShellNew", "", "NullFile");

            var kinds = WindowsNewFiles.In(classes, ["", files.Folder]);
            Assert.Equal([".bmp Bitmap ", ".docx Word Document word", ".raw Raw \u0001\u0002", ".rtf Rich Text {\\rtf1}"],
                kinds.OrderBy(kind => kind.Extension).Select(kind => $"{kind.Extension} {kind.Name} {System.Text.Encoding.Latin1.GetString(kind.Content()!)}"));

            void Set(string path, object? value, string? name = null)
            {
                using var key = classes.CreateSubKey(path);
                if (value is not null)
                    key.SetValue(name, value);
            }
        }

        Assert.True(File.Exists(template));
    }

    [Fact]
    public void TheRealOnesCanBeRead()
    {
        // Only looks. Which there are depends on the computer.
        foreach (var kind in NewFiles.Kinds())
        {
            Assert.NotEmpty(kind.Name);
            Assert.DoesNotContain(".txt", OperatingSystem.IsWindows() ? kind.Extension : "");
        }
    }
}
