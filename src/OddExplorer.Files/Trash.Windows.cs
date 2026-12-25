using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace OddExplorer.Files;

/// <summary>
/// Windows: IFileOperation, as Explorer does it. Windows deletes for good, without a word, what is too large for the bin or lies on a drive
/// without one. Two things are in the way of that: Works looks at the settings of the bin first, and while it runs, Windows asks us before each
/// thing (PreDeleteItem) and says whether it is going to be recycled; when it is not, the answer is no.
/// </summary>
internal sealed unsafe partial class RecycleBin : ITrash
{
    private static readonly WindowsDisk Disk = new();

    public bool Works(string path)
    {
        if (!IsPlain(path)) return false;
        string root = Paths.Root(path);
        if (Win.GetDriveType(root) != 3) return false;   // sticks, network, discs have none
        var (off, largest) = Settings(root);
        if (off) return false;
        long size = 0;
        var folders = new Stack<string>();
        var top = Disk.Need(path).Entry;
        if (top.IsRealFolder) folders.Push(path); else if (!top.IsLink) size = top.Size;
        while (size <= largest && folders.TryPop(out string? folder))
            try
            {
                Disk.List(folder, e =>
                {
                    if (e.IsRealFolder) folders.Push(Paths.Join(folder, e.Name)); else if (!e.IsLink) size += e.Size;
                    if (!IsPlainName(e.Name) || folder.Length + e.Name.Length > 240) size = long.MaxValue / 2;   // the shell cannot reach it, and would leave it out or delete it
                });
            }
            catch (DiskException) { }
        return size <= largest;
    }

    /// <summary>
    /// The shell "cleans" names: asked for "report." it takes "report", which is another file. What it does not understand exactly it never gets.
    /// </summary>
    internal static bool IsPlain(string path) => path.Length < 250 && path.Length > 3 && path[1] == ':' && path[3..].Split('\\').All(IsPlainName);

    private static bool IsPlainName(string name)
    {
        if (name.Length == 0 || name[^1] is '.' or ' ' || name[0] == ' ') return false;
        int dot = name.IndexOf('.');
        string start = (dot < 0 ? name : name[..dot]).TrimEnd().ToUpperInvariant();
        return !(start is "CON" or "PRN" or "AUX" or "NUL" || start.Length == 4 && (start.StartsWith("COM") || start.StartsWith("LPT")));
    }

    /// <summary>What the settings of the bin say for this drive: switched off, and how much fits.</summary>
    private static (bool Off, long Largest) Settings(string root)
    {
        char* name = stackalloc char[64];
        string volume = Win.GetVolumeName(root, name, 64) ? new string(name) : "";
        int open = volume.IndexOf('{'), close = volume.IndexOf('}');
        const string explorer = @"Software\Microsoft\Windows\CurrentVersion\";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var policy = hive.OpenSubKey(explorer + @"Policies\Explorer");
            if (policy?.GetValue("NoRecycleFiles") is int and not 0) return (true, 0);
        }
        using var key = open < 0 || close < open ? null : Registry.CurrentUser.OpenSubKey(explorer + @"Explorer\BitBucket\Volume\" + volume[open..(close + 1)]);
        if (key?.GetValue("NukeOnDelete") is int and not 0) return (true, 0);
        if (key?.GetValue("MaxCapacity") is int megabytes && megabytes > 0) return (false, (long)megabytes << 20);
        // Never opened yet, so Windows would choose: about a twentieth of the drive. Beyond that it is better to ask.
        return (false, Win.GetDiskFreeSpaceEx(root, out _, out long total, out _) ? total / 20 : 0);
    }

