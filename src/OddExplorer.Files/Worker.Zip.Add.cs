using System.Buffers.Binary;
using System.IO.Compression;

namespace OddExplorer.Files;

/// <summary>
/// "Add to this ZIP". The archive is never changed: a new one is written beside it, from the packed bytes of the old one as they are and the new files.
/// It is read back completely, and only then the old one goes to the trash, like any file that is replaced. Undo brings it back.
/// </summary>
internal sealed partial class Worker
{
    /// <summary>Something that has a name in the archive: from before, or from this job (Old is null then).</summary>
    private sealed record InZip(string Name, Entry Entry, ZipDirectory.One? Old);

    private void AddToZip()
    {
        if (job.Work.Count == 0) return;
        _rest = job.Work;
        string target = Paths.Join(job.Work[0].ToFolder!, job.Work[0].Name!), first = job.Work[0].Source;
        try
        {
            // A link stays a link: the archive that it leads to gets the files.
            if (_disk.Need(target).Entry.IsLink) target = File.ResolveLinkTarget(Paths.Raw(target), true)?.FullName is { } real ? Paths.Full(real) : throw new DiskException(ProblemKind.Gone, 0, target);
            AddTo(target, Paths.Parent(target)!, first);
        }
        catch (InvalidDataException e) { Fail(new DiskException(ProblemKind.Damaged, 0, target, e.Message), target, null); }
        catch (IOException e) { Fail(e, e is DiskException { Path: { Length: > 0 } where } && !where.Contains(Parts.PartEnd) ? where : target, null); }
    }

    private void AddTo(string target, string folder, string first)
    {
        RememberDrives(Paths.Parent(first) ?? first, folder);
        var was = _disk.Need(target);
        if (was.Entry.IsFolder) throw new DiskException(ProblemKind.KindDiffers, 0, target);
        var drives = new HashSet<ulong> { was.Volume };
        foreach (var item in job.Work) if (TryLook(item.Source) is { } info) drives.Add(info.Volume);
        jobs.WaitForDrives(job, drives);
        job.SetState(JobState.Counting);

        ZipDirectory directory;
        using (var source = _disk.Open(target)) { was = source.Info; directory = ZipDirectory.Read(source); }
        var there = new Dictionary<string, InZip>();
        using (var archive = Zip.Open(_disk.Open(target)))
        {
            if (archive.Entries.Count != directory.Files.Count) throw new DiskException(ProblemKind.Damaged, 0, target);
            var known = directory.Files.Zip(archive.Entries).ToDictionary(p => p.Second, p => p.First);
            foreach (var one in Zip.List(archive))
            {
                string at = "";
                for (int i = 0; i < one.Parts.Length; i++)
                {
                    at = at == "" ? one.Parts[i] : at + "/" + one.Parts[i];
                    bool last = i == one.Parts.Length - 1, isFolder = !last || one.IsFolder;
                    if (last || !there.ContainsKey(Paths.Fold(at)))
                        there[Paths.Fold(at)] = new InZip(at, new Entry(one.Parts[i], isFolder ? -1 : one.Source.Length, last ? one.ModifiedUtc.Ticks : 0, 0, isFolder ? EntryFlags.Folder : EntryFlags.None), last ? known[one.Source] : null);
                }
            }
        }

        var plan = PlanInto(there, target, was, out var replaced);
        if (plan.Count == 0) return;
        job.Bytes += directory.Start;
        job.SetState(JobState.Running);

        string part = Paths.Join(folder, Parts.Name(Paths.Name(target), journal.Token, ++_number, Parts.PartEnd));
        journal.Part(part, first, target, true);
        journal.Flush();
        using (var to = _disk.Create(part, null, plain: true))
        {
            if (!WriteTogether(to, target, was, directory, plan, replaced)) return;
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(part, (UnixFileMode)(was.Mode & 0x1FF));
            // It is whole and on the disk. From here on it is like any file that replaces another one: see PlaceCarefully.
            job.Check();
            byte[]? origin = _disk.Origin(target);
            journal.Replacing(part, target);
            var away = PutAway(target, was) ?? throw new DiskException(ProblemKind.Changed, 0, target);
            bool placed;
            try { placed = to.Place(target); }
            catch (DiskException) { BringBack(away); throw; }
            if (!placed) { BringBack(away); throw new DiskException(ProblemKind.Changed, 0, target); }
            to.Dispose();
            Settle(away);
            if (origin != null) _disk.MarkOrigin(target, origin);
        }
        _rest = [];
        // Without a trash the old one is gone for good, and what was in it is only in the new one now. Undo must not take that away.
        if (!(Actions.Count > 0 && Actions[^1] is { What: Did.Final } final && final.Path == target)) RecordMade(target);
        job.AddResult(target);
    }

