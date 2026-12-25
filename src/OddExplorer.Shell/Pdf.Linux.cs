using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>poppler, which Evince and Okular use too. It is asked by one thread at a time.</summary>
internal sealed unsafe class LinuxPdf(nint document) : PdfPages.IDocument
{
    private const string Poppler = "libpoppler-glib.so.8", Cairo = "libcairo.so.2";

    [DllImport(Poppler)] private static extern nint poppler_document_new_from_file(byte* uri, byte* password, nint* error);
    [DllImport(Poppler)] private static extern int poppler_document_get_n_pages(nint document);
    [DllImport(Poppler)] private static extern nint poppler_document_get_page(nint document, int page);
    [DllImport(Poppler)] private static extern void poppler_page_get_size(nint page, double* width, double* height);
    [DllImport(Poppler)] private static extern void poppler_page_render(nint page, nint cairo);
    [DllImport(Cairo)] private static extern nint cairo_image_surface_create(int format, int width, int height);
    [DllImport(Cairo)] private static extern int cairo_surface_status(nint surface);
    [DllImport(Cairo)] private static extern byte* cairo_image_surface_get_data(nint surface);
    [DllImport(Cairo)] private static extern int cairo_image_surface_get_stride(nint surface);
    [DllImport(Cairo)] private static extern void cairo_surface_flush(nint surface);
    [DllImport(Cairo)] private static extern void cairo_surface_destroy(nint surface);
    [DllImport(Cairo)] private static extern nint cairo_create(nint surface);
    [DllImport(Cairo)] private static extern void cairo_destroy(nint cairo);
    [DllImport(Cairo)] private static extern void cairo_scale(nint cairo, double x, double y);
    [DllImport(Cairo)] private static extern void cairo_set_source_rgb(nint cairo, double red, double green, double blue);
    [DllImport(Cairo)] private static extern void cairo_paint(nint cairo);

    private static readonly Lock Gate = new();

    internal static LinuxPdf? Open(string path)
    {
        if (!File.Exists(path)) return null;
        nint error = 0;
        lock (Gate)
            fixed (byte* uri = Glib.Utf8(Glib.Uri(path) ?? FileClipboardFormats.ToUri(path)))
            {
                nint document = poppler_document_new_from_file(uri, null, &error);
                if (error != 0) Glib.g_clear_error(&error);
                return document == 0 ? null : new LinuxPdf(document);
            }
    }

    public int Count { get { lock (Gate) return poppler_document_get_n_pages(document); } }

    public (double Width, double Height) Size(int page)
    {
        lock (Gate)
        {
            nint one = poppler_document_get_page(document, page);
            if (one == 0) return default;
            double width, height;
            poppler_page_get_size(one, &width, &height);
            Glib.g_object_unref(one);
            return (width, height);
        }
    }

    public Pixels? Render(int page, int width, int height, CancellationToken ct)
    {
        lock (Gate)
        {
            if (ct.IsCancellationRequested) return null;
            nint one = poppler_document_get_page(document, page);
            if (one == 0) return null;
            // 0 is ARGB32: blue first in memory and multiplied with alpha, just what is wanted.
            nint surface = cairo_image_surface_create(0, width, height);
            try
            {
                if (cairo_surface_status(surface) != 0) return null;
                double w, h;
                poppler_page_get_size(one, &w, &h);
                nint cairo = cairo_create(surface);
                cairo_set_source_rgb(cairo, 1, 1, 1);
                cairo_paint(cairo);
                cairo_scale(cairo, width / w, height / h);
                poppler_page_render(one, cairo);
                cairo_destroy(cairo);
                cairo_surface_flush(surface);
                byte* data = cairo_image_surface_get_data(surface);
                int stride = cairo_image_surface_get_stride(surface);
                byte[] pixels = new byte[width * height * 4];
                for (int y = 0; y < height; y++) new Span<byte>(data + (long)y * stride, width * 4).CopyTo(pixels.AsSpan(y * width * 4));
                return new Pixels(width, height, pixels);
            }
            finally
            {
                cairo_surface_destroy(surface);
                Glib.g_object_unref(one);
            }
        }
    }

    public void Dispose() { lock (Gate) Glib.g_object_unref(document); }
}
