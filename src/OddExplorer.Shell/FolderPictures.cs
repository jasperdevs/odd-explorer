namespace OddExplorer.Shell;

/// <summary>The icon of a folder with one or two of the pictures that are in it, drawn the same on all systems.</summary>
public static class FolderPictures
{
    // What is in a very large folder further down is not looked for.
    private const int MostNames = 500, MostTries = 4;
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".heic", ".heif", ".avif" };
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".mkv", ".webm", ".m4v", ".avi" };
    private static readonly string[] Covers = ["folder", "cover", "front", "album"];

    /// <summary>
    /// null when there is nothing to show, for folders with an icon of their own, and in the network. Not on the window's thread.
    /// A Mac asks its user before a program may look into Documents and the like: these have icons of their own, and are never opened here.
    /// </summary>
    public static Pixels? Of(string folder, int size, CancellationToken ct) => size is < 32 or > 1024 || ct.IsCancellationRequested ? null : Quiet.Try(() =>
    {
        if (HasOwnIcon(folder) || IsFar(folder))
            return null;
        var shown = new List<Pixels>();
        foreach (string file in Inside(folder))
        {
            // Files that are only online are not downloaded for this. Broken ones have no picture.
            if (!ct.IsCancellationRequested && FilePictures.Thumbnail(file, size / 2, onlyCached: false, ct) is { } picture && Math.Max(picture.Width, picture.Height) is var side && side <= size / 2 + 1 && side >= size / 8)
                shown.Add(picture);
            if (shown.Count == 2)
                break;
        }

        return shown.Count == 0 || FilePictures.Icon(folder, isFolder: true, size) is not { } icon ? null : Draw(icon, shown, size);
    }, null);

    private static bool HasOwnIcon(string folder) => OperatingSystem.IsWindows() ? WindowsPictures.HasOwnIcon(folder)
        : OperatingSystem.IsMacOS() ? MacPictures.HasOwnIcon(folder) : LinuxPictures.IconKey(folder, true) != "folder";

    private static bool IsFar(string folder) => folder.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder).DriveType is DriveType.Network or DriveType.CDRom;

    /// <summary>The ones to try, best first: the cover of an album, pictures by their names, and videos when there are no pictures.</summary>
    internal static IReadOnlyList<string> Inside(string folder)
    {
        var names = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline }).Take(MostNames).ToList();
        var pictures = names.Where(name => Pictures.Contains(Path.GetExtension(name))).ToList();
        if (pictures.Find(name => Covers.Contains(Path.GetFileNameWithoutExtension(name), StringComparer.OrdinalIgnoreCase)) is { } cover)
            return [cover];
        return [.. (pictures.Count > 0 ? pictures : names.Where(name => Videos.Contains(Path.GetExtension(name)))).Order(StringComparer.OrdinalIgnoreCase).Take(MostTries)];
    }

    internal static Pixels Draw(Pixels icon, IReadOnlyList<Pixels> pictures, int size)
    {
        byte[] all = new byte[size * size * 4];
        Put(icon, (size - icon.Width) / 2, (size - icon.Height) / 2);
        int edge = Math.Max(1, size / 64), away = pictures.Count > 1 ? size / 14 : 0;
        // The first one is in front, and the second looks out behind it.
        for (int i = pictures.Count - 1; i >= 0; i--)
        {
            var picture = pictures[i];
            int left = (size - picture.Width) / 2 + (i == 0 ? -away : away), top = size * 58 / 100 - picture.Height / 2 + (i == 0 ? away : -away) / 2;
            Fill(left - edge - 1, top - edge - 1, picture.Width + 2 * edge + 2, picture.Height + 2 * edge + 2, 0, 60);
            Fill(left - edge, top - edge, picture.Width + 2 * edge, picture.Height + 2 * edge, 255, 255);
            Put(picture, left, top);
        }

        return new Pixels(size, size, all);

        void Fill(int left, int top, int width, int height, int gray, int alpha)
        {
            for (int y = Math.Max(0, top); y < Math.Min(size, top + height); y++)
                for (int x = Math.Max(0, left); x < Math.Min(size, left + width); x++)
                    Over((y * size + x) * 4, gray * alpha / 255, gray * alpha / 255, gray * alpha / 255, alpha);
        }

        void Put(Pixels picture, int left, int top)
        {
            for (int y = Math.Max(0, -top); y < Math.Min(picture.Height, size - top); y++)
                for (int x = Math.Max(0, -left); x < Math.Min(picture.Width, size - left); x++)
                {
                    int from = (y * picture.Width + x) * 4;
                    Over(((y + top) * size + x + left) * 4, picture.Bgra[from], picture.Bgra[from + 1], picture.Bgra[from + 2], picture.Bgra[from + 3]);
                }
        }

        // The colors are multiplied with their alpha already.
        void Over(int at, int b, int g, int r, int a)
        {
            int rest = 255 - a;
            all[at] = (byte)Math.Min(255, b + (all[at] * rest + 127) / 255);
            all[at + 1] = (byte)Math.Min(255, g + (all[at + 1] * rest + 127) / 255);
            all[at + 2] = (byte)Math.Min(255, r + (all[at + 2] * rest + 127) / 255);
            all[at + 3] = (byte)Math.Min(255, a + (all[at + 3] * rest + 127) / 255);
        }
    }
}
