using System.IO;
using System.Windows.Media.Imaging;

namespace OddExplorer.Services;

/// <summary>How many pixels a picture has, from its first bytes: a small file can hold a picture of many gigabytes.</summary>
internal static class PictureSize
{
    public static (int Width, int Height) Read(Stream stream)
    {
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        return (frame.PixelWidth, frame.PixelHeight);
    }
}
