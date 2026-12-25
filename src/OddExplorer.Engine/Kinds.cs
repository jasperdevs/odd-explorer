using System.IO.Hashing;
using System.Text;

namespace OddExplorer.Engine;

/// <summary>The kind of a file by its name alone, the same answer the index gives in its rows.</summary>
public static class FileKinds
{
    /// <summary>By the extension of a file name or path, in any case. Other when it has none or it is unknown.</summary>
    public static FileKind OfName(string name)
    {
        if (string.IsNullOrEmpty(name)) return FileKind.Other;
        // The same rule as the index: the dot must not be the first character (".gitignore" has no extension),
        // and an extension is short and has no blank in it.
        int start = name.AsSpan().LastIndexOfAny('/', '\\') + 1;
        ReadOnlySpan<char> leaf = name.AsSpan(start);
        int dot = leaf.LastIndexOf('.');
        if (dot <= 0 || dot == leaf.Length - 1) return FileKind.Other;
        ReadOnlySpan<char> extension = leaf[(dot + 1)..];
        if (extension.Length > 16 || extension.Contains(' ')) return FileKind.Other;
        return Kinds.OfExtension(Folding.FoldToString(extension));
    }
}

/// <summary>Which extension is which kind of file. Extensions are lower case without the dot.</summary>
internal static class Kinds
{
    private static readonly Dictionary<string, FileKind> s_byExtension = Build();

    private static Dictionary<string, FileKind> Build()
    {
        var map = new Dictionary<string, FileKind>(StringComparer.Ordinal);
        void Add(FileKind kind, string list)
        {
            foreach (string e in list.Split(' ', StringSplitOptions.RemoveEmptyEntries)) map[e] = kind;
        }
        Add(FileKind.Document, "pdf doc docx docm dot dotx odt rtf txt md markdown tex wpd pages xls xlsx xlsm xlsb ods csv tsv numbers " +
                               "ppt pptx pptm pps ppsx odp key epub mobi azw azw3 fb2 djvu xps oxps one msg eml log nfo vsd vsdx pub");
        Add(FileKind.Picture, "jpg jpeg jpe jfif png gif bmp tif tiff webp heic heif avif svg ico psd psb ai eps raw cr2 cr3 nef arw dng orf rw2 " +
                              "raf pef srw xcf kra tga dds jxl jp2 pcx ppm pgm pbm exr hdr cur icns");
        Add(FileKind.Video, "mp4 m4v mkv avi mov wmv flv webm mpg mpeg m2ts mts vob 3gp 3g2 ogv rm rmvb asf divx f4v mxf");
        Add(FileKind.Audio, "mp3 wav flac aac m4a ogg oga opus wma aiff aif ape alac mid midi amr ac3 dts mka wv m4b caf");
        Add(FileKind.Archive, "zip rar 7z tar gz tgz bz2 tbz2 xz txz zst lz lz4 lzma cab iso img dmg jar war arj z cpio wim vhd vhdx vmdk rpm deb pkg apk xpi crx nupkg whl");
        // "ts" is far more often TypeScript than a video stream on the disks of people who have either.
        Add(FileKind.Code, "c h cpp cc cxx hpp hh hxx cs fs fsx vb java kt kts scala groovy go rs swift m mm py pyw rb php pl pm lua r jl dart " +
                           "js mjs cjs jsx ts tsx vue svelte html htm xhtml css scss sass less json jsonc json5 xml xsl xslt xsd yaml yml toml ini cfg conf " +
                           "sh bash zsh fish ps1 psm1 psd1 bat cmd sql asm s cmake make mk gradle csproj fsproj vbproj sln slnx props targets xaml axaml " +
                           "razor cshtml proto graphql gql tf hcl dockerfile ipynb el clj cljs ex exs erl hs ml pas d nim zig v sv gd shader glsl hlsl wgsl");
        Add(FileKind.App, "exe msi msix appx appxbundle msixbundle com scr lnk app appimage desktop flatpak snap command action workflow");
        return map;
    }

    /// <summary>Every extension that has a kind. The search in Rust gets it from here, so there is one list only.</summary>
    internal static IReadOnlyDictionary<string, FileKind> All => s_byExtension;

    public static FileKind OfExtension(string extension) =>
        s_byExtension.TryGetValue(extension, out FileKind kind) ? kind : FileKind.Other;

    public static bool TryParseKind(string word, out FileKind kind)
    {
        switch (word.ToLowerInvariant())
        {
            case "folder": case "folders": case "dir": case "directory": kind = FileKind.Folder; return true;
            case "document": case "documents": case "doc": case "docs": kind = FileKind.Document; return true;
            case "picture": case "pictures": case "image": case "images": case "photo": case "photos": case "pic": kind = FileKind.Picture; return true;
            case "video": case "videos": case "movie": case "movies": kind = FileKind.Video; return true;
            case "audio": case "music": case "sound": case "song": case "songs": kind = FileKind.Audio; return true;
            case "archive": case "archives": case "compressed": case "zip": kind = FileKind.Archive; return true;
            case "code": case "source": kind = FileKind.Code; return true;
            case "app": case "apps": case "application": case "applications": case "program": case "programs": kind = FileKind.App; return true;
            case "other": case "file": kind = FileKind.Other; return true;
        }
        kind = FileKind.Other;
        return false;
    }
}

