using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace OddExplorer.Engine;

/// <summary>
/// The readable text of a file: for the content index and for the app's preview. Plain text and code, PDF, the
/// zipped XML formats of Word, Excel, PowerPoint and LibreOffice, HTML and simple RTF. A file it cannot read
/// (binary, broken, locked, password, online-only) gives null. It never fetches a cloud placeholder's data.
/// </summary>
public static class FileText
{
    /// <summary>Text of at most <paramref name="maxChars"/> characters, or null. Only throws OperationCanceledException.</summary>
    public static string? Read(string path, int maxChars, CancellationToken ct = default) => Extract(path, maxChars, ct, null, true);

    private const long MaxDocumentBytes = 256L * 1024 * 1024;   // a PDF or office file bigger than this is not opened
    private const long MaxUnzippedBytes = 128L * 1024 * 1024;   // per XML part: guards against zip bombs

    private static readonly HashSet<string> s_textExtensions = new(StringComparer.Ordinal)
    {
        "txt", "md", "markdown", "log", "csv", "tsv", "tex", "nfo", "srt", "vtt", "org", "rst", "adoc", "text", "readme",
        "c", "h", "cpp", "cc", "cxx", "hpp", "hh", "hxx", "cs", "fs", "fsx", "vb", "java", "kt", "kts", "scala", "groovy", "go", "rs",
        "swift", "m", "mm", "py", "pyw", "rb", "php", "pl", "pm", "lua", "r", "jl", "dart", "js", "mjs", "cjs", "jsx", "ts", "tsx", "vue",
        "svelte", "css", "scss", "sass", "less", "json", "jsonc", "json5", "xml", "xsl", "xslt", "xsd", "yaml", "yml", "toml", "ini",
        "cfg", "conf", "sh", "bash", "zsh", "fish", "ps1", "psm1", "psd1", "bat", "cmd", "sql", "asm", "s", "cmake", "make", "mk",
        "gradle", "csproj", "fsproj", "vbproj", "sln", "slnx", "props", "targets", "xaml", "axaml", "razor", "cshtml", "proto",
        "graphql", "gql", "tf", "hcl", "el", "clj", "cljs", "ex", "exs", "erl", "hs", "ml", "pas", "d", "nim", "zig", "gd", "glsl",
        "hlsl", "wgsl", "gitignore", "editorconfig", "env", "properties", "svg", "desktop", "plist", "reg", "diff", "patch",
    };

    private static readonly HashSet<string> s_documentExtensions = new(StringComparer.Ordinal)
    {
        "pdf", "docx", "docm", "dotx", "xlsx", "xlsm", "pptx", "pptm", "ppsx", "odt", "ods", "odp", "html", "htm", "xhtml", "rtf",
    };

    /// <summary>Does the content index read files with this extension (lower case, no dot)?</summary>
    internal static bool Handles(string extension, ITextInPictures? pictures) =>
        s_textExtensions.Contains(extension) || s_documentExtensions.Contains(extension) || SafeCanRead(pictures, extension);

