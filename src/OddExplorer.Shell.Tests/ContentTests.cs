using System.Diagnostics;
using System.Text;

namespace OddExplorer.Shell.Tests;

/// <summary>PDF pages and facts.</summary>
public class ContentTests(ITestOutputHelper output)
{
    /// <summary>The library without WinRT has none on Windows. On Linux poppler has to be installed.</summary>
    private static bool HasPdf =>
#if WINDOWS
        true;
#else
        OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() && TestFiles.OnDesktop;
#endif

    [Fact]
    public void PagesAreDrawnUprightAndInColor()
    {
        Assert.SkipUnless(HasPdf, "No PDF here");
        using var files = new TestFiles();
        string path = files.Pdf("Grüße 日本.pdf");
        var watch = Stopwatch.StartNew();
        using var pages = PdfPages.Open(path);
        Assert.NotNull(pages);
        Assert.Equal(2, pages.Count);
        Assert.Equal((200, 100), Round(pages.Size(0)));
        Assert.Equal((200, 100), Round(pages.Size(1)));
        var first = pages.Render(0, 400, default);
        output.WriteLine($"open and first page: {watch.ElapsedMilliseconds} ms");
        TestFiles.Keep("pdf", [first, pages.Render(1, 400, default)]);
        Assert.Equal((400, 200), (first!.Width, first.Height));
        Assert.True(TestFiles.At(first, .5, .1) is { G: > 240, R: < 20, B: < 20, A: 255 }, "the green stripe belongs on top");
        Assert.True(TestFiles.At(first, .25, .6) is { R: > 240, G: < 20, B: < 20 }, "red belongs to the left");
        Assert.True(TestFiles.At(first, .75, .6) is { B: > 240, G: < 20, R: < 20 }, "blue belongs to the right");
        // Turned to the right: what was below is now to the left.
        var second = pages.Render(1, 100, default)!;
        Assert.Equal((100, 50), (second.Width, second.Height));
        Assert.True(TestFiles.At(second, .25, .5) is { R: > 240, G: < 20 });
        Assert.Equal((255, 255, 255, 255), TestFiles.At(second, .75, .5));

        Assert.Null(pages.Render(2, 100, default));
        Assert.Null(pages.Render(-1, 100, default));
        Assert.Null(pages.Render(0, 0, default));
        Assert.Null(pages.Render(0, 100, new CancellationToken(true)));
        Assert.Equal((0, 0), pages.Size(7));
        // It may go away while it is shown.
        File.Delete(path);
        pages.Dispose();
        Assert.Null(pages.Render(0, 100, default));

        static (int, int) Round((double Width, double Height) size) => ((int)Math.Round(size.Width), (int)Math.Round(size.Height));
    }

    [Fact]
    public void BrokenPdfFilesAreNull()
    {
        using var files = new TestFiles();
        Assert.Null(PdfPages.Open(files.Text("broken.pdf", "%PDF-1.4 and nothing")));
        Assert.Null(PdfPages.Open(files.Write("empty.pdf", [])));
        Assert.Null(PdfPages.Open(Path.Combine(files.Folder, "gone.pdf")));
        Assert.Null(PdfPages.Open(files.Folder));
    }

    private Dictionary<string, string> Read(string path)
    {
        var facts = FileFacts.Read(path, default);
        output.WriteLine(Path.GetFileName(path) + ": " + string.Join(", ", facts));
        Assert.All(facts, fact => Assert.Contains(fact.Name, FileFacts.Names));
        return facts.ToDictionary(f => f.Name, f => f.Value);
    }

