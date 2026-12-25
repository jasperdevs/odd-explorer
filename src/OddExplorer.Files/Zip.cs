using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace OddExplorer.Files;

/// <summary>What an archive says about itself, made safe: no name in it can lead out of the folder it is unpacked into.</summary>
internal static class Zip
{
    /// <param name="Parts">The way to it, without "..", drive letters or empty names.</param>
    /// <param name="Mode">The rights and the kind as Unix keeps them. 0: not known.</param>
    public sealed record Packed(ZipArchiveEntry Source, string[] Parts, bool IsFolder, int Mode)
    {
        public bool IsLink => (Mode & 0xF000) == 0xA000;
        public DateTime ModifiedUtc => Source.LastWriteTime.UtcDateTime;
    }

    public static bool IsZip(string name) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Throws DiskException(Damaged) for what is no zip.</summary>
    public static ZipArchive Open(Source source)
    {
        try { return new ZipArchive(new SourceStream(source), ZipArchiveMode.Read, false, NameEncoding); }
        catch (Exception e) when (e is InvalidDataException or IOException and not DiskException) { source.Dispose(); throw new DiskException(ProblemKind.Damaged, 0, source.Path, e.Message); }
        catch { source.Dispose(); throw; }
    }

    /// <param name="refused">Names that nothing can be made of.</param>
    public static List<Packed> List(ZipArchive archive, Action<string>? refused = null)
    {
        var list = new List<Packed>();
        foreach (var entry in archive.Entries)
        {
            // Some old programs on Windows write "\" where "/" belongs.
            string name = entry.FullName.Replace('\\', '/');
            string[] parts = [.. name.Split('/').Where(p => p is not ("" or "."))];
            if (parts.Length == 0) continue;
            if (parts.Contains("..") || name.Contains('\0')) { refused?.Invoke(entry.FullName); continue; }
            if (parts[0] == "__MACOSX") continue;   // notes that only a Mac understands, and only from its own program
            int mode = entry.ExternalAttributes >>> 16;
            list.Add(new Packed(entry, parts, name[^1] == '/' || (mode & 0xF000) == 0x4000, mode));
        }
        return list;
    }

    // ---- Names ----

    public static readonly Encoding NameEncoding = new Names8();

    /// <summary>For names without the note "this is UTF-8". Many programs forget the note; the others mean the old letters of their system.</summary>
    private sealed class Names8 : Encoding
    {
        private static readonly UTF8Encoding Strict = new(false, true);
        private static readonly Encoding Old = OldLetters();

        private static Encoding OldLetters()
        {
            var pages = CodePagesEncodingProvider.Instance;
            try { return pages.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage) ?? pages.GetEncoding(437)!; }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { return pages.GetEncoding(437)!; }
        }

        private static Encoding For(byte[] bytes, int index, int count)
        {
            try { Strict.GetCharCount(bytes, index, count); return Strict; } catch (DecoderFallbackException) { return Old; }
        }

        public override int GetByteCount(char[] chars, int index, int count) => UTF8.GetByteCount(chars, index, count);
        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) => UTF8.GetBytes(chars, charIndex, charCount, bytes, byteIndex);
        public override int GetCharCount(byte[] bytes, int index, int count) => For(bytes, index, count).GetCharCount(bytes, index, count);
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex) => For(bytes, byteIndex, byteCount).GetChars(bytes, byteIndex, byteCount, chars, charIndex);
        public override int GetMaxByteCount(int charCount) => UTF8.GetMaxByteCount(charCount);
        public override int GetMaxCharCount(int byteCount) => UTF8.GetMaxCharCount(byteCount);
    }

    /// <summary>A name that this drive can hold, as near as possible to the one in the archive.</summary>
    public static string Fitting(Names.Rules rules, string folder, string name)
    {
        for (int i = 0; i < 4; i++)
            switch (rules.Check(folder, name))
            {
                case NameProblem.Letters: name = string.Concat(name.Select(c => rules.Letters.Contains(c) && c != ' ' || c < 32 && rules.LikeWindows ? '_' : c)); break;
                case NameProblem.EndsWithDotOrSpace: name = name.TrimEnd('.', ' ') + "_"; break;
                case NameProblem.Reserved or NameProblem.Empty: name = "_" + name.Trim(); break;
                case NameProblem.TooLong when name.Length > 60:
                    string extension = Names.Extension(name), start = name[..^extension.Length];
                    int most = Math.Max(1, 255 - Encoding.UTF8.GetByteCount(extension));
                    while (start.Length > 1 && Encoding.UTF8.GetByteCount(start) > most) start = start[..^(char.IsLowSurrogate(start[^1]) && start.Length > 2 ? 2 : 1)];
                    name = start + extension;
                    break;
                default: return name;
            }
        return name;
    }

    // ---- Kinds that packing makes no smaller ----

    private static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".bz2", ".xz", ".zst", ".br", ".cab", ".jar", ".apk", ".docx", ".xlsx", ".pptx", ".odt", ".epub", ".msix", ".nupkg",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".avif", ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".flac",
    };
    public static CompressionLevel LevelFor(string name) => Small.Contains(Path.GetExtension(name)) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
}

