using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace OddExplorer.Engine.Tests;

/// <summary>Sample files of every kind the engine reads text from. They are made here, by hand.</summary>
internal static class Samples
{
    public static string Zip(string path, params (string Name, string Xml)[] parts)
    {
        using FileStream stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach ((string name, string xml) in parts)
        {
            using Stream entry = zip.CreateEntry(name).Open();
            entry.Write(Encoding.UTF8.GetBytes(xml));
        }
        return path;
    }

    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";

    public static string Docx(string path, params string[] paragraphs) => Zip(path,
        ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
        ("word/document.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"{W}\"><w:body>" +
            string.Concat(paragraphs.Select(p => $"<w:p><w:pPr/><w:r><w:rPr><w:b/></w:rPr><w:t xml:space=\"preserve\">{p}</w:t></w:r></w:p>")) +
            "</w:body></w:document>"));

    public static string Xlsx(string path) => Zip(path,
        ("xl/sharedStrings.xml", $"<sst xmlns=\"{S}\"><si><t>Invoice</t></si><si><r><t>Zan</t></r><r><t>zibar</t></r></si></sst>"),
        ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{S}\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>8</v></c><c r=\"B1\"><v>4711</v></c>" +
            "<c r=\"C1\" t=\"inlineStr\"><is><t>inline words</t></is></c></row></sheetData></worksheet>"));

    public static string Pptx(string path) => Zip(path,
        ("ppt/slides/slide2.xml", $"<p:sld xmlns:a=\"{A}\" xmlns:p=\"{P}\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>Milestones</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>"),
        ("ppt/slides/slide1.xml", $"<p:sld xmlns:a=\"{A}\" xmlns:p=\"{P}\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>Road</a:t></a:r><a:r><a:t>map</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>"),
        ("ppt/notesSlides/notesSlide1.xml", $"<p:notes xmlns:a=\"{A}\" xmlns:p=\"{P}\"><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>Speaker reminder</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:notes>"));

    public static string Odt(string path) => Zip(path,
        ("mimetype", "application/vnd.oasis.opendocument.text"),
        ("content.xml", "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\">" +
            "<office:automatic-styles/><office:body><office:text><text:h>Heading</text:h><text:p>Open <text:span>document</text:span> text</text:p></office:text></office:body></office:document-content>"));

    public static string Pdf(string path, params string[] lines)
    {
        var builder = new PdfDocumentBuilder();
        PdfPageBuilder page = builder.AddPage(PageSize.A4);
        PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);
        double y = 760;
        foreach (string line in lines)
        {
            page.AddText(line, 12, new PdfPoint(40, y), font);
            y -= 24;
        }
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    public const string Html = "<!DOCTYPE html><html><head><title>Menu</title><style>p{color:red}</style><script>var hidden = 1;</script></head>" +
                               "<body><h1>Caf&eacute; menu</h1><p>Soup &amp; bread<br>today</p><!-- secret --><div>last</div></body></html>";

    public const string Rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}{\*\generator Something;}\f0 Hello \b bold\b0  world\par Caf\'e9 \u8364?5\par}";
}

public class FileTextTests
{
    [Fact]
    public void Word_excel_powerpoint_and_libreoffice()
    {
        using var folder = new TempFolder("text");
        Assert.Equal("Quarterly budget\nSecond & last", FileText.Read(Samples.Docx(folder.Sub("a.docx"), "Quarterly budget", "Second &amp; last"), 10_000)!.Trim());

        string sheet = FileText.Read(Samples.Xlsx(folder.Sub("a.xlsx")), 10_000)!;
        Assert.Contains("Invoice", sheet);
        Assert.Contains("Zanzibar", sheet);
        Assert.Contains("4711", sheet);
        Assert.Contains("inline words", sheet);
        Assert.DoesNotContain("8", sheet); // the number of a shared text is not text

        string slides = FileText.Read(Samples.Pptx(folder.Sub("a.pptx")), 10_000)!;
        Assert.True(slides.IndexOf("Roadmap", StringComparison.Ordinal) >= 0, slides);
        Assert.True(slides.IndexOf("Roadmap", StringComparison.Ordinal) < slides.IndexOf("Milestones", StringComparison.Ordinal), slides); // slide 1 before 2
        Assert.Contains("Speaker reminder", slides);

        Assert.Equal("Heading\nOpen document text", FileText.Read(Samples.Odt(folder.Sub("a.odt")), 10_000)!.Trim());
    }

