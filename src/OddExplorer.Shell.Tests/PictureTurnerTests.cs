using System.Buffers.Binary;
using System.IO.Compression;

namespace OddExplorer.Shell.Tests;

public class PictureTurnerTests
{
    // A PNG the simple way: no filter, one piece.
    private static byte[] Make(int width, int height, int depth, int color, byte[] lines, params (string Kind, byte[] Data)[] more)
    {
        using var packed = new MemoryStream();
        using (var pack = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < height; y++)
            {
                pack.WriteByte(0);
                pack.Write(lines, y * (lines.Length / height), lines.Length / height);
            }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = ((byte)depth, (byte)color);
        return [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, .. Chunk("IHDR", header), .. more.SelectMany(one => Chunk(one.Kind, one.Data)), .. Chunk("IDAT", packed.ToArray()), .. Chunk("IEND", [])];
    }

    private static byte[] Chunk(string kind, byte[] data)
    {
        byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(kind), .. data], result = new byte[data.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(result, data.Length);
        body.CopyTo(result, 4);
        uint crc = uint.MaxValue;
        foreach (byte b in body)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }

        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(result.Length - 4), ~crc);
        return result;
    }

    private static List<(string Kind, byte[] Data)> Chunks(byte[] file)
    {
        var all = new List<(string, byte[])>();
        for (int at = 8; at < file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            all.Add((System.Text.Encoding.ASCII.GetString(file, at + 4, 4), file.AsSpan(at + 8, length).ToArray()));
            at += length + 12;
        }

        return all;
    }

    /// <summary>The lines without a filter, for pictures that are written without one.</summary>
    private static (int Width, int Height, byte[] Lines) Plain(byte[] file)
    {
        var chunks = Chunks(file);
        int width = BinaryPrimitives.ReadInt32BigEndian(chunks[0].Data), height = BinaryPrimitives.ReadInt32BigEndian(chunks[0].Data.AsSpan(4));
        using var all = new MemoryStream();
        using (var unpack = new ZLibStream(new MemoryStream([.. chunks.Where(one => one.Kind == "IDAT").SelectMany(one => one.Data)]), CompressionMode.Decompress))
            unpack.CopyTo(all);
        byte[] data = all.ToArray();
        int line = data.Length / height;
        return (width, height, [.. Enumerable.Range(0, height).SelectMany(y => { Assert.Equal(0, data[y * line]); return data.AsSpan(y * line + 1, line - 1).ToArray(); })]);
    }

    [Fact]
    public void PixelsSmallerThanAByteFindTheirPlace()
    {
        // 3 x 2: 1 0 0 / 1 1 0. To the right: 1 1 / 1 0 / 0 0.
        var right = Plain(PictureTurner.Turn(Make(3, 2, 1, 0, [0b10000000, 0b11000000]), right: true)!);
        Assert.Equal((2, 3), (right.Width, right.Height));
        Assert.Equal(new byte[] { 0b11000000, 0b10000000, 0 }, right.Lines);
        var left = Plain(PictureTurner.Turn(Make(3, 2, 4, 3, [0x12, 0x30, 0x45, 0x60], ("PLTE", new byte[21])), right: false)!);
        Assert.Equal(new byte[] { 0x36, 0x25, 0x14 }, left.Lines);
    }

    [Theory]
    [InlineData(8, 0, 1), InlineData(16, 0, 2), InlineData(8, 2, 3), InlineData(16, 2, 6), InlineData(8, 4, 2), InlineData(16, 4, 4), InlineData(8, 6, 4), InlineData(16, 6, 8)]
    public void FourTurnsAndThereAndBackAreTheSamePicture(int depth, int color, int size)
    {
        byte[] lines = new byte[7 * 5 * size];
        new Random(depth * 10 + color).NextBytes(lines);
        byte[] start = PictureTurner.Turn(PictureTurner.Turn(Make(7, 5, depth, color, lines), true)!, false)!, turned = start;
        for (int i = 0; i < 4; i++)
        {
            turned = PictureTurner.Turn(turned, true)!;
            Assert.Equal(i % 2 == 0 ? 5 : 7, BinaryPrimitives.ReadInt32BigEndian(turned.AsSpan(16)));
        }

        Assert.Equal(start, turned);
        // Both written by the same code, so once more against the pixels themselves, with a filter for each line.
        Assert.Equal(lines, Pixels(start, size));
    }

    private static byte[] Pixels(byte[] file, int step)
    {
        var chunks = Chunks(file);
        int height = BinaryPrimitives.ReadInt32BigEndian(chunks[0].Data.AsSpan(4));
        using var all = new MemoryStream();
        using (var unpack = new ZLibStream(new MemoryStream([.. chunks.Where(one => one.Kind == "IDAT").SelectMany(one => one.Data)]), CompressionMode.Decompress))
            unpack.CopyTo(all);
        byte[] data = all.ToArray();
        int line = data.Length / height - 1;
        var lines = new byte[height + 1][];
        lines[0] = new byte[line];
        for (int y = 0; y < height; y++)
        {
            byte[] now = lines[y + 1] = data.AsSpan(y * (line + 1) + 1, line).ToArray(), up = lines[y];
            for (int i = 0; i < line; i++)
            {
                int a = i < step ? 0 : now[i - step], b = up[i], c = i < step ? 0 : up[i - step], p = a + b - c;
                int paeth = Math.Abs(p - a) <= Math.Abs(p - b) && Math.Abs(p - a) <= Math.Abs(p - c) ? a : Math.Abs(p - b) <= Math.Abs(p - c) ? b : c;
                now[i] += (byte)new[] { 0, a, b, (a + b) / 2, paeth }[data[y * (line + 1)]];
            }
        }

        return [.. lines.Skip(1).SelectMany(one => one)];
    }

    [Fact]
    public void WhatIsKnownAboutAPngStays()
    {
        byte[] size = [0, 0, 0, 10, 0, 0, 0, 20, 1];
        var chunks = Chunks(PictureTurner.Turn(Make(1, 1, 8, 0, [7], ("gAMA", [0, 0, 1, 2]), ("pHYs", size), ("tEXt", [.. "Title\0Sea"u8]), ("abCd", [5])), true)!);
        Assert.Equal(["IHDR", "gAMA", "pHYs", "tEXt", "abCd", "IDAT", "IEND"], chunks.Select(one => one.Kind));
        Assert.Equal(new byte[] { 0, 0, 0, 20, 0, 0, 0, 10, 1 }, chunks[2].Data);
        Assert.Equal("Title\0Sea"u8.ToArray(), chunks[3].Data);
    }

    [Fact]
    public void WhatWouldLoseSomethingIsLeftAlone()
    {
        Assert.Null(PictureTurner.Turn(Make(1, 1, 8, 0, [7], ("acTL", new byte[8])), true)); // it moves
        Assert.Null(PictureTurner.Turn(Make(1, 1, 8, 0, [7], ("abCD", [1])), true)); // belongs to the pixels, and nobody knows how
        Assert.Null(PictureTurner.Turn(Make(1, 1, 8, 0, [7], ("eXIf", [.. "MM\0*\0\0\0\b\0\u0001\u0001\u0012\0\u0003\0\0\0\u0001\0\u0006\0\0"u8])), true));
        byte[] broken = Make(2, 1, 8, 0, [7, 8]), interlaced = Make(1, 1, 8, 0, [7]);
        broken[45] ^= 1;
        Assert.Null(PictureTurner.Turn(broken, true));
        Assert.Null(PictureTurner.Turn(broken[..40], true));
        interlaced = [.. interlaced[..8], .. Chunk("IHDR", [.. interlaced[16..28], 1]), .. interlaced[33..]];
        Assert.Null(PictureTurner.Turn(interlaced, true));
        Assert.Null(PictureTurner.Turn([.. "GIF89a"u8], true));
        Assert.Null(PictureTurner.Turn([0xFF, 0xD8, 0xFF], true));
        Assert.Null(PictureTurner.Turn([], true));
        Assert.True(PictureTurner.CanTurn("a.JPG"));
        Assert.False(PictureTurner.CanTurn("a.gif"));
    }

    [Fact]
    public void APhotoOnlyGetsAnotherNote()
    {
        using var files = new TestFiles();
        byte[] photo = File.ReadAllBytes(files.Jpeg("a.jpg")), turned = PictureTurner.Turn(photo, right: true)!;
        int at = Assert.Single(Enumerable.Range(0, photo.Length).Where(i => photo[i] != turned[i]));
        Assert.Equal((6, 3), (photo[at], turned[at]));
        Assert.Equal(photo, PictureTurner.Turn(turned, right: false));
    }

    [Fact]
    public void EachSideLeadsToTheNextOne()
    {
        for (int side = 1; side <= 8; side++)
        {
            Assert.Equal(side, PictureTurner.Next(PictureTurner.Next(side, true), false));
            int four = side;
            for (int i = 0; i < 4; i++)
                four = PictureTurner.Next(four, true);
            Assert.Equal(side, four);
        }

        Assert.Equal((6, 8), (PictureTurner.Next(1, true), PictureTurner.Next(1, false)));
    }

    /// <summary>A picture with these parts in front. What comes after them is only passed on.</summary>
    private static byte[] Photo(params (byte Kind, byte[] Data)[] parts) =>
        [0xFF, 0xD8, .. parts.SelectMany(part => (byte[])[0xFF, part.Kind, (byte)(part.Data.Length + 2 >> 8), (byte)(part.Data.Length + 2), .. part.Data]), 0xFF, 0xDA, 0, 2, 1, 2, 3, 0xFF, 0xD9];

    [Fact]
    public void APhotoWithoutTheNoteGetsOne()
    {
        byte[] jfif = [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0];
        byte[] turned = PictureTurner.Turn(Photo((0xE0, jfif)), true)!;
        Assert.Equal(jfif, turned[6..20]);
        Assert.Equal("Exif\0\0MM"u8.ToArray(), turned[24..32]);
        Assert.Equal(Photo((0xE0, jfif)), PictureTurner.Turn(turned, false)![..20].Concat(PictureTurner.Turn(turned, false)![56..]));
        Assert.Equal(6, turned[49]);

        // One with other notes: the list goes to the end, in the right order, and what it points to stays where it was.
        byte[] exif = [.. "Exif\0\0"u8, .. "II"u8, 42, 0, 8, 0, 0, 0, 2, 0, 0x0F, 1, 2, 0, 5, 0, 0, 0, 38, 0, 0, 0, 0x32, 1, 3, 0, 1, 0, 0, 0, 9, 0, 0, 0, 0, 0, 0, 0, .. "Sony\0"u8];
        turned = PictureTurner.Turn(Photo((0xE1, exif)), false)!;
        byte[] tiff = turned[12..(4 + (turned[4] << 8 | turned[5]))];
        int list = BinaryPrimitives.ReadInt32LittleEndian(tiff.AsSpan(4));
        Assert.Equal(44, list);
        Assert.Equal([0x10F, 0x112, 0x132], Enumerable.Range(0, tiff[list]).Select(i => (int)BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(list + 2 + i * 12))));
        Assert.Equal("Sony\0"u8.ToArray(), tiff[38..43]);
        Assert.Equal(8, tiff[list + 2 + 12 + 8]);
        Assert.Equal(new byte[] { 0xFF, 0xDA, 0, 2, 1, 2, 3, 0xFF, 0xD9 }, turned[^9..]);

        // Pictures behind the first one are found by counting bytes.
        Assert.Null(PictureTurner.Turn(Photo((0xE2, [.. "MPF\0"u8, 1, 2])), true));
    }

    [Fact]
    public void TheSameNoteAsTextChangesToo()
    {
        byte[] text = [.. "http://ns.adobe.com/xap/1.0/\0<x tiff:Orientation=\"1\" a=\"1\"/>"u8];
        string turned = System.Text.Encoding.Latin1.GetString(PictureTurner.Turn(Photo((0xE1, text)), true)!);
        Assert.Contains("tiff:Orientation=\"6\" a=\"1\"", turned);
    }

    [Fact]
    public void TurnedPicturesKeepWhatBelongsToTheFile()
    {
        using var files = new TestFiles();
        string photo = files.Jpeg("a.jpg"), gif = files.Text("b.jpg", "GIF89a");
        var made = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetCreationTimeUtc(photo, made);
        byte[] before = File.ReadAllBytes(photo);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(photo + ":note", "mine");
        else
            File.SetUnixFileMode(photo, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        var folder = new LooseFolder(files.Folder, default);
        new TurnedPictures([photo, gif], true).Receive(folder);
        string turned = Assert.Single(folder.Results);
        Assert.Equal("a.jpg", Path.GetFileName(turned));
        Assert.Equal(PictureTurner.Turn(before, true), File.ReadAllBytes(turned));
        Assert.Equal(before, File.ReadAllBytes(photo));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("mine", File.ReadAllText(turned + ":note"));
            Assert.Equal(made, File.GetCreationTimeUtc(turned));
        }
        else
            Assert.Equal(File.GetUnixFileMode(photo), File.GetUnixFileMode(turned));
        Assert.Equal(("b.jpg", LooseTrouble.Loses), (Assert.Single(folder.Problems).Name, folder.Problems[0].Why));
        folder.Delete();
    }
}
