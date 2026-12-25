using System.IO;
using SkiaSharp;

namespace OddExplorer.Services;

/// <summary>How many pixels a picture has, from its first bytes: a small file can hold a picture of many gigabytes.</summary>
internal static class PictureSize
{
    public static (int Width, int Height) Read(Stream stream)
    {
        using var held = new SKManagedStream(stream, disposeManagedStream: false);
        using var codec = SKCodec.Create(held) ?? throw new NotSupportedException("This is not a picture.");
        return (codec.Info.Width, codec.Info.Height);
    }
}