    [Fact]
    public void Pdf()
    {
        using var folder = new TempFolder("text");
        string text = FileText.Read(Samples.Pdf(folder.Sub("a.pdf"), "Invoice number 4711", "Second line here"), 10_000)!;
        Assert.Contains("Invoice number 4711", text);
        Assert.Contains("Second line here", text);
        Assert.Contains('\n', text.Trim());
    }

    [Fact]
    public void Html_and_rtf()
    {
        using var folder = new TempFolder("text");
        string html = FileText.Read(folder.File("a.html", Samples.Html), 10_000)!;
        Assert.Contains("Café menu", html);
        Assert.Contains("Soup & bread\ntoday", html);
        Assert.Contains("last", html);
        Assert.DoesNotContain("hidden", html);
        Assert.DoesNotContain("color", html);
        Assert.DoesNotContain("secret", html);
        Assert.DoesNotContain("<", html);

        File.WriteAllText(folder.Sub("a.rtf"), Samples.Rtf, Encoding.ASCII);
        Assert.Equal("Hello bold world\nCafé €5", FileText.Read(folder.Sub("a.rtf"), 10_000)!.Trim());
        File.WriteAllText(folder.Sub("b.rtf"), "not rtf at all");
        Assert.Null(FileText.Read(folder.Sub("b.rtf"), 10_000));
    }

    [Fact]
    public void Plain_text_in_several_encodings()
    {
        using var folder = new TempFolder("text");
        File.WriteAllText(folder.Sub("utf8.txt"), "Grüße aus Köln, 東京", new UTF8Encoding(false));
        File.WriteAllText(folder.Sub("bom.txt"), "Grüße aus Köln", new UTF8Encoding(true));
        File.WriteAllText(folder.Sub("utf16.txt"), "Grüße aus Köln", Encoding.Unicode);
        File.WriteAllText(folder.Sub("utf16be.txt"), "Grüße aus Köln", Encoding.BigEndianUnicode);
        File.WriteAllBytes(folder.Sub("utf16-no-mark.txt"), Encoding.Unicode.GetBytes("plain words without a mark"));
        File.WriteAllBytes(folder.Sub("latin1.txt"), Encoding.Latin1.GetBytes("Grüße aus Köln"));
        File.WriteAllText(folder.Sub("code.cs"), "class Program { }");
        File.WriteAllText(folder.Sub("no-extension"), "words in a file without extension");

        Assert.Equal("Grüße aus Köln, 東京", FileText.Read(folder.Sub("utf8.txt"), 1000));
        Assert.Equal("Grüße aus Köln", FileText.Read(folder.Sub("bom.txt"), 1000));
        Assert.Equal("Grüße aus Köln", FileText.Read(folder.Sub("utf16.txt"), 1000));
        Assert.Equal("Grüße aus Köln", FileText.Read(folder.Sub("utf16be.txt"), 1000));
        Assert.Equal("plain words without a mark", FileText.Read(folder.Sub("utf16-no-mark.txt"), 1000));
        Assert.Equal("Grüße aus Köln", FileText.Read(folder.Sub("latin1.txt"), 1000));
        Assert.Equal("class Program { }", FileText.Read(folder.Sub("code.cs"), 1000));
        Assert.Equal("words in a file without extension", FileText.Read(folder.Sub("no-extension"), 1000));
    }