    private static bool SafeCanRead(ITextInPictures? pictures, string extension)
    {
        try { return pictures is not null && pictures.CanRead(extension); }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    /// <summary><paramref name="sniffUnknown"/>: also try files with an unknown extension if they look like text.</summary>
    internal static string? Extract(string path, int maxChars, CancellationToken ct, ITextInPictures? pictures, bool sniffUnknown)
    {
        if (string.IsNullOrEmpty(path) || maxChars <= 0) return null;
        ct.ThrowIfCancellationRequested();
        try
        {
            if (CloudFiles.IsPlaceholder(path)) return null;
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0 || info.Length == 0) return null;
            string extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            int byteBudget = (int)Math.Min(int.MaxValue / 2, (long)maxChars * 8);
            string? text;
            switch (extension)
            {
                case "pdf":
                    text = info.Length > MaxDocumentBytes ? null : Pdf(path, maxChars, ct);
                    break;
                case "docx": case "docm": case "dotx":
                    text = info.Length > MaxDocumentBytes ? null : Word(path, maxChars, ct);
                    break;
                case "xlsx": case "xlsm":
                    text = info.Length > MaxDocumentBytes ? null : Excel(path, maxChars, ct);
                    break;
                case "pptx": case "pptm": case "ppsx":
                    text = info.Length > MaxDocumentBytes ? null : PowerPoint(path, maxChars, ct);
                    break;
                case "odt": case "ods": case "odp":
                    text = info.Length > MaxDocumentBytes ? null : OpenDocument(path, maxChars, ct);
                    break;
                case "html": case "htm": case "xhtml":
                    text = PlainText(path, byteBudget) is { } html ? Html(html, maxChars) : null;
                    break;
                case "rtf":
                    text = PlainText(path, byteBudget) is { } rtf ? Rtf(rtf, maxChars) : null;
                    break;
                default:
                    if (SafeCanRead(pictures, extension)) text = pictures!.ReadText(path, ct);
                    else if (sniffUnknown || s_textExtensions.Contains(extension)) text = PlainText(path, maxChars);
                    else text = null;
                    break;
            }
            if (string.IsNullOrWhiteSpace(text)) return null;
            return text.Length > maxChars ? text[..maxChars] : text;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is not OutOfMemoryException and not StackOverflowException)
        {
            // Broken PDF, password, locked file, bad zip, odd XML: this file has no text for us. Parsers of
            // other people's files throw many kinds of exception; none of them may stop the app.
            return null;
        }
    }

    // ---- plain text ----

    /// <summary>Decodes a text file; null when it looks binary.</summary>
    internal static string? PlainText(string path, int maxChars)
    {
        int wanted = (int)Math.Min(Math.Min(int.MaxValue / 2, (long)maxChars * 4 + 4), 64L * 1024 * 1024);
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
        {
            bytes = new byte[(int)Math.Min(wanted, stream.Length)];
            int read = 0;
            while (read < bytes.Length)
            {
                int n = stream.Read(bytes, read, bytes.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < bytes.Length) Array.Resize(ref bytes, read);
        }
        return Decode(bytes, maxChars);
    }

    internal static string? Decode(byte[] bytes, int maxChars)
    {
        if (bytes.Length == 0) return null;
        string text;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) text = Encoding.Unicode.GetString(bytes, 2, (bytes.Length - 2) & ~1);
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) text = Encoding.BigEndianUnicode.GetString(bytes, 2, (bytes.Length - 2) & ~1);
        else
        {
            ReadOnlySpan<byte> head = bytes.AsSpan(0, Math.Min(bytes.Length, 8192));
            int zeros = 0, control = 0, evenZeros = 0, oddZeros = 0;
            for (int i = 0; i < head.Length; i++)
            {
                byte b = head[i];
                if (b == 0)
                {
                    zeros++;
                    if ((i & 1) == 0) evenZeros++; else oddZeros++;
                }
                else if (b < 0x20 && b != '\t' && b != '\n' && b != '\r' && b != 0x0C && b != 0x1B) control++;
            }
            if (zeros > 0)
            {
                // UTF-16 without a mark has a zero in every other byte for Latin text; anything else with zeros is binary.
                bool little = oddZeros > head.Length / 4 && evenZeros < head.Length / 40 + 1;
                bool big = evenZeros > head.Length / 4 && oddZeros < head.Length / 40 + 1;
                if (!little && !big) return null;
                text = (little ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(bytes, 0, bytes.Length & ~1);
            }
            else
            {
                if (control > head.Length / 10) return null;
                try
                {
                    // The read may have cut a character in half at the end: leave the cut one off.
                    int length = bytes.Length;
                    int back = 0;
                    while (back < 3 && length - back > 0 && (bytes[length - back - 1] & 0xC0) == 0x80) back++;
                    if (length - back > 0 && bytes[length - back - 1] >= 0xC0)
                    {
                        byte lead = bytes[length - back - 1];
                        int need = lead >= 0xF0 ? 3 : lead >= 0xE0 ? 2 : 1;
                        if (back < need) length -= back + 1;
                    }
                    text = new UTF8Encoding(false, true).GetString(bytes, 0, length);
                }
                catch (DecoderFallbackException)
                {
                    text = Encoding.Latin1.GetString(bytes); // an old one-byte encoding: close enough to search in
                }
            }
        }
        return text.Length > maxChars ? text[..maxChars] : text;
    }

