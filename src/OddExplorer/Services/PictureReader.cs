using System.Drawing;
using System.IO;
using OddExplorer.Engine;
using OddSnap.Helpers;

namespace OddExplorer.Services;

/// <summary>Gives the engine the words in pictures, read by what the system has for that. Nothing leaves the computer.</summary>
internal sealed class PictureReader(AppSettings settings) : ITextInPictures
{
    private const long Largest = 40L * 1024 * 1024, MostPixels = 60_000_000;
    private static readonly HashSet<string> Known = ["png", "jpg", "jpeg", "bmp", "gif", "tif", "tiff", .. OperatingSystem.IsWindows() ? (string[])[] : ["webp"]];

    public static PictureReader Create(AppSettings settings) => new(settings);

    /// <summary>Whether this system can read pictures at all, for the switch in Settings.</summary>
    public static bool IsPossible
    {
        get
        {
            try
            {
                return OcrService.GetAvailableRecognizerLanguages().Count > 0;
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogWarning("pictures.languages", ex.Message);
                return false;
            }
        }
    }

    public bool CanRead(string extension) => settings.ReadPictures && Known.Contains(extension);

    public string? ReadText(string path, CancellationToken ct)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= Largest })
                return null;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var (width, height) = PictureSize.Read(file);
                if (width < 20 || height < 12 || (long)width * height > MostPixels)
                    return null;
            }

            using var picture = BitmapPerf.LoadDetached(path);
            return OcrService.RecognizeAsync(picture, "auto", ct).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return null; // broken, locked or not really a picture
        }
    }
}
