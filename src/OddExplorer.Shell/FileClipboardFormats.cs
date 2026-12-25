using System.Buffers.Binary;
using System.Text;

namespace OddExplorer.Shell;

/// <summary>
/// Copied and cut files as bytes, in the way each system's own explorer writes and reads them. The window puts them on the clipboard,
/// under exactly these names, and uses the same ones for dragging.
/// </summary>
public static class FileClipboardFormats
{
    /// <summary>Windows calls it CF_HDROP and it has the number 15. WPF knows it as "FileDrop"; give it a stream with the bytes.</summary>
    public const string WindowsFiles = "FileDrop";
    public const string WindowsEffect = "Preferred DropEffect";
    public const string Gnome = "x-special/gnome-copied-files";
    public const string Kde = "application/x-kde-cutselection";
    public const string UriList = "text/uri-list";
    /// <summary>macOS wants one clipboard item per file. This holds all of them, one URL per line: make one item with public.file-url of each line.</summary>
    public const string Mac = "public.file-url";

    /// <summary>The formats that Read can use on this system.</summary>
    public static IReadOnlyList<string> Formats { get; } =
        OperatingSystem.IsWindows() ? [WindowsFiles, WindowsEffect] : OperatingSystem.IsMacOS() ? [Mac] : [Gnome, Kde, UriList];

    /// <summary>All formats of this system for these files. macOS has no cut there: "Move here" is Command + Option + V.</summary>
    public static IReadOnlyList<(string Format, byte[] Data)> Make(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return [];
        if (OperatingSystem.IsWindows()) return MakeWindows(paths, cut);
        return OperatingSystem.IsMacOS() ? [(Mac, Encoding.UTF8.GetBytes(string.Join('\n', paths.Select(ToUri))))] : MakeLinux(paths, cut);
    }

    /// <summary>get returns the bytes of a format, or null when the clipboard does not have it. null when there are no files.</summary>
    public static (IReadOnlyList<string> Paths, bool Cut)? Read(Func<string, byte[]?> get) => Quiet.Try(() =>
    {
        (IReadOnlyList<string> Paths, bool Cut) found = OperatingSystem.IsWindows() ? ReadWindows(get)
                  : OperatingSystem.IsMacOS() ? (ReadUris(get(Mac)), false)
                  : ReadLinux(get);
        return found.Paths.Count > 0 ? found : ((IReadOnlyList<string>, bool)?)null;
    }, null);

    /// <summary>
    /// After cut files were pasted: tells the app they came from, so it does not show them as cut any longer. On the window's thread.
    /// Only Windows has this. Elsewhere the one who pasted empties the clipboard.
    /// </summary>
    public static void TellSourceItWasMoved()
    {
        if (OperatingSystem.IsWindows()) Quiet.Try(WindowsClipboard.TellSourceItWasMoved);
    }

    internal static IReadOnlyList<(string, byte[])> MakeWindows(IReadOnlyList<string> paths, bool cut)
    {
        // DROPFILES: where the names start, a point, "in the window's frame", "the names are UTF-16". Then the names, each ended by a zero, and one more.
        byte[] names = Encoding.Unicode.GetBytes(string.Concat(paths.Select(path => path + '\0')) + '\0');
        byte[] files = new byte[20 + names.Length];
        files[0] = 20;
        files[16] = 1;
        names.CopyTo(files, 20);
        // Copy, or link where copying is not possible (5), as Explorer writes it. 2 is move.
        return [(WindowsFiles, files), (WindowsEffect, [(byte)(cut ? 2 : 5), 0, 0, 0])];
    }

    internal static (IReadOnlyList<string> Paths, bool Cut) ReadWindows(Func<string, byte[]?> get)
    {
        if (get(WindowsFiles) is not { Length: > 20 } files) return ([], false);
        int start = BinaryPrimitives.ReadInt32LittleEndian(files);
        if (start < 0 || start >= files.Length) return ([], false);
        bool wide = BinaryPrimitives.ReadInt32LittleEndian(files.AsSpan(16)) != 0;
        string names = (wide ? Encoding.Unicode : Encoding.Default).GetString(files, start, files.Length - start);
        int end = names.IndexOf("\0\0", StringComparison.Ordinal);
        if (end >= 0) names = names[..end];
        int effect = get(WindowsEffect) is { Length: >= 4 } bytes ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : 0;
        // Only "move" and nothing else is a cut: some apps allow both.
        return (names.Split('\0', StringSplitOptions.RemoveEmptyEntries), (effect & 3) == 2);
    }

    internal static IReadOnlyList<(string, byte[])> MakeLinux(IReadOnlyList<string> paths, bool cut)
    {
        string[] uris = [.. paths.Select(ToUri)];
        return
        [
            // Nautilus, Nemo, Caja and Thunar read the first, with no line break at the end. KDE and every other app read the others.
            (Gnome, Encoding.UTF8.GetBytes((cut ? "cut\n" : "copy\n") + string.Join('\n', uris))),
            (Kde, [(byte)(cut ? '1' : '0')]),
            (UriList, Encoding.UTF8.GetBytes(string.Concat(uris.Select(uri => uri + "\r\n")))),
        ];
    }

    internal static (IReadOnlyList<string> Paths, bool Cut) ReadLinux(Func<string, byte[]?> get)
    {
        if (get(Gnome) is { Length: > 0 } gnome)
        {
            string text = Encoding.UTF8.GetString(gnome);
            var paths = ReadUris(gnome);
            if (paths.Count > 0) return (paths, text.StartsWith("cut", StringComparison.Ordinal));
        }
        return (ReadUris(get(UriList)), get(Kde) is [(byte)'1', ..]);
    }

    private static IReadOnlyList<string> ReadUris(byte[]? data) => data is null ? [] :
        [.. Encoding.UTF8.GetString(data).Split(['\r', '\n', '\0'], StringSplitOptions.RemoveEmptyEntries).Select(FromUri).OfType<string>()];

    /// <summary>Every byte that is not plain is written as %XX: Uri leaves some alone that other apps then read wrongly.</summary>
    internal static string ToUri(string path)
    {
        var uri = new StringBuilder("file://", path.Length + 16);
        string slashes = Path.DirectorySeparatorChar == '\\' ? path.Replace('\\', '/') : path;
        if (!slashes.StartsWith('/')) uri.Append('/');
        foreach (byte b in Encoding.UTF8.GetBytes(slashes))
        {
            if (b < 128 && (char.IsAsciiLetterOrDigit((char)b) || "/-._~:".Contains((char)b))) uri.Append((char)b);
            else uri.Append('%').Append(b.ToString("X2"));
        }
        return uri.ToString();
    }

    internal static string? FromUri(string line)
    {
        if (!line.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        string rest = line[5..];
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            // file://computer/path is allowed; only this computer's own files are of use here.
            int slash = rest.IndexOf('/', 2);
            if (slash < 0) return null;
            string host = rest[2..slash];
            if (host.Length > 0 && host != "localhost" && !host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return null;
            rest = rest[slash..];
        }
        string path = Uri.UnescapeDataString(rest);
        if (OperatingSystem.IsWindows()) path = path.TrimStart('/').Replace('/', '\\');
        return path.Length > 0 ? path : null;
    }
}
