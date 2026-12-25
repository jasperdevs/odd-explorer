using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>https://developer.apple.com/documentation/coregraphics/cgpdfdocument</summary>
internal sealed unsafe class MacPdf(nint document) : PdfPages.IDocument
{
    private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const int CropBox = 1;

    [StructLayout(LayoutKind.Sequential)] private struct Transform { public double A, B, C, D, X, Y; }

    [DllImport(Graphics)] private static extern nint CGPDFDocumentCreateWithURL(nint url);
    [DllImport(Graphics)] private static extern byte CGPDFDocumentIsUnlocked(nint document);
    [DllImport(Graphics)] private static extern nint CGPDFDocumentGetNumberOfPages(nint document);
    [DllImport(Graphics)] private static extern nint CGPDFDocumentGetPage(nint document, nint page);
    [DllImport(Graphics)] private static extern Apple.Area CGPDFPageGetBoxRect(nint page, int box);
    [DllImport(Graphics)] private static extern int CGPDFPageGetRotationAngle(nint page);
    [DllImport(Graphics)] private static extern Transform CGPDFPageGetDrawingTransform(nint page, int box, Apple.Area place, int turn, byte keepRatio);
    [DllImport(Graphics)] private static extern void CGContextSetRGBFillColor(nint context, double red, double green, double blue, double alpha);
    [DllImport(Graphics)] private static extern void CGContextFillRect(nint context, Apple.Area place);
    [DllImport(Graphics)] private static extern void CGContextScaleCTM(nint context, double x, double y);
    [DllImport(Graphics)] private static extern void CGContextConcatCTM(nint context, Transform transform);
    [DllImport(Graphics)] private static extern void CGContextDrawPDFPage(nint context, nint page);

    internal static MacPdf? Open(string path) => !File.Exists(path) ? null : Apple.Pool(() =>
    {
        nint document = CGPDFDocumentCreateWithURL(Apple.Url(path));
        if (document == 0) return null;
        if (CGPDFDocumentIsUnlocked(document) != 0) return new MacPdf(document);
        Apple.Release(document);
        return null;
    });

    public int Count => (int)CGPDFDocumentGetNumberOfPages(document);

    // Pages count from 1 here, and belong to the document.
    public (double Width, double Height) Size(int page) => Size(CGPDFDocumentGetPage(document, page + 1));

    private static (double Width, double Height) Size(nint page)
    {
        if (page == 0) return default;
        var box = CGPDFPageGetBoxRect(page, CropBox);
        return CGPDFPageGetRotationAngle(page) % 180 == 0 ? (box.Width, box.Height) : (box.Height, box.Width);
    }

    public Pixels? Render(int page, int width, int height, CancellationToken ct) => Apple.Pool(() =>
    {
        nint one = CGPDFDocumentGetPage(document, page + 1);
        var (w, h) = Size(one);
        if (one == 0 || w <= 0 || h <= 0) return null;
        return Apple.Draw(width, height, context =>
        {
            CGContextSetRGBFillColor(context, 1, 1, 1, 1);
            CGContextFillRect(context, new Apple.Area(0, 0, width, height));
            // The transform turns the page the right way up but never makes it larger, so that comes first.
            CGContextScaleCTM(context, width / w, height / h);
            CGContextConcatCTM(context, CGPDFPageGetDrawingTransform(one, CropBox, new Apple.Area(0, 0, w, h), 0, 1));
            CGContextDrawPDFPage(context, one);
        });
    });

    public void Dispose() => Apple.Release(document);
}
