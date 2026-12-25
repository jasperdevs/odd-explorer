using System.IO.Compression;
using System.Text;
using OddSnap.Models;
using OddExplorer.Services;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Files that are empty, broken, locked or not what they say: the preview never fails and never eats the memory.</summary>
public sealed class AwkwardFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("oddexplorer-awkward-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private string Make(string name, byte[] data)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>A real PNG in one shade of gray, a line at a time, so that a gigantic one costs nothing to make.</summary>
    private static byte[] Png(int width, int height)
    {
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 1; // one bit for each pixel
        Chunk("IHDR", header);
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var line = new byte[1 + (width + 7) / 8];
            for (int y = 0; y < height; y++)
                zip.Write(line);
        }

        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return file.ToArray();

        void Chunk(string kind, byte[] data)
        {
            byte[] body = [.. Encoding.ASCII.GetBytes(kind), .. data];
            Span<byte> number = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            file.Write(number);
            file.Write(body);
            uint crc = 0xFFFFFFFF;
            foreach (byte b in body)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++)
                    crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }

            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            file.Write(number);
        }
    }

    [Theory]
    [InlineData(300, 200, 300, 200)]
    [InlineData(2000, 1000, 640, 320)]
    [InlineData(20, 12000, 1, 640)]
    [InlineData(12000, 20, 640, 1)]
    public void PicturesOfAnyShapeStaySmall(int width, int height, int shownWidth, int shownHeight) => AppThread.Run(() =>
    {
        var picture = PreviewPane.LoadPicture(Make("picture.png", Png(width, height)));
        Assert.NotNull(picture);
        Assert.InRange(picture.PixelWidth, shownWidth, shownWidth + 1);
        Assert.InRange(picture.PixelHeight, shownHeight, shownHeight + 1);
    });

    [Fact]
    public void AGiganticPictureIsNotOpened() => AppThread.Run(() =>
        Assert.Null(PreviewPane.LoadPicture(Make("huge.png", Png(30000, 30000)))));

    [Fact]
    public void BrokenPicturesKeepTheirIcon() => AppThread.Run(() =>
    {
        byte[] good = Png(400, 300);
        Assert.Null(PreviewPane.LoadPicture(Make("empty.png", [])));
        Assert.Null(PreviewPane.LoadPicture(Make("text.png", Encoding.UTF8.GetBytes("not a picture"))));
        _ = PreviewPane.LoadPicture(Make("half.png", good[..(good.Length / 2)])); // the half that is there may be shown
        Assert.Null(PreviewPane.LoadPicture(Path.Combine(_folder, "gone.png")));
        string locked = Make("locked.png", good);
        using var held = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (OperatingSystem.IsWindows())
            Assert.Null(PreviewPane.LoadPicture(locked));
    });

    [Fact]
    public void WordsAreOnlyReadInRealPictures()
    {
        var reader = PictureReader.Create(new AppSettings { ReadPictures = true });
        Assert.True(reader.CanRead("png"));
        Assert.False(reader.CanRead("txt"));
        Assert.False(PictureReader.Create(new AppSettings()).CanRead("png"));
        Assert.Null(reader.ReadText(Make("huge.png", Png(30000, 30000)), default));
        Assert.Null(reader.ReadText(Make("empty.png", []), default));
        Assert.Null(reader.ReadText(Make("text.png", Encoding.UTF8.GetBytes("not a picture")), default));
        Assert.Null(reader.ReadText(Path.Combine(_folder, "gone.png"), default));
    }
}
