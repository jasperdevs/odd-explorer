using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace OddExplorer.Explorer;

internal sealed partial class MovingPicture
{
    /// <summary>null when it has only one picture, is too large, or is broken. Call it beside the window.</summary>
    public static IReadOnlyList<(BitmapSource Picture, TimeSpan Time)>? Read(string path, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var codec = SKCodec.Create(stream);
            if (codec is null || codec.FrameCount < 2 || (long)codec.Info.Width * codec.Info.Height * codec.FrameCount > MostPixels)
                return null;
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKBitmap(info);
            var all = new List<(BitmapSource, TimeSpan)>();
            var frames = codec.FrameInfo;
            for (int i = 0; i < frames.Length; i++)
            {
                if (ct.IsCancellationRequested)
                    return null;
                // Skia puts the pictures before it underneath by itself.
                if (codec.GetPixels(info, canvas.GetPixels(), new SKCodecOptions(i)) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                    return null;
                var picture = BitmapSource.Create(info.Width, info.Height, 96, 96, PixelFormats.Pbgra32, null, canvas.Bytes, info.RowBytes);
                picture.Freeze();
                all.Add((picture, TimeOf(frames[i].Duration)));
            }

            return all;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