    [Fact]
    public void PicturesSayTheirSizeAndCamera()
    {
        using var files = new TestFiles();
        Assert.Equal("600 × 300", Read(files.PngPicture("a.png", 600, 300))["Size"]);
        var photo = Read(files.Jpeg("a.jpg"));
        Assert.Equal("32 × 64", photo["Size"]);
        Assert.Equal("Odd Camera 1", photo["Camera"]);
        Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 9).ToString("g"), photo["Taken"]);
        // For a column as it is, so that it can be sorted.
        var facts = FileFacts.ForColumns(files.Jpeg("a.jpg"), true, default);
        Assert.Equal((new DateTime(2024, 5, 6, 7, 8, 9), 32, 64, 0), (facts.Taken!.Value, facts.Width, facts.Height, facts.Seconds));
        Assert.Same(ColumnFacts.None, FileFacts.ForColumns(files.Text("a.txt"), false, default));
        Assert.Same(ColumnFacts.None, FileFacts.ForColumns(Path.Combine(files.Folder, "gone.jpg"), true, default));
    }

    [Fact]
    public void SoundAndFilmsSayTheirLength()
    {
        using var files = new TestFiles();
        // 8000 bytes a second, 90 seconds.
        byte[] wave = [.. "RIFF"u8, .. Little(36 + 720000), .. "WAVEfmt "u8, .. Little(16), 1, 0, 1, 0, .. Little(8000), .. Little(8000), 1, 0, 8, 0, .. "data"u8, .. Little(720000), .. new byte[720000]];
        Assert.Equal("1:30", Read(files.Write("a.wav", wave))["Length"]);

        // An MP3 with a constant 128 kbit/s and a tag.
        byte[] frame = [0xFF, 0xFB, 0x90, 0x00, .. new byte[413]];
        byte[] title = [.. "TIT2"u8, 0, 0, 0, 7, 0, 0, 3, .. "Grüße"u8[..6]], artist = [.. "TPE1"u8, 0, 0, 0, 4, 0, 0, 0, .. "Odd"u8];
        byte[] mp3 = [.. "ID3"u8, 3, 0, 0, 0, 0, 0, (byte)(title.Length + artist.Length), .. title, .. artist, .. Enumerable.Repeat(frame, 2297).SelectMany(b => b)];
        var song = Read(files.Write("a.mp3", mp3));
        Assert.Equal("1:00", song["Length"]);
        Assert.Equal("Grüß", song["Title"]);
        Assert.Equal("Odd", song["Artist"]);
        Assert.Equal(new ColumnFacts(null, 60, 0, 0, "Odd", "Grüß"), FileFacts.ForColumns(Path.Combine(files.Folder, "a.mp3"), true, default));

        // 3725 seconds, 1920 x 1080 filmed upright.
        byte[] movie = Box("moov", [.. Box("mvhd", [.. new byte[12], .. Big(1000), .. Big(3725000), .. new byte[80]]),
            .. Box("trak", Box("tkhd", [.. new byte[40], .. Big(0), .. Big(0x10000), .. new byte[28], .. Big(1920 << 16), .. Big(1080 << 16)])),
            .. Box("udta", Box("meta", [0, 0, 0, 0, .. Box("ilst", Box("\u00A9nam", Box("data", [0, 0, 0, 1, 0, 0, 0, 0, .. "Holiday"u8])))]))]);
        var film = Read(files.Write("a.mp4", [.. Box("ftyp", [.. "isom"u8, 0, 0, 0, 0]), .. Box("mdat", new byte[5000]), .. movie]));
        Assert.Equal("1:02:05", film["Length"]);
        Assert.Equal("1080 × 1920", film["Size"]);
        Assert.Equal("Holiday", film["Title"]);

        byte[] info = [0x15, 0x49, 0xA9, 0x66, 0x8F, 0x2A, 0xD7, 0xB1, 0x83, 0x0F, 0x42, 0x40, 0x44, 0x89, 0x84, 0x47, 0x6A, 0x60, 0x00, 0xEC];
        info[4] = 0x80 | 14;
        byte[] tracks = [0x16, 0x54, 0xAE, 0x6B, 0x80 | 12, 0xAE, 0x80 | 10, 0xE0, 0x80 | 8, 0xB0, 0x82, 0x02, 0x80, 0xBA, 0x82, 0x01, 0xE0];
        var web = Read(files.Write("a.webm", [0x1A, 0x45, 0xDF, 0xA3, 0x80, 0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. info[..19], .. tracks]));
        Assert.Equal("1:00", web["Length"]);
        Assert.Equal("640 × 480", web["Size"]);

        static byte[] Little(int value) => BitConverter.GetBytes(value);
        static byte[] Big(int value) => [.. BitConverter.GetBytes(value).Reverse()];
        static byte[] Box(string name, byte[] body) => [.. Big(body.Length + 8), .. Encoding.Latin1.GetBytes(name), .. body];
    }

    [Fact]
    public void DocumentsSayTheirAuthor()
    {
        using var files = new TestFiles();
        string path = Path.Combine(files.Folder, "a.docx");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var core = new StreamWriter(zip.CreateEntry("docProps/core.xml").Open()))
                core.Write("<c:p xmlns:c='c' xmlns:dc='dc'><dc:title>A letter</dc:title><dc:creator>Someone</dc:creator></c:p>");
            using var app = new StreamWriter(zip.CreateEntry("docProps/app.xml").Open());
            app.Write("<Properties><Pages>3</Pages></Properties>");
        }
        var facts = Read(path);
        Assert.Equal(("A letter", "Someone", "3"), (facts["Title"], facts["Author"], facts["Pages"]));
    }

    [Fact]
    public void ProgramsSayTheirVersion()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows");
        var facts = Read(Path.Combine(Environment.SystemDirectory, "notepad.exe"));
        Assert.Contains("Microsoft", facts["Company"]);
        Assert.NotEmpty(facts["Version"]);
    }

    [Fact]
    public void BrokenFilesSayNothing()
    {
        using var files = new TestFiles();
        string photo = files.Jpeg("whole.jpg");
        byte[] bytes = File.ReadAllBytes(photo);
        // Cut off everywhere, and with every byte wrong once.
        for (int i = 0; i < bytes.Length; i += 3)
        {
            Headers.Read(files.Write("cut.jpg", bytes[..i]), default);
            byte[] wrong = [.. bytes];
            wrong[i] ^= 0xFF;
            Headers.Read(files.Write("wrong.jpg", wrong), default);
        }
        foreach (string start in (string[])["RIFF", "fLaC", "ID3", "\0\0\0\x08ftyp", "PK\x03\x04", "\x1A\x45\xDF\xA3", "\0\0\0\0moov", "GIF8", "BM"])
            Headers.Read(files.Write("noise.docx", [.. Encoding.Latin1.GetBytes(start), .. Enumerable.Range(0, 500).Select(i => (byte)(i * 37))]), default);
        Assert.Empty(FileFacts.Read(files.Text("a.oddunknown"), default));
        Assert.Empty(FileFacts.Read(files.Write("empty.jpg", []), default));
        Assert.Empty(FileFacts.Read(Path.Combine(files.Folder, "gone.jpg"), default));
        Assert.Empty(FileFacts.Read(files.Folder, default));
    }
}
