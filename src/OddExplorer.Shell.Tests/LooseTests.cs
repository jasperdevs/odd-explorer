using System.Runtime.InteropServices;
using System.Text;

namespace OddExplorer.Shell.Tests;

/// <summary>Things that are let go without being a file. All of it is made up here, and written into a temporary folder.</summary>
public class LooseTests
{
    private static readonly DateTime May = new(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc), June = new(2023, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    private static LooseFolder Receive(MadeUpData data, string target, CancellationToken cancel = default)
    {
        nint pointer = data.Pointer();
        try
        {
            using var source = WindowsLoose.From(pointer)!;
            var folder = new LooseFolder(target, cancel);
            if (source.Begin(folder))
                Task.Run(() => source.Receive(folder)).GetAwaiter().GetResult();
            else
                source.Receive(folder);
            return folder;
        }
        finally { Marshal.Release(pointer); }
    }

    private static string[] Everything(LooseFolder folder) => [.. Directory.EnumerateFileSystemEntries(folder.Path, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder.Path, path)).Order(StringComparer.Ordinal)];
    private static void Windows() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");

    [Theory, InlineData(true), InlineData(false)]
    public void MemoryIsWrittenWithItsDates(bool wide)
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().Files(wide, new MadeUpData.File("Offer.txt", "Hello"u8.ToArray(), Modified: May, Created: June), new("Empty.txt", [])), files.Folder);
        Assert.Empty(folder.Problems);
        string path = Path.Combine(folder.Path, "Offer.txt");
        Assert.Equal([path, Path.Combine(folder.Path, "Empty.txt")], folder.Results);
        Assert.Equal("Hello", File.ReadAllText(path));
        Assert.Equal((May, June), (File.GetLastWriteTimeUtc(path), File.GetCreationTimeUtc(path)));
        Assert.True((File.GetAttributes(folder.Path) & FileAttributes.Hidden) != 0);
        folder.Delete();
        Assert.Empty(Directory.GetFileSystemEntries(files.Folder));
    }

    [Fact]
    public void ALargeStreamIsReadToItsEnd()
    {
        Windows();
        using var files = new TestFiles();
        const int length = 5_000_123;
        var folder = Receive(new MadeUpData().Files(new MadeUpData.File("Film.bin", Give: () => new MadeUpStream(length))), files.Folder);
        Assert.Empty(folder.Problems);
        byte[] got = File.ReadAllBytes(folder.Results.Single());
        Assert.Equal(length, got.Length);
        Assert.Equal(length, folder.BytesDone);
        Assert.True(Enumerable.Range(0, length).All(i => got[i] == MadeUpStream.ByteAt(i)));
    }

    [Theory, InlineData(400_000, 200_000, -1), InlineData(200_000, -1, 400_000)]
    public void AStreamThatBreaksOffLeavesNothing(int length, int failsAt, int says)
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().Files(new MadeUpData.File("Half.bin", Give: () => new MadeUpStream(length, says, failsAt)), new("Whole.txt", "Whole"u8.ToArray())), files.Folder);
        Assert.Equal([new LooseProblem("Half.bin", LooseTrouble.BrokeOff)], folder.Problems);
        Assert.Equal(["Whole.txt"], Everything(folder));
    }

    [Fact]
    public void AFileThatIsSmallerThanWasSaidIsKeptAndTold()
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().Files(new MadeUpData.File("Mail.txt", "Hello"u8.ToArray(), Size: 900)), files.Folder);
        Assert.Equal([new LooseProblem("Mail.txt", LooseTrouble.Shorter)], folder.Problems);
        Assert.Single(folder.Results);
    }

    [DllImport("ole32", CharSet = CharSet.Unicode, PreserveSig = false)] private static extern void StgCreateDocfile(string? path, uint mode, uint reserved, out nint storage);
    [DllImport("ole32", CharSet = CharSet.Unicode, PreserveSig = false)] private static extern void StgOpenStorage(string path, nint before, uint mode, nint exclude, uint reserved, out nint storage);

    [Fact]
    public unsafe void AMailOfOutlookBecomesACompoundFile()
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().Files(new MadeUpData.File("Lunch on Friday.msg", Give: () =>
        {
            StgCreateDocfile(null, 0x04001012, 0, out nint storage); // in the temp folder, and gone when it is closed
            nint stream;
            fixed (char* name = "__substg1.0_0037001F")
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, uint, uint, uint, nint*, int>)new Com(storage)[3])(storage, name, 0x1011, 0, 0, &stream));
            fixed (byte* text = "Lunch"u8)
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, byte*, uint, uint*, int>)new Com(stream)[4])(stream, text, 5, null));
            Marshal.Release(stream);
            return storage;
        })), files.Folder);
        Assert.Empty(folder.Problems);
        string path = folder.Results.Single();
        Assert.Equal([0xD0, 0xCF, 0x11, 0xE0], File.ReadAllBytes(path)[..4]);
        StgOpenStorage(path, 0, 0x10, 0, 0, out nint read);
        nint found = 0;
        fixed (char* name = "__substg1.0_0037001F")
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, char*, nint, uint, uint, nint*, int>)new Com(read)[4])(read, name, 0, 0x10, 0, &found));
        byte[] subject = new byte[5];
        fixed (byte* to = subject)
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint, byte*, uint, uint*, int>)new Com(found)[3])(found, to, 5, null));
        Marshal.Release(found);
        Marshal.Release(read);
        Assert.Equal("Lunch"u8.ToArray(), subject);
    }

    [Fact]
    public void FoldersComeWithWhatIsInThem()
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().Files(new MadeUpData.File("Trip", IsFolder: true, Modified: May), new(@"Trip\Day 1", IsFolder: true), new(@"Trip\Day 1\a.txt", [1]), new(@"Trip\b.txt", [2]), new(@"Never said\c.txt", [3])), files.Folder);
        Assert.Empty(folder.Problems);
        Assert.Equal(["Never said", "Never said\\c.txt", "Trip", "Trip\\Day 1", "Trip\\Day 1\\a.txt", "Trip\\b.txt"], Everything(folder));
        Assert.Equal(["Trip", "Never said"], folder.Results.Select(Path.GetFileName));
        Assert.Equal(May, Directory.GetLastWriteTimeUtc(Path.Combine(folder.Path, "Trip")));
    }

    [Fact]
    public void SameNamesAreAllKept()
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().Files(new MadeUpData.File("image.png", [1]), new("IMAGE.png", [2]), new("image.png", [3])), files.Folder);
        Assert.Empty(folder.Problems);
        Assert.Equal([1, 2, 3], folder.Results.Select(path => (int)File.ReadAllBytes(path).Single()));
        Assert.Equal(3, folder.Results.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(@"..\..\out.txt")]
    [InlineData(@"C:\Windows\out.txt")]
    [InlineData(@"\\server\share\out.txt")]
    [InlineData(@"\out.txt")]
    [InlineData("../../out.txt")]
    [InlineData(@"a\..\..\..\out.txt")]
    [InlineData("out.txt:hidden")]
    [InlineData("CON")]
    [InlineData("com1.txt")]
    [InlineData("a<b>c|d?.txt")]
    [InlineData("name. . ")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("Invoice\u202Efdp.exe")]
    [InlineData("a\r\nb\t.txt")]
    [InlineData(@"C:out.txt")]
    [InlineData(@"\\?\C:\out.txt")]
    public void NoNameLeadsOut(string name)
    {
        Windows();
        using var files = new TestFiles();
        string target = Directory.CreateDirectory(Path.Combine(files.Folder, "one", "two", "target")).FullName;
        var folder = Receive(new MadeUpData().Files(new MadeUpData.File(name, [7])), target);
        Assert.Empty(folder.Problems);
        string only = Directory.EnumerateFiles(files.Folder, "*", SearchOption.AllDirectories).Single();
        Assert.StartsWith(folder.Path + "\\", only);
        Assert.Equal([7], File.ReadAllBytes(only));
        string made = Path.GetFileName(only);
        Assert.DoesNotContain(made, letter => char.IsControl(letter) || "<>:\"|?*\u202E".Contains(letter));
        Assert.False(made.EndsWith('.') || made.EndsWith(' '));
        Assert.DoesNotContain(Path.GetFileNameWithoutExtension(made).ToUpperInvariant(), (string[])["CON", "COM1"]);
    }

    [Fact]
    public void AListThatLiesAboutItsLengthIsReadAsFarAsItGoes()
    {
        Windows();
        byte[] list = new byte[4 + 592 + 100];
        BitConverter.TryWriteBytes(list, uint.MaxValue);
        Assert.Single(WindowsLoose.ReadNames(list, true));
        Assert.Empty(WindowsLoose.ReadNames([1, 0], true));
        Assert.Empty(WindowsLoose.ReadNames([5, 0, 0, 0], false));
    }

    [Fact]
    public void WhoCanWaitIsReadBesideTheWindow()
    {
        Windows();
        using var files = new TestFiles();
        var data = new MadeUpWaitingData();
        data.Files(new MadeUpData.File("a.bin", Give: () => new MadeUpStream(300_000)));
        nint pointer = data.Pointer();
        using var source = WindowsLoose.From(pointer)!;
        Marshal.Release(pointer);
        var folder = new LooseFolder(files.Folder);
        Assert.True(source.Begin(folder));
        Assert.True(data.HasStarted);
        int other = 0;
        var thread = new Thread(() => { other = Environment.CurrentManagedThreadId; source.Receive(folder); });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Single(folder.Results);
        Assert.All(data.AskedFrom, asked => Assert.Equal(other, asked));
        Assert.Equal((0, 1u), data.Ended); // "copied", so nothing is deleted there
    }

    [Fact]
    public void CancelStopsInTheMiddleAndTellsTheOtherProgram()
    {
        Windows();
        using var files = new TestFiles();
        using var cancel = new CancellationTokenSource();
        var data = new MadeUpWaitingData();
        data.Files(new MadeUpData.File("a.bin", Give: () => new MadeUpStream(long.MaxValue, 0, read: at => { if (at > 600_000) cancel.Cancel(); })));
        nint pointer = data.Pointer();
        using var source = WindowsLoose.From(pointer)!;
        Marshal.Release(pointer);
        var folder = new LooseFolder(files.Folder, cancel.Token);
        Assert.True(source.Begin(folder));
        Assert.ThrowsAny<OperationCanceledException>(() => source.Receive(folder));
        Assert.Empty(folder.Results);
        Assert.Empty(Everything(folder));
        Assert.True(data.Ended is { Result: < 0, Effects: 0 });
    }

    [Fact]
    public void AFileThatABrowserStillLoadsIsWaitedFor()
    {
        Windows();
        using var files = new TestFiles();
        string made = files.Text(Path.Combine("browser", "Report.pdf"), "report");
        byte[] list = FileClipboardFormats.MakeWindows([made], false).First(format => format.Item1 == FileClipboardFormats.WindowsFiles).Item2;
        int asked = 0;
        var data = new MadeUpWaitingData();
        data.With("FileDrop", () => data.HasStarted && ++asked > 3 ? list : null).With("ZoneIdentifier", [3, 0, 0, 0]);
        string target = Directory.CreateDirectory(Path.Combine(files.Folder, "target")).FullName;
        var folder = Receive(data, target);
        Assert.Empty(folder.Problems);
        Assert.Equal("report", File.ReadAllText(folder.Results.Single()));
        Assert.True(File.Exists(made));
        Assert.Contains("ZoneId=3", File.ReadAllText(folder.Results.Single() + ":Zone.Identifier"));
    }

    [Theory, InlineData("ZoneIdentifier", 3, true), InlineData("ZoneIdentifier", 1, false), InlineData("text/x-moz-url", 65, true), InlineData("Something else", 0, false)]
    public void WhatComesFromTheInternetIsMarked(string format, byte first, bool isMarked)
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().With(format, [first, 0, 0, 0]).Files(new MadeUpData.File("setup.exe", [1])), files.Folder);
        Assert.Equal(isMarked, File.Exists(folder.Results.Single() + ":Zone.Identifier"));
    }

    [Fact]
    public void NothingAtAllIsSaid()
    {
        Windows();
        using var files = new TestFiles();
        var folder = Receive(new MadeUpData().Files(), files.Folder);
        Assert.Equal([new LooseProblem("", LooseTrouble.BrokeOff)], folder.Problems);
        Assert.Empty(Directory.GetFileSystemEntries(files.Folder));
    }

    [Fact]
    public void KindsAreKnownWithoutReading()
    {
        Windows();
        var data = new MadeUpData().With("UniformResourceLocatorW", "https://example.com/a b").With("PNG", [1]).With("UnicodeText", "x").Files(new MadeUpData.File("a", [1]));
        nint pointer = data.Pointer();
        using var source = WindowsLoose.From(pointer)!;
        Marshal.Release(pointer);
        Assert.Equal([LooseKind.Files, LooseKind.Picture, LooseKind.Address, LooseKind.Text], source.Kinds);
        Assert.Empty(data.AskedFrom);
        Assert.Equal("https://example.com/a b", source.Address()?.Address);
        Assert.Null(source.Picture()); // it said PNG, but it is none
        Assert.Equal("x", source.Text());
    }

    [Fact]
    public void ACopiedPictureIsABmpWithoutItsBeginning()
    {
        byte[] picture = new byte[40 + 2 * 2 * 4];
        (picture[0], picture[4], picture[8], picture[12], picture[14]) = (40, 2, 2, 1, 32);
        byte[] file = WindowsLoose.ToBmp(picture)!;
        Assert.Equal("BM"u8.ToArray(), file[..2]);
        Assert.Equal(54, BitConverter.ToInt32(file, 10));
        Assert.Null(WindowsLoose.ToBmp(picture[..40]));
        Assert.Null(WindowsLoose.ToBmp([1, 2, 3]));
    }

    // Addresses and text, on every system

    [Theory, InlineData("javascript:alert(1)"), InlineData("file:///C:/a.exe"), InlineData("not one"), InlineData(""), InlineData("ftp://example.com/")]
    public void OnlyPagesBecomeLinks(string address) => Assert.Null(WebLinks.Make(address, "Title"));

    [Fact]
    public void ALinkHasTheNameOfThePage()
    {
        var (name, content) = WebLinks.Make("https://example.com/a?b=1&c=2", "Bread / \"best\" recipe\nIconFile=x")!.Value;
        string text = Encoding.UTF8.GetString(content);
        Assert.Equal(OperatingSystem.IsWindows() ? ".url" : OperatingSystem.IsMacOS() ? ".webloc" : ".desktop", Path.GetExtension(name));
        Assert.StartsWith("Bread - ", name);
        Assert.Contains(OperatingSystem.IsMacOS() ? "https://example.com/a?b=1&amp;c=2" : "URL=https://example.com/a?b=1&c=2", text);
        Assert.DoesNotContain("\nIconFile", text);
        Assert.StartsWith("example.com", WebLinks.Make("https://example.com/", null)!.Value.Name);
    }

    [Fact]
    public void AddressesAreReadFromWhatBrowsersGive()
    {
        Assert.Equal(("https://example.com/", "A page"), WebLinks.ReadPair(Encoding.Unicode.GetBytes("https://example.com/\nA page")));
        Assert.Equal(("https://example.com/", "Ä"), WebLinks.ReadPair(Encoding.UTF8.GetBytes("https://example.com/\nÄ")));
        Assert.Null(WebLinks.ReadPair("file:///a\nb"u8.ToArray()));
        Assert.Equal("http://b.example/", WebLinks.ReadList("# a list\r\nfile:///a\r\nhttp://b.example/\r\n"u8.ToArray())?.Address);
    }

    [Fact]
    public void PathsAreNoText()
    {
        string path = OperatingSystem.IsWindows() ? @"C:\Users\a b.txt" : Path.GetTempPath();
        Assert.True(LooseText.IsPaths(path));
        Assert.True(LooseText.IsPaths($"\"{path}\"\r\n{path}\r\n"));
        Assert.True(LooseText.IsPaths("file:///a/b"));
        Assert.False(LooseText.IsPaths(path + "\nand then"));
        Assert.False(LooseText.IsPaths("// a comment"));
        Assert.False(LooseText.IsPaths(" \n"));
        Assert.False(LooseText.IsPaths("Hello"));
    }

    [Fact]
    public void OnlyOurFoldersAreDeleted()
    {
        using var files = new TestFiles();
        var folder = new LooseFolder(files.Folder);
        folder.Make();
        Assert.True(LooseFolder.IsOurs(folder.Path));
        Assert.False(LooseFolder.IsOurs(files.Folder));
        Assert.False(LooseFolder.IsOurs(Path.GetFileName(folder.Path)));
        Assert.False(LooseFolder.IsOurs(files.Text(".0123456789ab" + LooseFolder.End)));
    }

    // Linux, with a made-up program instead of X11

    [Theory, InlineData('S'), InlineData('F'), InlineData('E')]
    public void AProgramOnLinuxSavesWhereItIsTold(char answer)
    {
        using var files = new TestFiles();
        string? told = null;
        using var source = new LinuxLoose(format => format == "XdndDirectSave0", format =>
        {
            if (format == "application/octet-stream")
                return answer == 'F' ? "Hello"u8.ToArray() : null;
            if (answer == 'S')
                File.WriteAllText(told!, "Hello");
            return [(byte)answer];
        }, () => "../picture.png", uri => { told = FileClipboardFormats.FromUri(uri); return true; });
        Assert.Equal([LooseKind.Files], source.Kinds);
        var folder = new LooseFolder(files.Folder);
        source.Receive(folder);
        Assert.StartsWith(folder.Path + Path.DirectorySeparatorChar, told);
        if (answer == 'E')
            Assert.Equal([new LooseProblem("picture.png", LooseTrouble.BrokeOff)], folder.Problems);
        else
            Assert.Equal("Hello", File.ReadAllText(folder.Results.Single()));
    }
}
