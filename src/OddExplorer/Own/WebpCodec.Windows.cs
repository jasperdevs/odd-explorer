using System.Drawing;
using System.IO;

namespace OddSnap.Services;

/// <summary>
/// OddSnap brings SkiaSharp to read WebP, which is 10 MB. OddExplorer leaves such pictures to Windows, which shows them in
/// the preview, and does not read the words in them.
/// </summary>
internal static class WebpCodec
{
    public static bool IsWebp(string path) => Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase);
    public static Bitmap Read(Stream stream) => throw new NotSupportedException();
}
