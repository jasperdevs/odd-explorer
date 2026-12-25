#if WINDOWS
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OddExplorer.Shell;

/// <summary>Windows' own PDF pages, the ones Edge once had.</summary>
internal sealed class WindowsPdf(PdfDocument document, FileStream file) : PdfPages.IDocument
{
    internal static WindowsPdf? Open(string path)
    {
        // Others may rename or delete it while it is shown.
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try { return new WindowsPdf(Task.Run(() => PdfDocument.LoadFromStreamAsync(file.AsRandomAccessStream()).AsTask()).GetAwaiter().GetResult(), file); }
        catch { file.Dispose(); throw; }
    }

    public int Count => (int)document.PageCount;

    public (double Width, double Height) Size(int page)
    {
        using var one = document.GetPage((uint)page);
        return (one.Size.Width * 72 / 96, one.Size.Height * 72 / 96);
    }

    // On a thread of .NET's own: waiting on the window's thread for something that needs the window's thread would last forever.
    public Pixels? Render(int page, int width, int height, CancellationToken ct) => Task.Run(async () =>
    {
        using var one = document.GetPage((uint)page);
        using var picture = new InMemoryRandomAccessStream();
        // It only gives files of pictures. BMP is the one that costs nothing to write and read.
        await one.RenderToStreamAsync(picture, new PdfPageRenderOptions { DestinationWidth = (uint)width, DestinationHeight = (uint)height, BitmapEncoderId = BitmapEncoder.BmpEncoderId, IsIgnoringHighContrast = true }).AsTask(ct).ConfigureAwait(false);
        var decoder = await BitmapDecoder.CreateAsync(picture).AsTask(ct).ConfigureAwait(false);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct).ConfigureAwait(false);
        return new Pixels((int)decoder.PixelWidth, (int)decoder.PixelHeight, data.DetachPixelData());
    }, ct).GetAwaiter().GetResult();

    public void Dispose() => file.Dispose();
}
#endif