/// <summary>
/// Every extension seen gets a small number, so an entry stores two bytes instead of text, and a kind or ext
/// filter is one table lookup per file. Changed only under the index's write lock.
/// </summary>
internal sealed class ExtTable
{
    private readonly List<string> _names = [""];
    private readonly Dictionary<string, ushort> _ids = new(StringComparer.Ordinal) { [""] = 0 };
    private readonly Dictionary<string, ushort>.AlternateLookup<ReadOnlySpan<char>> _lookup;
    private byte[] _kinds = new byte[64];
    private byte[] _lengths = new byte[64];

    public ExtTable() => _lookup = _ids.GetAlternateLookup<ReadOnlySpan<char>>();

    public int Count => _names.Count;
    public string Name(int id) => _names[id];
    public FileKind KindOf(int id) => (FileKind)_kinds[id];
    /// <summary>Bytes of the folded extension, without the dot.</summary>
    public int LengthOf(int id) => _lengths[id];
    public IReadOnlyList<string> Names => _names;

    public bool TryGet(string extension, out ushort id) => _ids.TryGetValue(extension, out id);

    /// <summary>The id for the extension of a folded name; 0 when it has none (or the table is full).</summary>
    public ushort ForName(ReadOnlySpan<byte> folded)
    {
        int dot = folded.LastIndexOf((byte)'.');
        int length = folded.Length - dot - 1;
        if (dot <= 0 || length == 0 || length > 16) return 0;
        ReadOnlySpan<byte> ext = folded[(dot + 1)..];
        if (ext.IndexOf((byte)' ') >= 0) return 0;
        Span<char> chars = stackalloc char[16];
        if (!Encoding.UTF8.TryGetChars(ext, chars, out int n)) return 0;
        if (_lookup.TryGetValue(chars[..n], out ushort id)) return id;
        return Add(new string(chars[..n]), length);
    }

    private ushort Add(string extension, int byteLength)
    {
        if (_names.Count >= ushort.MaxValue) return 0;
        ushort id = (ushort)_names.Count;
        _names.Add(extension);
        _ids[extension] = id;
        if (id >= _kinds.Length)
        {
            Array.Resize(ref _kinds, _kinds.Length * 2);
            Array.Resize(ref _lengths, _lengths.Length * 2);
        }
        _kinds[id] = (byte)Kinds.OfExtension(extension);
        _lengths[id] = (byte)byteLength;
        return id;
    }

    public void ReplaceWith(ExtTable other)
    {
        _names.Clear();
        _names.Add("");
        _ids.Clear();
        _ids[""] = 0;
        for (int i = 1; i < other._names.Count; i++) Add(other._names[i], other._lengths[i]);
    }

    /// <summary>Used when loading a saved index: the ids must come back in the saved order.</summary>
    public bool Restore(IReadOnlyList<string> names)
    {
        if (names.Count == 0 || names[0].Length != 0 || names.Count > ushort.MaxValue) return false;
        for (int i = 1; i < names.Count; i++)
        {
            if (_ids.ContainsKey(names[i])) return false;
            Add(names[i], Math.Min(255, Encoding.UTF8.GetByteCount(names[i])));
        }
        return true;
    }
}

/// <summary>
/// Where a file is says how likely someone wants it: Documents beats node_modules. Each entry keeps one small
/// number, its parent's plus its own, so ranking a hit costs nothing.
/// </summary>
internal static class LocationRules
{
    private static readonly Dictionary<ulong, sbyte> s_folders = Build();

    private static Dictionary<ulong, sbyte> Build()
    {
        var map = new Dictionary<ulong, sbyte>();
        void Add(sbyte value, params string[] names)
        {
            foreach (string name in names) map[XxHash3.HashToUInt64(Encoding.UTF8.GetBytes(name))] = value;
        }
        Add(4, "desktop", "documents", "downloads", "pictures", "music", "videos", "movies");
        Add(2, "applications", "program files", "program files (x86)", "start menu");
        Add(-8, "node_modules", ".git", "appdata", "site-packages", "__pycache__", "temp", "tmp", "cache", "caches", ".cache",
            "$recycle.bin", "windows", "winsxs", "system32", "programdata", "system volume information", ".svn", ".hg",
            ".venv", "venv", ".nuget", ".npm", ".cargo", ".gradle", ".m2", ".trash", "library");
        return map;
    }

    /// <summary>What a folder or file adds to its parent's number.</summary>
    public static int Adjust(ReadOnlySpan<byte> foldedName, bool isFolder, bool hiddenOrSystem, int depth)
    {
        bool dot = foldedName.Length > 0 && foldedName[0] == '.';
        if (!isFolder) return hiddenOrSystem || dot ? -2 : 0;
        if (s_folders.TryGetValue(XxHash3.HashToUInt64(foldedName), out sbyte value))
            return value > 0 && depth > 3 ? 0 : value; // "Documents" deep inside a project is not the user's Documents
        return hiddenOrSystem || dot ? -6 : 0;
    }

    /// <summary>A root starts with what the folders in its own path say.</summary>
    public static (int Location, int Depth) ForRootPath(string path)
    {
        int location = 0, depth = 0;
        foreach (string part in path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.EndsWith(':')) continue; // drive letter
            depth++;
            location += Adjust(Folding.FoldToBytes(part), true, false, depth);
        }
        return (Math.Clamp(location, -100, 100), Math.Min(depth, 200));
    }
}
