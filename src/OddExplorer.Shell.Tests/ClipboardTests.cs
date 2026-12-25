using System.Text;

namespace OddExplorer.Shell.Tests;

/// <summary>Only bytes. The real clipboard is never touched here.</summary>
public class ClipboardTests
{
    private static readonly string[] Names = OperatingSystem.IsWindows()
        ? [@"C:\a b\Grüße 日本 #1%20.txt", @"\\server\share\x&y.txt", @"D:\"]
        : ["/a b/Grüße 日本 #1%20.txt", "/x&y'\"\\z.txt", "/"];

    [Theory, InlineData(true), InlineData(false)]
    public void WhatIsMadeCanBeRead(bool cut)
    {
        var made = FileClipboardFormats.Make(Names, cut).ToDictionary(f => f.Format, f => f.Data);
        var read = FileClipboardFormats.Read(made.GetValueOrDefault);
        Assert.NotNull(read);
        Assert.Equal(Names, read.Value.Paths);
        Assert.Equal(cut && !OperatingSystem.IsMacOS(), read.Value.Cut);
        Assert.All(FileClipboardFormats.Formats, format => Assert.Contains(format, made.Keys));
    }

    [Fact]
    public void NothingMakesNothing()
    {
        Assert.Empty(FileClipboardFormats.Make([], true));
        Assert.Null(FileClipboardFormats.Read(_ => null));
        Assert.Null(FileClipboardFormats.Read(_ => []));
        Assert.Null(FileClipboardFormats.Read(_ => [200, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21]));
    }

    [Fact]
    public void WindowsBytesAreThoseOfExplorer()
    {
        var made = FileClipboardFormats.MakeWindows([@"C:\a", @"C:\b"], true).ToDictionary(f => f.Item1, f => f.Item2);
        byte[] files = made[FileClipboardFormats.WindowsFiles];
        Assert.Equal([20, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0], files[..20]);
        Assert.Equal("C:\\a\0C:\\b\0\0", Encoding.Unicode.GetString(files, 20, files.Length - 20));
        Assert.Equal([2, 0, 0, 0], made[FileClipboardFormats.WindowsEffect]);
        Assert.Equal([5, 0, 0, 0], FileClipboardFormats.MakeWindows([@"C:\a"], false)[1].Item2);
        // Some apps offer both copy and move: that is not a cut.
        Assert.False(FileClipboardFormats.ReadWindows(f => f == FileClipboardFormats.WindowsFiles ? files : [3, 0, 0, 0]).Cut);
    }

    [Fact]
    public void LinuxTextIsThatOfNautilusAndDolphin()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Paths with /");
        var made = FileClipboardFormats.MakeLinux(["/a b/ü.txt", "/c"], true).ToDictionary(f => f.Item1, f => Encoding.UTF8.GetString(f.Item2));
        Assert.Equal("cut\nfile:///a%20b/%C3%BC.txt\nfile:///c", made[FileClipboardFormats.Gnome]);
        Assert.Equal("1", made[FileClipboardFormats.Kde]);
        Assert.Equal("file:///a%20b/%C3%BC.txt\r\nfile:///c\r\n", made[FileClipboardFormats.UriList]);
    }

    [Fact]
    public void AddressesOfOtherComputersAndPagesAreNotFiles()
    {
        Assert.Null(FileClipboardFormats.FromUri("https://example.com/a"));
        Assert.Null(FileClipboardFormats.FromUri("file://other-computer/a"));
        string expected = OperatingSystem.IsWindows() ? @"C:\a b" : "/C:/a b";
        Assert.Equal(expected, FileClipboardFormats.FromUri("file:///C:/a%20b"));
        Assert.Equal(expected, FileClipboardFormats.FromUri("file://localhost/C:/a%20b"));
    }

    [Fact]
    public void TheShellReadsOurBytesAndIsToldAboutTheMove()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        using var files = new TestFiles();
        string a = files.Text("a.txt"), b = files.Text(Path.Combine("other", "b.txt"));
        // A data object of the shell that is not on the clipboard.
        using var data = Selection.Data([a, b]);
        Assert.False(data.IsNull);
        var read = FileClipboardFormats.Read(name => WindowsClipboard.Get(data, name));
        Assert.Equal([a, b], read!.Value.Paths);
        Assert.True(WindowsClipboard.TellSourceItWasMoved(data));
        Assert.Equal([2, 0, 0, 0], WindowsClipboard.Get(data, "Paste Succeeded")![..4]);
        Assert.Null(WindowsClipboard.Get(data, "Performed DropEffect"));
    }
}
