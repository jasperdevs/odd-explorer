using System.Text;

namespace OddExplorer.Files;

/// <summary>
/// Paths as text. The .NET functions are not used for this because they "clean" paths: on Windows "C:\a\report." would
/// become "C:\a\report", which is another file.
/// </summary>
internal static class Paths
{
    public static readonly char Separator = Path.DirectorySeparatorChar;
    private static readonly bool Windows = OperatingSystem.IsWindows();

    /// <summary>An absolute path without ".", ".." and doubled separators. Anything else is refused, never guessed.</summary>
    public static string Full(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0')) throw new ArgumentException("A path cannot have a zero in it.", nameof(path));
        if (Windows)
        {
            path = path.Replace('/', '\\');
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
            else if (path.StartsWith(@"\\?\") && path.Length >= 6 && path[5] == ':') path = path[4..];
        }
        int root = RootLength(path);
        if (root == 0) throw new ArgumentException($"Not an absolute path: {path}", nameof(path));
        var parts = new List<string>();
        foreach (string part in path[root..].Split(Separator))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else parts.Add(part);
        }
        string start = path[..root];
        if (parts.Count == 0) return start;
        return (start[^1] == Separator ? start : start + Separator) + string.Join(Separator, parts);
    }

    /// <summary>How much of the text is the root: "/", "C:\", "\\server\share", "\\?\Volume{…}\". 0: not absolute.</summary>
    public static int RootLength(string path)
    {
        if (!Windows) return path.StartsWith('/') ? 1 : 0;
        if (path.Length >= 3 && path[1] == ':' && path[2] == '\\' && char.IsAsciiLetter(path[0])) return 3;
        if (path.Length == 2 && path[1] == ':' && char.IsAsciiLetter(path[0])) return 0;
        if (!path.StartsWith(@"\\")) return 0;
        if (path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\"))
        {
            int end = path.IndexOf('\\', 4);
            return end < 0 ? path.Length : end + 1;
        }
        int server = path.IndexOf('\\', 2);
        if (server < 3 || server + 1 >= path.Length) return 0;
        int share = path.IndexOf('\\', server + 1);
        return share < 0 ? path.Length : share;
    }

    public static bool IsRoot(string path) => RootLength(path) >= path.Length;
    public static string Root(string path) => path[..RootLength(path)];

    public static string Name(string path)
    {
        int cut = path.LastIndexOf(Separator);
        return cut < RootLength(path) - 1 || IsRoot(path) ? path : path[(cut + 1)..];
    }

    public static string? Parent(string path)
    {
        if (IsRoot(path)) return null;
        int root = RootLength(path), cut = path.LastIndexOf(Separator);
        return path[..Math.Max(cut, root)];
    }

    public static string Join(string folder, string name) => folder[^1] == Separator ? folder + name : folder + Separator + name;

    /// <summary>What the system calls get. On Windows the long form, which also keeps dots and spaces at the end.</summary>
    public static string Raw(string path)
    {
        if (!Windows || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\")) return path;
        return path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    /// <summary>One form for texts that a careless file system may take for the same name.</summary>
    public static string Fold(string name)
    {
        try { return name.Normalize(NormalizationForm.FormC).ToUpperInvariant(); }
        catch (ArgumentException) { return name.ToUpperInvariant(); }   // half a surrogate pair
    }

    /// <summary>By text alone, capitals ignored: path is the folder or inside it.</summary>
    public static bool IsInside(string path, string folder)
    {
        path = Fold(path); folder = Fold(folder);
        return path == folder || (path.StartsWith(folder, StringComparison.Ordinal) && (folder[^1] == Separator || path[folder.Length] == Separator));
    }
}
