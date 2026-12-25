using System.Buffers.Binary;
using System.IO.Compression;

namespace OddExplorer.Shell;

/// <summary>
/// Turns pictures by a quarter without losing anything. In a photo (JPEG) only the note is changed that says which side is up, so
/// neither the picture nor what the camera wrote is touched. A PNG is not packed with loss, so its pixels are put in their new places.
/// All others would get worse, or lose what is in them, and are left alone.
/// </summary>
public static class PictureTurner
{
    private const int Largest = 1 << 30;

    /// <summary>Goes by the name only.</summary>
    public static bool CanTurn(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".jpe" or ".jfif" or ".png";

    /// <summary>The whole new file, or null when something of it would be lost.</summary>
    internal static byte[]? Turn(byte[] file, bool right) => Quiet.Try(() =>
        file.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) ? Jpeg(file, right) : WebLinks.IsPng(file) ? Png(file, right) : null, null);

    // JPEG. The numbers of the note: 1 is upright, 3 upside down, 6 and 8 on a side, and the others are the same in a mirror.

    internal static int Next(int side, bool right) => (side, right) switch
    {
        (6, true) or (8, false) => 3,
        (3, true) or (1, false) => 8,
        (8, true) or (6, false) => 1,
        (2, true) or (4, false) => 7,
        (7, true) or (5, false) => 4,
        (4, true) or (2, false) => 5,
        (5, true) or (7, false) => 2,
        _ => 6,
    };

