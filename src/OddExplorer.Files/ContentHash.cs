using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace OddExplorer.Files;

/// <summary>XXH64: finds every accident on the way to a disk, at several gigabytes a second. It is no protection against someone who wants to
/// cheat, and need not be. (The one of .NET is a package of its own.)</summary>
internal struct ContentHash
{
    private const ulong P1 = 11400714785074694791, P2 = 14029467366897019727, P3 = 1609587929392839161, P4 = 9650029242287828579, P5 = 2870177450012600261;
    private ulong _a, _b, _c, _d, _seed, _length;
    private byte[]? _rest;
    private int _restCount;

    public ContentHash(ulong seed)
    {
        _seed = seed;
        unchecked { _a = seed + P1 + P2; _b = seed + P2; _c = seed; _d = seed - P1; }
    }

    private static ulong Round(ulong sum, ulong input) => unchecked(BitOperations.RotateLeft(sum + input * P2, 31) * P1);
    private static ulong Merge(ulong hash, ulong sum) => unchecked((hash ^ Round(0, sum)) * P1 + P4);

    public void Add(ReadOnlySpan<byte> data)
    {
        _length += (ulong)data.Length;
        if (_restCount > 0)
        {
            int take = Math.Min(32 - _restCount, data.Length);
            data[..take].CopyTo(_rest.AsSpan(_restCount));
            _restCount += take;
            data = data[take..];
            if (_restCount < 32) return;
            Blocks(_rest);
            _restCount = 0;
        }
        int whole = data.Length & ~31;
        Blocks(data[..whole]);
        if (whole == data.Length) return;
        _rest ??= new byte[32];
        data[whole..].CopyTo(_rest);
        _restCount = data.Length - whole;
    }

    private void Blocks(ReadOnlySpan<byte> data)
    {
        var words = MemoryMarshal.Cast<byte, ulong>(data);
        ulong a = _a, b = _b, c = _c, d = _d;
        for (int i = 0; i + 3 < words.Length; i += 4)
        {
            a = Round(a, words[i]); b = Round(b, words[i + 1]); c = Round(c, words[i + 2]); d = Round(d, words[i + 3]);
        }
        _a = a; _b = b; _c = c; _d = d;
    }

    public readonly ulong Value
    {
        get
        {
            unchecked
            {
                ulong hash = _length >= 32
                    ? Merge(Merge(Merge(Merge(BitOperations.RotateLeft(_a, 1) + BitOperations.RotateLeft(_b, 7) + BitOperations.RotateLeft(_c, 12) + BitOperations.RotateLeft(_d, 18), _a), _b), _c), _d)
                    : _seed + P5;
                hash += _length;
                var rest = _rest.AsSpan(0, _restCount);
                for (; rest.Length >= 8; rest = rest[8..]) hash = BitOperations.RotateLeft(hash ^ Round(0, BinaryPrimitives.ReadUInt64LittleEndian(rest)), 27) * P1 + P4;
                if (rest.Length >= 4) { hash = BitOperations.RotateLeft(hash ^ BinaryPrimitives.ReadUInt32LittleEndian(rest) * P1, 23) * P2 + P3; rest = rest[4..]; }
                foreach (byte one in rest) hash = BitOperations.RotateLeft(hash ^ one * P5, 11) * P1;
                hash = (hash ^ hash >> 33) * P2;
                hash = (hash ^ hash >> 29) * P3;
                return hash ^ hash >> 32;
            }
        }
    }

    public static ulong Of(ReadOnlySpan<byte> data, ulong seed = 0) { var hash = new ContentHash(seed); hash.Add(data); return hash.Value; }
    public static ulong Of(string text, ulong seed = 0) => Of(MemoryMarshal.AsBytes(text.AsSpan()), seed);
}

/// <summary>
/// What a job made, in 24 bytes, however large the tree is: each file adds a number made of its name, size and date. Undo looks at the tree
/// again, and only when it comes to the same sum was nothing changed, added or taken away since.
/// </summary>
internal struct Digest : IEquatable<Digest>
{
    public long Count;
    public ulong A, B;

    // Files that a system drops into folders just because somebody looked at them.
    private static bool IsLitter(string path) => Paths.Name(path) is ".DS_Store" or "Thumbs.db" or "desktop.ini" or ".directory";

    private static (ulong, ulong) Numbers(string relative, Entry entry)
    {
        string text = entry.IsLink ? relative + "\0@" : entry.IsFolder ? relative + "\0/" : $"{relative}\0{entry.Size}\0{entry.ModifiedTicksUtc}";
        return (ContentHash.Of(text, 1), ContentHash.Of(text, 2));
    }

    /// <param name="relative">The path below the top; "" for the top itself.</param>
    public void Add(string relative, Entry entry)
    {
        if (IsLitter(relative)) return;
        var (a, b) = Numbers(relative, entry);
        unchecked { Count++; A += a; B += b; }
    }

    public void Take(string relative, Entry entry)
    {
        if (IsLitter(relative)) return;
        var (a, b) = Numbers(relative, entry);
        unchecked { Count--; A -= a; B -= b; }
    }

    /// <summary>null: it is not there (any more).</summary>
    public static Digest? Of(Disk disk, string path)
    {
        if (disk.Look(path) is not { } top) return null;
        var digest = new Digest();
        digest.Add("", top.Entry);
        if (!top.Entry.IsRealFolder) return digest;
        var folders = new Stack<(string Path, string Relative)>();
        folders.Push((path, ""));
        while (folders.TryPop(out var at))
            disk.List(at.Path, entry =>
            {
                string relative = at.Relative == "" ? entry.Name : at.Relative + "/" + entry.Name;
                digest.Add(relative, entry);
                if (entry.IsRealFolder) folders.Push((Paths.Join(at.Path, entry.Name), relative));
            });
        return digest;
    }

    public readonly bool Equals(Digest other) => Count == other.Count && A == other.A && B == other.B;
    public override readonly bool Equals(object? other) => other is Digest d && Equals(d);
    public override readonly int GetHashCode() => HashCode.Combine(Count, A, B);
    public override readonly string ToString() => $"{Count:x}.{A:x}.{B:x}";
    public static Digest Parse(string text)
    {
        string[] parts = text.Split('.');
        return new Digest { Count = Convert.ToInt64(parts[0], 16), A = Convert.ToUInt64(parts[1], 16), B = Convert.ToUInt64(parts[2], 16) };
    }
}
