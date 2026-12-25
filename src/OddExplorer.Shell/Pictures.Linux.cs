using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OddExplorer.Shell;

/// <summary>
/// Icons from the theme, thumbnails from the folder all file managers share, or made as they do it.
/// https://specifications.freedesktop.org/thumbnail-spec/latest/
/// </summary>
internal static unsafe class LinuxPictures
{
    private static readonly (string Folder, int Size)[] Sizes = [("normal", 128), ("large", 256), ("x-large", 512), ("xx-large", 1024)];
    private static readonly string[] SpecialNames = ["user-desktop", "folder-documents", "folder-download", "folder-music", "folder-pictures", "folder-publicshare", "folder-templates", "folder-videos"];

    private static readonly Lazy<Dictionary<string, string>> SpecialFolders = new(() =>
    {
        var folders = new Dictionary<string, string> { ["/"] = "drive-harddisk" };
        Quiet.Try(() =>
        {
            for (int i = 0; i < SpecialNames.Length; i++)
                if (Marshal.PtrToStringUTF8(Glib.g_get_user_special_dir(i)) is { Length: > 1 } path) folders[Path.TrimEndingDirectorySeparator(path)] = SpecialNames[i];
        });
        // Last: a special folder that is not set is the home folder.
        folders[Path.TrimEndingDirectorySeparator(Xdg.Home)] = "user-home";
        return folders;
    });

    internal static string IconKey(string path, bool isFolder)
    {
        if (isFolder) return path.Length > 1 && !SpecialFolders.Value.ContainsKey(Path.TrimEndingDirectorySeparator(path)) ? "folder" : path;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        // "a.tar.gz" has another icon than "a.gz", "Makefile" another than "README".
        return extension == ".desktop" ? path : extension.Length < 2 ? "file:" + Path.GetFileName(path).ToLowerInvariant() : path.EndsWith(".tar" + extension, StringComparison.OrdinalIgnoreCase) ? ".tar" + extension : extension;
    }

    internal static Pixels? Icon(string path, bool isFolder, int size) => FromNames(Names(path, isFolder), size);

    private static IReadOnlyList<string> Names(string path, bool isFolder)
    {
        if (isFolder) return SpecialFolders.Value.TryGetValue(path.Length > 1 ? Path.TrimEndingDirectorySeparator(path) : path, out string? special) ? [special, "folder"] : ["folder", "inode-directory"];
        if (path.EndsWith(".desktop", StringComparison.Ordinal) && KeyFile.Read(path).GetValueOrDefault("Desktop Entry")?.GetValueOrDefault("Icon") is { Length: > 0 } own) return [own, "application-x-executable"];
        fixed (byte* kind = Glib.Utf8(Glib.KindOf(path, false)))
        {
            nint icon = Glib.g_content_type_get_icon(kind);
            var names = Glib.IconNames(icon);
            if (icon != 0) Glib.g_object_unref(icon);
            // The symbolic ones have one dark color, for a program that paints them itself. Without another one the window has its own.
            return [.. names.Where(name => !name.EndsWith("-symbolic", StringComparison.Ordinal)), "text-x-generic", "unknown"];
        }
    }

    internal static Pixels? FromNames(IReadOnlyList<string> names, int size)
    {
        if (IconTheme.Current.Find(names, size) is not { } file || Glib.LoadPicture(file, size, true) is not (not 0 and var picture)) return null;
        var pixels = Glib.ToPixels(picture);
        Glib.g_object_unref(picture);
        if (pixels.Width == size && pixels.Height == size) return pixels;
        // Not square: in the middle.
        byte[] square = new byte[size * size * 4];
        int left = (size - pixels.Width) / 2, top = (size - pixels.Height) / 2;
        for (int y = 0; y < pixels.Height; y++) pixels.Bgra.AsSpan(y * pixels.Width * 4, pixels.Width * 4).CopyTo(square.AsSpan(((top + y) * size + left) * 4));
        return new Pixels(size, size, square);
    }