    private static byte[]? Jpeg(byte[] file, bool right)
    {
        int exif = 0, exifLength = 0, after = 2, xmp = 0, xmpLength = 0;
        bool hasMore = false;
        for (int at = 2; ;)
        {
            if (at + 4 > file.Length || file[at] != 0xFF)
                return null;
            int kind = file[at + 1];
            if (kind == 0xFF) { at++; continue; }
            if (kind == 0xDA)
                break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 2));
            if (length < 2 || at + 2 + length > file.Length)
                return null;
            var part = file.AsSpan(at + 4, length - 2);
            if (kind == 0xE0 && at == 2)
                after = at + 2 + length;
            else if (kind == 0xE1 && exif == 0 && part.StartsWith("Exif\0\0"u8))
                (exif, exifLength) = (at + 10, length - 8);
            else if (kind == 0xE1 && xmp == 0 && part.StartsWith("http://ns.adobe.com/xap/1.0/\0"u8))
                (xmp, xmpLength) = (at + 4, length - 2);
            else if (kind == 0xE2 && part.StartsWith("MPF\0"u8))
                hasMore = true;
            at += 2 + length;
        }

        if (exif == 0)
        {
            // Pictures behind the first one are found by counting from its start, so nothing may be put in.
            if (hasMore)
                return null;
            byte side = (byte)Next(1, right);
            byte[] note = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM"u8, 0, 42, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, side, 0, 0, 0, 0, 0, 0];
            return TurnXmp([.. file.AsSpan(0, after), .. note, .. file.AsSpan(after)], xmp + (xmp > after ? note.Length : 0), xmpLength, side);
        }

        var tiff = file.AsSpan(exif, exifLength);
        bool little = tiff[0] == 'I';
        int list = (int)Number32(tiff[4..], little), count = Number16(tiff[list..], little), place = count;
        for (int i = 0; i < count; i++)
        {
            var entry = tiff.Slice(list + 2 + i * 12, 12);
            int tag = Number16(entry, little);
            if (tag == 0x112)
            {
                if (Number16(entry[2..], little) != 3 || Number32(entry[4..], little) != 1)
                    return null;
                int side = Next(Number16(entry[8..], little), right);
                byte[] turned = [.. file];
                Put16(turned.AsSpan(exif + list + 2 + i * 12 + 8), side, little);
                return TurnXmp(turned, xmp, xmpLength, side);
            }

            if (tag > 0x112 && place == count)
                place = i;
        }

        // There is no such note yet. All places in there are counted from its start: so the list moves to the end, one longer, and the rest stays.
        int even = exifLength + (exifLength & 1), larger = even - exifLength + 2 + (count + 1) * 12 + 4;
        if (hasMore || exifLength + 8 + larger > 0xFFFF)
            return null;
        byte[] longer = new byte[even + 2 + (count + 1) * 12 + 4];
        tiff.CopyTo(longer);
        Put32(longer.AsSpan(4), (uint)even, little);
        Put16(longer.AsSpan(even), count + 1, little);
        var to = longer.AsSpan(even + 2);
        tiff.Slice(list + 2, place * 12).CopyTo(to);
        var added = to.Slice(place * 12, 12);
        Put16(added, 0x112, little);
        Put16(added[2..], 3, little);
        Put32(added[4..], 1, little);
        Put16(added[8..], Next(1, right), little);
        tiff.Slice(list + 2 + place * 12, (count - place) * 12 + 4).CopyTo(to[((place + 1) * 12)..]);
        byte[] result = [.. file.AsSpan(0, exif), .. longer, .. file.AsSpan(exif + exifLength)];
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(exif - 8), (ushort)(exifLength + 8 + larger));
        return TurnXmp(result, xmp + (xmp > exif ? larger : 0), xmpLength, Next(1, right));
    }

    /// <summary>Some programs write the same note a second time as text, and believe that one.</summary>
    private static byte[] TurnXmp(byte[] file, int start, int length, int side)
    {
        if (length == 0)
            return file;
        var text = file.AsSpan(start, length);
        foreach (var name in (byte[][])[[.. "tiff:Orientation=\""u8], [.. "tiff:Orientation='"u8], [.. "<tiff:Orientation>"u8]])
            if (text.IndexOf(name) is >= 0 and var at && at + name.Length < length && text[at + name.Length] is >= (byte)'1' and <= (byte)'8')
                text[at + name.Length] = (byte)('0' + side);
        return file;
    }

    private static int Number16(ReadOnlySpan<byte> s, bool little) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
    private static uint Number32(ReadOnlySpan<byte> s, bool little) => little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
    private static void Put16(Span<byte> s, int value, bool little) { if (little) BinaryPrimitives.WriteUInt16LittleEndian(s, (ushort)value); else BinaryPrimitives.WriteUInt16BigEndian(s, (ushort)value); }
    private static void Put32(Span<byte> s, uint value, bool little) { if (little) BinaryPrimitives.WriteUInt32LittleEndian(s, value); else BinaryPrimitives.WriteUInt32BigEndian(s, value); }

    // PNG. https://www.w3.org/TR/png-3/

    private static byte[]? Png(byte[] file, bool right)
    {
        var before = new List<(string Kind, byte[] Data)>();
        var behind = new List<(string Kind, byte[] Data)>();
        using var packed = new MemoryStream();
        bool isOver = false;
        for (int at = 8; !isOver;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            var body = file.AsSpan(at + 4, checked(length + 4));
            if (length < 0 || BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + length)) != Crc(body))
                return null;
            string kind = System.Text.Encoding.ASCII.GetString(body[..4]);
            byte[] data = body[4..].ToArray();
            at += 12 + length;
            switch (kind)
            {
                case "IDAT": packed.Write(data); break;
                case "IEND": isOver = true; break;
                case "acTL": return null; // it moves
                case "eXIf" when Side(data) != 1: return null; // which side is up is said there, and few programs believe it
                case "oFFs" or "sTER": return null; // what they say depends on the direction
                case not ("IHDR" or "PLTE" or "tRNS" or "cHRM" or "gAMA" or "iCCP" or "sBIT" or "sRGB" or "cICP" or "mDCV" or "cLLI" or "mDCv" or "cLLi" or "bKGD" or "hIST" or "sPLT" or "tIME" or "eXIf" or "pHYs") when char.IsUpper(kind[3]) || char.IsUpper(kind[0]):
                    return null; // it asks not to be kept when the pixels change
                default: (packed.Length == 0 ? before : behind).Add((kind, data)); break;
            }
        }

        if (before is not [("IHDR", { Length: 13 } header), ..] || header[12] != 0)
            return null;
        int width = BinaryPrimitives.ReadInt32BigEndian(header), height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
        int bits = header[8] * (header[9] switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 });
        if (width <= 0 || height <= 0 || bits == 0)
            return null;
        long line = ((long)width * bits + 7) / 8, newLine = ((long)height * bits + 7) / 8;
        if ((line + 1) * height > Largest || (newLine + 1) * width > Largest)
            return null;
        byte[] pixels = new byte[line * height];
        packed.Position = 0;
        using (var unpack = new ZLibStream(packed, CompressionMode.Decompress))
            Unfilter(unpack, pixels, (int)line, Math.Max(1, bits / 8));

        byte[] turned = new byte[newLine * width];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int toX = right ? height - 1 - y : y, toY = right ? x : width - 1 - x;
                if (bits >= 8)
                    pixels.AsSpan((int)(y * line) + x * (bits / 8), bits / 8).CopyTo(turned.AsSpan((int)(toY * newLine) + toX * (bits / 8)));
                else
                {
                    int value = pixels[y * line + x * bits / 8] >> 8 - bits - x * bits % 8 & (1 << bits) - 1;
                    turned[toY * newLine + toX * bits / 8] |= (byte)(value << 8 - bits - toX * bits % 8);
                }
            }

        BinaryPrimitives.WriteInt32BigEndian(header, height);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), width);
        foreach (var (kind, data) in before)
            if (kind == "pHYs" && data.Length == 9)
            {
                byte[] across = data[..4];
                data.AsSpan(4, 4).CopyTo(data);
                across.CopyTo(data, 4);
            }

        using var made = new MemoryStream();
        using (var pack = new ZLibStream(made, CompressionLevel.Optimal, leaveOpen: true))
            Filter(pack, turned, (int)newLine, bits / 8, header[9] == 3);
        using var result = new MemoryStream();
        result.Write(file.AsSpan(0, 8));
        foreach (var (kind, data) in before)
            Chunk(kind, data);
        Chunk("IDAT", made.ToArray());
        foreach (var (kind, data) in behind)
            Chunk(kind, data);
        Chunk("IEND", []);
        return result.ToArray();

        void Chunk(string kind, byte[] data)
        {
            byte[] number = new byte[4], body = [.. System.Text.Encoding.ASCII.GetBytes(kind), .. data];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            result.Write(number);
            result.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc(body));
            result.Write(number);
        }
    }

    private static int Side(ReadOnlySpan<byte> tiff)
    {
        bool little = tiff[0] == 'I';
        int list = (int)Number32(tiff[4..], little);
        for (int i = 0; i < Number16(tiff[list..], little); i++)
            if (tiff.Slice(list + 2 + i * 12, 12) is var entry && Number16(entry, little) == 0x112)
                return Number16(entry[8..], little);
        return 1;
    }

    private static int Guess(int left, int up, int corner)
    {
        int a = Math.Abs(up - corner), b = Math.Abs(left - corner), c = Math.Abs(left + up - 2 * corner);
        return a <= b && a <= c ? left : b <= c ? up : corner;
    }

    private static void Unfilter(Stream from, byte[] pixels, int line, int step)
    {
        for (int start = 0; start < pixels.Length; start += line)
        {
            int filter = from.ReadByte();
            if (filter is < 0 or > 4)
                throw new InvalidDataException();
            from.ReadExactly(pixels, start, line);
            for (int i = 0; filter != 0 && i < line; i++)
            {
                int left = i >= step ? pixels[start + i - step] : 0, up = start > 0 ? pixels[start + i - line] : 0, corner = i >= step && start > 0 ? pixels[start + i - line - step] : 0;
                pixels[start + i] += (byte)(filter switch { 1 => left, 2 => up, 3 => (left + up) / 2, _ => Guess(left, up, corner) });
            }
        }
    }

    /// <summary>Takes for each line the way with the smallest numbers, as most programs do.</summary>
    private static void Filter(Stream to, byte[] pixels, int line, int step, bool isPlain)
    {
        isPlain |= step == 0; // few colors, or pixels smaller than a byte: these pack best as they are
        byte[] best = new byte[line + 1], tried = new byte[line + 1];
        for (int start = 0; start < pixels.Length; start += line)
        {
            long least = long.MaxValue;
            for (int filter = 0; filter < (isPlain ? 1 : 5); filter++)
            {
                tried[0] = (byte)filter;
                long sum = 0;
                for (int i = 0; i < line; i++)
                {
                    int left = i >= step ? pixels[start + i - step] : 0, up = start > 0 ? pixels[start + i - line] : 0, corner = i >= step && start > 0 ? pixels[start + i - line - step] : 0;
                    byte value = (byte)(pixels[start + i] - filter switch { 0 => 0, 1 => left, 2 => up, 3 => (left + up) / 2, _ => Guess(left, up, corner) });
                    tried[i + 1] = value;
                    sum += value > 127 ? 256 - value : value;
                }

                if (sum < least)
                    (least, best, tried) = (sum, tried, best);
            }

            to.Write(best);
        }
    }

    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int i = 0; i < 8; i++)
            c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1;
        return c;
    })];

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in data)
            crc = CrcTable[(byte)(crc ^ b)] ^ crc >> 8;
        return ~crc;
    }
}