    /// <summary>What goes in, and under which names. Names that are taken are asked about like in a copy.</summary>
    /// <param name="replaced">What makes room, by the name of what comes instead.</param>
    private List<ToPack> PlanInto(Dictionary<string, InZip> there, string target, Info was, out Dictionary<string, List<ZipDirectory.One>> replaced)
    {
        var plan = new List<ToPack>();
        var instead = replaced = [];
        long bytes = 0;
        job.Items = 0;
        _forFiles = job.Options.IfExists is Choice.Merge or Choice.Continue or Choice.Cancel ? null : job.Options.IfExists;
        _forFolders = job.Options.IfExists switch { null => null, Choice.KeepBoth => Choice.KeepBoth, _ => Choice.Merge };

        void Add(string path, Entry entry, string inside, string name)
        {
            job.Check();
            if (_disk.Need(path).IsSameFile(was)) throw new DiskException(ProblemKind.IntoItself, 0, path);
            if (entry.IsLink && OperatingSystem.IsWindows()) { job.Add(new Problem(path, ProblemKind.LostParts, null, "link") { IsNote = true }); return; }
            string At(string n) => inside == "" ? n : inside + "/" + n;
            string Free() => Names.Free(null, "", name, entry.IsFolder, n => there.ContainsKey(Paths.Fold(At(n))));
            List<ZipDirectory.One>? old = null;
            bool isNew = true;
            while (there.TryGetValue(Paths.Fold(At(name)), out var taken))
            {
                bool ours = taken.Old == null && plan.Any(p => p.Name == taken.Name), folders = entry.IsRealFolder && taken.Entry.IsFolder;
                // Two things from different folders with one name: as in a new archive.
                if (ours && inside == "") { name = Free(); continue; }
                bool differ = entry.IsRealFolder != taken.Entry.IsFolder;
                var choice = folders ? _forFolders : (ours || differ) && _forFiles is Choice.Replace or Choice.ReplaceOlder ? null : _forFiles;
                string? newName = null;
                if (choice == null)
                {
                    var reply = job.Ask(new Question(folders ? QuestionKind.FolderExists : QuestionKind.Exists, entry, path, taken.Entry, Inside(target, taken.Name), null, 0) { IsOurs = ours, KindsDiffer = differ });
                    (choice, newName) = (reply.Choice, reply.NewName);
                    if (reply.ForAll) { if (folders) _forFolders = choice; else _forFiles = choice; }
                }
                if (choice == Choice.ReplaceOlder && !folders) choice = taken.Entry.ModifiedTicksUtc < entry.ModifiedTicksUtc - 2 * TimeSpan.TicksPerSecond ? Choice.Replace : Choice.Skip;
                if (choice == Choice.KeepBoth)
                {
                    name = newName is { Length: > 0 } && newName is not ("." or "..") && newName.AsSpan().IndexOfAny('/', '\\', '\0') < 0 ? newName : Free();
                    continue;
                }
                // It stands in the archive as it was written there, and that is its name also when only the capitals differ.
                if (choice == Choice.Merge && folders) { name = taken.Entry.Name; isNew = false; break; }
                if (choice != Choice.Replace || ours) { job.Items++; job.Progress(1, 0); return; }
                string key = Paths.Fold(At(name));
                var gone = there.Where(t => t.Key == key || t.Key.StartsWith(key + "/", StringComparison.Ordinal)).ToList();
                old = [.. gone.Where(g => g.Value.Old != null).Select(g => g.Value.Old!)];
                foreach (var one in gone) there.Remove(one.Key);
            }
            var pack = new ToPack(path, entry, At(name));
            if (isNew) { there[Paths.Fold(pack.Name)] = new InZip(pack.Name, entry with { Name = name }, null); plan.Add(pack); job.Items++; }
            if (old != null) instead[pack.Name] = old;
            if (entry.IsRealFolder)
            {
                if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new DiskException(ProblemKind.TooLong, 0, path);
                var list = new List<Entry>();
                _disk.List(path, e => { if (!Parts.IsLive(e.Name)) list.Add(e); }, job.Token);
                foreach (var child in list.OrderBy(e => e.IsRealFolder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                    try { Add(Paths.Join(path, child.Name), child, pack.Name, child.Name); }
                    catch (DiskException e) { Fail(e, Paths.Join(path, child.Name), null); }
            }
            else if (!entry.IsLink) job.Bytes = bytes += Math.Max(0, entry.Size);
        }

        foreach (var item in TopOnly(job.Work))
            try { Add(item.Source, _disk.Need(item.Source).Entry, "", Paths.IsRoot(item.Source) ? "Drive" : Paths.Name(item.Source)); }
            catch (DiskException e) { Fail(e, item.Source, null); }
        long online = plan.Where(p => (p.Entry.Flags & EntryFlags.OnlineOnly) != 0).Sum(p => p.Entry.Size);
        if (plan.Find(p => (p.Entry.Flags & EntryFlags.OnlineOnly) != 0) is { } far
            && job.Ask(new Question(QuestionKind.OnlineOnly, far.Entry, far.Path, null, null, null, 0) { Bytes = online }).Choice != Choice.Continue)
        {
            int before = plan.Count;
            plan.RemoveAll(p => (p.Entry.Flags & EntryFlags.OnlineOnly) != 0);
            job.Items -= before - plan.Count;
            job.Bytes = bytes - online;
        }
        return plan;
    }

    /// <summary>The new files first, because only then it is known which of them could be read, and what they were to replace stays otherwise. false: none could.</summary>
    private bool WriteTogether(Part to, string target, Info was, ZipDirectory directory, List<ToPack> plan, Dictionary<string, List<ZipDirectory.One>> replaced)
    {
        // What is before the first file belongs to it too: a program that unpacks itself, say.
        long start = directory.Files.Count == 0 ? 0 : directory.Files.Min(f => f.At);
        var ranges = new List<(long Offset, long Length)>();
        var hash = new ContentHash(0);
        byte[] block = new byte[Block];
        using var old = _disk.Open(target);
        if (!old.Info.IsUnchanged(was)) throw new DiskException(ProblemKind.Changed, 0, target);
        long end = 0;
        void Keep(long from, long length)
        {
            ranges.Add((end, length));
            while (length > 0)
            {
                job.Check();
                int count = old.Read(from, block.AsSpan(0, (int)Math.Min(Block, length)));
                if (count == 0) throw new DiskException(ProblemKind.Changed, 0, target);
                hash.Add(block.AsSpan(0, count));
                to.Write(end, block.AsSpan(0, count));
                (from, end, length) = (from + count, end + count, length - count);
                Credit(count, 3);
            }
        }
        if (start > 0) Keep(0, start);

        var packed = new HashSet<string>();
        if (!Pack(to, plan, end, 3, packed)) return false;
        ZipDirectory added;
        try { using var back = to.ReadBack(); added = ZipDirectory.Read(back); }
        catch (InvalidDataException e) { throw new DiskException(ProblemKind.CheckFailed, 0, target, e.Message); }   // we have just made it
        if (added.Files.Count != packed.Count) throw new DiskException(ProblemKind.CheckFailed, 0, target);
        end = added.Start;

        var gone = replaced.Where(r => packed.Contains(r.Key) || packed.Contains(r.Key + "/")).SelectMany(r => r.Value).ToHashSet();
        var stays = directory.Files.Where(f => !gone.Contains(f)).ToList();
        // Each file reaches to the next one. Two lines can name the same place.
        long[] places = [.. directory.Files.Select(f => f.At).Distinct().Order(), directory.Start];
        var needed = stays.Select(f => f.At).ToHashSet();
        long left = start;
        for (int i = 0; i + 1 < places.Length; i++) if (needed.Contains(places[i])) left += places[i + 1] - places[i];
        job.Bytes -= directory.Start - left;   // what was replaced is not copied
        var now = new Dictionary<long, long>();
        for (int i = 0; i + 1 < places.Length; i++)
        {
            if (!needed.Contains(places[i])) continue;
            // Neighbors in one piece: an archive can have a hundred thousand small files.
            long from = places[i];
            while (true)
            {
                now[places[i]] = end + places[i] - from;
                if (i + 2 >= places.Length || !needed.Contains(places[i + 1])) break;
                i++;
            }
            Keep(from, places[i + 1] - from);
        }
        if (!old.Now().IsUnchanged(was)) throw new DiskException(ProblemKind.Changed, 0, target);

        byte[] list = ZipDirectory.Write([.. stays.Select(f => f.MovedTo(now[f.At])), .. added.Files], end, directory.Comment);
        to.Write(end, list);
        ranges.Add((end, list.Length));
        hash.Add(list);
        end += list.Length;
        to.Flush(true);

        job.SetState(JobState.Checking);
        using (var back = to.ReadBack()) if (!Renewal.IsWhole(back, end, ranges, hash.Value, job.Check, count => { Credit(Math.Min(count, left), 1); left -= Math.Min(count, left); })) throw new DiskException(ProblemKind.CheckFailed, 0, target);
        // The bytes of the old ones are the same as before. The new ones are unpacked, as somebody will some day.
        bool good;
        try
        {
            using var archive = Zip.Open(to.ReadBack());
            good = archive.Entries.Count == stays.Count + added.Files.Count;
            if (good) ZipDirectory.CheckHeads(to.ReadBack(), now => now.Files.Skip(stays.Count));
            for (int i = stays.Count; good && i < archive.Entries.Count; i++) good = Unpack(archive.Entries[i], block, null, 1);
        }
        catch (InvalidDataException) { good = false; }   // we have just made it, so it is not the archive of the person that is damaged
        catch (DiskException e) when (e.Kind == ProblemKind.Damaged) { good = false; }
        return good ? true : throw new DiskException(ProblemKind.CheckFailed, 0, target);
    }
}

/// <summary>The list at the end of a ZIP file, byte for byte: what is in it that this library does not know of is kept that way.</summary>
internal sealed class ZipDirectory
{
    /// <param name="Raw">Its line in the list.</param>
    /// <param name="At">Where its head and content begin.</param>
    public sealed record One(byte[] Raw, long At)
    {
        public One MovedTo(long at)
        {
            if (at == At) return this;
            byte[] raw = [.. Raw];
            if (U32(raw, 42) != uint.MaxValue)
            {
                if (at < uint.MaxValue) { BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(42), (uint)at); return new One(raw, at); }
                raw = WithLarge(raw, at);
                return new One(raw, at);
            }
            BinaryPrimitives.WriteInt64LittleEndian(raw.AsSpan(LargePlace(raw)), at);
            return new One(raw, at);
        }

        /// <summary>It has moved behind 4 GB: such a number needs the longer form.</summary>
        private static byte[] WithLarge(byte[] raw, long at)
        {
            int name = U16(raw, 28), extra = U16(raw, 30);
            int block = Large(raw), into = block < 0 ? 46 + name : block + 4 + U16(raw, block + 2);
            byte[] add = new byte[block < 0 ? 12 : 8];
            if (block < 0) { add[0] = 1; add[2] = 8; } else BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(block + 2), (ushort)(U16(raw, block + 2) + 8));
            BinaryPrimitives.WriteInt64LittleEndian(add.AsSpan(add.Length - 8), at);
            if (extra + add.Length > ushort.MaxValue) throw new InvalidDataException("Too much beside a name.");
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(30), (ushort)(extra + add.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(42), uint.MaxValue);
            return [.. raw[..into], .. add, .. raw[into..]];
        }
    }

