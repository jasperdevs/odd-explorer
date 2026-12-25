using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OddExplorer.Services;

/// <summary>
/// Phones and cameras save a photo the way the sensor lies and note beside it how to turn it. Neither WPF nor Skia look at that
/// note, so it is read here.
/// </summary>
internal static class Upright
{
    /// <summary>1 to 8, as EXIF counts. 1, as it should be, for everything without a note and everything that can't be read.</summary>
    public static int Read(Stream stream)
    {
        try
        {
            Span<byte> head = stackalloc byte[4];
            stream.ReadExactly(head[..2]);
            if (head[0] != 0xFF || head[1] != 0xD8)
                return 1;
            for (int parts = 0; parts < 40; parts++)
            {
                stream.ReadExactly(head);
                int length = BinaryPrimitives.ReadUInt16BigEndian(head[2..]) - 2;
                if (head[0] != 0xFF || head[1] is 0xDA or 0xD9 || length < 0)
                    return 1;
                byte[] part = new byte[length];
                stream.ReadExactly(part);
                if (head[1] == 0xE1 && part.AsSpan().StartsWith("Exif\0\0"u8))
                    return Find(part.AsSpan(6));
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // Cut off or damaged: then it is shown as it is.
        }

        return 1;
    }

    private static int Find(ReadOnlySpan<byte> about)
    {
        bool small = about[0] == 'I';
        int at = small ? BinaryPrimitives.ReadInt32LittleEndian(about[4..]) : BinaryPrimitives.ReadInt32BigEndian(about[4..]);
        int count = Two(about[at..], small);
        for (int i = 0; i < count; i++)
        {
            var entry = about.Slice(at + 2 + i * 12, 12);
            if (Two(entry, small) == 0x0112)
                return Two(entry[8..], small) is >= 1 and <= 8 and var turn ? turn : 1;
        }

        return 1;

        static int Two(ReadOnlySpan<byte> bytes, bool small) => small ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
    }

    public static bool SwapsSides(int turn) => turn >= 5;

    public static BitmapSource Turn(BitmapSource picture, int turn)
    {
        if (turn is < 2 or > 8)
            return picture;
        if (picture.Format != PixelFormats.Pbgra32 && picture.Format != PixelFormats.Bgra32 && picture.Format != PixelFormats.Bgr32)
            picture = new FormatConvertedBitmap(picture, PixelFormats.Pbgra32, null, 0);
        int width = picture.PixelWidth, height = picture.PixelHeight;
        int[] from = new int[width * height], to = new int[width * height];
        picture.CopyPixels(from, width * 4, 0);
        int newWidth = SwapsSides(turn) ? height : width, newHeight = SwapsSides(turn) ? width : height;
        for (int y = 0; y < newHeight; y++)
            for (int x = 0; x < newWidth; x++)
            {
                var (atX, atY) = turn switch
                {
                    2 => (width - 1 - x, y),
                    3 => (width - 1 - x, height - 1 - y),
                    4 => (x, height - 1 - y),
                    5 => (y, x),
                    6 => (y, height - 1 - x),
                    7 => (width - 1 - y, height - 1 - x),
                    _ => (width - 1 - y, x),
                };
                to[y * newWidth + x] = from[atY * width + atX];
            }

        var upright = BitmapSource.Create(newWidth, newHeight, 96, 96, picture.Format, null, to, newWidth * 4);
        upright.Freeze();
        return upright;
    }
}