/// <summary>Pictures of one folder, turned. They are written like everything that comes from elsewhere, and then take the place of the old ones.</summary>
public sealed class TurnedPictures(IReadOnlyList<string> paths, bool right) : LooseSource
{
    public override IReadOnlyList<LooseKind> Kinds => [LooseKind.Files];
    public override bool Begin(LooseFolder folder) => true;

    private protected override void Read(LooseFolder folder)
    {
        folder.Expect(paths.Count, -1);
        foreach (string original in paths)
        {
            var facts = new FileInfo(original);
            folder.FileAt(facts.Name, -1, null, Quiet.Try(() => facts.CreationTimeUtc, DateTime.UtcNow), path =>
            {
                // A link would become a file, and with another name it would stand beside the old one.
                if (facts.LinkTarget is not null || Path.GetFileName(path) != facts.Name || facts.Length > int.MaxValue - (1 << 20) || PictureTurner.Turn(File.ReadAllBytes(original), right) is not { } turned)
                    throw new LooseException(LooseTrouble.Loses);
                // A copy first: with it come rights, marks and everything else that belongs to a file.
                File.Copy(original, path);
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                using (var file = new FileStream(path, FileMode.Truncate, FileAccess.Write))
                    file.Write(turned);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attributes);
            });
        }
    }
}
