using System.IO.Compression;
using System.Text;

namespace OddExplorer.Files;

/// <summary>
/// "Compress to ZIP" and "Extract all". Both work like a copy: what is made has a strange name until it is complete, checked and on the disk.
/// Nothing half made is ever seen, and Undo takes away what came.
/// </summary>
internal sealed partial class Worker
{
    /// <summary>The files are moved to their place, and count as new.</summary>
    private bool TakesOver => job.TakesOver || job.Kind == JobKind.Extract;
    /// <summary>For Extract: the hidden folder that it is unpacked into, and what the person knows it as.</summary>
    private (string At, string Archive)? _staged;
    /// <summary>For Extract: what gets its place now, for the count of conflicts.</summary>
    private List<Item>? _tops;

    private long _worked, _credited;

    /// <param name="of4">How much of the work of one byte this was, in quarters.</param>
    private void Credit(long bytes, int of4)
    {
        _worked += bytes * of4;
        job.Progress(0, _worked / 4 - _credited);
        _credited = _worked / 4;
    }

    // ---- Compress ----

    private sealed record ToPack(string Path, Entry Entry, string Name);

    private void Compress()
    {
        if (job.Work.Count == 0) return;
        _rest = job.Work;
        string folder = job.Work[0].ToFolder!, name = job.Work[0].Name!, first = job.Work[0].Source;
        RememberDrives(Paths.Parent(first) ?? first, folder);
        if (NameTrouble(folder, name) is { } trouble) { Fail(trouble, Paths.Join(folder, name), null); return; }
        var drives = new HashSet<ulong>();
        foreach (var item in job.Work) if (TryLook(item.Source) is { } info) drives.Add(info.Volume);
        try { drives.Add(Facts(folder).Id); } catch (DiskException) { }
        jobs.WaitForDrives(job, drives);
        job.SetState(JobState.Counting);

        var plan = new List<ToPack>();
        var tops = new HashSet<string>();
        long bytes = 0, online = 0; ToPack? firstOnline = null;
        void Add(string path, Entry entry, string inside)
        {
            job.Check();
            if (entry.IsLink && OperatingSystem.IsWindows()) { job.Add(new Problem(path, ProblemKind.LostParts, null, "link") { IsNote = true }); return; }
            var one = new ToPack(path, entry, inside);
            plan.Add(one);
            job.Items = plan.Count;
            if (entry.IsRealFolder)
            {
                if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) { Fail(new DiskException(ProblemKind.TooLong, 0, path), path, null); return; }
                var list = new List<Entry>();
                try { _disk.List(path, e => { if (!Parts.IsLive(e.Name)) list.Add(e); }, job.Token); } catch (DiskException e) { Fail(e, path, null); }
                foreach (var child in list.OrderBy(e => e.IsRealFolder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)) Add(Paths.Join(path, child.Name), child, inside + "/" + child.Name);
            }
            else if (!entry.IsLink)
            {
                bytes += Math.Max(0, entry.Size);
                job.Bytes = bytes;
                if ((entry.Flags & EntryFlags.OnlineOnly) != 0) { online += entry.Size; firstOnline ??= one; }
            }
        }
        foreach (var item in TopOnly(job.Work))
            try
            {
                var info = _disk.Need(item.Source);
                // Two things from different folders can have one name.
                string top = Names.Free(null, "", Paths.IsRoot(item.Source) ? "Drive" : Paths.Name(item.Source), info.Entry.IsFolder, n => tops.Contains(Paths.Fold(n)));
                tops.Add(Paths.Fold(top));
                Add(item.Source, info.Entry, top);
            }
            catch (DiskException e) { Fail(e, item.Source, null); }
        if (firstOnline is { } far && job.Ask(new Question(QuestionKind.OnlineOnly, far.Entry, far.Path, null, null, null, 0) { Bytes = online }).Choice != Choice.Continue)
        {
            plan.RemoveAll(p => (p.Entry.Flags & EntryFlags.OnlineOnly) != 0);
            job.Items = plan.Count;
            job.Bytes = bytes - online;
        }
        if (plan.Count == 0) return;