/// <summary>The check number of zip files.</summary>
internal struct Crc32()
{
    private static readonly uint[][] Tables = Make();
    private uint _value = 0xFFFFFFFF;
    public readonly uint Value => ~_value;

    private static uint[][] Make()
    {
        var tables = new uint[8][];
        for (int t = 0; t < 8; t++) tables[t] = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            tables[0][i] = c;
        }
        for (int t = 1; t < 8; t++) for (int i = 0; i < 256; i++) tables[t][i] = tables[0][(byte)tables[t - 1][i]] ^ (tables[t - 1][i] >> 8);
        return tables;
    }

    public void Add(ReadOnlySpan<byte> data)
    {
        uint c = _value;
        var t = Tables;
        for (; data.Length >= 8; data = data[8..])
        {
            uint a = c ^ BinaryPrimitives.ReadUInt32LittleEndian(data), b = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            c = t[7][(byte)a] ^ t[6][(byte)(a >> 8)] ^ t[5][(byte)(a >> 16)] ^ t[4][a >> 24] ^ t[3][(byte)b] ^ t[2][(byte)(b >> 8)] ^ t[1][(byte)(b >> 16)] ^ t[0][b >> 24];
        }
        foreach (byte one in data) c = t[0][(byte)(c ^ one)] ^ (c >> 8);
        _value = c;
    }
}

/// <summary>A file that is open for reading, for what wants a stream. Reads whole sectors, as reading past the memory of the system needs it.</summary>
internal sealed class SourceStream(Source source) : Stream
{
    private const int Size = 1 << 18;
    private Aligned? _block = Aligned.Rent(Size);
    private long _start, _position;
    private int _count;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => source.Info.Size;
    public override long Position { get => _position; set => _position = value; }

    public override int Read(Span<byte> buffer)
    {
        if (_block == null) throw new ObjectDisposedException(source.Path);
        if (buffer.Length == 0 || _position >= Length) return 0;
        if (_position < _start || _position >= _start + _count)
        {
            long start = _position & ~4095L;
            _count = 0;
            _count = source.Read(start, _block.Span[..Size]);
            _start = start;
            if (_position >= _start + _count) return 0;   // it became shorter
        }
        int from = (int)(_position - _start), count = Math.Min(buffer.Length, _count - from);
        _block.Span.Slice(from, count).CopyTo(buffer);
        _position += count;
        return count;
    }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override long Seek(long offset, SeekOrigin origin)
    {
        long to = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => Length + offset };
        return _position = to >= 0 ? to : throw new IOException("Before the beginning");   // how it is found out that a file is too small for an archive
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing && _block is { } block) { _block = null; Aligned.Return(block); source.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>A new file, for what wants a stream to write to. It gathers small pieces, and may go back to correct what it wrote.</summary>
internal sealed class PartStream(Part part) : Stream
{
    private readonly byte[] _gathered = new byte[1 << 18];
    private int _count;
    private long _start, _length;
    /// <summary>Something went wrong: nobody wants the end of it any more.</summary>
    public bool IsGivenUp { get; set; }
    public override bool CanRead => false;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => Math.Max(_length, _start + _count);
    public override long Position { get => _start + _count; set { if (value == Position) return; Flush(); _start = value; } }

    public override void Write(ReadOnlySpan<byte> data)
    {
        if (IsGivenUp) return;
        while (data.Length > 0)
        {
            int count = Math.Min(data.Length, _gathered.Length - _count);
            data[..count].CopyTo(_gathered.AsSpan(_count));
            _count += count;
            data = data[count..];
            if (_count == _gathered.Length) Flush();
        }
    }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Flush()
    {
        if (_count == 0) return;
        if (!IsGivenUp) part.Write(_start, _gathered.AsSpan(0, _count));
        _start += _count;
        _count = 0;
        _length = Math.Max(_length, _start);
    }
    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
