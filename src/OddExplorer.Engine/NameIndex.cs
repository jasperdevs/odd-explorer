using System.IO.Hashing;
using System.Runtime.CompilerServices;
using System.Text;

namespace OddExplorer.Engine;

/// <summary>The bits kept per entry. The public EntryFlags are made from these when a row is shown.</summary>
internal static class F
{
    public const ushort Folder = 1, Hidden = 2, System = 4, Link = 8, Cloud = 16;
    /// <summary>Removed: the slot stays until the next compaction so ids of running searches stay true.</summary>
    public const ushort Deleted = 32;
    public const ushort Root = 64, Offline = 128;
    /// <summary>A folder that is listed as an entry but never opened: link, excluded, other file system, online-only.</summary>
    public const ushort NoEnter = 256;
    /// <summary>The folder's content has been read at least once. A scan that was cut short leaves folders without it.</summary>
    public const ushort Listed = 512;
    /// <summary>What a directory listing decides; the rest is the index's own bookkeeping.</summary>
    public const ushort FromDisk = Folder | Hidden | System | Link | Cloud;
}

/// <summary>
/// All names in memory as parallel arrays, not one object per file. An entry is a number; its row is the same index
/// in every array. Names live in two byte pools: as written (for showing) and folded (for searching, each followed
/// by a zero byte, in entry order, so a hit offset in the pool leads back to its entry by binary search).
///
/// Ids never change while the engine runs: a removed entry is only flagged, a renamed one gets a new id at the end
/// (its folded name must stay in pool order). Compact() squeezes the holes out and then bumps Epoch, which tells
/// holders of old ids (search results) that those are void.
///
/// Locking: callers take Lock for reading or writing around every call. Searches read for a few milliseconds,
/// writers apply a batch and leave, so neither waits long and no search sees half a change.
/// </summary>
internal sealed class NameIndex
{
    public readonly ReaderWriterLockSlim Lock = new(LockRecursionPolicy.NoRecursion);
    public readonly bool CaseSensitive;
    public readonly ExtTable Ext = new();

    internal int Count;          // entries including removed ones
    internal int Live;           // entries not removed
    internal int FolderCount;    // live folders
    internal int[] Parent;       // -1 for a root
    internal int[] RawOff;       // Count + 1 offsets into Raw
    internal int[] FoldOff;      // Count + 1 offsets into Fold
    internal long[] Size;        // files: bytes. Folders: number of live children (their size on disk means nothing)
    internal long[] Mtime;       // UTC ticks
    internal ushort[] Flags;
    internal ushort[] ExtId;
    internal sbyte[] Loc;        // location score, see LocationRules
    internal byte[] Depth;
    internal byte[] Raw;
    internal byte[] Fold;
    internal int RawLen, FoldLen;

    // Open-addressing table of entry ids keyed by (parent, folded name): finds "this name in this folder" without
    // any per-folder child list. -1 empty, -2 was used.
    private int[] _slots;
    private int _slotFill;

    private readonly List<int> _roots = [];
    private readonly List<string> _rootPaths = [];

    /// <summary>Goes up with every change.</summary>
    public long Version;
    /// <summary>Goes up when ids were renumbered.</summary>
    public int Epoch;
    /// <summary>True while every parent has a smaller id than its children, which makes "everything below X" one pass.</summary>
    public bool Ordered = true;

    public static readonly char Sep = Path.DirectorySeparatorChar;

    public NameIndex(bool caseSensitive, int capacity = 1024)
    {
        CaseSensitive = caseSensitive;
        capacity = Math.Max(capacity, 16);
        Parent = new int[capacity];
        RawOff = new int[capacity + 1];
        FoldOff = new int[capacity + 1];
        Size = new long[capacity];
        Mtime = new long[capacity];
        Flags = new ushort[capacity];
        ExtId = new ushort[capacity];
        Loc = new sbyte[capacity];
        Depth = new byte[capacity];
        Raw = new byte[capacity * 16];
        Fold = new byte[capacity * 16];
        _slots = new int[capacity * 3 / 2 + 1];
        _slots.AsSpan().Fill(-1);
    }