    // ---- PDF ----

    private static string? Pdf(string path, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        using PdfDocument document = PdfDocument.Open(path);
        foreach (Page page in document.GetPages())
        {
            ct.ThrowIfCancellationRequested();
            double lastBottom = double.NaN;
            foreach (Word word in page.GetWords())
            {
                // Words on one line share a baseline; a new baseline is a new line.
                double bottom = word.BoundingBox.Bottom;
                if (!double.IsNaN(lastBottom) && Math.Abs(bottom - lastBottom) > Math.Max(2, word.BoundingBox.Height * 0.5)) sb.Append('\n');
                else if (sb.Length > 0 && sb[^1] != '\n') sb.Append(' ');
                sb.Append(word.Text);
                lastBottom = bottom;
            }
            sb.Append('\n');
            if (sb.Length >= maxChars) break;
        }
        return sb.ToString();
    }

    // ---- zipped XML ----

    private static XmlReader Xml(Stream stream) => XmlReader.Create(new CappedStream(stream, MaxUnzippedBytes), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = true,
    });

    // Walks one XML part. Text of the elements named in `text` is taken; the end of a `paragraph` element is a
    // line break. Text is read as nodes, so nothing is skipped the way ReadElementContentAsString would.
    private static void Collect(XmlReader xml, StringBuilder sb, int maxChars, CancellationToken ct, Func<string, bool> text,
        Func<string, bool> paragraph, Func<XmlReader, string?>? onElement = null)
    {
        int depthOfText = -1;
        while (sb.Length < maxChars && xml.Read())
        {
            ct.ThrowIfCancellationRequested();
            switch (xml.NodeType)
            {
                case XmlNodeType.Element:
                    if (onElement?.Invoke(xml) is { } insert) sb.Append(insert);
                    if (!xml.IsEmptyElement && text(xml.LocalName)) depthOfText = xml.Depth;
                    else if (xml.IsEmptyElement && paragraph(xml.LocalName)) sb.Append('\n');
                    break;
                case XmlNodeType.Text:
                case XmlNodeType.SignificantWhitespace:
                case XmlNodeType.Whitespace:
                case XmlNodeType.CDATA:
                    if (depthOfText >= 0 && xml.Depth > depthOfText) sb.Append(xml.Value);
                    break;
                case XmlNodeType.EndElement:
                    if (xml.Depth == depthOfText) depthOfText = -1;
                    if (paragraph(xml.LocalName)) sb.Append('\n');
                    break;
            }
        }
    }

    private static string? Word(string path, int maxChars, CancellationToken ct)
    {
        using ZipArchive zip = ZipFile.OpenRead(path);
        var sb = new StringBuilder();
        foreach (string part in new[] { "word/document.xml", "word/footnotes.xml", "word/endnotes.xml" })
        {
            ZipArchiveEntry? entry = zip.GetEntry(part);
            if (entry is null) continue;
            using XmlReader xml = Xml(entry.Open());
            Collect(xml, sb, maxChars, ct, n => n == "t", n => n == "p",
                x => x.LocalName switch { "tab" => "\t", "br" or "cr" => "\n", _ => null });
        }
        return sb.ToString();
    }

    private static string? Excel(string path, int maxChars, CancellationToken ct)
    {
        using ZipArchive zip = ZipFile.OpenRead(path);
        var sb = new StringBuilder();
        // Texts of all cells live once in sharedStrings; sheets hold numbers and texts written in place.
        if (zip.GetEntry("xl/sharedStrings.xml") is { } shared)
        {
            using XmlReader xml = Xml(shared.Open());
            Collect(xml, sb, maxChars, ct, n => n == "t", n => n == "si");
        }
        foreach (ZipArchiveEntry sheet in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            if (sb.Length >= maxChars) break;
            using XmlReader xml = Xml(sheet.Open());
            // A cell with t="s" only holds the number of a shared string: not text.
            bool sharedCell = false;
            Collect(xml, sb, maxChars, ct, n => n == "t" || (n == "v" && !sharedCell), n => n == "row", x =>
            {
                if (x.LocalName == "c")
                {
                    sharedCell = x.GetAttribute("t") == "s";
                    return " ";
                }
                return null;
            });
        }
        return sb.ToString();
    }

    private static string? PowerPoint(string path, int maxChars, CancellationToken ct)
    {
        using ZipArchive zip = ZipFile.OpenRead(path);
        var sb = new StringBuilder();
        static int Number(string name)
        {
            int n = 0;
            foreach (char c in Path.GetFileNameWithoutExtension(name))
                if (char.IsAsciiDigit(c)) n = n * 10 + (c - '0');
            return n;
        }
        var parts = zip.Entries
            .Where(e => (e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) ||
                         e.FullName.StartsWith("ppt/notesSlides/notesSlide", StringComparison.OrdinalIgnoreCase)) &&
                        e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName.Contains("notes", StringComparison.OrdinalIgnoreCase) ? 1 : 0).ThenBy(e => Number(e.FullName));
        foreach (ZipArchiveEntry slide in parts)
        {
            if (sb.Length >= maxChars) break;
            using XmlReader xml = Xml(slide.Open());
            Collect(xml, sb, maxChars, ct, n => n == "t", n => n == "p", x => x.LocalName == "br" ? "\n" : null);
        }
        return sb.ToString();
    }

    private static string? OpenDocument(string path, int maxChars, CancellationToken ct)
    {
        using ZipArchive zip = ZipFile.OpenRead(path);
        ZipArchiveEntry? content = zip.GetEntry("content.xml");
        if (content is null) return null;
        var sb = new StringBuilder();
        using XmlReader xml = Xml(content.Open());
        Collect(xml, sb, maxChars, ct, n => n == "body", n => n is "p" or "h" or "table-row",
            x => x.LocalName switch { "tab" => "\t", "s" => " ", "line-break" => "\n", "table-cell" => " ", _ => null });
        return sb.ToString();
    }

    /// <summary>Stops a zip entry that unpacks to far more than any real document would.</summary>
    private sealed class CappedStream(Stream inner, long limit) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            _read += n;
            if (_read > limit) throw new InvalidDataException("Too much data in one part of the document.");
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---- HTML ----

    internal static string Html(string html, int maxChars)
    {
        var sb = new StringBuilder(Math.Min(html.Length, 1 << 20));
        int i = 0;
        while (i < html.Length && sb.Length < maxChars)
        {
            char c = html[i];
            if (c != '<')
            {
                int next = html.IndexOf('<', i);
                if (next < 0) next = html.Length;
                sb.Append(html, i, next - i);
                i = next;
                continue;
            }
            if (html.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3;
                continue;
            }
            int close = html.IndexOf('>', i + 1);
            if (close < 0) break;
            ReadOnlySpan<char> tag = html.AsSpan(i + 1, close - i - 1).Trim();
            bool closing = tag.StartsWith("/");
            if (closing) tag = tag[1..];
            int nameEnd = 0;
            while (nameEnd < tag.Length && char.IsAsciiLetterOrDigit(tag[nameEnd])) nameEnd++;
            string name = tag[..nameEnd].ToString().ToLowerInvariant();
            i = close + 1;
            if (!closing && name is "script" or "style" or "noscript" or "template")
            {
                // What is in these is not what someone reads on the page.
                int end = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                if (end < 0) break;
                int after = html.IndexOf('>', end);
                i = after < 0 ? html.Length : after + 1;
                continue;
            }
            switch (name)
            {
                case "br": case "p": case "div": case "li": case "tr": case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                case "section": case "article": case "header": case "footer": case "blockquote": case "pre": case "table": case "ul": case "ol": case "title":
                    sb.Append('\n');
                    break;
                default:
                    sb.Append(' ');
                    break;
            }
        }
        return Tidy(WebUtility.HtmlDecode(sb.ToString()));
    }

    // Runs of blanks become one, and empty lines go.
    private static string Tidy(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool space = false, newline = true;
        foreach (char c in text)
        {
            if (c == '\n' || c == '\r')
            {
                if (!newline) sb.Append('\n');
                newline = true;
                space = false;
            }
            else if (char.IsWhiteSpace(c) || c == '\u00A0') space = !newline;
            else
            {
                if (space) sb.Append(' ');
                sb.Append(c);
                space = false;
                newline = false;
            }
        }
        return sb.ToString().TrimEnd();
    }

    // ---- RTF (the simple kind: text, paragraphs, \'hh and \uN characters) ----

    internal static string? Rtf(string rtf, int maxChars)
    {
        if (!rtf.StartsWith("{\\rtf", StringComparison.Ordinal)) return null;
        var sb = new StringBuilder();
        var skipStack = new Stack<bool>();
        bool skip = false;
        int unicodeSkip = 1, pendingSkip = 0;
        int i = 0;
        while (i < rtf.Length && sb.Length < maxChars)
        {
            char c = rtf[i];
            if (c == '{') { skipStack.Push(skip); i++; continue; }
            if (c == '}') { skip = skipStack.Count > 0 && skipStack.Pop(); i++; continue; }
            if (c == '\\')
            {
                i++;
                if (i >= rtf.Length) break;
                char n = rtf[i];
                if (n is '\\' or '{' or '}')
                {
                    if (pendingSkip > 0) pendingSkip--;
                    else if (!skip) sb.Append(n);
                    i++;
                    continue;
                }
                if (n == '*') { skip = true; i++; continue; } // {\*\something ...}: not text
                if (n == '\'')
                {
                    if (i + 2 < rtf.Length && int.TryParse(rtf.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out int code))
                    {
                        if (pendingSkip > 0) pendingSkip--;
                        else if (!skip) sb.Append((char)code); // Latin-1: right for Western text, close for the rest
                    }
                    i += 3;
                    continue;
                }
                if (n is '~') { if (!skip) sb.Append(' '); i++; continue; }
                if (!char.IsAsciiLetter(n)) { i++; continue; }
                int start = i;
                while (i < rtf.Length && char.IsAsciiLetter(rtf[i])) i++;
                string word = rtf[start..i];
                int numberStart = i;
                if (i < rtf.Length && rtf[i] == '-') i++;
                while (i < rtf.Length && char.IsAsciiDigit(rtf[i])) i++;
                bool hasNumber = int.TryParse(rtf.AsSpan(numberStart, i - numberStart), out int number);
                if (i < rtf.Length && rtf[i] == ' ') i++;
                switch (word)
                {
                    case "par": case "line": case "sect": case "page": case "row":
                        if (!skip) sb.Append('\n');
                        break;
                    case "tab": case "cell":
                        if (!skip) sb.Append('\t');
                        break;
                    case "uc":
                        if (hasNumber) unicodeSkip = Math.Clamp(number, 0, 8);
                        break;
                    case "u":
                        if (hasNumber && !skip) sb.Append((char)(ushort)(short)number);
                        pendingSkip = unicodeSkip; // the plain-text stand-in that follows
                        break;
                    case "fonttbl": case "colortbl": case "stylesheet": case "info": case "pict": case "object": case "header":
                    case "footer": case "footnote": case "themedata": case "datastore": case "generator": case "xmlnstbl": case "listtable":
                    case "listoverridetable": case "rsidtbl": case "latentstyles": case "fldinst":
                        skip = true;
                        break;
                }
                continue;
            }
            if (c is '\r' or '\n') { i++; continue; }
            if (pendingSkip > 0) pendingSkip--;
            else if (!skip) sb.Append(c);
            i++;
        }
        return sb.ToString();
    }
}