    internal static Pixels? Thumbnail(string path, int size, bool onlyCached, CancellationToken ct)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length == 0) return null;
        string cache = Path.Combine(Xdg.Cache, "thumbnails");
        // A thumbnail of a thumbnail would never end.
        if (path.StartsWith(cache + "/", StringComparison.Ordinal)) return Load(path, size);
        if (Glib.Uri(path) is not { } uri) return null;
        string name = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(uri))) + ".png";
        string time = new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds().ToString();
        int wanted = Math.Max(0, Array.FindIndex(Sizes, s => s.Size >= size) is var found && found < 0 ? Sizes.Length - 1 : found);
        for (int i = wanted; i < Sizes.Length; i++)
            if (Load(Path.Combine(cache, Sizes[i].Folder, name), size, time) is { } known) return known;
        if (onlyCached || ct.IsCancellationRequested) return null;

        string folder = Path.Combine(cache, Sizes[wanted].Folder), draft = Path.Combine(folder, $"{Guid.NewGuid():N}.oddexplorer.png");
        string kind = Glib.KindOf(path, false);
        nint picture = kind.StartsWith("image/", StringComparison.Ordinal) ? Glib.LoadPicture(path, Sizes[wanted].Size, false) : 0;
        try
        {
            // Only the user may see them.
            Directory.CreateDirectory(folder);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (picture == 0 && Make(path, uri, kind, draft, Sizes[wanted].Size, ct)) picture = Glib.LoadPicture(draft, Sizes[wanted].Size, false);
            if (picture == 0) return kind == "application/pdf" ? FirstPage(path, size, ct) : null;
            Save(picture, draft, Path.Combine(folder, name), uri, time);
            return Shrink(Glib.ToPixels(picture), size);
        }
        finally
        {
            if (picture != 0) Glib.g_object_unref(picture);
            File.Delete(draft);
        }
    }

    private static Pixels? FirstPage(string path, int size, CancellationToken ct)
    {
        using var pages = PdfPages.Open(path);
        if (pages is null) return null;
        var (width, height) = pages.Size(0);
        return pages.Render(0, height > width ? Math.Max(1, (int)(size * width / height)) : size, ct);
    }

    private static Pixels? Load(string path, int size, string? time = null)
    {
        if (!File.Exists(path)) return null;
        // Made from an older version of the file?
        if (time is not null && NoteIn(path, "Thumb::MTime") is { } made && made.Split('.')[0] != time) return null;
        nint picture = Glib.LoadPicture(path, size, false);
        if (picture == 0) return null;
        var pixels = Glib.ToPixels(picture);
        Glib.g_object_unref(picture);
        return pixels;
    }

    /// <summary>A text in a PNG file. gdk-pixbuf loses them when it makes a picture smaller.</summary>
    internal static string? NoteIn(string path, string name)
    {
        using var file = File.OpenRead(path);
        file.Position = 8;
        byte[] head = new byte[8];
        while (file.ReadAtLeast(head, 8, false) == 8)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(head);
            string kind = Encoding.ASCII.GetString(head, 4, 4);
            // The notes come before the picture.
            if (kind == "IDAT" || length < 0) return null;
            if (kind == "tEXt" && length < 65536)
            {
                byte[] text = new byte[length];
                file.ReadExactly(text);
                if (Encoding.Latin1.GetString(text).Split('\0', 2) is [var key, var value] && key == name) return value;
                length = 0;
            }
            file.Position += length + 4;
        }
        return null;
    }

    /// <summary>With the program that is installed for this kind of file, as GNOME and others do it.</summary>
    private static bool Make(string path, string uri, string kind, string output, int size, CancellationToken ct)
    {
        foreach (string folder in Xdg.DataFolders.Select(folder => Path.Combine(folder, "thumbnailers")).Where(Directory.Exists))
            foreach (string file in Directory.EnumerateFiles(folder, "*.thumbnailer"))
            {
                var entry = KeyFile.Read(file).GetValueOrDefault("Thumbnailer Entry");
                if (entry?.GetValueOrDefault("Exec") is not { } exec || !entry.GetValueOrDefault("MimeType", "").Split(';').Contains(kind)) continue;
                var command = KeyFile.Command(exec, [], new Dictionary<char, string> { ['u'] = uri, ['i'] = path, ['o'] = output, ['s'] = size.ToString() });
                if (command.Count > 0 && Programs.Run(command[0], command.Skip(1), TimeSpan.FromSeconds(20), ct) is not null && File.Exists(output)) return true;
                if (ct.IsCancellationRequested) return false;
            }
        return false;
    }

    private static void Save(nint picture, string draft, string target, string uri, string time) => Quiet.Try(() =>
    {
        byte[][] texts = [.. ((string[])["tEXt::Thumb::URI", "tEXt::Thumb::MTime", "tEXt::Software", uri, time, "OddExplorer"]).Select(Glib.Utf8)];
        var held = texts.Select(text => GCHandle.Alloc(text, GCHandleType.Pinned)).ToArray();
        nint* keys = stackalloc nint[4], values = stackalloc nint[4];
        for (int i = 0; i < 3; i++) (keys[i], values[i]) = (held[i].AddrOfPinnedObject(), held[i + 3].AddrOfPinnedObject());
        keys[3] = values[3] = 0;
        bool saved;
        fixed (byte* path = Glib.Utf8(draft), type = "png\0"u8) saved = Glib.gdk_pixbuf_savev(picture, path, type, keys, values, null) != 0;
        foreach (var handle in held) handle.Free();
        if (!saved) return;
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(draft, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        // In one step, so nobody reads half of it.
        File.Move(draft, target, true);
    });

    /// <summary>Averages. Only used on what was just made in the next larger standard size.</summary>
    internal static Pixels Shrink(Pixels picture, int size)
    {
        int largest = Math.Max(picture.Width, picture.Height);
        if (largest <= size) return picture;
        int width = Math.Max(1, picture.Width * size / largest), height = Math.Max(1, picture.Height * size / largest);
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int left = x * picture.Width / width, right = Math.Max(left + 1, (x + 1) * picture.Width / width), top = y * picture.Height / height, bottom = Math.Max(top + 1, (y + 1) * picture.Height / height);
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int v = top; v < bottom; v++)
                        for (int u = left; u < right; u++) sum += picture.Bgra[(v * picture.Width + u) * 4 + c];
                    pixels[(y * width + x) * 4 + c] = (byte)(sum / ((right - left) * (bottom - top)));
                }
            }
        return new Pixels(width, height, pixels);
    }
}
