using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace OddSnap.Services;

/// <summary>A word in a picture and where it is. In OddSnap this is part of what hides private words; the shared reader wants the name.</summary>
internal static class PrivateInfoHider
{
    internal readonly record struct Word(string Text, RectangleF Bounds);
}

/// <summary>Only what the shared reader needs: a very large picture made smaller.</summary>
internal static class CaptureOutputService
{
    public static Bitmap PrepareBitmap(Bitmap source, int maxLongEdge)
    {
        double scale = Math.Min(1, (double)maxLongEdge / Math.Max(source.Width, source.Height));
        var smaller = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)), PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(smaller);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(source, new Rectangle(0, 0, smaller.Width, smaller.Height));
        return smaller;
    }
}