        job.SetState(JobState.Running);
        string at = Paths.Join(folder, Parts.Name(name, journal.Token, ++_number, Parts.PartEnd));
        // The journal must never name a file that was there before: Undo would take it for ours.
        string target = Paths.Join(folder, Names.Free(_disk, folder, name, false, null));
        journal.Part(at, first, target);
        journal.Flush();
        try
        {
            using var part = _disk.Create(at, null, plain: true);
            if (!Pack(part, plan, 0, job.Options.Verify ? 3 : 4, [])) return;
            if (job.Options.Verify) CheckPacked(part);
            while (true)
            {
                job.Check();
                if (_disk.Look(target) != null || !part.Place(target))
                {
                    target = Paths.Join(folder, Names.Free(_disk, folder, name, false, null));   // taken since the look: the next number
                    journal.Part(at, first, target);
                    journal.Flush();
                    continue;
                }
                part.Dispose();
                _rest = [];
                RecordMade(target);
                job.AddResult(target);
                return;
            }
        }
        catch (InvalidDataException e) { Fail(new DiskException(ProblemKind.CheckFailed, 0, at, e.Message), Paths.Join(folder, name), null); }
        catch (IOException e) { Fail(e, e is DiskException { Path: var where } && where != at ? where : Paths.Join(folder, name), null); }
    }

    /// <summary>false: nothing of it could be read.</summary>
    /// <param name="at">Where to begin in the file.</param>
    /// <param name="packed">Gets the names of all that is in it.</param>
    private bool Pack(Part part, List<ToPack> plan, long at, int of4, HashSet<string> packed)
    {
        var stream = new PartStream(part) { Position = at };
        bool any = false;
        byte[] block = new byte[1 << 18];
        var archive = new ZipArchive(stream, ZipArchiveMode.Create, true);
        try
        {
            foreach (var one in plan)
            {
                job.Check();
                job.CurrentPath = one.Path;
                if (one.Entry.IsRealFolder) { New(one, one.Name + "/", CompressionLevel.NoCompression, 0x41ED); any = true; job.Progress(1, 0); continue; }
                if (one.Entry.IsLink)
                {
                    if (_disk.LinkText(one.Path) is { } text) using (var to = New(one, one.Name, CompressionLevel.NoCompression, 0xA1FF).Open()) to.Write(Encoding.UTF8.GetBytes(text));
                    any = true; job.Progress(1, 0);
                    continue;
                }
                // Opened before its place in the archive is made: one that cannot be read leaves nothing behind.
                Source source;
                try { source = _disk.Open(one.Path); } catch (DiskException e) { Fail(e, one.Path, null); job.Progress(1, Math.Max(0, one.Entry.Size)); continue; }
                using (source)
                using (var to = New(one, one.Name, Zip.LevelFor(one.Name), OperatingSystem.IsWindows() ? 0 : (int)(source.Info.Mode & 0xFFFF)).Open())
                    for (long read = 0; ;)
                    {
                        job.Check();
                        int count = source.Read(read, block);
                        if (count <= 0) break;
                        to.Write(block, 0, count);
                        read += count;
                        Credit(count, of4);
                    }
                any = true;
                job.Progress(1, 0);
            }
        }
        catch { stream.IsGivenUp = true; throw; }
        finally { archive.Dispose(); }
        if (!any) return false;
        stream.Flush();
        part.Flush(true);
        return true;

        ZipArchiveEntry New(ToPack one, string name, CompressionLevel level, int mode)
        {
            var entry = archive.CreateEntry(name, level);
            packed.Add(name);
            var when = new DateTime(Math.Max(0, one.Entry.ModifiedTicksUtc), DateTimeKind.Utc).ToLocalTime();
            entry.LastWriteTime = when.Year is >= 1980 and < 2108 ? when : new DateTime(when.Year < 1980 ? 1980 : 2107, 1, 1);   // all that the format can say
            if (!OperatingSystem.IsWindows()) entry.ExternalAttributes = mode << 16 | (one.Entry.IsRealFolder ? 0x10 : 0);
            return entry;
        }
    }

    /// <summary>Reads back what is on the disk and unpacks it, as somebody will some day.</summary>
    private void CheckPacked(Part part)
    {
        job.SetState(JobState.Checking);
        byte[] block = new byte[1 << 18];
        ZipArchive archive;
        try { archive = Zip.Open(part.ReadBack()); }
        catch (DiskException e) when (e.Kind == ProblemKind.Damaged) { throw new DiskException(ProblemKind.CheckFailed, 0, part.Path, e.Message); }   // we have just made it
        using var _ = archive;
        try { ZipDirectory.CheckHeads(part.ReadBack(), directory => directory.Files); }
        catch (InvalidDataException e) { throw new DiskException(ProblemKind.CheckFailed, 0, part.Path, e.Message); }
        if (archive.Entries.Count == 0) throw new DiskException(ProblemKind.CheckFailed, 0, part.Path);
        foreach (var entry in archive.Entries) if (!Unpack(entry, block, null, 1)) throw new DiskException(ProblemKind.CheckFailed, 0, part.Path);
    }

    /// <summary>false: it is not what the archive promises.</summary>
    private bool Unpack(ZipArchiveEntry entry, byte[] block, Action<long, ReadOnlyMemory<byte>>? to, int of4)
    {
        var crc = new Crc32();
        long read = 0;
        using var from = entry.Open();
        while (true)
        {
            job.Check();
            int count = from.Read(block);
            if (count <= 0) break;
            // A small archive can claim little and hold endlessly much.
            if (read + count > entry.Length) return false;
            crc.Add(block.AsSpan(0, count));
            to?.Invoke(read, block.AsMemory(0, count));
            read += count;
            Credit(count, of4);
        }
        return read == entry.Length && crc.Value == entry.Crc32;
    }

    // ---- Extract ----

    private void Extract()
    {
        job.SetState(JobState.Counting);
        var groups = job.Work.GroupBy(w => (w.Source, w.ToFolder, IsWhole: w.Name == null)).ToList();
        RememberDrives(Paths.Parent(job.Work[0].Source), job.Work[0].ToFolder);
        job.Items = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            _rest = groups.Skip(i).SelectMany(g => g);
            job.Check();
            string archive = groups[i].Key.Source;
            job.CurrentPath = archive;
            try { ExtractOne(archive, groups[i].Key.ToFolder!, groups[i].Key.IsWhole ? null : [.. groups[i].Select(w => w.Name!.Split('/'))]); }
            catch (InvalidDataException e) { Fail(new DiskException(ProblemKind.Damaged, 0, archive, e.Message), archive, null); }
            catch (IOException e) { Fail(e, archive, null); }
        }
        _rest = [];
    }

    /// <param name="only">null: all of it, into a folder of its own. Else these, as if they were copied out of a folder.</param>
    private void ExtractOne(string path, string toFolder, List<string[]>? only)
    {
        using var archive = Zip.Open(_disk.Open(path));
        var plan = Zip.List(archive, name => job.Add(new Problem(Inside(path, name), ProblemKind.NameNotAllowed)));
        if (only != null) plan = [.. plan.SelectMany(p => only.Where(o => StartsWith(p.Parts, o)).Take(1).Select(o => p with { Parts = p.Parts[(o.Length - 1)..] }))];
        if (plan.Count == 0) { if (only != null) throw new DiskException(ProblemKind.Gone, 0, path); return; }

        long bytes = plan.Sum(p => p.IsFolder ? 0 : p.Source.Length);
        job.Items += plan.Count;
        job.Bytes += bytes;
        var target = _disk.LookThrough(toFolder) ?? throw new DiskException(ProblemKind.Gone, 0, toFolder);
        if (!target.Entry.IsFolder) throw new DiskException(ProblemKind.KindDiffers, 0, toFolder);
        jobs.WaitForDrives(job, [target.Volume, _disk.Need(path).Volume]);
        var facts = _disk.Facts(toFolder);
        if (bytes > facts.Free)
        {
            var reply = job.Ask(new Question(QuestionKind.NoSpace, _disk.Need(path).Entry, path, null, toFolder, null, 0) { Bytes = bytes - facts.Free });
            if (reply.Choice != Choice.Continue) throw new DiskException(ProblemKind.NoSpace, 0, toFolder);
        }
        job.SetState(JobState.Running);

        // One thing in it needs no folder around it. More would lie about among the other files.
        string own = Paths.Name(path);
        own = Zip.IsZip(own) && own.Length > 4 ? own[..^4].TrimEnd('.', ' ') : own + " files";
        bool wraps = only == null && plan.Select(p => Paths.Fold(p.Parts[0])).Distinct().Count() > 1;

        string staged = Paths.Join(toFolder, Parts.Name(own, journal.Token, ++_number, Parts.PartEnd));
        journal.Stage(staged, path);
        try
        {
            if (!_disk.MakeFolder(staged)) throw new DiskException(ProblemKind.Exists, 0, staged);
            if (OperatingSystem.IsWindows()) try { File.SetAttributes(Paths.Raw(staged), FileAttributes.Hidden | FileAttributes.Directory); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            _staged = (staged, path);
            string inside = staged;
            if (wraps && !_disk.MakeFolder(inside = Paths.Join(staged, own))) throw new DiskException(ProblemKind.WriteError, 0, inside);
            if (!Unpack(plan, path, inside, facts)) return;

            // From here on it is like everything that arrives: see FileJobs.Arrive.
            var tops = new List<Entry>();
            _disk.List(staged, tops.Add);
            _tops = [.. tops.Select(t => new Item(Paths.Join(staged, t.Name), toFolder, t.Name))];
            SettleStaged(_tops);
            _fileConflicts = -1; _folderConflicts = 0;
            _forFiles = job.Options.IfExists is Choice.Merge or Choice.Continue or Choice.Cancel ? null : job.Options.IfExists ?? (only == null ? Choice.KeepBoth : null);
            _forFolders = job.Options.IfExists switch { null => only == null ? Choice.KeepBoth : null, Choice.KeepBoth => Choice.KeepBoth, _ => Choice.Merge };
            var slow = new List<(Item, Info)>();
            long done = job.ItemsDone, items = job.Items;
            foreach (var item in _tops)
                try { MoveInside(item.Source, _disk.Need(item.Source), toFolder, item.Name!, item, slow, true); }
                catch (IOException e) { Fail(e, item.Source, null); }
            job.Items = items;   // they were counted when they were unpacked
            job.Progress(done - job.ItemsDone, 0);
            // A folder in the target can lead to another drive.
            if (slow.Count > 0) { CopyAll(slow); job.SetState(JobState.Running); }
        }
        finally
        {
            _staged = null;
            _tops = null;
            try { if (_disk.Look(staged) != null) FreedesktopTrash.Wipe(_disk, staged); journal.Unstaged(staged); }
            catch (DiskException) { }   // somebody looks into it, or the drive is gone. The journal knows it, and the next start tries again
        }
    }

    private static bool StartsWith(string[] parts, string[] start) => parts.Length >= start.Length && parts.AsSpan(0, start.Length).SequenceEqual(start);
    private static string Inside(string archive, string name) => Paths.Join(archive, name.Replace('/', Paths.Separator));

    /// <summary>false: nothing came out of it.</summary>
    private bool Unpack(List<Zip.Packed> plan, string archive, string into, DriveFacts facts)
    {
        var rules = Names.Rules.For(into);
        var folders = new Dictionary<string, string>();
        var dates = new List<(string Path, DateTime When)>();
        var links = new List<(string Path, Zip.Packed Packed)>();
        byte[] block = new byte[1 << 18];
        byte[]? origin = _disk.Origin(archive);
        bool any = false;

        string FolderFor(ReadOnlySpan<string> parts)
        {
            string at = into, key = "";
            foreach (string part in parts)
            {
                key += '/' + (rules.CapitalsCount ? part : Paths.Fold(part));
                if (!folders.TryGetValue(key, out string? known))
                {
                    known = Paths.Join(at, FreeIn(at, part, true));
                    if (!_disk.MakeFolder(known)) throw new DiskException(ProblemKind.Exists, 0, known);
                    folders[key] = known;
                }
                at = known;
            }
            return at;
        }
        string FreeIn(string folder, string name, bool isFolder) => Names.Free(_disk, folder, Zip.Fitting(rules, folder, name), isFolder, null);

        foreach (var one in plan)
        {
            job.Check();
            string shown = job.CurrentPath = Inside(archive, one.Source.FullName);
            long before = _worked;
            try
            {
                if (one.IsFolder) { dates.Add((FolderFor(one.Parts), one.ModifiedUtc)); any = true; continue; }
                if (one.Source.IsEncrypted) throw new DiskException(ProblemKind.NeedsPassword, 0, shown);
                if (one.Source.Length > facts.LargestFile) throw new DiskException(ProblemKind.TooLargeForDrive, 0, shown);
                string folder = FolderFor(one.Parts.AsSpan(0, one.Parts.Length - 1)), path = Paths.Join(folder, FreeIn(folder, one.Parts[^1], false));
                if (one.IsLink && !OperatingSystem.IsWindows()) { links.Add((path, one)); continue; }
                using (var part = _disk.Create(path, null, plain: true))
                {
                    if (!Unpack(one.Source, block, (at, data) => part.Write(at, data.Span), 4)) throw new DiskException(ProblemKind.Damaged, 0, shown);
                    part.Keep();
                }
                any = true;
                if (origin != null) _disk.MarkOrigin(path, origin);
                try
                {
                    // Only "may be run"; who may read it is for this computer to say.
                    if (!OperatingSystem.IsWindows() && (one.Mode & 0x49) != 0) File.SetUnixFileMode(path, File.GetUnixFileMode(path) | (UnixFileMode)(one.Mode & 0x49));
                    File.SetLastWriteTimeUtc(Paths.Raw(path), one.ModifiedUtc);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
            catch (InvalidDataException e) { Trouble(new DiskException(ProblemKind.Damaged, 0, shown, e.Message)); }
            catch (DiskException e) when (e.Kind != ProblemKind.NoSpace) { Trouble(e); }
            finally { job.Progress(1, 0); }

            void Trouble(DiskException e)
            {
                Fail(e, shown, null);
                Credit(Math.Max(0, one.Source.Length - (_worked - before) / 4), 4);
            }
        }
        // Links last, so that nothing is ever written through one.
        foreach (var (path, one) in links)
        {
            string shown = Inside(archive, one.Source.FullName);
            try
            {
                using var from = one.Source.Open();
                using var text = new MemoryStream();
                from.CopyTo(text);
                string to = Encoding.UTF8.GetString(text.ToArray());
                if (!StaysInside(one.Parts.Length - 1, to)) throw new DiskException(ProblemKind.NameNotAllowed, 0, shown);
                if (_disk.MakeLink(to, path, false)) any = true;
            }
            catch (InvalidDataException e) { Fail(new DiskException(ProblemKind.Damaged, 0, shown, e.Message), shown, null); }
            catch (DiskException e) { Fail(e, shown, null); }
        }
        foreach (var (path, when) in dates.OrderByDescending(d => d.Path.Length))
            try { Directory.SetLastWriteTimeUtc(Paths.Raw(path), when); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return any;
    }

    /// <summary>A link in an archive may lead to its neighbors, and nowhere else.</summary>
    /// <param name="depth">How many folders of the archive it lies in.</param>
    private static bool StaysInside(int depth, string to)
    {
        if (to.Length is 0 or > 4096 || to[0] == '/' || to.Contains('\0')) return false;
        foreach (string part in to.Split('/'))
            if (part == "..") { if (--depth < 0) return false; } else if (part is not ("" or ".")) depth++;
        return true;
    }
}