    public required List<One> Files { get; init; }
    /// <summary>Where the list begins, and so where the files end.</summary>
    public required long Start { get; init; }
    public required byte[] Comment { get; init; }

    private static int U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    private static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    private static long I64(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt64LittleEndian(data[at..]);

    /// <summary>The block of long numbers in the extra part of a line. -1: none.</summary>
    private static int Large(ReadOnlySpan<byte> raw)
    {
        int at = 46 + U16(raw, 28), end = at + U16(raw, 30);
        for (; at + 4 <= end; at += 4 + U16(raw, at + 2)) if (U16(raw, at) == 1) return at + 4 + U16(raw, at + 2) <= end ? at : throw Bad();
        return -1;
    }

    private static int LargePlace(ReadOnlySpan<byte> raw)
    {
        int block = Large(raw);
        int skip = (U32(raw, 24) == uint.MaxValue ? 8 : 0) + (U32(raw, 20) == uint.MaxValue ? 8 : 0);
        return block >= 0 && skip + 8 <= U16(raw, block + 2) ? block + 4 + skip : throw Bad();
    }

    private static InvalidDataException Bad() => new("The list of files in it is damaged.");

    private static byte[] Bytes(Source source, long at, long length)
    {
        if (at < 0 || length < 0 || length > int.MaxValue / 2 || at + length > source.Info.Size) throw Bad();
        // Whole sectors: that is all that can be read past the memory of the system.
        long start = at & ~4095L;
        var memory = Aligned.Rent(1 << 18);
        byte[] data = new byte[length];
        try
        {
            for (long done = 0; done < length;)
            {
                long block = (at + done) & ~4095L;
                int skip = (int)(at + done - block), count = source.Read(block, memory.Span[..(1 << 18)]) - skip;
                if (count <= 0) throw Bad();
                count = (int)Math.Min(count, length - done);
                memory.Span.Slice(skip, count).CopyTo(data.AsSpan((int)done));
                done += count;
            }
        }
        finally { Aligned.Return(memory); }
        return data;
    }

    /// <summary>Throws InvalidDataException.</summary>
    public static ZipDirectory Read(Source source)
    {
        long size = source.Info.Size, from = Math.Max(0, size - 22 - ushort.MaxValue);
        byte[] tail = Bytes(source, from, size - from);
        int at = tail.Length - 22;
        while (at >= 0 && !(U32(tail, at) == 0x06054b50 && at + 22 + U16(tail, at + 20) <= tail.Length)) at--;
        if (at < 0) throw Bad();
        long count = U16(tail, at + 10), length = U32(tail, at + 12), start = U32(tail, at + 16), end = from + at;
        byte[] comment = tail[(at + 22)..(at + 22 + U16(tail, at + 20))];
        if (count == ushort.MaxValue || length == uint.MaxValue || start == uint.MaxValue)
            if (end >= 20 && Bytes(source, end - 20, 20) is var way && U32(way, 0) == 0x07064b50)
            {
                end = I64(way, 8);
                byte[] large = Bytes(source, end, 56);
                if (U32(large, 0) != 0x06064b50) throw Bad();
                (count, length, start) = (I64(large, 32), I64(large, 40), I64(large, 48));
            }
        // Also what consists of several files, or has something in front that its numbers do not count.
        if (start < 0 || length < 0 || start + length != end || count != (count & int.MaxValue)) throw Bad();
        byte[] list = Bytes(source, start, length);
        var files = new List<One>();
        for (int line = 0; line < list.Length;)
        {
            if (files.Count == count || line + 46 > list.Length || U32(list, line) != 0x02014b50) throw Bad();
            int all = 46 + U16(list, line + 28) + U16(list, line + 30) + U16(list, line + 32);
            if (line + all > list.Length) throw Bad();
            byte[] raw = list[line..(line + all)];
            if ((U16(raw, 8) & 0x2000) != 0) throw new DiskException(ProblemKind.NeedsPassword, 0, source.Path);   // even the names are locked
            long place = U32(raw, 42);
            if (place == uint.MaxValue && Large(raw) >= 0) place = I64(raw, LargePlace(raw));
            if (place < 0 || place + 30 > start) throw Bad();
            files.Add(new One(raw, place));
            line += all;
        }
        if (files.Count != count) throw Bad();
        return new ZipDirectory { Files = files, Start = start, Comment = comment };
    }

    /// <summary>
    /// Each file has a head of its own that says the same as the list. .NET does not look at it, but other programs do.
    /// Closes <paramref name="source"/>. Throws InvalidDataException.
    /// </summary>
    public static void CheckHeads(Source source, Func<ZipDirectory, IEnumerable<One>> which)
    {
        using var stream = new SourceStream(source);
        foreach (var file in which(Read(source)))
        {
            byte[] raw = file.Raw, head = new byte[30 + U16(raw, 28)];
            stream.Position = file.At;
            try { stream.ReadExactly(head); } catch (EndOfStreamException) { throw Bad(); }
            // Kind of packing, date, then the check number and both sizes, when they were known at the beginning. At last the name.
            bool same = U32(head, 0) == 0x04034b50 && head.AsSpan(6, 8).SequenceEqual(raw.AsSpan(8, 8)) && U16(head, 26) == U16(raw, 28) && head.AsSpan(30).SequenceEqual(raw.AsSpan(46, head.Length - 30));
            if (same && (U16(raw, 8) & 8) == 0)
                same = U32(head, 14) == U32(raw, 16) && (U32(head, 18) == uint.MaxValue || U32(head, 18) == U32(raw, 20)) && (U32(head, 22) == uint.MaxValue || U32(head, 22) == U32(raw, 24));
            if (!same) throw Bad();
        }
    }

    /// <summary>The list and all that comes after it.</summary>
    /// <param name="start">Where it will stand.</param>
    public static byte[] Write(IReadOnlyList<One> files, long start, byte[] comment)
    {
        using var to = new MemoryStream();
        foreach (var file in files) to.Write(file.Raw);
        long length = to.Length;
        void Number(long number, int bytes) { for (int i = 0; i < bytes; i++) to.WriteByte((byte)(number >> 8 * i)); }
        bool large = files.Count >= ushort.MaxValue || length >= uint.MaxValue || start >= uint.MaxValue;
        if (large)
        {
            Number(0x06064b50, 4); Number(44, 8); Number(45, 2); Number(45, 2); Number(0, 4); Number(0, 4);
            Number(files.Count, 8); Number(files.Count, 8); Number(length, 8); Number(start, 8);
            Number(0x07064b50, 4); Number(0, 4); Number(start + length, 8); Number(1, 4);
        }
        Number(0x06054b50, 4); Number(0, 4);
        for (int i = 0; i < 2; i++) Number(large ? ushort.MaxValue : files.Count, 2);
        Number(large ? uint.MaxValue : length, 4); Number(large ? uint.MaxValue : start, 4);
        Number(comment.Length, 2);
        to.Write(comment);
        return to.ToArray();
    }
}