    [Fact]
    public void Only_as_much_as_asked_for_is_returned()
    {
        using var folder = new TempFolder("text");
        File.WriteAllText(folder.Sub("long.txt"), string.Concat(Enumerable.Repeat("äbc ", 50_000)));
        Assert.Equal("äbc äbc äb", FileText.Read(folder.Sub("long.txt"), 10));
        for (int n = 1000; n < 1008; n++) Assert.Equal(n, FileText.Read(folder.Sub("long.txt"), n)!.Length); // a cut in the middle of a letter does no harm
        Assert.Equal(200_000, FileText.Read(folder.Sub("long.txt"), 5_000_000)!.Length);
        Assert.Equal(5, FileText.Read(Samples.Docx(folder.Sub("a.docx"), "Quarterly budget"), 5)!.Length);
        Assert.Null(FileText.Read(folder.Sub("long.txt"), 0));
    }

    [Fact]
    public void Things_that_have_no_text_give_null_and_never_throw()
    {
        using var folder = new TempFolder("text");
        byte[] noise = new byte[4096];
        new Random(3).NextBytes(noise);
        noise[10] = 0;
        foreach (string name in new[] { "a.bin", "a.exe", "a.txt", "a.pdf", "a.docx", "a.xlsx", "a.pptx", "a.odt", "noext" })
        {
            File.WriteAllBytes(folder.Sub(name), noise);
            Assert.Null(FileText.Read(folder.Sub(name), 1000));
        }
        File.WriteAllBytes(folder.Sub("empty.txt"), []);
        Assert.Null(FileText.Read(folder.Sub("empty.txt"), 1000));
        Assert.Null(FileText.Read(folder.Sub("missing.txt"), 1000));
        Assert.Null(FileText.Read(folder.Path, 1000));
        Assert.Null(FileText.Read("", 1000));
        Assert.Null(FileText.Read("\0", 1000));
        // A zip that is no document, a document with a part that is no XML, and one that asks for a DTD.
        Assert.Null(FileText.Read(Samples.Zip(folder.Sub("other.docx"), ("readme.txt", "hello")), 1000));
        Assert.Null(FileText.Read(Samples.Zip(folder.Sub("broken.docx"), ("word/document.xml", "<w:document><w:body>")), 1000));
        Assert.Null(FileText.Read(Samples.Zip(folder.Sub("dtd.docx"), ("word/document.xml",
            "<?xml version=\"1.0\"?><!DOCTYPE d [<!ENTITY a \"aaaaaaaaaa\">]><d xmlns:w=\"x\"><w:t>&a;</w:t></d>")), 1000));

        using (var locked = new FileStream(folder.Sub("locked.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            locked.Write("text"u8);
            locked.Flush();
            if (OperatingSystem.IsWindows()) Assert.Null(FileText.Read(folder.Sub("locked.txt"), 1000));
        }

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        File.WriteAllText(folder.Sub("ok.txt"), "text");
        Assert.ThrowsAny<OperationCanceledException>(() => FileText.Read(folder.Sub("ok.txt"), 1000, cancelled.Token));
    }

    [Fact]
    public void Excerpt_shows_the_place_of_the_words()
    {
        string body = "First line.\nThe Résumé of Zoë\tis on the second line, and a lot more text follows it to the very end of this sample.";
        Assert.Equal("…. The Résumé of Zoë is on…", SearchEngine.Excerpt(body, "resume of zoe", 6));
        Assert.Equal("First line. The R…", SearchEngine.Excerpt(body, "FIRST", 12));
        Assert.Equal("…s sample.", SearchEngine.Excerpt(body, "sample.", 2));
        // Not found as a whole: the longest word that is there.
        Assert.Contains("second", SearchEngine.Excerpt(body, "zzz second", 5));
        Assert.Null(SearchEngine.Excerpt(body, "nowhere", 10));
    }
}
