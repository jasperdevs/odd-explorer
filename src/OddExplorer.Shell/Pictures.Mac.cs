using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>Icons from NSWorkspace, pictures from ImageIO, everything else from Quick Look, as in Finder.</summary>
internal static unsafe class MacPictures
{
    private const string ImageIO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";

    [DllImport(ImageIO)] private static extern nint CGImageSourceCreateWithURL(nint url, nint options);
    [DllImport(ImageIO)] private static extern nint CGImageSourceGetType(nint source);
    [DllImport(ImageIO)] private static extern nint CGImageSourceCreateThumbnailAtIndex(nint source, nint index, nint options);

    internal static string IconKey(string path, bool isFolder)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (!isFolder) return extension.Length < 2 ? "file" : extension;
        string trimmed = path.Length > 1 ? Path.TrimEndingDirectorySeparator(path) : path;
        // Apps and other bundles are folders with an ending.
        return extension.Length > 1 || HasOwnIcon(trimmed) ? path : "folder";
    }

    /// <summary>Finder marks the folders in the home folder and at the top. One with a picture of its own keeps it in a file with this name.</summary>
    internal static bool HasOwnIcon(string folder) => folder == "/" || folder == Xdg.Home || Path.GetDirectoryName(folder) is "/" or "/Volumes" or "/Users" || Path.GetDirectoryName(folder) == Xdg.Home
        || File.Exists(Path.Combine(folder, "Icon\r"));

    internal static Pixels? Icon(string path, bool isFolder, int size)
    {
        string key = IconKey(path, isFolder);
        return Apple.Pool(() =>
        {
            nint workspace = Apple.Send(Apple.Class("NSWorkspace", "AppKit"), "sharedWorkspace");
            if (key == path && Path.Exists(path)) return FromImage(Apple.Send(workspace, "iconForFile:", Apple.Text(path)), size);
            nint kinds = Apple.Class("UTType", "UniformTypeIdentifiers");
            nint kind = isFolder ? Apple.Send(kinds, "typeWithIdentifier:", Apple.Text("public.folder"))
                : key == "file" ? Apple.Send(kinds, "typeWithIdentifier:", Apple.Text("public.data"))
                : Apple.Send(kinds, "typeWithFilenameExtension:", Apple.Text(key[1..]));
            return kind == 0 ? null : FromImage(Apple.Send(workspace, "iconForContentType:", kind), size);
        });
    }

    /// <summary>An NSImage has several sizes in it; asked for a place of this size it gives the one that fits.</summary>
    internal static Pixels? FromImage(nint image, int size)
    {
        if (image == 0) return null;
        var place = new Apple.Area(0, 0, size, size);
        nint picture = Apple.Send(image, "CGImageForProposedRect:context:hints:", (nint)(&place), 0, 0);
        return picture == 0 ? null : Apple.Draw(size, size, context => Apple.CGContextDrawImage(context, new Apple.Area(0, 0, size, size), picture));
    }

    internal static Pixels? Thumbnail(string path, int size, bool onlyCached, CancellationToken ct)
    {
        // Quick Look has no way to ask only for what is there already.
        if (onlyCached || !Path.Exists(path) || File.Exists(path) && new FileInfo(path).Length == 0) return null;
        return Apple.Pool(() =>
        {
            nint url = Apple.Url(path);
            if (IsOnlyOnline(url) || ct.IsCancellationRequested) return null;
            return FromPicture(url, size) ?? FromQuickLook(url, size, ct);
        });
    }

    /// <summary>In iCloud and not on this Mac.</summary>
    internal static bool IsOnlyOnline(nint url)
    {
        nint value = 0;
        return Apple.Is(url, "getResourceValue:forKey:error:", &value, Apple.Constant("NSURLUbiquitousItemDownloadingStatusKey", "Foundation"), 0) && value != 0
            && Apple.Is(value, "isEqualToString:", Apple.Constant("NSURLUbiquitousItemDownloadingStatusNotDownloaded", "Foundation"));
    }

    private static Pixels? FromPicture(nint url, int size)
    {
        nint source = CGImageSourceCreateWithURL(url, 0);
        if (source == 0) return null;
        try
        {
            // A PDF counts as a picture here, but Quick Look puts it on white paper.
            if (Apple.Text(CGImageSourceGetType(source)) is null or "com.adobe.pdf") return null;
            nint yes = Apple.Number(1);
            nint options = Apple.Map((Apple.Constant("kCGImageSourceCreateThumbnailFromImageAlways", "ImageIO"), yes), (Apple.Constant("kCGImageSourceCreateThumbnailWithTransform", "ImageIO"), yes),
                (Apple.Constant("kCGImageSourceThumbnailMaxPixelSize", "ImageIO"), Apple.Number(size)));
            nint image = CGImageSourceCreateThumbnailAtIndex(source, 0, options);
            var pixels = Apple.ToPixels(image, size);
            Apple.Release(image);
            return pixels;
        }
        finally { Apple.Release(source); }
    }

    private static Pixels? FromQuickLook(nint url, int size, CancellationToken ct)
    {
        nint generator = Apple.Send(Apple.Class("QLThumbnailGenerator", "QuickLookThumbnailing"), "sharedGenerator");
        // 4: a real thumbnail, not the icon and not a rough one.
        nint request = Apple.Send(Apple.Send(Apple.Class("QLThumbnailGenerationRequest", "QuickLookThumbnailing"), "alloc"),
            "initWithFileAtURL:size:scale:representationTypes:", url, new Apple.Extent(size, size), 1, 4);
        if (generator == 0 || request == 0) return null;
        var answer = new TaskCompletionSource<Pixels?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Apple.WithBlock((thumbnail, _) =>
            {
                Pixels? pixels = null;
                try { if (thumbnail != 0) pixels = Apple.ToPixels(Apple.Send(thumbnail, "CGImage"), size); }
                finally { answer.TrySetResult(pixels); }
            }, block => Apple.Send(generator, "generateBestRepresentationForRequest:completionHandler:", request, block));
            if (answer.Task.Wait(20_000, ct)) return answer.Task.Result;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!answer.Task.IsCompleted) Apple.Send(generator, "cancelRequest:", request);
            Apple.Release(request);
        }
        return null;
    }
}