    public static bool DefaultCaseSensitive => !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());

    // ---- reading ----

    public IReadOnlyList<int> Roots => _roots;
    public IReadOnlyList<string> RootPaths => _rootPaths;
    public int Dead => Count - Live;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsDeleted(int id) => (Flags[id] & F.Deleted) != 0;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFolder(int id) => (Flags[id] & F.Folder) != 0;
    public bool IsValid(int id) => (uint)id < (uint)Count && (Flags[id] & F.Deleted) == 0;

    public ReadOnlySpan<byte> FoldSpan(int id) => Fold.AsSpan(FoldOff[id], FoldOff[id + 1] - FoldOff[id] - 1);
    public ReadOnlySpan<byte> RawSpan(int id) => Raw.AsSpan(RawOff[id], RawOff[id + 1] - RawOff[id]);

    /// <summary>The name as shown. For a root that is the last part of its path.</summary>
    public string GetName(int id)
    {
        string raw = Wtf8.DecodeToString(RawSpan(id));
        return (Flags[id] & F.Root) != 0 ? RootLeaf(raw) : raw;
    }

    public static string RootLeaf(string rootPath)
    {
        string trimmed = rootPath.TrimEnd('/', '\\');
        int cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        string leaf = cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
        return leaf.Length == 0 ? rootPath : leaf;
    }

    [ThreadStatic] private static StringBuilder? t_builder;

    public string GetPath(int id)
    {
        StringBuilder sb = t_builder ??= new StringBuilder(260);
        sb.Clear();
        AppendPath(sb, id);
        return sb.ToString();
    }

    /// <summary>The folder an entry is in. For a root: the folder its path is in, or "" for a drive.</summary>
    public string GetFolderPath(int id)
    {
        int parent = Parent[id];
        if (parent >= 0) return GetPath(parent);
        string trimmed = Wtf8.DecodeToString(RawSpan(id)).TrimEnd('/', '\\');
        int cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        if (cut < 0) return "";
        if (cut == 0) return trimmed[..1];
        string folder = trimmed[..cut];
        return folder.EndsWith(':') ? folder + Sep : folder;
    }

    private void AppendPath(StringBuilder sb, int id)
    {
        Span<int> chain = stackalloc int[64];
        int n = 0;
        int[]? big = null;
        // The limit only matters for a damaged index with a loop in it: never hang.
        for (int cur = id; cur >= 0 && n < 4096; cur = Parent[cur])
        {
            if (n == chain.Length)
            {
                int[] grown = new int[chain.Length * 4];
                chain.CopyTo(grown);
                big = grown;
                chain = big;
            }
            chain[n++] = cur;
        }
        Span<char> chars = stackalloc char[512];
        for (int i = n - 1; i >= 0; i--)
        {
            ReadOnlySpan<byte> raw = RawSpan(chain[i]);
            if (i != n - 1 && (sb.Length == 0 || (sb[^1] != Sep && sb[^1] != '/'))) sb.Append(Sep);
            if (raw.Length <= chars.Length) sb.Append(chars[..Wtf8.Decode(raw, chars)]);
            else sb.Append(Wtf8.DecodeToString(raw));
        }
    }

    public int ChildCount(int id) => IsFolder(id) ? (int)Size[id] : 0;

    private static uint Hash(int parent, ReadOnlySpan<byte> folded) => (uint)XxHash3.HashToUInt64(folded, parent);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SlotFor(uint hash) => (int)(((ulong)hash * (ulong)_slots.Length) >> 32);

    /// <summary>The entry with this name directly in this folder, or -1.</summary>
    public int Find(int parent, ReadOnlySpan<char> name)
    {
        byte[]? big = name.Length > 256 ? new byte[Folding.MaxBytes(name.Length)] : null;
        Span<byte> folded = big ?? stackalloc byte[768];
        folded = folded[..Folding.Fold(name, folded)];
        return Find(parent, name, folded);
    }

    private int Find(int parent, ReadOnlySpan<char> name, ReadOnlySpan<byte> folded)
    {
        int[] slots = _slots;
        int i = SlotFor(Hash(parent, folded));
        for (int probes = 0; probes < slots.Length; probes++)
        {
            int id = slots[i];
            if (id == -1) return -1;
            if (id >= 0 && Parent[id] == parent && NameEquals(id, name, folded)) return id;
            if (++i == slots.Length) i = 0;
        }
        return -1;
    }

    private bool NameEquals(int id, ReadOnlySpan<char> name, ReadOnlySpan<byte> folded)
    {
        if (!FoldSpan(id).SequenceEqual(folded)) return false;
        ReadOnlySpan<byte> raw = RawSpan(id);
        if (CaseSensitive)
        {
            byte[]? big = name.Length > 256 ? new byte[Wtf8.MaxBytes(name.Length)] : null;
            Span<byte> bytes = big ?? stackalloc byte[768];
            return raw.SequenceEqual(bytes[..Wtf8.Encode(name, bytes)]);
        }
        // Folding also drops accents, which a file system does not: "résumé" and "resume" are two files.
        char[]? bigChars = raw.Length > 768 ? new char[raw.Length] : null;
        Span<char> chars = bigChars ?? stackalloc char[768];
        ReadOnlySpan<char> stored = chars[..Wtf8.Decode(raw, chars)];
        if (MemoryExtensions.Equals(stored, name, StringComparison.OrdinalIgnoreCase)) return true;
        return NormalizationBlind && SameInAnyForm(stored, name);
    }

    /// <summary>
    /// macOS treats "é" as one character and as "e" plus an accent as the same name, and different programs hand
    /// out one or the other for the same file. Windows and Linux keep them apart, so only there this is off.
    /// </summary>
    internal static readonly bool NormalizationBlind = OperatingSystem.IsMacOS();

    internal static bool SameInAnyForm(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (System.Text.Ascii.IsValid(a) && System.Text.Ascii.IsValid(b)) return false; // plain letters have one form only
        try
        {
            return string.Equals(a.ToString().Normalize(System.Text.NormalizationForm.FormC), b.ToString().Normalize(System.Text.NormalizationForm.FormC),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false; // half a surrogate pair in a name: no form to compare
        }
    }

    private static bool IsSep(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

    /// <summary>The root this path is in (the longest one), or -1. <paramref name="rest"/> is what follows the root.</summary>
    public int FindRootOf(ReadOnlySpan<char> path, out ReadOnlySpan<char> rest)
    {
        int best = -1, bestLength = -1;
        StringComparison how = CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int r = 0; r < _roots.Count; r++)
        {
            string root = _rootPaths[r];
            if (root.Length <= bestLength || !path.StartsWith(root, how)) continue;
            if (path.Length == root.Length || IsSep(root[^1]) || IsSep(path[root.Length]))
            {
                best = _roots[r];
                bestLength = root.Length;
            }
        }
        rest = best < 0 ? default : path[bestLength..];
        return best;
    }

    /// <summary>The entry for a full path, or -1.</summary>
    public int FindPath(ReadOnlySpan<char> path)
    {
        int id = FindRootOf(path, out ReadOnlySpan<char> rest);
        while (id >= 0 && rest.Length > 0)
        {
            int start = 0;
            while (start < rest.Length && IsSep(rest[start])) start++;
            int end = start;
            while (end < rest.Length && !IsSep(rest[end])) end++;
            if (end > start) id = Find(id, rest[start..end]);
            rest = rest[end..];
        }
        return id;
    }

    public int RootIdOf(string rootPath)
    {
        StringComparison how = CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int r = 0; r < _roots.Count; r++)
            if (string.Equals(_rootPaths[r], rootPath, how)) return _roots[r];
        return -1;
    }

    public string? RootPathOf(int rootId)
    {
        int r = _roots.IndexOf(rootId);
        return r < 0 ? null : _rootPaths[r];
    }

    /// <summary>The root an entry is under.</summary>
    public int RootOfEntry(int id)
    {
        for (int guard = 0; guard < 4096 && Parent[id] >= 0; guard++) id = Parent[id];
        return id;
    }

    /// <summary>Live entries directly in a folder, found by looking through the parent column (fast, but a full pass).</summary>
    public void ChildrenOf(int folder, List<int> into)
    {
        ReadOnlySpan<int> parents = Parent.AsSpan(0, Count);
        int from = 0;
        while (from < parents.Length)
        {
            int hit = parents[from..].IndexOf(folder);
            if (hit < 0) break;
            int id = from + hit;
            if ((Flags[id] & F.Deleted) == 0) into.Add(id);
            from = id + 1;
        }
    }

    /// <summary>
    /// Marks everything below the folders marked in <paramref name="bits"/> (one bit per entry). When
    /// <paramref name="order"/> is given, it receives the newly marked ids, parents before children.
    /// </summary>
    public void MarkDescendants(ulong[] bits, List<int>? order = null, int from = 0)
    {
        int count = Count;
        int[] parent = Parent;
        ushort[] flags = Flags;
        bool again;
        do
        {
            again = false;
            for (int i = from; i < count; i++)
            {
                int p = parent[i];
                if (p < 0 || (bits[p >> 6] & (1UL << p)) == 0) continue;
                if ((bits[i >> 6] & (1UL << i)) != 0 || (flags[i] & F.Deleted) != 0) continue;
                bits[i >> 6] |= 1UL << i;
                order?.Add(i);
                // Only a folder marked after its children were passed makes another round necessary.
                if (!Ordered && (flags[i] & F.Folder) != 0) again = true;
            }
        } while (again);
    }

    public ulong[] NewBits() => new ulong[(Count + 63) / 64 + 1];

    public long MemoryBytes =>
        (long)Parent.Length * 4 + (long)RawOff.Length * 4 + (long)FoldOff.Length * 4 + (long)Size.Length * 8 + (long)Mtime.Length * 8 +
        (long)Flags.Length * 2 + (long)ExtId.Length * 2 + Loc.Length + Depth.Length + Raw.Length + Fold.Length + (long)_slots.Length * 4;

    // ---- changing (write lock held) ----

    private void EnsureEntries(int needed)
    {
        if (needed <= Parent.Length) return;
        int capacity = Math.Max(needed, Parent.Length + Parent.Length / 2);
        Array.Resize(ref Parent, capacity);
        Array.Resize(ref RawOff, capacity + 1);
        Array.Resize(ref FoldOff, capacity + 1);
        Array.Resize(ref Size, capacity);
        Array.Resize(ref Mtime, capacity);
        Array.Resize(ref Flags, capacity);
        Array.Resize(ref ExtId, capacity);
        Array.Resize(ref Loc, capacity);
        Array.Resize(ref Depth, capacity);
    }

    private static void EnsurePool(ref byte[] pool, int used, int extra)
    {
        if ((long)used + extra <= pool.Length) return;
        long capacity = Math.Max((long)used + extra, (long)pool.Length + pool.Length / 2);
        if (capacity > Array.MaxLength) capacity = Array.MaxLength;
        if (used + (long)extra > capacity) throw new InvalidOperationException("The index is full.");
        Array.Resize(ref pool, (int)capacity);
    }

    /// <summary>Gives back memory that growing left unused, once a scan is over.</summary>
    public void TrimExcess()
    {
        int capacity = Count + Math.Max(256, Count / 64);
        if (Parent.Length > capacity + capacity / 16)
        {
            Array.Resize(ref Parent, capacity);
            Array.Resize(ref RawOff, capacity + 1);
            Array.Resize(ref FoldOff, capacity + 1);
            Array.Resize(ref Size, capacity);
            Array.Resize(ref Mtime, capacity);
            Array.Resize(ref Flags, capacity);
            Array.Resize(ref ExtId, capacity);
            Array.Resize(ref Loc, capacity);
            Array.Resize(ref Depth, capacity);
        }
        int rawCapacity = RawLen + Math.Max(4096, RawLen / 64);
        if (Raw.Length > rawCapacity + rawCapacity / 16) Array.Resize(ref Raw, rawCapacity);
        int foldCapacity = FoldLen + Math.Max(4096, FoldLen / 64);
        if (Fold.Length > foldCapacity + foldCapacity / 16) Array.Resize(ref Fold, foldCapacity);
        int wanted = SlotCapacityFor(Live);
        if (_slots.Length > wanted + wanted / 4) RebuildSlots(wanted);
    }

    private static int SlotCapacityFor(int live) => (int)Math.Min(Array.MaxLength, (long)live * 3 / 2 + 64);

    public int AddRoot(string path)
    {
        int existing = RootIdOf(path);
        if (existing >= 0) return existing;
        string leaf = RootLeaf(path);
        byte[] folded = Folding.FoldToBytes(leaf);
        int id = AddCore(-1, path, folded, 0, 0, F.Folder | F.Root);
        _roots.Add(id);
        _rootPaths.Add(path);
        return id;
    }

    /// <summary>Adds an entry without looking whether it is there already.</summary>
    public int Add(int parent, ReadOnlySpan<char> name, long size, long mtime, ushort flags)
    {
        byte[]? big = name.Length > 256 ? new byte[Folding.MaxBytes(name.Length)] : null;
        Span<byte> folded = big ?? stackalloc byte[768];
        return AddCore(parent, name, folded[..Folding.Fold(name, folded)], size, mtime, flags);
    }

    private int AddCore(int parent, ReadOnlySpan<char> name, ReadOnlySpan<byte> folded, long size, long mtime, ushort flags)
    {
        int id = Count;
        EnsureEntries(id + 1);
        EnsurePool(ref Raw, RawLen, Wtf8.MaxBytes(name.Length));
        EnsurePool(ref Fold, FoldLen, folded.Length + 1);

        RawOff[id] = RawLen;
        RawLen += Wtf8.Encode(name, Raw.AsSpan(RawLen));
        RawOff[id + 1] = RawLen;
        FoldOff[id] = FoldLen;
        folded.CopyTo(Fold.AsSpan(FoldLen));
        FoldLen += folded.Length;
        Fold[FoldLen++] = 0;
        FoldOff[id + 1] = FoldLen;

        bool folder = (flags & F.Folder) != 0;
        Parent[id] = parent;
        Size[id] = folder ? 0 : size;
        Mtime[id] = mtime;
        Flags[id] = flags;
        ExtId[id] = Ext.ForName(folded);
        Count = id + 1;
        Live++;
        if (folder) FolderCount++;
        SetDerived(id);
        if (parent >= 0)
        {
            Size[parent]++;
            SlotInsert(id);
        }
        Version++;
        return id;
    }

    private void SetDerived(int id)
    {
        int parent = Parent[id];
        ushort flags = Flags[id];
        if (parent < 0)
        {
            (int location, int depth) = LocationRules.ForRootPath(Wtf8.DecodeToString(RawSpan(id)));
            Loc[id] = (sbyte)location;
            Depth[id] = (byte)depth;
            return;
        }
        int d = Math.Min(255, Depth[parent] + 1);
        Depth[id] = (byte)d;
        int adjust = LocationRules.Adjust(FoldSpan(id), (flags & F.Folder) != 0, (flags & (F.Hidden | F.System)) != 0, d);
        Loc[id] = (sbyte)Math.Clamp(Loc[parent] + adjust, -100, 100);
    }

    private void SlotInsert(int id)
    {
        if ((long)(_slotFill + 1) * 4 > (long)_slots.Length * 3)
        {
            // The new table is made from all entries, and this one is among them already. Put in a second time,
            // it stayed findable after it was removed.
            RebuildSlots(SlotCapacityFor(Math.Max(Live, 16) + Live / 4));
            return;
        }
        InsertNoGrow(id);
    }

    private void InsertNoGrow(int id)
    {
        int[] slots = _slots;
        int i = SlotFor(Hash(Parent[id], FoldSpan(id)));
        while (slots[i] >= 0)
            if (++i == slots.Length) i = 0;
        if (slots[i] == -1) _slotFill++;
        slots[i] = id;
    }

    private void SlotRemove(int id)
    {
        int[] slots = _slots;
        int i = SlotFor(Hash(Parent[id], FoldSpan(id)));
        for (int probes = 0; probes < slots.Length; probes++)
        {
            int at = slots[i];
            if (at == -1) return;
            if (at == id) { slots[i] = -2; return; }
            if (++i == slots.Length) i = 0;
        }
    }

    private void RebuildSlots(int capacity)
    {
        _slots = new int[Math.Max(capacity, 16)];
        _slots.AsSpan().Fill(-1);
        _slotFill = 0;
        for (int id = 0; id < Count; id++)
            if ((Flags[id] & F.Deleted) == 0 && Parent[id] >= 0) InsertNoGrow(id);
    }

    /// <summary>New size, time and attributes from disk. Keeps the index's own flags.</summary>
    public bool SetInfo(int id, long size, long mtime, ushort diskFlags)
    {
        ushort flags = (ushort)((Flags[id] & ~F.FromDisk) | (diskFlags & F.FromDisk) | (Flags[id] & F.Folder));
        bool folder = (flags & F.Folder) != 0;
        if ((folder || Size[id] == size) && Mtime[id] == mtime && Flags[id] == flags) return false;
        if (!folder) Size[id] = size;
        Mtime[id] = mtime;
        Flags[id] = flags;
        Version++;
        return true;
    }

    public void SetFlag(int id, ushort flag, bool on)
    {
        ushort now = on ? (ushort)(Flags[id] | flag) : (ushort)(Flags[id] & ~flag);
        if (now == Flags[id]) return;
        Flags[id] = now;
        Version++;
    }

    /// <summary>Removes an entry and everything below it.</summary>
    public void Remove(int id)
    {
        if (!IsValid(id)) return;
        if (IsFolder(id) && Size[id] > 0)
        {
            ulong[] bits = NewBits();
            bits[id >> 6] |= 1UL << id;
            var below = new List<int>();
            MarkDescendants(bits, below, Ordered ? id + 1 : 0);
            // Children first, so every parent's child count ends at zero.
            for (int i = below.Count - 1; i >= 0; i--) Tombstone(below[i]);
        }
        Tombstone(id);
    }

    /// <summary>Removes everything below a folder but keeps the folder.</summary>
    public void RemoveChildren(int id)
    {
        if (!IsValid(id) || !IsFolder(id) || Size[id] == 0) return;
        ulong[] bits = NewBits();
        bits[id >> 6] |= 1UL << id;
        var below = new List<int>();
        MarkDescendants(bits, below, Ordered ? id + 1 : 0);
        for (int i = below.Count - 1; i >= 0; i--) Tombstone(below[i]);
    }

    private void Tombstone(int id)
    {
        ushort flags = Flags[id];
        if ((flags & F.Deleted) != 0) return;
        int parent = Parent[id];
        if (parent >= 0)
        {
            SlotRemove(id);
            if (Size[parent] > 0) Size[parent]--;
        }
        else
        {
            int r = _roots.IndexOf(id);
            if (r >= 0) { _roots.RemoveAt(r); _rootPaths.RemoveAt(r); }
        }
        Flags[id] = (ushort)(flags | F.Deleted);
        Live--;
        if ((flags & F.Folder) != 0) FolderCount--;
        Version++;
    }

    /// <summary>
    /// Gives an entry another name. The entry gets a new id (returned), because folded names are kept in id order;
    /// what was in a renamed folder is hung under the new id.
    /// </summary>
    public int Rename(int id, ReadOnlySpan<char> newName)
    {
        int parent = Parent[id];
        if (parent < 0) return id;
        ushort flags = Flags[id];
        long children = (flags & F.Folder) != 0 ? Size[id] : 0;
        int fresh = Add(parent, newName, Size[id], Mtime[id], flags);
        if (children > 0)
        {
            int from = 0;
            while (from < Count)
            {
                int hit = Parent.AsSpan(from, Count - from).IndexOf(id);
                if (hit < 0) break;
                int child = from + hit;
                from = child + 1;
                if ((Flags[child] & F.Deleted) != 0) continue;
                SlotRemove(child);
                Parent[child] = fresh;
                SlotInsert(child);
            }
            Size[fresh] = children;
            Size[id] = 0;
            Ordered = false;
            RecomputeBelow(fresh);
        }
        Tombstone(id);
        return fresh;
    }

    /// <summary>Hangs an entry under another folder, keeping its id and what is below it.</summary>
    public void Move(int id, int newParent)
    {
        int old = Parent[id];
        if (old < 0 || old == newParent) return;
        SlotRemove(id);
        if (Size[old] > 0) Size[old]--;
        Parent[id] = newParent;
        Size[newParent]++;
        SlotInsert(id);
        if (newParent > id) Ordered = false;
        SetDerived(id);
        if (IsFolder(id) && Size[id] > 0) RecomputeBelow(id);
        Version++;
    }

    // Location and depth of everything below a folder depend on the folder: do them again after a move or rename.
    private void RecomputeBelow(int folder)
    {
        ulong[] bits = NewBits();
        bits[folder >> 6] |= 1UL << folder;
        var below = new List<int>();
        MarkDescendants(bits, below);
        foreach (int id in below) SetDerived(id);
    }

    /// <summary>
    /// Squeezes out removed entries and renumbers the rest, parents first. Every id held outside becomes void:
    /// Epoch says so. Returns false when there was nothing to do.
    /// </summary>
    public bool Compact()
    {
        if (Live == Count && Ordered) return false;
        int count = Count;
        int[] order = new int[Live];
        int[] newId = new int[count];
        newId.AsSpan().Fill(-1);
        int n = 0;
        // Parents before children: go round until every live entry whose parent is placed is placed too.
        bool progress = true;
        while (n < order.Length && progress)
        {
            progress = false;
            for (int i = 0; i < count; i++)
            {
                if (newId[i] >= 0 || (Flags[i] & F.Deleted) != 0) continue;
                int p = Parent[i];
                if (p >= 0 && newId[p] < 0) continue;
                newId[i] = n;
                order[n++] = i;
                progress = true;
            }
        }
        // What is left has no living root above it (should not happen): it is dropped.
        var compact = new NameIndex(CaseSensitive, n + Math.Max(256, n / 64));
        compact.EnsurePoolsFor(RawLen, FoldLen);
        Span<char> chars = stackalloc char[1024];
        for (int k = 0; k < n; k++)
        {
            int old = order[k];
            ReadOnlySpan<byte> raw = RawSpan(old);
            char[]? big = raw.Length > chars.Length ? new char[raw.Length] : null;
            Span<char> name = big ?? chars;
            name = name[..Wtf8.Decode(raw, name)];
            int parent = Parent[old] < 0 ? -1 : newId[Parent[old]];
            long children = IsFolder(old) ? 0 : Size[old];
            int id = compact.AddCore(parent, name, FoldSpan(old), children, Mtime[old], Flags[old]);
            if (parent < 0)
            {
                compact._roots.Add(id);
                compact._rootPaths.Add(new string(name));
            }
        }
        TakeFrom(compact);
        Ordered = true;
        Epoch++;
        Version++;
        return true;
    }

    private void EnsurePoolsFor(int raw, int fold)
    {
        if (Raw.Length < raw) Raw = new byte[raw + 4096];
        if (Fold.Length < fold) Fold = new byte[fold + 4096];
    }

    private void TakeFrom(NameIndex other)
    {
        Count = other.Count; Live = other.Live; FolderCount = other.FolderCount;
        Parent = other.Parent; RawOff = other.RawOff; FoldOff = other.FoldOff; Size = other.Size; Mtime = other.Mtime;
        Flags = other.Flags; ExtId = other.ExtId; Loc = other.Loc; Depth = other.Depth;
        Raw = other.Raw; Fold = other.Fold; RawLen = other.RawLen; FoldLen = other.FoldLen;
        _slots = other._slots; _slotFill = other._slotFill;
        _roots.Clear(); _roots.AddRange(other._roots);
        _rootPaths.Clear(); _rootPaths.AddRange(other._rootPaths);
        Ext.ReplaceWith(other.Ext);
    }

    /// <summary>Forgets everything. Used when a saved file cannot be trusted or all roots go.</summary>
    public void Clear()
    {
        TakeFrom(new NameIndex(CaseSensitive));
        Ordered = true;
        Epoch++;
        Version++;
    }

    // ---- loading (IndexFile) ----

    /// <summary>
    /// Takes over arrays read from a saved file after checking that they make sense together. A file can pass its
    /// checksums and still be nonsense (another program's bug): then this says no and the engine scans again.
    /// </summary>
    internal bool Adopt(int count, int[] parent, int[] rawOff, int[] foldOff, long[] size, long[] mtime, ushort[] flags,
        ushort[] extId, sbyte[] loc, byte[] depth, byte[] raw, byte[] fold, int[] slots, IReadOnlyList<string> extNames)
    {
        if (count < 0 || parent.Length < count || rawOff.Length < count + 1 || foldOff.Length < count + 1 || size.Length < count ||
            mtime.Length < count || flags.Length < count || extId.Length < count || loc.Length < count || depth.Length < count ||
            slots.Length < 16)
            return false;
        var ext = new ExtTable();
        if (!ext.Restore(extNames)) return false;
        if (rawOff[0] != 0 || foldOff[0] != 0 || rawOff[count] > raw.Length || foldOff[count] > fold.Length) return false;
        int live = 0, folders = 0, extCount = ext.Count;
        var roots = new List<int>();
        for (int i = 0; i < count; i++)
        {
            if (rawOff[i + 1] < rawOff[i] || foldOff[i + 1] <= foldOff[i]) return false;
            if (fold[foldOff[i + 1] - 1] != 0) return false;
            int p = parent[i];
            if (p < -1 || p >= count || p == i || extId[i] >= extCount) return false;
            ushort f = flags[i];
            if ((f & F.Deleted) != 0) continue;
            if (p >= 0 && ((flags[p] & F.Folder) == 0 || (flags[p] & F.Deleted) != 0)) return false;
            if (((f & F.Root) != 0) != (p < 0)) return false;
            live++;
            if ((f & F.Folder) != 0) folders++;
            if (p < 0) roots.Add(i);
        }
        int filled = 0;
        foreach (int s in slots)
        {
            if (s < -2 || s >= count) return false;
            if (s != -1) filled++;
        }
        if (filled >= slots.Length) return false;

        Count = count; Live = live; FolderCount = folders;
        Parent = parent; RawOff = rawOff; FoldOff = foldOff; Size = size; Mtime = mtime; Flags = flags; ExtId = extId;
        Loc = loc; Depth = depth; Raw = raw; Fold = fold; RawLen = rawOff[count]; FoldLen = foldOff[count];
        _slots = slots; _slotFill = filled;
        _roots.Clear(); _rootPaths.Clear();
        foreach (int r in roots)
        {
            _roots.Add(r);
            _rootPaths.Add(Wtf8.DecodeToString(RawSpan(r)));
        }
        Ext.ReplaceWith(ext);
        Ordered = true;
        for (int i = 0; i < count; i++)
            if (parent[i] > i && (flags[i] & F.Deleted) == 0) { Ordered = false; break; }
        Epoch++;
        Version++;
        return true;
    }

    internal int[] SlotsForSave => _slots;

    // ---- order by full path ----

    private int[]? _pathRank;
    private long _pathRankVersion = -1;
    private readonly object _rankGate = new();

    /// <summary>
    /// The place of every entry when all are sorted by full path (a folder right before what is in it). Sorting a
    /// big result by path with this is a sort of numbers; comparing paths one by one took seconds for half a
    /// million results. Built when first asked for and kept until the index changes. Read lock held.
    /// </summary>
    public int[] PathRanks()
    {
        lock (_rankGate)
        {
            if (_pathRank is not null && _pathRankVersion == Version && _pathRank.Length >= Count) return _pathRank;
            int count = Count;
            var children = new ChildIndex(this);
            Comparison<int> byName = CompareNames;
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, 8192),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8) }, range =>
                {
                    for (int folder = range.Item1; folder < range.Item2; folder++)
                    {
                        Span<int> inside = children.Mutable(folder);
                        if (inside.Length > 1) inside.Sort(byName);
                    }
                });
            int[] rank = new int[count];
            int[] roots = [.. _roots];
            Array.Sort(roots, byName);
            var stack = new Stack<int>(1024);
            for (int i = roots.Length - 1; i >= 0; i--) stack.Push(roots[i]);
            int next = 0;
            while (stack.TryPop(out int id))
            {
                rank[id] = next++;
                ReadOnlySpan<int> inside = children.Of(id);
                for (int i = inside.Length - 1; i >= 0; i--) stack.Push(inside[i]);
            }
            _pathRank = rank;
            _pathRankVersion = Version;
            return rank;
        }
    }

    /// <summary>Names in the order lists show them: without case and accents first, then exactly.</summary>
    public int CompareNames(int a, int b)
    {
        if (a == b) return 0;
        int c = FoldSpan(a).SequenceCompareTo(FoldSpan(b));
        if (c == 0) c = RawSpan(a).SequenceCompareTo(RawSpan(b));
        return c != 0 ? c : a.CompareTo(b);
    }
}

