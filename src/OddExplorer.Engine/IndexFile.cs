using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;

namespace OddExplorer.Engine;

/// <summary>Files in the data folder hold the names of all of someone's files: user-only, and never half written.</summary>
internal static class SafeFile
{
    public static void CreateUserOnlyFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder); // under the user's profile: its rights come from there
            return;
        }
        const UnixFileMode OnlyMe = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder, OnlyMe);
            return;
        }
        // Made earlier by someone else (the app, an older version) and open to others: close it, if it is ours
        // to close. Only when it clearly is the data folder: empty, or with our files in it.
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(folder);
            if ((mode & ~OnlyMe) == 0) return;
            bool ours = File.Exists(Path.Combine(folder, "engine.json")) || File.Exists(Path.Combine(folder, "index.odx")) ||
                        !Directory.EnumerateFileSystemEntries(folder).Any();
            if (ours) File.SetUnixFileMode(folder, OnlyMe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static FileStream CreateUserOnly(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0 };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    /// <summary>Writes beside the target, flushes to the disk, then moves into place: a crash leaves the old file or the new one.</summary>
    public static void WriteAtomic(string path, Action<Stream> write)
    {
        string temp = path + ".tmp";
        using (FileStream stream = CreateUserOnly(temp))
        {
            write(stream);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
    }

    public static void WriteAtomic(string path, byte[] bytes) => WriteAtomic(path, s => s.Write(bytes));
}

/// <summary>
/// The saved index: a header, then the index's arrays as they are in memory, each with a checksum, then an end
/// mark. Loading is reading the arrays back, so a million files load in a fraction of a second. A file that is cut
/// short, fails a checksum, has another version or does not make sense is not used: the engine scans again.
/// </summary>
internal static class IndexFile
{
    private static ReadOnlySpan<byte> Magic => "ODDEXIDX"u8;
    private static ReadOnlySpan<byte> EndMark => "ODDEXEND"u8;
    internal const uint Version = 1;
    private const int HeaderSize = 48, SectionHeaderSize = 24;

    private enum Section : uint { Parent = 1, RawOff, FoldOff, Size, Mtime, Flags, Ext, Loc, Depth, Raw, Fold, Slots, ExtNames, Meta }

    /// <summary>Takes the read lock for as long as copying the arrays takes; checksums and the disk come after.</summary>
    public static void Save(NameIndex ix, string path, IReadOnlyDictionary<string, string> meta)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
        var parts = new List<(Section Id, byte[] Data)>();
        int count;
        ix.Lock.EnterReadLock();
        try
        {
            count = ix.Count;
            parts.Add((Section.Parent, Copy<int>(ix.Parent, count)));
            parts.Add((Section.RawOff, Copy<int>(ix.RawOff, count + 1)));
            parts.Add((Section.FoldOff, Copy<int>(ix.FoldOff, count + 1)));
            parts.Add((Section.Size, Copy<long>(ix.Size, count)));
            parts.Add((Section.Mtime, Copy<long>(ix.Mtime, count)));
            parts.Add((Section.Flags, Copy<ushort>(ix.Flags, count)));
            parts.Add((Section.Ext, Copy<ushort>(ix.ExtId, count)));
            parts.Add((Section.Loc, Copy<sbyte>(ix.Loc, count)));
            parts.Add((Section.Depth, Copy<byte>(ix.Depth, count)));
            parts.Add((Section.Raw, Copy<byte>(ix.Raw, ix.RawLen)));
            parts.Add((Section.Fold, Copy<byte>(ix.Fold, ix.FoldLen)));
            parts.Add((Section.Slots, Copy<int>(ix.SlotsForSave, ix.SlotsForSave.Length)));
            parts.Add((Section.ExtNames, Encoding.UTF8.GetBytes(string.Join('\n', ix.Ext.Names))));
        }
        finally
        {
            ix.Lock.ExitReadLock();
        }
        var text = new StringBuilder();
        foreach ((string key, string value) in meta)
            text.Append(key.Replace('\t', ' ').Replace('\n', ' ')).Append('\t').Append(value.Replace('\n', ' ')).Append('\n');
        parts.Add((Section.Meta, Encoding.UTF8.GetBytes(text.ToString())));

        Span<byte> header = stackalloc byte[HeaderSize];
        header.Clear();
        Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], Version);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], ix.CaseSensitive ? 1u : 0u);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], count);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], parts.Count);
        BinaryPrimitives.WriteInt64LittleEndian(header[24..], DateTime.UtcNow.Ticks);
        BinaryPrimitives.WriteUInt64LittleEndian(header[40..], XxHash3.HashToUInt64(header[..40]));
        byte[] headerBytes = header.ToArray();

        SafeFile.WriteAtomic(path, stream =>
        {
            stream.Write(headerBytes);
            Span<byte> sectionHeader = stackalloc byte[SectionHeaderSize];
            foreach ((Section id, byte[] data) in parts)
            {
                sectionHeader.Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(sectionHeader, (uint)id);
                BinaryPrimitives.WriteInt64LittleEndian(sectionHeader[8..], data.LongLength);
                BinaryPrimitives.WriteUInt64LittleEndian(sectionHeader[16..], XxHash3.HashToUInt64(data));
                stream.Write(sectionHeader);
                stream.Write(data);
            }
            stream.Write(EndMark);
        });
    }

    private static byte[] Copy<T>(T[] array, int count) where T : unmanaged =>
        MemoryMarshal.AsBytes(array.AsSpan(0, count)).ToArray();

    /// <summary>Fills the index from a saved file. False (and an untouched index) when the file is not there or not trusted.</summary>
    public static bool TryLoad(NameIndex ix, string path, out Dictionary<string, string> meta)
    {
        try
        {
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan);
                return TryLoad(ix, stream, out meta);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        meta = new Dictionary<string, string>(StringComparer.Ordinal);
        return false;
    }

    /// <summary>The same from any stream that knows its length (the tests damage a copy in memory).</summary>
    public static bool TryLoad(NameIndex ix, Stream stream, out Dictionary<string, string> meta)
    {
        meta = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!BitConverter.IsLittleEndian) return false;
            long length = stream.Length;
            Span<byte> header = stackalloc byte[HeaderSize];
            if (!ReadAll(stream, header)) return false;
            if (!header[..8].SequenceEqual(Magic)) return false;
            if (BinaryPrimitives.ReadUInt64LittleEndian(header[40..]) != XxHash3.HashToUInt64(header[..40])) return false;
            if (BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != Version) return false;
            bool caseSensitive = (BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) & 1) != 0;
            if (caseSensitive != ix.CaseSensitive) return false;
            int count = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
            int sections = BinaryPrimitives.ReadInt32LittleEndian(header[20..]);
            if (count < 0 || sections != 14) return false;
            // Room to grow a little without copying everything at the first new file.
            int capacity = count + Math.Max(256, count / 64);

            int[]? parent = null, rawOff = null, foldOff = null, slots = null;
            long[]? size = null, mtime = null;
            ushort[]? flags = null, ext = null;
            sbyte[]? loc = null;
            byte[]? depth = null, raw = null, fold = null, extNames = null, metaBytes = null;
            Span<byte> sectionHeader = stackalloc byte[SectionHeaderSize];
            for (int s = 0; s < sections; s++)
            {
                if (!ReadAll(stream, sectionHeader)) return false;
                var id = (Section)BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader);
                long bytes = BinaryPrimitives.ReadInt64LittleEndian(sectionHeader[8..]);
                ulong checksum = BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader[16..]);
                if (bytes < 0 || bytes > length - stream.Position || bytes > Array.MaxLength) return false;
                if (BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader[4..]) != 0) return false;
                bool ok = id switch
                {
                    Section.Parent => Read(stream, bytes, count, capacity, checksum, ref parent),
                    Section.RawOff => Read(stream, bytes, count + 1, capacity + 1, checksum, ref rawOff),
                    Section.FoldOff => Read(stream, bytes, count + 1, capacity + 1, checksum, ref foldOff),
                    Section.Size => Read(stream, bytes, count, capacity, checksum, ref size),
                    Section.Mtime => Read(stream, bytes, count, capacity, checksum, ref mtime),
                    Section.Flags => Read(stream, bytes, count, capacity, checksum, ref flags),
                    Section.Ext => Read(stream, bytes, count, capacity, checksum, ref ext),
                    Section.Loc => Read(stream, bytes, count, capacity, checksum, ref loc),
                    Section.Depth => Read(stream, bytes, count, capacity, checksum, ref depth),
                    Section.Raw => Read(stream, bytes, (int)bytes, (int)Math.Min(Array.MaxLength, bytes + Math.Max(4096, bytes / 64)), checksum, ref raw),
                    Section.Fold => Read(stream, bytes, (int)bytes, (int)Math.Min(Array.MaxLength, bytes + Math.Max(4096, bytes / 64)), checksum, ref fold),
                    Section.Slots => bytes % 4 == 0 && Read(stream, bytes, (int)(bytes / 4), (int)(bytes / 4), checksum, ref slots),
                    Section.ExtNames => Read(stream, bytes, (int)bytes, (int)bytes, checksum, ref extNames),
                    Section.Meta => Read(stream, bytes, (int)bytes, (int)bytes, checksum, ref metaBytes),
                    _ => false,
                };
                if (!ok) return false;
            }
            Span<byte> end = stackalloc byte[8];
            if (!ReadAll(stream, end) || !end.SequenceEqual(EndMark) || stream.Position != length) return false;
            if (parent is null || rawOff is null || foldOff is null || size is null || mtime is null || flags is null || ext is null ||
                loc is null || depth is null || raw is null || fold is null || slots is null || extNames is null || metaBytes is null)
                return false;

            string[] names = Encoding.UTF8.GetString(extNames).Split('\n');
            ix.Lock.EnterWriteLock();
            try
            {
                if (!ix.Adopt(count, parent, rawOff, foldOff, size, mtime, flags, ext, loc, depth, raw, fold, slots, names)) return false;
            }
            finally
            {
                ix.Lock.ExitWriteLock();
            }
            foreach (string line in Encoding.UTF8.GetString(metaBytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) meta[line[..tab]] = line[(tab + 1)..];
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or OverflowException)
        {
            return false;
        }
    }

    private static bool Read<T>(Stream stream, long bytes, int elements, int capacity, ulong checksum, ref T[]? array) where T : unmanaged
    {
        if (array is not null || elements < 0 || bytes != (long)elements * System.Runtime.CompilerServices.Unsafe.SizeOf<T>()) return false;
        // Not zeroed first: all of it is read from the file a moment later, only the spare room at the end is cleared.
        array = GC.AllocateUninitializedArray<T>(Math.Max(capacity, elements));
        array.AsSpan(elements).Clear();
        Span<byte> target = MemoryMarshal.AsBytes(array.AsSpan(0, elements));
        return ReadAll(stream, target) && XxHash3.HashToUInt64(target) == checksum;
    }

    private static bool ReadAll(Stream stream, Span<byte> target)
    {
        while (target.Length > 0)
        {
            int n = stream.Read(target);
            if (n <= 0) return false;
            target = target[n..];
        }
        return true;
    }
}
