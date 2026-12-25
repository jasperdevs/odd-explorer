using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace OddExplorer.Shell;

/// <summary>
/// Facts from the first bytes of common files, the same on all systems. It jumps from part to part and never reads the pictures or the
/// sound themselves. A broken file ends in an exception, which the caller takes for "nothing to say".
/// </summary>
internal static class Headers
{
    internal static Dictionary<string, string> Read(string path, CancellationToken ct)
    {
        var facts = new Dictionary<string, string>();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        byte[] start = new byte[64];
        int length = file.ReadAtLeast(start, start.Length, false);
        // What was found before a broken place is still true.
        Quiet.Try(() => Read(file, start.AsSpan(0, length), facts, ct));
        return facts;
    }

    private static void Read(Stream file, ReadOnlySpan<byte> s, Dictionary<string, string> facts, CancellationToken ct)
    {
        if (s.Length < 12) return;
        if (s.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) facts["Size"] = Words.Size(Big32(s[16..]), Big32(s[20..]));
        else if (s.StartsWith("GIF8"u8)) facts["Size"] = Words.Size(Little16(s[6..]), Little16(s[8..]));
        else if (s.StartsWith("BM"u8) && Little32(s[14..]) >= 40) facts["Size"] = Words.Size(Little32(s[18..]), Math.Abs(Little32(s[22..])));
        else if (s.StartsWith("RIFF"u8) && s[8..].StartsWith("WEBP"u8)) WebP(s, facts);
        else if (s.StartsWith("RIFF"u8) && s[8..].StartsWith("WAVE"u8)) Wave(file, facts, ct);
        else if (s.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8])) Jpeg(file, facts, ct);
        else if (s.StartsWith("fLaC"u8)) Flac(file, facts, ct);
        else if (s.StartsWith("ID3"u8) || s[0] == 0xFF && (s[1] & 0xE6) == 0xE2) Mp3(file, s, facts);
        else if (s[4..].StartsWith("ftyp"u8) || s[4..].StartsWith("moov"u8)) Boxes(file, 0, file.Length, facts, new Movie(), ct);
        else if (s.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3])) Matroska(file, facts, ct);
        else if (s.StartsWith("PK\x03\x04"u8) && Path.GetExtension(((FileStream)file).Name).ToLowerInvariant() is ".docx" or ".docm" or ".xlsx" or ".xlsm" or ".pptx" or ".pptm" or ".odt" or ".ods" or ".odp") Office(file, facts);
    }

    private static int Big32(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadInt32BigEndian(s);
    private static int Little32(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadInt32LittleEndian(s);
    private static int Big16(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16BigEndian(s);
    private static int Little16(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16LittleEndian(s);

    /// <summary>No part that is of use here is larger, except covers, and those are not wanted.</summary>
    private static byte[] Take(Stream file, long count, int limit = 1 << 20)
    {
        byte[] data = new byte[Math.Clamp(count, 0, limit)];
        return data[..file.ReadAtLeast(data, data.Length, false)];
    }

    private static void Add(Dictionary<string, string> facts, string name, string? value)
    {
        if (value?.Trim('\0', ' ') is { Length: > 0 } text) facts.TryAdd(name, text);
    }

    private static void AddLength(Dictionary<string, string> facts, double seconds)
    {
        if (seconds is > 0 and < 1e8) facts.TryAdd("Length", Words.Length(TimeSpan.FromSeconds(seconds)));
    }

    private static void WebP(ReadOnlySpan<byte> s, Dictionary<string, string> facts)
    {
        var (width, height) = s[12..16] switch
        {
            [.., (byte)'X'] => (1 + s[24] + (s[25] << 8) + (s[26] << 16), 1 + s[27] + (s[28] << 8) + (s[29] << 16)),
            [.., (byte)'L'] => (1 + (Little32(s[21..]) & 0x3FFF), 1 + (Little32(s[21..]) >> 14 & 0x3FFF)),
            _ => (Little16(s[26..]) & 0x3FFF, Little16(s[28..]) & 0x3FFF),
        };
        facts["Size"] = Words.Size(width, height);
    }

    private static void Wave(Stream file, Dictionary<string, string> facts, CancellationToken ct)
    {
        file.Position = 12;
        for (int perSecond = 0; !ct.IsCancellationRequested;)
        {
            byte[] head = Take(file, 8);
            if (head.Length < 8) return;
            uint size = (uint)Little32(head.AsSpan(4));
            if (head.AsSpan().StartsWith("data"u8))
            {
                if (perSecond > 0) AddLength(facts, (double)Math.Min(size, file.Length - file.Position) / perSecond);
                return;
            }
            long next = file.Position + size + (size & 1);
            if (head.AsSpan().StartsWith("fmt "u8)) perSecond = Little32(Take(file, 16).AsSpan(8));
            file.Position = next;
        }
    }

    private static void Jpeg(Stream file, Dictionary<string, string> facts, CancellationToken ct)
    {
        file.Position = 2;
        bool isTurned = false;
        while (!ct.IsCancellationRequested)
        {
            byte[] head = Take(file, 4);
            if (head.Length < 4 || head[0] != 0xFF) return;
            int kind = head[1], size = Big16(head.AsSpan(2)) - 2;
            long next = file.Position + size;
            if (kind == 0xE1 && Take(file, size) is var app && app.AsSpan().StartsWith("Exif\0\0"u8)) Quiet.Try(() => isTurned = Exif(app.AsSpan(6), facts) >= 5);
            // Start of frame, in all its kinds. The other three between them are tables.
            else if (kind is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                byte[] frame = Take(file, 5);
                int height = Big16(frame.AsSpan(1)), width = Big16(frame.AsSpan(3));
                facts["Size"] = isTurned ? Words.Size(height, width) : Words.Size(width, height);
                return;
            }
            else if (kind == 0xDA) return;
            file.Position = next;
        }
    }

    /// <summary>Camera and date. Gives back how the picture is turned: 5 and more is on its side.</summary>
    private static int Exif(ReadOnlySpan<byte> s, Dictionary<string, string> facts)
    {
        bool little = s[0] == 'I';
        int turned = 1, detail = 0;
        string? maker = null, model = null;
        Directory(s, Number32(s[4..], little), facts);
        if (detail > 0) Directory(s, detail, facts);
        // Many write the maker into the model as well.
        Add(facts, "Camera", maker is not null && model is not null && !model.StartsWith(maker.Split(' ')[0], StringComparison.OrdinalIgnoreCase) ? maker + " " + model : model ?? maker);
        return turned;

        void Directory(ReadOnlySpan<byte> s, int place, Dictionary<string, string> facts)
        {
            int count = Number16(s[place..], little);
            for (int i = 0; i < count; i++)
            {
                var entry = s.Slice(place + 2 + i * 12, 12);
                int value = Number32(entry[8..], little);
                switch (Number16(entry, little))
                {
                    case 0x10F: maker = Text(s, entry); break;
                    case 0x110: model = Text(s, entry); break;
                    case 0x112: turned = Number16(entry[8..], little); break;
                    case 0x8769: detail = value; break;
                    case 0x9003 when DateTime.TryParseExact(Text(s, entry), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken):
                        facts.TryAdd("Taken", Words.Date(taken));
                        break;
                }
            }
        }

        string Text(ReadOnlySpan<byte> s, ReadOnlySpan<byte> entry)
        {
            int count = Number32(entry[4..], little);
            return Encoding.UTF8.GetString(count <= 4 ? entry.Slice(8, count) : s.Slice(Number32(entry[8..], little), count)).Trim('\0', ' ');
        }

        static int Number16(ReadOnlySpan<byte> s, bool little) => little ? Little16(s) : Big16(s);
        static int Number32(ReadOnlySpan<byte> s, bool little) => little ? Little32(s) : Big32(s);
    }

    private static void Flac(Stream file, Dictionary<string, string> facts, CancellationToken ct)
    {
        file.Position = 4;
        for (bool last = false; !last && !ct.IsCancellationRequested;)
        {
            byte[] head = Take(file, 4);
            if (head.Length < 4) return;
            last = (head[0] & 0x80) != 0;
            int size = Big32(head) & 0xFFFFFF;
            long next = file.Position + size;
            if ((head[0] & 0x7F) == 0)
            {
                byte[] info = Take(file, 34);
                int rate = Big32(info.AsSpan(10)) >>> 12;
                long samples = (long)(info[13] & 15) << 32 | (uint)Big32(info.AsSpan(14));
                if (rate > 0) AddLength(facts, (double)samples / rate);
            }
            else if ((head[0] & 0x7F) == 4)
            {
                // Vorbis comments: a name of the program, then "TITLE=..." and others.
                byte[] all = Take(file, size);
                int at = 4 + Little32(all);
                int count = Little32(all.AsSpan(at));
                at += 4;
                for (int i = 0; i < count; i++)
                {
                    int length = Little32(all.AsSpan(at));
                    string[] pair = Encoding.UTF8.GetString(all, at + 4, length).Split('=', 2);
                    at += 4 + length;
                    if (pair is [var name, var value] && name.ToUpperInvariant() switch { "TITLE" => "Title", "ARTIST" => "Artist", "ALBUM" => "Album", _ => null } is { } known) Add(facts, known, value);
                }
            }
            file.Position = next;
        }
    }

    private static void Mp3(Stream file, ReadOnlySpan<byte> s, Dictionary<string, string> facts)
    {
        long sound = 0;
        if (s.StartsWith("ID3"u8))
        {
            int version = s[3], size = SevenBits(s[6..]);
            sound = 10 + size;
            file.Position = 10;
            byte[] tag = Take(file, size);
            // Version 2.2 has shorter names and numbers.
            int nameLength = version == 2 ? 3 : 4, headLength = version == 2 ? 6 : 10;
            for (int at = 0; at + headLength < tag.Length && tag[at] != 0;)
            {
                string name = Encoding.ASCII.GetString(tag, at, nameLength);
                var number = tag.AsSpan(at + nameLength);
                int length = version == 2 ? number[0] << 16 | number[1] << 8 | number[2] : version == 4 ? SevenBits(number) : Big32(number);
                at += headLength;
                if (length <= 0 || at + length > tag.Length) break;
                if (name switch { "TIT2" or "TT2" => "Title", "TPE1" or "TP1" => "Artist", "TALB" or "TAL" => "Album", _ => null } is { } known) Add(facts, known, Text(tag.AsSpan(at, length)));
                at += length;
            }
        }

        file.Position = sound;
        byte[] frame = Take(file, 4096);
        int start = 0;
        while (start < frame.Length - 200 && !(frame[start] == 0xFF && (frame[start + 1] & 0xE6) == 0xE2 && (frame[start + 2] & 0xF0) is not 0xF0 and not 0 && (frame[start + 2] & 0x0C) != 0x0C)) start++;
        if (start >= frame.Length - 200) return;
        // MPEG 1 (3), 2 (2) or 2.5 (0), layer 3.
        int kind = frame[start + 1] >> 3 & 3;
        int rate = (kind == 3 ? [44100, 48000, 32000] : kind == 2 ? [22050, 24000, 16000] : (ReadOnlySpan<int>)[11025, 12000, 8000])[frame[start + 2] >> 2 & 3];
        int kilobits = (kind == 3 ? [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320] : (ReadOnlySpan<int>)[0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160])[frame[start + 2] >> 4];
        // Files with a changing rate say in the first frame how many frames there are.
        int info = Math.Max(frame.AsSpan(start, 200).IndexOf("Xing"u8), frame.AsSpan(start, 200).IndexOf("Info"u8));
        if (info > 0 && (frame[start + info + 7] & 1) != 0) AddLength(facts, Big32(frame.AsSpan(start + info + 8)) * (kind == 3 ? 1152.0 : 576.0) / rate);
        else AddLength(facts, (file.Length - sound - start) / (kilobits * 125.0));

        static int SevenBits(ReadOnlySpan<byte> s) => s[0] << 21 | s[1] << 14 | s[2] << 7 | s[3];
        static string Text(ReadOnlySpan<byte> s) => (s[0] switch { 1 => Unicode(s[1..]), 2 => Encoding.BigEndianUnicode.GetString(s[1..]), 3 => Encoding.UTF8.GetString(s[1..]), _ => Encoding.Latin1.GetString(s[1..]) }).TrimEnd('\0').Replace("\0", ", ");
        static string Unicode(ReadOnlySpan<byte> s) => s is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(s[2..]) : Encoding.Unicode.GetString(s is [0xFF, 0xFE, ..] ? s[2..] : s);
    }

    private sealed class Movie { internal long Pixels; }

    /// <summary>MP4, MOV and M4A are boxes in boxes. Only those that lead to the wanted ones are opened.</summary>
    private static void Boxes(Stream file, long start, long end, Dictionary<string, string> facts, Movie movie, CancellationToken ct, int depth = 0)
    {
        for (long at = start; at + 8 <= end && !ct.IsCancellationRequested && depth < 8;)
        {
            file.Position = at;
            byte[] head = Take(file, 16);
            if (head.Length < 8) return;
            long size = (uint)Big32(head), body = at + 8;
            if (size == 1) (size, body) = (BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)), at + 16);
            else if (size == 0) size = end - at;
            if (size < 8) return;
            file.Position = body;
            switch (Encoding.Latin1.GetString(head, 4, 4))
            {
                case "moov" or "trak" or "udta" or "ilst": Boxes(file, body, at + size, facts, movie, ct, depth + 1); break;
                // Four bytes of version come first.
                case "meta": Boxes(file, body + 4, at + size, facts, movie, ct, depth + 1); break;
                case "mvhd":
                    byte[] time = Take(file, 32);
                    bool isLong = time[0] == 1;
                    double unit = Big32(time.AsSpan(isLong ? 20 : 12));
                    if (unit > 0) AddLength(facts, (isLong ? BinaryPrimitives.ReadInt64BigEndian(time.AsSpan(24)) : (uint)Big32(time.AsSpan(16))) / unit);
                    break;
                case "tkhd":
                    byte[] track = Take(file, 96);
                    int matrix = track[0] == 1 ? 52 : 40;
                    int width = Big16(track.AsSpan(matrix + 36)), height = Big16(track.AsSpan(matrix + 40));
                    // A phone held upright films on its side and says so with a matrix whose first number is 0.
                    if (Big32(track.AsSpan(matrix)) == 0) (width, height) = (height, width);
                    if ((long)width * height > movie.Pixels) (movie.Pixels, facts["Size"]) = ((long)width * height, Words.Size(width, height));
                    break;
                case "\u00A9nam": Add(facts, "Title", Entry()); break;
                case "\u00A9ART": Add(facts, "Artist", Entry()); break;
                case "\u00A9alb": Add(facts, "Album", Entry()); break;
            }
            at += size;

            // A "data" box: 8 bytes of head, 8 of kind and language, the text.
            string? Entry() => Take(file, Math.Min(size - 8, 4096)) is { Length: > 16 } data && data.AsSpan(4).StartsWith("data"u8) ? Encoding.UTF8.GetString(data, 16, Math.Min(data.Length, Big32(data)) - 16) : null;
        }
    }

    /// <summary>MKV and WebM: a number for the kind, a number for the size, then the content.</summary>
    private static void Matroska(Stream file, Dictionary<string, string> facts, CancellationToken ct)
    {
        double unit = 1_000_000, length = 0;
        long width = 0, height = 0;
        file.Position = 0;
        Walk(file.Length, 0);
        AddLength(facts, length * unit / 1e9);
        if (width > 0 && height > 0) facts["Size"] = Words.Size(width, height);

        void Walk(long end, int depth)
        {
            while (file.Position < end && !ct.IsCancellationRequested)
            {
                long kind = Number(true), size = Number(false), body = file.Position;
                // The films themselves start here. What is wanted comes before that, or it is not worth the search.
                if (kind is 0x1F43B675 or -1 || size < 0 && kind != 0x18538067) { file.Position = end; return; }
                switch (kind)
                {
                    case 0x18538067 or 0x1549A966 or 0x1654AE6B or 0xAE or 0xE0 when depth < 6: Walk(size < 0 ? end : Math.Min(end, body + size), depth + 1); break;
                    case 0x2AD7B1: unit = Whole(size); break;
                    case 0x4489: length = size == 4 ? BinaryPrimitives.ReadSingleBigEndian(Take(file, 4)) : BinaryPrimitives.ReadDoubleBigEndian(Take(file, 8)); break;
                    case 0xB0 when width == 0: width = Whole(size); break;
                    case 0xBA when height == 0: height = Whole(size); break;
                    case 0x7BA9: Add(facts, "Title", Encoding.UTF8.GetString(Take(file, size, 4096))); break;
                }
                if (size < 0) return;
                file.Position = body + size;
            }
        }

        long Whole(long size) => Take(file, Math.Min(size, 8)).Aggregate(0L, (sum, b) => sum << 8 | b);

        // The first byte says with its zeros how many bytes there are. In kinds the mark stays in. All ones: size not known.
        long Number(bool keepMark)
        {
            int first = file.ReadByte();
            if (first <= 0) return -1;
            int count = byte.LeadingZeroCount((byte)first);
            long value = keepMark ? first : first & (0x7F >> count);
            bool unknown = (first & (0x7F >> count)) == 0x7F >> count;
            for (int i = 0; i < count; i++)
            {
                int next = file.ReadByte();
                unknown &= next == 255;
                value = value << 8 | (uint)next;
            }
            return !keepMark && unknown ? -1 : value;
        }
    }

    /// <summary>Word, Excel, PowerPoint and OpenDocument are ZIP files with a page about themselves.</summary>
    private static void Office(Stream file, Dictionary<string, string> facts)
    {
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
        foreach (string name in (string[])["docProps/core.xml", "docProps/app.xml", "meta.xml"])
        {
            if (zip.GetEntry(name) is not { Length: < 1 << 20 } entry) continue;
            using var stream = entry.Open();
            foreach (var element in XDocument.Load(stream).Descendants())
                switch (element.Name.LocalName)
                {
                    case "title": Add(facts, "Title", element.Value); break;
                    case "creator": Add(facts, "Author", element.Value); break;
                    // Excel and PowerPoint write 0.
                    case "Pages" when element.Value != "0": Add(facts, "Pages", element.Value); break;
                    case "document-statistic" when element.Attributes().FirstOrDefault(a => a.Name.LocalName == "page-count") is { } pages: Add(facts, "Pages", pages.Value); break;
                }
        }
    }
}