/// <summary>
/// The children of every folder, built in two passes for a scan that has to compare many folders with the disk.
/// It is a picture of one moment: entries added later are not in it (the scan adds those itself).
/// </summary>
internal sealed class ChildIndex
{
    private readonly int[] _start;
    private readonly int[] _children;

    public ChildIndex(NameIndex index)
    {
        int count = index.Count;
        _start = new int[count + 2];
        for (int i = 0; i < count; i++)
        {
            int p = index.Parent[i];
            if (p >= 0 && (index.Flags[i] & F.Deleted) == 0) _start[p + 2]++;
        }
        for (int i = 2; i < _start.Length; i++) _start[i] += _start[i - 1];
        _children = new int[_start[^1]];
        for (int i = 0; i < count; i++)
        {
            int p = index.Parent[i];
            if (p >= 0 && (index.Flags[i] & F.Deleted) == 0) _children[_start[p + 1]++] = i;
        }
    }

    /// <summary>For putting a folder's children in another order.</summary>
    public Span<int> Mutable(int folder) =>
        folder + 1 < _start.Length ? _children.AsSpan(_start[folder], _start[folder + 1] - _start[folder]) : default;

    /// <summary>Empty for an entry that was added after this was built.</summary>
    public ReadOnlySpan<int> Of(int folder) =>
        folder + 1 < _start.Length ? _children.AsSpan(_start[folder], _start[folder + 1] - _start[folder]) : default;
}
