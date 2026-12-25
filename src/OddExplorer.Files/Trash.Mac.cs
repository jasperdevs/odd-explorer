using System.Runtime.InteropServices;

namespace OddExplorer.Files;

/// <summary>macOS: NSFileManager trashItemAtURL, which knows every volume and what "Put Back" needs, called through the Objective-C runtime.</summary>
internal sealed unsafe partial class MacTrash : ITrash
{
    private const string Objc = "/usr/lib/libobjc.A.dylib";
    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_getClass(string name);
    [LibraryImport(Objc, StringMarshalling = StringMarshalling.Utf8)] private static partial nint sel_registerName(string name);
    [LibraryImport(Objc)] private static partial nint objc_autoreleasePoolPush();
    [LibraryImport(Objc)] private static partial void objc_autoreleasePoolPop(nint pool);
    // One declaration for each shape of call: on Apple's processors arguments must have their real types.
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] private static partial nint Send(nint to, nint what);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] private static partial nint SendUrl(nint to, nint what, byte* path, byte isFolder, nint relativeTo);
    [LibraryImport(Objc, EntryPoint = "objc_msgSend")] private static partial byte SendTrash(nint to, nint what, nint url, nint* result, nint* error);

    private static readonly Disk Disk = Disk.Real;
    private static readonly Lazy<nint> Foundation = new(() => NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation"));

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/.Trash";

    public TrashedItem? Put(string path)
    {
        var entry = Disk.Need(path).Entry;
        _ = Foundation.Value;
        nint pool = objc_autoreleasePoolPush();
        try
        {
            nint url, result = 0, error = 0;
            fixed (byte* p = Libc.Bytes(path))
                url = SendUrl(objc_getClass("NSURL"), sel_registerName("fileURLWithFileSystemRepresentation:isDirectory:relativeToURL:"), p, entry.IsRealFolder ? (byte)1 : (byte)0, 0);
            nint manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            if (url == 0 || manager == 0) return null;
            if (SendTrash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, &result, &error) != 0)
            {
                byte* now = result == 0 ? null : (byte*)Send(result, sel_registerName("fileSystemRepresentation"));
                return new TrashedItem(now == null ? Home + "/" + Paths.Name(path) : Libc.Text(now), path, DateTime.UtcNow, entry);
            }
            long code = error == 0 ? 0 : Send(error, sel_registerName("code"));
            if (Disk.Look(path) == null) throw new DiskException(ProblemKind.Gone, (int)code, path);
            if (code is 3328) return null;   // NSFeatureUnsupportedError: this volume has no trash
            throw new DiskException(code is 513 or 257 ? ProblemKind.NoAccess : code is 255 ? ProblemKind.Locked : code is 640 ? ProblemKind.NoSpace : ProblemKind.CannotTrash, (int)code, path);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public void Restore(TrashedItem item, string to)
    {
        var result = Disk.Rename(item.Path, to);
        if (result != Renaming.Done) throw new DiskException(result == Renaming.Exists ? ProblemKind.Exists : ProblemKind.Other, 0, to);
    }

    private static List<string> Folders()
    {
        var list = new List<string> { Home };
        try { Disk.List("/Volumes", e =>
        {
            // On somebody's stick these could be links to anything, and emptying the trash would empty that.
            string trashes = $"/Volumes/{e.Name}/.Trashes", mine = $"{trashes}/{Libc.getuid()}";
            try { if (e.IsRealFolder && Disk.Look(trashes) is { Entry.IsRealFolder: true } && Disk.Look(mine) is { Entry.IsRealFolder: true } there && there.Owner == Libc.getuid()) list.Add(mine); } catch (DiskException) { }
        }); } catch (DiskException) { }
        return list;
    }

    /// <summary>macOS lets only programs with full disk access look into the trash: without it this list is empty.</summary>
    public IReadOnlyList<TrashedItem> List()
    {
        var list = new List<TrashedItem>();
        foreach (string folder in Folders())
            try { Disk.List(folder, e => { if (e.Name != ".DS_Store") list.Add(new TrashedItem(folder + "/" + e.Name, null, DateTime.MinValue, e)); }); } catch (DiskException) { }
        return list;
    }

    public void Remove(TrashedItem item) => FreedesktopTrash.Wipe(Disk, item.Path);

    public void Empty()
    {
        IOException? first = null;
        foreach (var item in List()) try { Remove(item); } catch (IOException e) { first ??= e; }
        if (first != null) throw first;
    }

    public bool Works(string path)
    {
        if (Paths.IsRoot(path) || Paths.IsInside(path, Home) || Paths.IsInside(Home, path)) return false;
        return !Disk.IsNetwork(path);   // for the rest the call itself answers
    }
}
