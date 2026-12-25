using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OddExplorer.Explorer;

internal sealed partial class MovingPicture
{
    /// <summary>null when it has only one picture, is too large, or is broken. Call it beside the window.</summary>
    public static IReadOnlyList<(BitmapSource Picture, TimeSpan Time)>? Read(string path, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count < 2 || decoder.Metadata is not BitmapMetadata screen)
                return null;
            int width = Number(screen, "/logscrdesc/Width"), height = Number(screen, "/logscrdesc/Height");
            if (width < 1 || height < 1 || (long)width * height * decoder.Frames.Count > MostPixels)
                return null;
            // Each picture only has what changed. Where it goes and what happens to it afterwards is written next to it.
            byte[] canvas = new byte[width * height * 4], before = [];
            var all = new List<(BitmapSource, TimeSpan)>();
            foreach (var frame in decoder.Frames)
            {
                if (ct.IsCancellationRequested)
                    return null;
                var about = frame.Metadata as BitmapMetadata;
                int left = Number(about, "/imgdesc/Left"), top = Number(about, "/imgdesc/Top"), after = Number(about, "/grctlext/Disposal");
                int w = Math.Min(frame.PixelWidth, width - left), h = Math.Min(frame.PixelHeight, height - top);
                if (after == 3)
                    before = (byte[])canvas.Clone();
                byte[] part = new byte[frame.PixelWidth * frame.PixelHeight * 4];
                new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0).CopyPixels(part, frame.PixelWidth * 4, 0);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int from = (y * frame.PixelWidth + x) * 4;
                        if (part[from + 3] != 0)
                            Buffer.BlockCopy(part, from, canvas, ((top + y) * width + left + x) * 4, 4);
                    }

                var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, canvas, width * 4);
                picture.Freeze();
                all.Add((picture, TimeOf(Number(about, "/grctlext/Delay") * 10)));
                if (after == 3)
                    canvas = before;
                else if (after == 2)
                    for (int y = 0; y < h; y++)
                        Array.Clear(canvas, ((top + y) * width + left) * 4, w * 4);
            }

            return all;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static int Number(BitmapMetadata? about, string name)
    {
        try
        {
            return about?.GetQuery(name) is { } value ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return 0;
        }
    }
}
