using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>Icons and thumbnails from Explorer's own picture factory, so they are the same ones, from the same cache.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsPictures
{
    private const int IconOnly = 0x4, ThumbnailOnly = 0x8, InCacheOnly = 0x10, ScaleUp = 0x100;

    // Icons do not wait behind thumbnails of large videos.
    private static readonly ShellThreads IconThreads = new("Icons", 2, TimeSpan.FromSeconds(6));
    private static readonly ShellThreads ThumbnailThreads = new("Thumbnails", Math.Clamp(Environment.ProcessorCount / 2, 2, 4), TimeSpan.FromSeconds(20));

    private static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".lnk", ".ico", ".cur", ".ani", ".url", ".scr", ".cpl", ".msc", ".pif", ".appref-ms", ".website", ".library-ms" };

    private static readonly Lazy<HashSet<string>> SpecialFolders = new(FindSpecialFolders);

    internal static string IconKey(string path, bool isFolder)
    {
        if (!isFolder)
        {
            string extension = Path.GetExtension(path);
            return extension.Length < 2 ? "file" : OwnIcon.Contains(extension) ? path.ToLowerInvariant() : extension.ToLowerInvariant();
        }
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        if (trimmed.EndsWith(':') || trimmed.Length <= 3 || path.StartsWith("::", StringComparison.Ordinal) || SpecialFolders.Value.Contains(trimmed)) return path.ToLowerInvariant();
        // A folder with a picture of its own is marked "read only" or "system". Asking a computer in the network for every folder would be slow.
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return "folder";
        var attributes = Quiet.Try(() => File.GetAttributes(path), FileAttributes.Directory);
        return (attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0 ? path.ToLowerInvariant() : "folder";
    }

    /// <summary>Many programs mark folders without a reason, so the file that would name the icon is looked at. Not for folders in the network.</summary>
    internal static bool HasOwnIcon(string folder)
    {
        if (IconKey(folder, true) == "folder") return false;
        string trimmed = Path.TrimEndingDirectorySeparator(folder);
        if (trimmed.EndsWith(':') || trimmed.Length <= 3 || SpecialFolders.Value.Contains(trimmed)) return true;
        var settings = new FileInfo(Path.Combine(folder, "desktop.ini"));
        return settings is { Exists: true, Length: < 65536 } && File.ReadAllText(settings.FullName) is var text
            && ((string[])["IconResource", "IconFile", "CLSID", "UICLSID"]).Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    internal static Pixels? Icon(string path, bool isFolder, int size)
    {
        string key = IconKey(path, isFolder);
        bool byKind = key is "file" or "folder" || key.StartsWith('.');
        return IconThreads.Run(() =>
        {
            Pixels? icon = null;
            if (!byKind && (isFolder || !IsOnline(path))) icon = Load(path, 0, size, IconOnly | ScaleUp);
            return icon ?? Load(@"C:\OddExplorer\any" + (isFolder ? "" : Path.GetExtension(path)), isFolder ? FileAttributes.Directory : FileAttributes.Normal, size, IconOnly | ScaleUp);
        });
    }

    internal static Pixels? Thumbnail(string path, int size, bool onlyCached, CancellationToken ct) =>
        ThumbnailThreads.Run(() => Load(path, 0, size, ThumbnailOnly | (onlyCached || IsOnline(path) ? InCacheOnly : 0)), ct);

    /// <summary>On a thread of the shell's kind. For any name the shell knows, also "shell:AppsFolder\...".</summary>
    internal static Pixels? IconHere(string name, int size) => Load(name, 0, size, IconOnly | ScaleUp);
    internal static Pixels? PictureHere(string name, int size) => Load(name, 0, size, ScaleUp);

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIconsW(string file, int index, int width, int height, nint* icon, uint* id, uint count, uint flags);
    [DllImport("user32")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);

    /// <summary>An icon inside a program: by its place, or by its number when that is negative.</summary>
    internal static Pixels? FromIconFile(string file, int index, int size)
    {
        nint icon = 0;
        uint id = 0;
        if (PrivateExtractIconsW(Environment.ExpandEnvironmentVariables(file), index, size, size, &icon, &id, 1, 0) is 0 or uint.MaxValue || icon == 0) return null;
        nint found = icon;
        try { return Win.Draw(size, size, dc => DrawIconEx(dc, 0, 0, found, size, size, 0, 0, 3)); }
        finally { DestroyIcon(found); }
    }

    private static bool IsOnline(string path) => Quiet.Try(() => Online.IsOnlyOnline(File.GetAttributes(path)), false);

    /// <summary>With attributes the path is made up: the shell takes our word for it and does not look at the disk.</summary>
    private static Pixels? Load(string path, FileAttributes attributes, int size, int flags)
    {
        using var context = new Com(attributes == 0 ? 0 : PretendFile.Context(attributes));
        Guid id = Win.ShellItemImageFactory;
        nint factory = 0, bitmap = 0;
        if (Win.SHCreateItemFromParsingName(path.Replace('/', '\\'), context.Pointer, &id, &factory) < 0) return null;
        using var item = new Com(factory);
        long wanted = (uint)size | (long)size << 32;   // SIZE, by value
        if (((delegate* unmanaged<nint, long, int, nint*, int>)item[3])(item.Pointer, wanted, flags, &bitmap) < 0) return null;
        try { return Win.ReadBitmap(bitmap); }
        finally { Win.DeleteObject(bitmap); }
    }

    private static HashSet<string> FindSpecialFolders()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Desktop, Documents, Downloads, Music, Pictures, Videos, Favorites, Links, Saved Games, Searches, Contacts, the user's own, OneDrive, Users, Windows.
        foreach (string text in (string[])["b4bfcc3a-db2c-424c-b029-7fe99a87c641", "fdd39ad0-238f-46af-adb4-6c85480369c7", "374de290-123f-4565-9164-39c4925e467b",
                     "4bd8d571-6d19-48d3-be97-422220080e43", "33e28130-4e1e-4676-835a-98395c3bc3bb", "18989b1d-99b5-455b-841c-ab7c74e4ddfc", "1777f761-68ad-4d8a-87bd-30b759fa33dd",
                     "bfb9d5e0-c6a9-404c-b2b2-ae6db6af4968", "4c5c32ff-bb9d-43b0-b5b4-2d72e54eaaa4", "7d1d3a04-debb-4115-95cf-2f29da2920da", "56784854-c6cb-462b-8169-88e350acb882",
                     "5e6c858f-0e22-4760-9afe-ea3317b67173", "a52bba46-e9e1-435f-b3d9-28daa648c0f6", "0762d272-c50a-4bb0-a382-697dcd729b80", "f38bf404-1d43-42f2-9305-67de0b28fc23"])
        {
            Guid id = new(text);
            nint path = 0;
            // "Do not check, do not create": only the name is wanted.
            int result = Win.SHGetKnownFolderPath(&id, 0x4000, 0, &path);
            if (Win.TakeString(path) is { Length: > 3 } folder && result >= 0) found.Add(Path.TrimEndingDirectorySeparator(folder));
        }
        return found;
    }
}

/// <summary>Tells the shell what a file is, so that it need not exist.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class PretendFile
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct FindData
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        public fixed char Name[260];
        public fixed char ShortName[14];
    }

    [ComImport, Guid("01e18d10-4d8b-11d2-855d-006008059367"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileSystemBindData
    {
        [PreserveSig] int SetFindData(FindData* data);
        [PreserveSig] int GetFindData(FindData* data);
    }

    [ComVisible(true)]
    private sealed class BindData(FileAttributes attributes) : IFileSystemBindData
    {
        public int SetFindData(FindData* data) => 0;
        public int GetFindData(FindData* data) { *data = new FindData { Attributes = (uint)attributes }; return 0; }
    }

    /// <summary>A bind context that says so. The caller releases it.</summary>
    internal static nint Context(FileAttributes attributes)
    {
        nint context;
        if (Win.CreateBindCtx(0, &context) < 0) return 0;
        nint data = Marshal.GetComInterfaceForObject<BindData, IFileSystemBindData>(new BindData(attributes));
        fixed (char* name = "File System Bind Data")
            _ = ((delegate* unmanaged<nint, char*, nint, int>)new Com(context)[9])(context, name, data);
        Marshal.Release(data);
        return context;
    }
}
