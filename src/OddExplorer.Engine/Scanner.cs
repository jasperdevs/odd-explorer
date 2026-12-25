using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace OddExplorer.Engine;

internal enum ScanMode
{
    /// <summary>List every folder and compare with the index.</summary>
    Full,
    /// <summary>Only list folders whose modified time changed (or that were never listed); stat the others.</summary>
    CatchUp,
    /// <summary>List the given folders; go into new subfolders only.</summary>
    Shallow,
}

/// <summary>
/// Reads folders from disk into the index. The reading itself is Rust's (core/engine): a whole tree in one call
/// with several threads, or one folder. What is read goes into the index one folder at a time in a short write
/// lock, so searches see it while the scan runs. Links are entries but are never entered, which also rules out
/// circles. Where the Rust library is not beside the program, the same is done in C#, the way it was before.
/// </summary>
internal sealed class Scanner
{
    private readonly NameIndex _ix;
    private readonly ExcludeList _excludes;
    private readonly HashSet<string> _mounts;

    public long Entries;
    public int Unreadable;
    public int CloudFoldersNotEntered;
    public volatile string? CurrentFolder;

    public Scanner(NameIndex ix, ExcludeList excludes)
    {
        _ix = ix;
        _excludes = excludes;
        _mounts = Volumes.MountPoints();
    }

    private readonly record struct Item(int Folder, string Path, bool List);

    internal struct DirEntry
    {
        public int NameAt, NameLength;
        public long Size;
        public long Mtime;
        public ushort Flags;
        public bool Enter;
        public bool Skip;
    }

    /// <summary>What is in one folder. Used again for every folder, and all names lie in one piece of memory.</summary>
    internal sealed class Listing
    {
        public readonly List<DirEntry> Entries = new(256);
        private char[] _names = new char[8192];
        private int _used;

        public void Clear()
        {
            Entries.Clear();
            _used = 0;
        }

        public ReadOnlySpan<char> Name(in DirEntry entry) => _names.AsSpan(entry.NameAt, entry.NameLength);

        /// <summary>An entry with the flags a listing decides (F.FromDisk), and F.NoEnter for a folder nobody looks into.</summary>
        public void Add(ReadOnlySpan<char> name, long size, long mtime, ushort flags)
        {
            if (_used + name.Length > _names.Length) Array.Resize(ref _names, Math.Max(_names.Length * 2, _used + name.Length));
            name.CopyTo(_names.AsSpan(_used));
            bool folder = (flags & F.Folder) != 0;
            Entries.Add(new DirEntry
            {
                NameAt = _used, NameLength = name.Length, Size = size, Mtime = mtime,
                Flags = (ushort)(flags & F.FromDisk), Enter = folder && (flags & F.NoEnter) == 0,
            });
            _used += name.Length;
        }
    }

    private sealed class Run
    {
        public required ScanMode Mode;
        public required CancellationToken Cancel;
        public ChildIndex? Children;
        public required HashSet<string> Roots;
        public readonly ConcurrentStack<Item> Pile = new();
        public int Pending;
        /// <summary>Only when Rust walks: the folders it will tell of, and which entry each of them is.</summary>
        public Dictionary<string, int>? Told;
    }