    public TrashedItem? Put(string path)
    {
        if (!Works(path)) return null;
        var before = Disk.Need(path);
        var began = DateTime.UtcNow.AddSeconds(-2);
        var sink = new Sink(path);
        int failed = OnShellThread(() =>
        {
            var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            object? item = null;
            try
            {
                // No windows, no sounds, no questions; to the bin; and not also the "page_files" folder that belongs to a "page.htm".
                operation.SetOperationFlags(0x4 | 0x10 | 0x200 | 0x400 | 0x40 | 0x2000 | 0x80000 | 0x100000);
                var kind = typeof(IShellItem).GUID;
                int result = SHCreateItemFromParsingName(path, 0, kind, out nint pointer);
                if (result < 0) return result;
                item = Marshal.GetObjectForIUnknown(pointer);
                Marshal.Release(pointer);
                operation.DeleteItem((IShellItem)item, sink);
                return operation.PerformOperations();
            }
            catch (COMException e) { return e.HResult; }
            finally { if (item != null) Marshal.FinalReleaseComObject(item); Marshal.FinalReleaseComObject(operation); }
        });
        if (sink.NewPath != null && Disk.Look(path) is not { } still) return new TrashedItem(sink.NewPath, path, DateTime.UtcNow, before.Entry);
        if (sink.Refused) return null;
        // It is gone, and the shell did not say where to: the bin itself knows.
        if (Disk.Look(path) == null && List().Where(t => t.From == path && t.DeletedUtc >= began).MaxBy(t => t.DeletedUtc) is { } found) return found;
        // Ask the file itself what is wrong with it; the shell has its own numbers for that.
        using (var file = Win.CreateFile(Paths.Raw(path), Win.DeleteRight, Win.ShareAll, 0, Win.OpenExisting, Win.BackupSemantics | Win.OpenReparsePoint, 0))
            if (file.IsInvalid) throw WindowsDisk.Error(path, true);
        int code = sink.Result < 0 ? sink.Result : failed;
        if ((code & 0xFFFF0000) == 0x80070000) throw WindowsDisk.Error(code & 0xFFFF, path, true);
        return null;
    }

