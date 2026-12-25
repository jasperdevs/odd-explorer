namespace OddExplorer.Shell;

/// <summary>Pages of a PDF as pictures, drawn by the system. The file can be renamed or deleted meanwhile. Any thread, one page at a time.</summary>
public sealed class PdfPages : IDisposable
{
    /// <summary>What each system has to do. Page numbers were checked before.</summary>
    internal interface IDocument : IDisposable
    {
        int Count { get; }
        (double Width, double Height) Size(int page);
        Pixels? Render(int page, int width, int height, CancellationToken ct);
    }

    private readonly Lock _gate = new();
    private IDocument? _document;

    private PdfPages(IDocument document)
    {
        _document = document;
        Count = document.Count;
    }

    /// <summary>null when it is broken, needs a password, or this system cannot draw PDF files.</summary>
    public static PdfPages? Open(string path) => Quiet.Try(() =>
    {
        IDocument? document = null;
#if WINDOWS
        document = WindowsPdf.Open(path);
#endif
        if (OperatingSystem.IsMacOS()) document = MacPdf.Open(path);
        else if (OperatingSystem.IsLinux()) document = LinuxPdf.Open(path);
        if (document is { Count: > 0 }) return new PdfPages(document);
        document?.Dispose();
        return null;
    }, null);

    public int Count { get; }

    /// <summary>In points (1/72 inch), turned the way it is shown. (0, 0) for a page that is not there.</summary>
    public (double Width, double Height) Size(int page)
    {
        lock (_gate)
            return _document is { } document && page >= 0 && page < Count ? Quiet.Try(() => document.Size(page), default) : default;
    }

    /// <summary>The first page is 0. On white paper, as high as the page needs.</summary>
    public Pixels? Render(int page, int width, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_document is not { } document || page < 0 || page >= Count || width < 1 || ct.IsCancellationRequested) return null;
            return Quiet.Try(() =>
            {
                var (w, h) = document.Size(page);
                if (w <= 0 || h <= 0) return null;
                // A page like a till receipt would need gigabytes.
                double height = Math.Max(1, Math.Round(width * h / w));
                return width * height > 100_000_000 ? null : document.Render(page, width, (int)height, ct);
            }, null);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            var document = _document;
            _document = null;
            if (document is not null) Quiet.Try(document.Dispose);
        }
    }
}