    /// <summary>Scans one root. A root that is not there (unplugged drive) keeps its entries and is marked offline.</summary>
    public void ScanRoot(int rootId, string rootPath, ScanMode mode, int threads, ThreadPriority priority, CancellationToken ct)
    {
        bool there;
        try { there = Directory.Exists(rootPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { there = false; }
        bool listed;
        _ix.Lock.EnterWriteLock();
        try
        {
            if (!_ix.IsValid(rootId)) return;
            _ix.SetFlag(rootId, F.Offline, !there);
            if (!there) return;
            listed = (_ix.Flags[rootId] & F.Listed) != 0;
        }
        finally
        {
            _ix.Lock.ExitWriteLock();
        }
        // A root that was never listed has nothing to catch up with: all of it is read, in one go.
        if (mode == ScanMode.CatchUp && (!listed || !Volumes.FolderTimesTrusted(rootPath))) mode = ScanMode.Full;
        Scan([(rootId, rootPath, mode != ScanMode.CatchUp)], mode, threads, priority, ct);
    }

    /// <summary>Scans the given folders (id, path, list it or only check below it).</summary>
    public void Scan(IReadOnlyList<(int Id, string Path, bool List)> seeds, ScanMode mode, int threads, ThreadPriority priority, CancellationToken ct)
    {
        var run = new Run
        {
            Mode = mode, Cancel = ct,
            Roots = new HashSet<string>(_ix.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase),
        };
        _ix.Lock.EnterReadLock();
        try
        {
            foreach (string root in _ix.RootPaths) run.Roots.Add(root);
            // Only worth building when there is something to compare with.
            if (mode != ScanMode.Shallow && _ix.Live > seeds.Count) run.Children = new ChildIndex(_ix);
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
        threads = Math.Max(1, threads);
        // Everything below the seeds: Rust reads the whole tree itself and tells of each folder.
        if (mode == ScanMode.Full && Core.Use && Walk(run, seeds, threads, priority)) return;
        foreach ((int id, string path, bool list) in seeds)
        {
            Interlocked.Increment(ref run.Pending);
            run.Pile.Push(new Item(id, path, list || run.Children is null));
        }
        if (threads == 1 && priority == ThreadPriority.Normal)
        {
            Work(run);
            return;
        }
        var workers = new Thread[threads];
        for (int i = 0; i < threads; i++)
        {
            workers[i] = new Thread(() => Work(run)) { IsBackground = true, Name = "OddExplorer scan", Priority = priority };
            workers[i].Start();
        }
        foreach (Thread worker in workers) worker.Join();
    }

    /// <summary>
    /// A full scan by Rust's walk. It reads with its own threads; what it finds comes here one folder at a time, a
    /// folder always before the folders inside it. False when it broke off for a reason of its own: then the
    /// scan is done the other way, which finds the same.
    /// </summary>
    private bool Walk(Run run, IReadOnlyList<(int Id, string Path, bool List)> seeds, int threads, ThreadPriority priority)
    {
        var told = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((int id, string path, bool _) in seeds) told[path] = id;
        run.Told = told;
        var seen = new HashSet<int>();
        var scratch = new List<int>();
        void Visit(string path, int state, long time, Listing listing)
        {
            if (!told.Remove(path, out int folder)) return;
            CurrentFolder = path;
            if (state == Core.Gone) FolderGone(folder, path);
            else if (state == Core.Unreadable) Interlocked.Increment(ref Unreadable);
            else
            {
                CountCloudFolders(listing);
                Apply(run, new Item(folder, path, true), listing, time, seen, scratch);
            }
        }
        bool done = false;
        void Ask()
        {
            try
            {
                Core.Walk([.. seeds.Select(seed => seed.Path)], threads, !_ix.CaseSensitive, _excludes.Patterns, _mounts, run.Roots, Visit, run.Cancel);
                done = true;
            }
            catch (OperationCanceledException)
            {
                done = true; // stopped on purpose: what is in so far stays, as with the other way
            }
            catch (Odd.Core.EngineException)
            {
                // A bug over there. The scan below does it again from the start and finds the same.
            }
        }
        if (priority == ThreadPriority.Normal) Ask();
        else
        {
            // With one thread Rust reads on the thread that asks, so that thread's priority is the scan's.
            var asker = new Thread(Ask) { IsBackground = true, Name = "OddExplorer scan", Priority = priority };
            asker.Start();
            asker.Join();
        }
        run.Told = null;
        return done;
    }

    private void Work(Run run)
    {
        var listing = new Listing();
        var seen = new HashSet<int>();
        var scratch = new List<int>();
        var spin = new SpinWait();
        while (!run.Cancel.IsCancellationRequested)
        {
            if (!run.Pile.TryPop(out Item item))
            {
                if (Volatile.Read(ref run.Pending) == 0) return;
                spin.SpinOnce(sleep1Threshold: 20);
                continue;
            }
            spin.Reset();
            try
            {
                if (item.List) ListFolder(run, item, listing, seen, scratch, -1);
                else Verify(run, item, listing, seen, scratch);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException or Odd.Core.EngineException)
            {
                // One odd folder must not end the scan.
                Interlocked.Increment(ref Unreadable);
            }
            finally
            {
                Interlocked.Decrement(ref run.Pending);
            }
        }
    }

    private static void Push(Run run, Item item)
    {
        // When Rust walks, it comes to this folder by itself: only remember which entry it is.
        if (run.Told is { } told)
        {
            told[item.Path] = item.Folder;
            return;
        }
        Interlocked.Increment(ref run.Pending);
        run.Pile.Push(item);
    }

    private static long FolderTime(string path)
    {
        try { return Directory.GetLastWriteTimeUtc(path).Ticks; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return 0; }
    }

    private static readonly EnumerationOptions s_options = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    // ---- the old way of reading a folder, in C#. Used where the Rust library is missing, and to compare. ----

    [ThreadStatic] private static byte[]? t_listBuffer;

    /// <summary>For tests and measurements: false lists Windows folders the ordinary .NET way, like everywhere else.</summary>
    internal static bool OneHandleListing = true;

    /// <summary>
    /// Windows: lists a folder through one handle and reads the folder's own time from that same handle. Opening
    /// a folder is the expensive part of a scan (every open passes the virus scanner); asking for the time by path
    /// and then listing opened each folder twice. False = did not work here: the caller lists the ordinary way,
    /// which also gives the proper error, so this is only ever a shortcut.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static unsafe bool TryListWindows(string path, Listing listing, out long folderTime)
    {
        folderTime = 0;
        // The \\?\ form takes a path exactly as it is written (long ones, names ending in a dot or a blank), so only
        // plain full paths go this way.
        string full;
        if (path.Length < 3 || path.Contains('/')) return false;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) full = path;
        else if (path.StartsWith(@"\\", StringComparison.Ordinal)) full = @"\\?\UNC\" + path[2..];
        else if (path[1] == ':' && path[2] == '\\') full = @"\\?\" + path;
        else return false;

        using Microsoft.Win32.SafeHandles.SafeFileHandle handle = WindowsNative.CreateFile(full, WindowsNative.ListDirectory,
            WindowsNative.FileShareAll, IntPtr.Zero, WindowsNative.OpenExisting, WindowsNative.BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return false;
        const long FileTimeToTicks = 504911232000000000; // from the year 1601 to the year 1
        const int NameAt = 68;                            // FILE_FULL_DIR_INFO up to the name
        byte[] buffer = t_listBuffer ??= new byte[64 * 1024];
        fixed (byte* start = buffer)
        {
            // FILE_BASIC_INFO: four times of 8 bytes (created, read, written, changed) and the attributes.
            if (WindowsNative.GetFileInformationByHandleEx(handle, WindowsNative.FileBasicInfo, start, 40))
            {
                long written = *(long*)(start + 16);
                if (written >= 0) folderTime = written + FileTimeToTicks;
            }
            int kind = WindowsNative.FileFullDirectoryRestartInfo;
            while (true)
            {
                if (!WindowsNative.GetFileInformationByHandleEx(handle, kind, start, (uint)buffer.Length))
                {
                    int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    // "No file" on the very first call is an empty drive: other folders hold at least "." and "..".
                    if (error == WindowsNative.NoMoreFiles || (error == WindowsNative.FileNotFound && kind == WindowsNative.FileFullDirectoryRestartInfo)) return true;
                    return false;
                }
                kind = WindowsNative.FileFullDirectoryInfo;
                byte* entry = start;
                byte* end = start + buffer.Length;
                while (true)
                {
                    if (entry + NameAt > end) return false;
                    uint next = *(uint*)entry;
                    uint nameBytes = *(uint*)(entry + 60);
                    if (nameBytes > (uint)(end - entry - NameAt)) return false;
                    var name = new ReadOnlySpan<char>(entry + NameAt, (int)(nameBytes / 2));
                    if (!name.SequenceEqual(".") && !name.SequenceEqual(".."))
                    {
                        int attributes = *(int*)(entry + 56);
                        long written = *(long*)(entry + 24);
                        long size = (attributes & (int)FileAttributes.Directory) == 0 ? *(long*)(entry + 40) : 0;
                        Make(listing, name, attributes, size, written >= 0 ? written + FileTimeToTicks : 0);
                    }
                    if (next == 0) break;
                    if (next > (uint)(end - entry)) return false;
                    entry += next;
                }
            }
        }
    }

    private static void Make(Listing listing, ReadOnlySpan<char> name, int attributes, long size, long mtime)
    {
        bool folder = (attributes & (int)FileAttributes.Directory) != 0;
        ushort flags = folder ? F.Folder : (ushort)0;
        if ((attributes & (int)FileAttributes.Hidden) != 0) flags |= F.Hidden;
        if ((attributes & (int)FileAttributes.System) != 0) flags |= F.System;
        bool enter = folder;
        if (OperatingSystem.IsWindows())
        {
            bool cloudBits = (attributes & (CloudFiles.WinAnyRecall | CloudFiles.WinPinned | CloudFiles.WinUnpinned)) != 0;
            // Cloud files are reparse points too, but they are not links.
            if ((attributes & (int)FileAttributes.ReparsePoint) != 0 && !cloudBits) { flags |= F.Link; enter = false; }
            if (folder)
            {
                // Listing a folder that is itself not fetched yet would fetch it from the network.
                if ((attributes & (CloudFiles.WinRecallOnOpen | CloudFiles.WinOffline)) != 0) { flags |= F.Cloud; enter = false; }
            }
            else if ((attributes & CloudFiles.WinAnyRecall) != 0) flags |= F.Cloud;
        }
        else if ((attributes & (int)FileAttributes.ReparsePoint) != 0) { flags |= F.Link; enter = false; }
        listing.Add(name, size, mtime, (ushort)(flags | (folder && !enter ? F.NoEnter : 0)));
    }

    /// <summary>Reads a folder in C#. Gives Core.Read, Core.Gone or Core.Unreadable, like Rust does.</summary>
    private static int ListInCSharp(string path, Listing listing, ref long folderTime)
    {
        // The folder's own time is asked for directly and before listing. Directly, because the time a parent's
        // listing gives for a subfolder can be out of date on NTFS. Before, because if the folder changes while
        // it is listed, the stored time is then older than the content and the next catch-up lists it again.
        // Windows gets both, in that order, from one open of the folder.
        bool listed = false;
        if (OperatingSystem.IsWindows() && OneHandleListing)
        {
            listed = TryListWindows(path, listing, out long time);
            if (!listed) listing.Clear();
            else if (time > 0) folderTime = time;
        }
        if (folderTime < 0) folderTime = FolderTime(path);
        try
        {
            if (!listed)
            {
                var entries = new FileSystemEnumerable<bool>(path, (ref FileSystemEntry entry) =>
                {
                    int attributes = (int)entry.Attributes;
                    long size = 0, mtime = 0;
                    try
                    {
                        if ((attributes & (int)FileAttributes.Directory) == 0) size = entry.Length;
                        mtime = entry.LastWriteTimeUtc.UtcTicks;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
                    Make(listing, entry.FileName, attributes, size, mtime);
                    return true;
                }, s_options);
                foreach (bool _ in entries) { }
            }
        }
        catch (DirectoryNotFoundException)
        {
            return Core.Gone;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // No rights (or a broken disk): skip it, count it, go on. If it is really gone, drop it.
            bool exists;
            try { exists = Directory.Exists(path); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { exists = true; }
            return exists ? Core.Unreadable : Core.Gone;
        }
        if (OperatingSystem.IsMacOS())
        {
            // Files that are only in iCloud: the flag is not among what a listing gives.
            Span<DirEntry> entries = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(listing.Entries);
            for (int i = 0; i < entries.Length; i++)
            {
                ref DirEntry entry = ref entries[i];
                bool folder = (entry.Flags & F.Folder) != 0;
                if ((entry.Flags & F.Link) == 0 && (folder || entry.Size > 0) &&
                    Posix.TryLStat(Path.Join(path, listing.Name(entry)), out Posix.Stat stat) && (stat.UserFlags & CloudFiles.MacDataless) != 0)
                {
                    entry.Flags |= F.Cloud;
                    entry.Enter = false;
                }
            }
        }
        return Core.Read;
    }

    // ---- what both ways share ----

    private void ListFolder(Run run, Item item, Listing listing, HashSet<int> seen, List<int> scratch, long folderTime)
    {
        listing.Clear();
        CurrentFolder = item.Path;
        int state;
        if (Core.Use)
        {
            state = Core.List(item.Path, folderTime, listing, out long time);
            if (time > 0) folderTime = time;
            else if (folderTime < 0) folderTime = 0;
        }
        else state = ListInCSharp(item.Path, listing, ref folderTime);
        if (state == Core.Gone)
        {
            FolderGone(item.Folder, item.Path);
            return;
        }
        if (state == Core.Unreadable)
        {
            Interlocked.Increment(ref Unreadable);
            return;
        }

        // Decide outside the lock which folders will be entered: that needs their full path.
        Span<DirEntry> entries = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(listing.Entries);
        for (int i = 0; i < entries.Length; i++)
        {
            ref DirEntry entry = ref entries[i];
            if ((entry.Flags & F.Folder) == 0) continue;
            ReadOnlySpan<char> name = listing.Name(entry);
            string path = Path.Join(item.Path, name);
            if (run.Roots.Contains(path)) { entry.Skip = true; continue; } // a root of its own: listed there, not twice
            if (entry.Enter && (_excludes.IsExcluded(name, path) || _mounts.Contains(path))) entry.Enter = false;
        }
        CountCloudFolders(listing);
        Apply(run, item, listing, folderTime, seen, scratch);
    }

    private void CountCloudFolders(Listing listing)
    {
        int cloudFolders = 0;
        foreach (DirEntry entry in listing.Entries)
            if ((entry.Flags & (F.Folder | F.Cloud)) == (F.Folder | F.Cloud) && !entry.Skip) cloudFolders++;
        if (cloudFolders > 0) Interlocked.Add(ref CloudFoldersNotEntered, cloudFolders);
    }

    /// <summary>Puts what a folder holds on disk into the index, and takes out what is no longer there.</summary>
    private void Apply(Run run, Item item, Listing listing, long folderTime, HashSet<int> seen, List<int> scratch)
    {
        Span<DirEntry> entries = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(listing.Entries);
        NameIndex ix = _ix;
        seen.Clear();
        ix.Lock.EnterWriteLock();
        try
        {
            int folderId = item.Folder;
            if (!ix.IsValid(folderId) || !ix.IsFolder(folderId)) return;
            bool fresh = ix.ChildCount(folderId) == 0;
            for (int i = 0; i < entries.Length; i++)
            {
                ref DirEntry entry = ref entries[i];
                if (entry.Skip) continue;
                ReadOnlySpan<char> name = listing.Name(entry);
                bool folder = (entry.Flags & F.Folder) != 0;
                int id = fresh ? -1 : ix.Find(folderId, name);
                if (id >= 0 && ix.IsFolder(id) != folder)
                {
                    ix.Remove(id); // a file became a folder or the other way round
                    id = -1;
                }
                if (id < 0)
                {
                    id = ix.Add(folderId, name, entry.Size, entry.Mtime, (ushort)(entry.Flags | (folder && !entry.Enter ? F.NoEnter : 0)));
                    if (!fresh) seen.Add(id);
                    if (folder && entry.Enter) Push(run, new Item(id, Path.Join(item.Path, name), true));
                    continue;
                }
                seen.Add(id);
                ix.SetInfo(id, entry.Size, folder ? ix.Mtime[id] : entry.Mtime, entry.Flags);
                if (!folder) continue;
                if (!entry.Enter)
                {
                    if ((ix.Flags[id] & F.NoEnter) == 0)
                    {
                        // Newly excluded (or turned into a link): what was below it leaves the index.
                        ix.RemoveChildren(id);
                        ix.SetFlag(id, F.NoEnter, true);
                        ix.SetFlag(id, F.Listed, false);
                    }
                    continue;
                }
                ix.SetFlag(id, F.NoEnter, false);
                if (run.Mode == ScanMode.Shallow) continue;
                Push(run, new Item(id, Path.Join(item.Path, name), run.Mode == ScanMode.Full || run.Children is null));
            }
            if (!fresh)
            {
                // What the index has in this folder and the disk does not is gone.
                if (run.Children is not null)
                {
                    foreach (int child in run.Children.Of(folderId))
                        if (ix.IsValid(child) && ix.Parent[child] == folderId && !seen.Contains(child)) ix.Remove(child);
                }
                else
                {
                    scratch.Clear();
                    ix.ChildrenOf(folderId, scratch);
                    foreach (int child in scratch)
                        if (!seen.Contains(child)) ix.Remove(child);
                }
            }
            ix.SetFlag(folderId, F.Listed, true);
            ix.SetInfo(folderId, 0, folderTime, (ushort)(ix.Flags[folderId] & F.FromDisk));
        }
        finally
        {
            ix.Lock.ExitWriteLock();
        }
        Interlocked.Add(ref Entries, entries.Length);
    }

    /// <summary>
    /// A folder could not be listed because it is not there. A root stays and is marked. Any other folder leaves
    /// the index, but only when the disk clearly says that it is gone while its root still answers: see ReallyGone.
    /// </summary>
    private void FolderGone(int folderId, string path)
    {
        string? rootPath = null;
        _ix.Lock.EnterReadLock();
        try
        {
            if (!_ix.IsValid(folderId)) return;
            if ((_ix.Flags[folderId] & F.Root) == 0) rootPath = _ix.RootPathOf(_ix.RootOfEntry(folderId));
        }
        finally
        {
            _ix.Lock.ExitReadLock();
        }
        bool gone = rootPath is not null && ReallyGone(path, rootPath, wasFolder: true);
        _ix.Lock.EnterWriteLock();
        try
        {
            if (!_ix.IsValid(folderId)) return;
            if ((_ix.Flags[folderId] & F.Root) != 0) _ix.SetFlag(folderId, F.Offline, true);
            else if (gone) _ix.Remove(folderId);
            else Interlocked.Increment(ref Unreadable);
        }
        finally
        {
            _ix.Lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// True only when the disk says clearly that nothing with this name is there any more (or, for what was a
    /// folder, that it is a file now), and the root it lies in is there and answers. A stick that is pulled out, a
    /// computer on the network that is off or a root that was moved away give an error for everything in them. That
    /// is no reason to forget their files: entries of a root that is away stay in the index (ENGINE-SPEC), and a
    /// later catching up would not bring them back, because the times of their folders did not change.
    /// </summary>
    internal static bool ReallyGone(string path, string? rootPath, bool wasFolder = false)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(rootPath)) return false;
        try
        {
            FileAttributes now = File.GetAttributes(path);
            if (!wasFolder || (now & FileAttributes.Directory) != 0) return false; // it is there
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false; // no answer is not "no"
        }
        return Answers(rootPath);
    }

    /// <summary>Whether a root is there right now. A stick that is pulled out and a computer that is off are not.</summary>
    internal static bool Answers(string rootPath)
    {
        try { return Directory.Exists(rootPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    // Catching up: one stat says whether the folder's list of names changed since it was last listed. If not,
    // nothing in it is read and only its subfolders are looked at the same way.
    private void Verify(Run run, Item item, Listing listing, HashSet<int> seen, List<int> scratch)
    {
        long now = FolderTime(item.Path);
        List<(int Id, string Name)>? folders = null;
        NameIndex ix = _ix;
        bool same;
        ix.Lock.EnterReadLock();
        try
        {
            if (!ix.IsValid(item.Folder)) return;
            same = now != 0 && (ix.Flags[item.Folder] & F.Listed) != 0 && ix.Mtime[item.Folder] == now;
            if (same)
            {
                foreach (int child in run.Children!.Of(item.Folder))
                {
                    ushort flags = ix.Flags[child];
                    if ((flags & (F.Deleted | F.NoEnter)) != 0 || (flags & F.Folder) == 0 || ix.Parent[child] != item.Folder) continue;
                    (folders ??= []).Add((child, ix.GetName(child)));
                }
            }
        }
        finally
        {
            ix.Lock.ExitReadLock();
        }
        if (!same)
        {
            ListFolder(run, item, listing, seen, scratch, now);
            return;
        }
        if (folders is null) return;
        foreach ((int id, string name) in folders) Push(run, new Item(id, Path.Join(item.Path, name), false));
    }

    /// <summary>What a path is on disk right now, in the index's terms. Null when it is not there.</summary>
    /// <summary>
    /// How the disk spells the last name of a path that was found without minding capitals (on macOS also without
    /// minding the form of accented letters). Asking for the file by path gives back the spelling that was asked
    /// with, so this reads the names of the folder it is in. Null when it cannot be told.
    /// </summary>
    public static string? TrueName(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        string name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(parent) || name.Length == 0) return null;
        try
        {
            string? other = null;
            var names = new FileSystemEnumerable<string>(parent, (ref FileSystemEntry entry) => entry.FileName.ToString(), s_options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    entry.FileName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    (NameIndex.NormalizationBlind && NameIndex.SameInAnyForm(entry.FileName, name)),
            };
            foreach (string found in names)
            {
                if (string.Equals(found, name, StringComparison.Ordinal)) return found; // spelled as asked: that is the one
                other ??= found;
            }
            return other;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Every name in a folder, as the disk spells it.</summary>
    public static IEnumerable<string> Names(string folder) =>
        new FileSystemEnumerable<string>(folder, (ref FileSystemEntry entry) => entry.FileName.ToString(), s_options);

    public static (long Size, long Mtime, ushort Flags, bool Enter)? Probe(string path) => Probe(path, out _);

    /// <summary>
    /// The same, and whether "nothing" means that the system said so: nothing has this name. False when it gave an
    /// error instead. Even then the root has to answer before an entry may leave the index, see ReallyGone: a drive
    /// that is not ready also says "nothing".
    /// </summary>
    public static (long Size, long Mtime, ushort Flags, bool Enter)? Probe(string path, out bool notThere)
    {
        notThere = false;
        try
        {
            var info = new FileInfo(path);
            int attributes = (int)info.Attributes;
            if (attributes == -1)
            {
                notThere = true;
                return null;
            }
            bool folder = (attributes & (int)FileAttributes.Directory) != 0;
            ushort flags = folder ? F.Folder : (ushort)0;
            if ((attributes & (int)FileAttributes.Hidden) != 0) flags |= F.Hidden;
            if ((attributes & (int)FileAttributes.System) != 0) flags |= F.System;
            bool enter = folder;
            if (OperatingSystem.IsWindows())
            {
                bool cloudBits = (attributes & (CloudFiles.WinAnyRecall | CloudFiles.WinPinned | CloudFiles.WinUnpinned)) != 0;
                if ((attributes & (int)FileAttributes.ReparsePoint) != 0 && !cloudBits) { flags |= F.Link; enter = false; }
                if (folder)
                {
                    if ((attributes & (CloudFiles.WinRecallOnOpen | CloudFiles.WinOffline)) != 0) { flags |= F.Cloud; enter = false; }
                }
                else if ((attributes & CloudFiles.WinAnyRecall) != 0) flags |= F.Cloud;
            }
            else
            {
                if ((attributes & (int)FileAttributes.ReparsePoint) != 0) { flags |= F.Link; enter = false; }
                else if (OperatingSystem.IsMacOS() && Posix.TryLStat(path, out Posix.Stat stat) && (stat.UserFlags & CloudFiles.MacDataless) != 0)
                {
                    flags |= F.Cloud;
                    enter = false;
                }
            }
            long size = folder ? 0 : info.Length;
            return (size, info.LastWriteTimeUtc.Ticks, flags, enter);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>May this folder be entered, going by the exclude list and other file systems?</summary>
    public bool MayEnter(string name, string path) => !_excludes.IsExcluded(name, path) && !_mounts.Contains(path);
}