    /// <summary>The shell wants a thread of its own kind.</summary>
    internal static T OnShellThread<T>(Func<T> work)
    {
        T result = default!;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new Thread(() => { try { result = work(); } catch (Exception e) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); } }) { IsBackground = true, Name = "Shell" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }

    // In the bin, "$Rabc123.txt" is the thing and "$Iabc123.txt" says where it was.
    private static string NoteOf(string item) => Paths.Join(Paths.Parent(item)!, "$I" + Paths.Name(item)[2..]);

    public void Restore(TrashedItem item, string to)
    {
        var result = Disk.Rename(item.Path, to);
        if (result != Renaming.Done) throw new DiskException(result == Renaming.Exists ? ProblemKind.Exists : ProblemKind.Other, 0, to);
        if (Paths.Name(item.Path).StartsWith("$R")) try { Disk.DeleteFile(NoteOf(item.Path), null); } catch (DiskException) { }
    }

    public IReadOnlyList<TrashedItem> List()
    {
        var list = new List<TrashedItem>();
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";
        uint letters = Win.GetLogicalDrives();
        for (int i = 0; i < 26; i++)
        {
            string root = (char)('A' + i) + @":\", bin = root + @"$Recycle.Bin\" + user;
            if ((letters & 1u << i) == 0 || Win.GetDriveType(root) != 3) continue;
            try
            {
                Disk.List(bin, e =>
                {
                    if (!e.Name.StartsWith("$R")) return;
                    string path = Paths.Join(bin, e.Name);
                    byte[] note = [];
                    try { note = File.ReadAllBytes(Paths.Raw(NoteOf(path))); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                    if (ReadNote(note) is { } read) list.Add(new TrashedItem(path, read.From, read.Deleted, e with { Name = Paths.Name(read.From) }));
                });
            }
            catch (DiskException) { }
        }
        return list;
    }

    /// <summary>Version (1: up to Windows 8, 2: since 10), size, when, and the path: 260 letters, or a count and that many.</summary>
    internal static (string From, DateTime Deleted, long Size)? ReadNote(byte[] data)
    {
        if (data.Length < 28) return null;
        long version = BitConverter.ToInt64(data, 0), size = BitConverter.ToInt64(data, 8), when = BitConverter.ToInt64(data, 16);
        int start = version == 2 ? 28 : 24;
        if (version is not (1 or 2) || when < 0 || when > DateTime.MaxValue.ToFileTimeUtc()) return null;
        string path = Encoding.Unicode.GetString(data, start, (data.Length - start) & ~1);
        int end = path.IndexOf('\0');
        if (end >= 0) path = path[..end];
        return path.Length < 3 ? null : (path, DateTime.FromFileTimeUtc(when), size);
    }

    public void Remove(TrashedItem item)
    {
        FreedesktopTrash.Wipe(Disk, item.Path);
        try { Disk.DeleteFile(NoteOf(item.Path), null); } catch (DiskException) { }
    }

    public void Empty()
    {
        int result = OnShellThread(() => SHEmptyRecycleBin(0, null, 7));   // no question, no window, no sound
        if (result < 0 && result != unchecked((int)0x8000FFFF)) throw new DiskException(ProblemKind.Other, result, "Recycle Bin");   // that one means it was empty
    }

    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)] private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid kind, out nint item);
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16, EntryPoint = "SHEmptyRecycleBinW")] private static partial int SHEmptyRecycleBin(nint window, string? root, uint flags);

    /// <summary>Windows tells what it is about to do, and may be stopped.</summary>
    private sealed class Sink(string path) : IFileOperationProgressSink
    {
        public string? NewPath;
        public bool Refused;
        public int Result;
        private const int Stop = unchecked((int)0x80004004);

        public int PreDeleteItem(uint flags, IShellItem item)
        {
            // 0x80: it is going to be recycled. And it must be the very file that was meant.
            string? about = PathOf(item);
            if ((flags & 0x80) != 0 && (about == null || about.Equals(path, StringComparison.OrdinalIgnoreCase) || about.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))) return 0;
            Refused = true;
            return Stop;
        }

        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? newItem)
        {
            if (result < 0) Result = result;
            else if (newItem != null && (PathOf(item) is not { } about || about.Equals(path, StringComparison.OrdinalIgnoreCase))) NewPath = PathOf(newItem);
            return 0;
        }

        private static string? PathOf(IShellItem item)
        {
            if (item.GetDisplayName(0x80058000, out nint text) < 0) return null;
            string? result = Marshal.PtrToStringUni(text);
            Marshal.FreeCoTaskMem(text);
            return result;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, nint item, nint name) => 0;
        public int PostRenameItem(uint flags, nint item, nint name, int result, nint newItem) => 0;
        public int PreMoveItem(uint flags, nint item, nint folder, nint name) => 0;
        public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint newItem) => 0;
        public int PreCopyItem(uint flags, nint item, nint folder, nint name) => 0;
        public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint newItem) => 0;
        public int PreNewItem(uint flags, nint folder, nint name) => 0;
        public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint newItem) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, in Guid handler, in Guid kind, out nint result);
        [PreserveSig] int GetParent(out nint parent);
        [PreserveSig] int GetDisplayName(uint form, out nint name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(nint other, uint hint, out int order);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint newItem);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint name);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint newItem);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint name);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint newItem);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? newItem);
        [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
        [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint newItem);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperation
    {
        uint Advise(IFileOperationProgressSink sink);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint window);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(nint item, nint folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        void MoveItems(nint items, nint folder);
        void CopyItem(nint item, nint folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        void CopyItems(nint items, nint folder);
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems(nint items);
        void NewItem(nint folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, nint sink);
        [PreserveSig] int PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }
}

/// <summary>.lnk files, made by the shell itself.</summary>
internal sealed class WindowsShortcuts : IShortcuts
{
    public string Extension => ".lnk";

    public void Make(string target, string path)
    {
        try
        {
            RecycleBin.OnShellThread(() =>
            {
                object link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
                try
                {
                    ((IShellLink)link).SetPath(target);
                    if (Paths.Parent(target) is { } folder) ((IShellLink)link).SetWorkingDirectory(folder);
                    ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, false);
                }
                finally { Marshal.FinalReleaseComObject(link); }
                return true;
            });
        }
        catch (Exception e) when (e is COMException or ArgumentException or UnauthorizedAccessException) { throw new IOException(e.Message, e); }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath(nint path, int length, nint data, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription(nint text, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory(nint text, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments(nint text, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int how);
        void SetShowCmd(int how);
        void GetIconLocation(nint path, int length, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
