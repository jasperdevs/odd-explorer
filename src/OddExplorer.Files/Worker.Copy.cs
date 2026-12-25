namespace OddExplorer.Files;

internal sealed partial class Worker
{
    // Many small files are written side by side and share one wait for the disk. Large ones go alone, with reading ahead.
    private const int BatchFiles = 1024, StraightFiles = 512, Block = 1 << 20;
    private const long BatchBytes = 64 << 20, StraightBytes = 64 << 20, Large = 4 << 20, Slow = 64 << 20;
    private static readonly int SideBySide = Math.Clamp(Environment.ProcessorCount, 2, 8);

    /// <summary>A folder that this job makes, with everything in it: one action for Undo.</summary>
    private sealed class Tree(string from, string to)
    {
        public readonly string From = from, To = to;
        public Digest Digest;
        public bool Recorded;
        public string Relative(string path) => path.Length == To.Length ? "" : path[(To.Length + 1)..].Replace(Paths.Separator, '/');
    }

    private sealed class FileCopy(string source, Entry entry, string folder, string name, Info? old, Tree? tree, Item again)
    {
        public readonly string Source = source;
        public readonly Entry Entry = entry;
        public readonly string Folder = folder;
        public string Name = name;
        public string Target => Paths.Join(Folder, Name);
        public Info? Old = old;                  // what it replaces, as it was when somebody agreed
        public readonly Tree? Tree = tree;
        public readonly Item Again = again;
        public string PartPath = "";
        public int PartNumber;
        public Part? Part;
        public Info Before;                      // the original, when it was read
        public Info? After;
        public long Read, Counted;
        public long Loose, MostLoose = 64 << 20; // see WriteOutNowAndThen
        public ulong Hash;
        public IReadOnlyList<(long Offset, long Length)>? Data;
        public string? Lost;
        public IOException? Error;
        public bool LeftOut;
        public bool Straight;                    // it has its name, and the rest is done behind the job
        public bool Checks;
    }

    private sealed record Arrival(string Source, Info Before, string Target, Info After, Item Again);

    private readonly Crew _crew = new(SideBySide);
    private readonly List<FileCopy> _batch = [];
    private long _batchBytes;
    private readonly List<Action> _afterBatch = [];
    private readonly List<Tree> _trees = [];
    private readonly HashSet<ulong> _made = [], _batchTargets = [];
    private readonly List<Arrival> _arrived = [];
    private readonly List<(string Path, Item Again, bool InTree)> _emptied = [];
    private readonly HashSet<string> _touched = [];
    private readonly HashSet<(string, string)> _provenApart = [];
    private readonly Dictionary<string, DriveFacts> _facts = [];
    private IEnumerable<Item> _rest = [];
    private readonly Dictionary<Item, string> _names = [];
    /// <summary>What is still to do when the job ends early, under the names that were chosen.</summary>
    public List<Item> Rest => [.. _rest.Select(i => _names.TryGetValue(i, out string? name) ? i with { Name = name } : i)];
    private Choice? _forFiles, _forFolders;
    private bool _skipNoSpace, _mayDownload, _skipOnline, _move;
    private int _fileConflicts = -1, _folderConflicts;

    private DriveFacts Facts(string folder) => _facts.TryGetValue(folder, out var facts) ? facts : _facts[folder] = _disk.Facts(folder);
    private static ulong Key(string path) => ContentHash.Of(Paths.Fold(path));

    private void CopyOrMove(IReadOnlyList<Item> work, bool move)
    {
        _move = move;
        // Undo comes here several times. An old file may be back by then under a name that was emptied before, and must not be taken for the original.
        _arrived.Clear(); _touched.Clear(); _trees.Clear(); _made.Clear(); _folderConflicts = 0; _fileConflicts = -1;
        var items = move || TakesOver ? TopOnly(work) : [.. work.Distinct()];
        job.Items = items.Count;
        if (items.Count == 0) return;
        _forFiles = job.Options.IfExists is Choice.Merge or Choice.Continue or Choice.Cancel ? null : job.Options.IfExists;
        _forFolders = job.Options.IfExists switch { null => null, Choice.KeepBoth => Choice.KeepBoth, _ => Choice.Merge };
        // Undo puts things back where they were. What stands there under the same name is usually the rest of the same folder.
        if (job.Step != null) _forFolders = Choice.Merge;
        RememberDrives(Paths.Parent(items[0].Source), items[0].ToFolder);
        job.SetState(JobState.Running);
        _rest = items;
        if (TakesOver) SettleStaged(items);

        // What stays on its drive is only renamed, and does not wait for anything.
        var slow = new List<(Item Item, Info Info)>();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            _rest = slow.Select(s => s.Item).Concat(items.Skip(i));
            job.Check();
            job.CurrentPath = item.Source;
            try
            {
                if (Paths.IsRoot(item.Source) && move) throw new DiskException(ProblemKind.NoAccess, 0, item.Source);
                var info = _disk.Need(item.Source);
                var folder = _disk.LookThrough(item.ToFolder!) ?? throw new DiskException(ProblemKind.Gone, 0, item.ToFolder!);
                if (!folder.Entry.IsFolder) throw new DiskException(ProblemKind.KindDiffers, 0, item.ToFolder!);
                if (info.Entry.IsRealFolder && IsInto(info, item.Source, item.ToFolder!)) throw new DiskException(ProblemKind.IntoItself, 0, item.Source);
                if (!move && !TakesOver || info.Volume != folder.Volume || info.Volume == 0) { slow.Add((item, info)); continue; }
                MoveInside(item.Source, info, item.ToFolder!, item.Name ?? Paths.Name(item.Source), item, slow, true);
            }
            catch (IOException e) { Fail(e, item.Source, item); }
        }
        _rest = slow.Select(s => s.Item);
        if (slow.Count > 0) CopyAll(slow);
        // Folders that an earlier job had to leave because something was still in them.
        foreach (string left in job.EmptyFolders)
            try { if (_disk.Look(left) is { Entry.IsRealFolder: true }) RemoveEmptied(left); } catch (DiskException) { }
        _rest = [];
    }

    /// <summary>Whoever wrote them did not wait for the disk. Without that the power could fail after a file has its name and before it has its content.</summary>
    private void SettleStaged(List<Item> items)
    {
        var files = new List<string>();
        void Add(string path, Entry entry)
        {
            if (entry.IsRealFolder) _disk.List(path, child => Add(Paths.Join(path, child.Name), child), job.Token);
            else if (!entry.IsLink) files.Add(path);
        }
        foreach (var item in items) try { if (_disk.Look(item.Source) is { } info) Add(item.Source, info.Entry); } catch (DiskException) { }   // said when it is its turn
        _crew.Each(files, path =>
        {
            job.Check();
            try { using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1); file.Flush(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // it may not be written to: then the system does it in its own time
        });
    }

    /// <summary>Whether a folder would go into itself: by identity, so that links, capitals and drive letters cannot hide it.</summary>
    private bool IsInto(Info source, string path, string toFolder)
    {
        if (Paths.IsInside(toFolder, path) && (_disk.LookThrough(path) is not { } same || same.IsSameFile(source) || same.Id == 0) && Facts(toFolder).CapitalsCount == false) return true;
        for (string? at = toFolder; at != null; at = Paths.Parent(at))
        {
            if (at == path) return true;
            try { if (_disk.LookThrough(at) is { } info && info.IsSameFile(source)) return true; } catch (DiskException) { }
        }
        // The folders above a link are not those above the place it leads to.
        return RealPath(toFolder) is { } real && real != toFolder && IsInto(source, path, real);
    }

    private string? RealPath(string folder)
    {
        for (string? at = folder; at != null; at = Paths.Parent(at))
        {
            try
            {
                if (_disk.Look(at) is not { Entry.IsLink: true } || _disk.LinkText(at) is not { } text) continue;
                string target = Paths.RootLength(text) > 0 ? text : Paths.Join(Paths.Parent(at)!, text);
                return Paths.Full(at.Length == folder.Length ? target : Paths.Join(target, folder[(at.Length + (at[^1] == Paths.Separator ? 0 : 1))..]));
            }
            catch (Exception e) when (e is DiskException or ArgumentException) { return null; }
        }
        return null;
    }

    // ---- When the name is taken ----

    private enum Way { Go, Leave, Merge, Replace, Arrived, SamePlace }
    private readonly record struct Decision(Way Way, string Name, Info? Old = null);

    /// <summary>One place, also when the two paths are written differently. Two hard links of a file are two places.</summary>
    private bool IsSamePlace(string a, string b, Info there)
    {
        if (a == b) return true;
        if (Paths.Fold(Paths.Name(a)) != Paths.Fold(Paths.Name(b)) || !_disk.Need(a).IsSameFile(there)) return false;
        return Paths.Parent(a) is { } x && Paths.Parent(b) is { } y && _disk.LookThrough(x) is { } one && _disk.LookThrough(y) is { } other && one.IsSameFile(other);
    }

    private Decision Resolve(string source, Entry entry, string folder, string name)
    {
        while (true)
        {
            job.Check();
            string target = Paths.Join(folder, name);
            if (_disk.Look(target) is not { } there) return new(Way.Go, name);
            if (IsSamePlace(source, target, there))
            {
                if (_move) return new(Way.SamePlace, name);
                name = Names.Free(_disk, folder, name, entry.IsFolder, null);
                continue;
            }
            // A name that this job itself has just given: two files that differ only in capitals, on a drive that does not see that. Never decided silently.
            bool ours = _made.Contains(Key(target));
            Choice? choice;
            bool folders = entry.IsRealFolder && there.Entry.IsRealFolder;
            if (folders)
            {
                if (!ours && WasAccepted(target)) return new(Way.Merge, name);
                choice = ours && _forFolders == Choice.Merge ? null : _forFolders;
            }
            else
            {
                if (job.SameIsArrived && (job.Step != null || job.Arrived.Contains(target) || IsInNewFolder(target)) && !there.IsSameFile(_disk.Need(source)) && Same(source, entry, target, there.Entry, true) == true) return new(Way.Arrived, name, there);
                bool differ = entry.IsRealFolder || there.Entry.IsRealFolder;
                choice = (ours || differ) && _forFiles is Choice.Replace or Choice.ReplaceOlder ? null : _forFiles;
            }
            string? newName = null;
            CountConflicts();
            if (folders) _folderConflicts--; else _fileConflicts--;
            if (choice == null)
            {
                var reply = job.Ask(new Question(folders ? QuestionKind.FolderExists : QuestionKind.Exists, entry, source, there.Entry, target,
                    folders ? null : Same(source, entry, target, there.Entry), Math.Max(0, folders ? _folderConflicts : _fileConflicts))
                    { IsOurs = ours || IsOurs(target), KindsDiffer = KindsDiffer(entry, there.Entry) });
                choice = reply.Choice;
                newName = reply.NewName;
                if (reply.ForAll) { if (folders) _forFolders = choice; else _forFiles = choice; }
            }
            switch (choice)
            {
                case Choice.Merge when folders:
                    Folders[target] = false;
                    journal.Folder(source, target, false, false);
                    return new(Way.Merge, name, there);
                case Choice.Replace:
                    return new(Way.Replace, name, there);
                case Choice.ReplaceOlder when !folders:
                    // Two seconds: as exact as a stick with FAT keeps its dates.
                    if (there.Modified < entry.ModifiedTicksUtc - 2 * TimeSpan.TicksPerSecond) return new(Way.Replace, name, there);
                    return new(Way.Leave, name);
                case Choice.KeepBoth:
                    name = newName != null && NameTrouble(folder, newName) == null ? newName : Names.Free(_disk, folder, name, entry.IsFolder, null);
                    continue;
                default:
                    return new(Way.Leave, name);
            }
        }
    }

    /// <summary>For the person who is asked: also what an earlier run of this job has brought, or the same Undo a moment ago.</summary>
    private bool IsOurs(string target) => job.Arrived.Contains(target)
        || job.Step != null && Actions.Any(a => a.What is Did.Restored or Did.Moved or Did.Renamed or Did.Carried && a.Other is { } other && Paths.Fold(other) == Paths.Fold(target));

    private static bool KindsDiffer(Entry entry, Entry there) => entry.IsFolder != there.IsFolder || there.IsFolder && (there.IsLink || entry.IsLink);

    /// <summary>An earlier run of this job made the folder, or was allowed to merge into it.</summary>
    private bool WasAccepted(string target)
    {
        if (job.Accepted.Count == 0) return false;
        return job.Accepted.ContainsKey(target) || IsInNewFolder(target);
    }

    private bool IsInNewFolder(string target)
    {
        if (job.Accepted.Count == 0) return false;
        for (string? up = Paths.Parent(target); up != null; up = Paths.Parent(up)) if (job.Accepted.TryGetValue(up, out bool isNew) && isNew) return true;
        return false;
    }

    /// <summary>null: too large to compare while somebody waits, or online only.</summary>
    private bool? Same(string a, Entry one, string b, Entry other, bool anySize = false)
    {
        if (one.IsLink || other.IsLink) return one.IsLink && other.IsLink && _disk.LinkText(a) is { } text && text == _disk.LinkText(b);
        if (one.IsFolder || other.IsFolder || one.Size != other.Size) return false;
        if (((one.Flags | other.Flags) & EntryFlags.OnlineOnly) != 0 || !anySize && one.Size > 64 << 20) return null;
        try
        {
            using var x = _disk.Open(a); using var y = _disk.Open(b);
            byte[] left = new byte[Block], right = new byte[Block];
            for (long at = 0; ;)
            {
                job.Check();
                int n = Fill(x, at, left), m = Fill(y, at, right);
                if (n != m || !left.AsSpan(0, n).SequenceEqual(right.AsSpan(0, m))) return false;
                if (n < Block) return true;
                at += n;
            }
        }
        catch (DiskException) { return anySize ? false : null; }
    }

    private static int Fill(Source source, long at, Span<byte> buffer)
    {
        int count = 0;
        for (int read; count < buffer.Length && (read = source.Read(at + count, buffer[count..])) > 0;) count += read;
        return count;
    }

    /// <summary>How many more questions like the first one would come, for "do this for all". Looks at names only, and not for long.</summary>
    private void CountConflicts()
    {
        if (_fileConflicts >= 0) return;
        _fileConflicts = 0;
        long began = Environment.TickCount64;
        var pairs = new Stack<(string From, string To)>();
        void Meet(string from, Entry entry, string to)
        {
            if (_disk.Get(to) is not { } there || from == to) return;
            if (entry.IsRealFolder && there.IsRealFolder) { _folderConflicts++; pairs.Push((from, to)); } else _fileConflicts++;
        }
        try
        {
            foreach (var item in _tops ?? [.. _rest])
                if (TryLook(item.Source) is { } info) Meet(item.Source, info.Entry, Paths.Join(item.ToFolder!, item.Name ?? Paths.Name(item.Source)));
            while (pairs.TryPop(out var pair) && Environment.TickCount64 - began < 1500)
                _disk.List(pair.From, e => { if (Environment.TickCount64 - began < 1500) Meet(Paths.Join(pair.From, e.Name), e, Paths.Join(pair.To, e.Name)); });
        }
        catch (DiskException) { }
    }

    // ---- Moving inside a drive ----

    private void MoveInside(string source, Info info, string folder, string name, Item again, List<(Item, Info)> slow, bool top)
    {
        while (true)
        {
            var way = Resolve(source, info.Entry, folder, name);
            string target = Paths.Join(folder, way.Name);
            switch (way.Way)
            {
                case Way.Leave: job.Progress(1, 0); return;
                case Way.SamePlace: job.Progress(1, 0); if (top) Came(source, source, info.Entry); return;
                case Way.Merge: MergeInside(source, target, again, slow, top); return;
                case Way.Arrived when TakesOver:
                    if (top) Came(source, target, info.Entry);
                    job.Progress(1, 0);
                    return;
                case Way.Arrived:
                    // Two files with the same content, one of them too many: the original goes, as at the end of any move.
                    if (!info.Entry.IsLink && _disk.Extras(source) != _disk.Extras(target)) throw new DiskException(ProblemKind.LostParts, 0, source);
                    RemoveOriginal(new Arrival(source, info, target, _disk.Need(target), again));
                    Record(new Done(Did.Carried, source, target));
                    job.Progress(1, 0);
                    return;
            }
            Away? away = null;
            if (way.Way == Way.Replace && (away = PutAway(target, way.Old!.Value)) == null) continue;   // it changed since the question: ask again
            Renaming result;
            try
            {
                journal.AboutToMove(source, target, false);
                result = _disk.Rename(source, target);
            }
            catch (DiskException) { if (away != null) BringBack(away.Value); throw; }
            if (result != Renaming.Done && away != null) BringBack(away.Value);
            if (result == Renaming.Exists) continue;
            if (result == Renaming.OtherDrive) { slow.Add((again.Source == source ? again with { Name = way.Name } : new Item(source, folder, way.Name), info)); return; }
            if (away != null) Settle(away.Value);
            if (TakesOver)
            {
                // It is there, also when it cannot be read right now. Undo leaves it alone then.
                Digest digest = default;
                try { digest = Digest.Of(_disk, target) ?? default; } catch (DiskException) { }
                Record(new Done(Did.Made, target, null, digest, From: _staged?.Archive ?? source));
            }
            else Record(new Done(Did.Moved, source, target));
            _made.Add(Key(target));
            if (top) Came(source, target, info.Entry);
            job.Progress(1, 0);
            return;
        }
    }

    private void MergeInside(string source, string target, Item again, List<(Item, Info)> slow, bool top)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new DiskException(ProblemKind.TooLong, 0, source);
        var self = _disk.Need(source).Entry;
        if (!self.IsRealFolder) throw new DiskException(ProblemKind.Changed, 0, source);
        var list = new List<Entry>();
        _disk.List(source, list.Add, job.Token);
        job.Items += list.Count;
        int before = slow.Count;
        foreach (var child in list)
        {
            string path = Paths.Join(source, child.Name);
            job.CurrentPath = path;
            var retry = new Item(path, target);
            try { MoveInside(path, _disk.Need(path), target, child.Name, retry, slow, false); }
            catch (IOException e) { Fail(e, path, retry); }
        }
        if (TakesOver) RemoveEmptied(source, false);   // nobody misses it
        else if (slow.Count > before) _emptied.Add((source, again, false));   // something inside is on another drive: later
        else if (!RemoveEmptied(source)) Leftover.Add(source);
        if (top) Came(source, target, self);
        job.Progress(1, 0);
    }

    /// <summary>Source folders that are not empty yet.</summary>
    public List<string> Leftover { get; } = [];

    // ---- Copying ----

    private void CopyAll(List<(Item Item, Info Info)> items)
    {
        var drives = new HashSet<ulong>();
        foreach (var (item, info) in items) { drives.Add(info.Volume); try { drives.Add(Facts(item.ToFolder!).Id); } catch (DiskException) { } }
        jobs.WaitForDrives(job, drives);
        job.SetState(JobState.Counting);

        long bytes = 0, online = 0; Entry? firstOnline = null; string firstOnlinePath = "";
        long filesBefore = job.ItemsDone;
        job.Items = filesBefore;
        foreach (var (item, info) in items)
        {
            void See(string path, Entry e)
            {
                if (e.IsFolder || e.IsLink) return;
                if ((e.Flags & EntryFlags.OnlineOnly) != 0) { online += e.Size; if (firstOnline == null) { firstOnline = e; firstOnlinePath = path; } }
                bytes += e.Size;
            }
            job.Items++;
            See(item.Source, info.Entry);
            job.Bytes = bytes;
            if (info.Entry.IsRealFolder) Count(item.Source, (path, e) => { See(path, e); job.Bytes = bytes; });
        }
        if (firstOnline is { } first)
        {
            var reply = job.Ask(new Question(QuestionKind.OnlineOnly, first, firstOnlinePath, null, null, null, 0) { Bytes = online });
            if (reply.Choice == Choice.Continue) _mayDownload = true; else _skipOnline = true;
        }
        foreach (var group in items.GroupBy(i => i.Item.ToFolder!))
        {
            DriveFacts facts;
            try { facts = _disk.Facts(group.Key); } catch (DiskException) { continue; }   // the first file will say what is wrong
            if (facts.Clones && items.All(i => i.Info.Volume == facts.Id)) continue;       // needs next to no room
            long missing = bytes - (_skipOnline ? online : 0) - facts.Free;
            if (missing <= 0) break;
            var reply = job.Ask(new Question(QuestionKind.NoSpace, items[0].Info.Entry, items[0].Item.Source, null, group.Key, null, 0) { Bytes = missing });
            if (reply.Choice != Choice.Continue) { job.Cancel(); job.Check(); }
            break;
        }

        job.SetState(JobState.Running);
        try
        {
            int finished = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var (item, info) = items[i];
                // For Cancel and the count of conflicts. A move has finished nothing before the originals are gone.
                if (!_move && _batch.Count == 0) finished = i;
                _rest = items.Skip(finished).Select(x => x.Item);
                job.CurrentPath = item.Source;
                try { CopyEntry(item.Source, info.Entry, item.ToFolder!, item.Name ?? Paths.Name(item.Source), null, true, item, true); }
                catch (IOException e) { Fail(e, item.Source, item); }
            }
            RunBatch();
            _rest = items.Select(x => x.Item);
            if (_move) RemoveOriginals();
        }
        finally
        {
            foreach (var file in _batch) file.Part?.Dispose();
            _batch.Clear();
            TakeEmptyBack();
            // After Cancel too: what is there now is what Undo has to take back.
            foreach (var tree in _trees) RecordTree(tree);
            foreach (var (path, _, _) in _emptied) Leftover.Add(path);
        }
    }

    /// <summary>New folders whose content is still to come. One that is empty at its source is not among them.</summary>
    private readonly List<(string Target, Tree Tree)> _begun = [];

    /// <summary>Canceled: a folder that this job has made and that nothing came into goes again. Only an empty one can, so nobody loses anything.</summary>
    private void TakeEmptyBack()
    {
        for (int i = _begun.Count - 1; i >= 0; i--)   // the deepest first
        {
            var (target, tree) = _begun[i];
            try { if (!_disk.DeleteEmptyFolder(target)) continue; } catch (DiskException) { continue; }
            _made.Remove(Key(target));
            tree.Digest.Take(tree.Relative(target), new Entry(Paths.Name(target), -1, 0, 0, EntryFlags.Folder));
            if (tree.To != target) continue;
            _trees.Remove(tree);
            Folders.Remove(target);
            job.TakeResult(target);
        }
        _begun.Clear();
    }

    private void RecordTree(Tree tree)
    {
        if (tree.Recorded) return;
        tree.Recorded = true;
        Record(_move ? new Done(Did.Carried, tree.From, tree.To, tree.Digest) : new Done(Did.Made, tree.To, null, tree.Digest, From: tree.From));
    }

    private void Count(string folder, Action<string, Entry> see)
    {
        var folders = new Stack<string>();
        folders.Push(folder);
        while (folders.TryPop(out string? at))
        {
            job.Check();
            try
            {
                _disk.List(at, e =>
                {
                    job.Items++;
                    string path = Paths.Join(at, e.Name);
                    see(path, e);
                    if (e.IsRealFolder) folders.Push(path);
                }, job.Token);
            }
            catch (DiskException) { }   // reported when it is its turn
        }
        job.Progress(0, 0);
    }

    private void Count(string folder, Action<Entry> see) => Count(folder, (_, e) => see(e));

    private void CopyEntry(string source, Entry entry, string folder, string name, Tree? tree, bool mayBeTaken, Item again, bool top)
    {
        job.Check();
        if ((entry.Flags & EntryFlags.Unreadable) != 0) throw new DiskException(ProblemKind.NoAccess, 0, source);
        var way = new Decision(Way.Go, name);
        if (mayBeTaken)
        {
            // Two things of this job can want one name. The first must really be there before anything is decided about the second:
            // "replace all" was said about the old files, not about the one that has just come.
            if (_batchTargets.Contains(Key(Paths.Join(folder, name)))) RunBatch();
            while (_batchTargets.Contains(Key(Paths.Join(folder, (way = Resolve(source, entry, folder, name)).Name)))) RunBatch();
        }
        name = way.Name;
        string target = Paths.Join(folder, name);
        switch (way.Way)
        {
            case Way.Leave: LeaveOut(source, entry); return;
            case Way.SamePlace: LeaveOut(source, entry); if (top) Came(source, target, entry); return;
            case Way.Arrived:
                // The content is there. When a move left the original because of something else that belongs to it, it goes on staying.
                if (_move && !entry.IsLink && _disk.Extras(source) != _disk.Extras(target)) throw new DiskException(ProblemKind.LostParts, 0, source);
                if (_move) _arrived.Add(new Arrival(source, _disk.Need(source), target, _disk.Need(target), again));
                if (_move && tree == null && !job.Before.Any(d => d.What == Did.Carried && d.Path == source && d.Other == target)) Record(new Done(Did.Carried, source, target));
                if (top) Came(source, target, entry);
                job.Progress(1, Math.Max(0, entry.Size));
                return;
        }
        if (top) { Came(source, target, entry); _names[again] = name; }
        if (entry.IsRealFolder) CopyFolder(source, entry, folder, name, way, tree, again with { Name = name });
        else if (entry.IsLink) CopyLink(source, entry, target, way, tree, again);
        else AddFile(new FileCopy(source, entry, folder, name, way.Old, tree, again));
    }

    /// <summary>Counts something as done that is not copied, with all that is in it.</summary>
    private void LeaveOut(string source, Entry entry)
    {
        long items = 1, bytes = Math.Max(0, entry.Size);
        if (entry.IsRealFolder)
        {
            long all = job.Items;
            Count(source, e => { items++; if (!e.IsLink) bytes += Math.Max(0, e.Size); });
            job.Items = all;
        }
        job.Progress(items, entry.IsLink ? 0 : bytes);
    }

    private void CopyLink(string source, Entry entry, string target, Decision way, Tree? tree, Item again)
    {
        Away? away = null;
        if (way.Way == Way.Replace && (away = PutAway(target, way.Old!.Value)) == null) throw new DiskException(ProblemKind.Changed, 0, target);
        bool made;
        try { made = _disk.CopyLink(source, target); }
        catch (DiskException) { if (away != null) BringBack(away.Value); throw; }
        if (!made) { if (away != null) BringBack(away.Value); throw new DiskException(ProblemKind.Exists, 0, target); }
        if (away != null) Settle(away.Value);
        MadeOne(source, target, _disk.Need(target).Entry, tree);
        if (_move) { _touched.Add(Paths.Parent(target)!); _arrived.Add(new Arrival(source, _disk.Need(source), target, _disk.Need(target), again)); }
        job.Progress(1, 0);
    }

    private void MadeOne(string source, string target, Entry after, Tree? tree)
    {
        _made.Add(Key(target));
        if (tree != null) { tree.Digest.Add(tree.Relative(target), after); return; }
        var digest = new Digest();
        digest.Add("", after);
        Record(_move ? new Done(Did.Carried, source, target, digest) : new Done(Did.Made, target, null, digest, From: source));
    }

    private void CopyFolder(string source, Entry entry, string folder, string name, Decision way, Tree? tree, Item again)
    {
        string target = Paths.Join(folder, name);
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new DiskException(ProblemKind.TooLong, 0, source);
        if (!_disk.Need(source).Entry.IsRealFolder) throw new DiskException(ProblemKind.Changed, 0, source);
        // First the list: a folder that cannot be read does not leave an empty one behind.
        var list = new List<Entry>();
        _disk.List(source, e => { if (!Parts.IsLive(e.Name)) list.Add(e); }, job.Token);

        bool isNew = way.Way != Way.Merge;
        Tree? own = null;
        if (isNew)
        {
            if (way.Way == Way.Replace)
            {
                if (!_trash.Works(target)) throw new DiskException(ProblemKind.CannotTrash, 0, target);
                RunBatch();
                if (PutAway(target, way.Old!.Value) == null) throw new DiskException(ProblemKind.Changed, 0, target);
            }
            journal.Folder(source, target, true, tree == null);
            if (!_disk.MakeFolder(target)) throw new DiskException(ProblemKind.Exists, 0, target);
            _made.Add(Key(target));
            if (list.Count > 0) _begun.Add((target, tree ?? (own = new Tree(source, target))));
            if (tree == null) Folders[target] = true;
            if (tree == null) _trees.Add(own = tree = own ?? new Tree(source, target));
            tree.Digest.Add(tree.Relative(target), new Entry(name, -1, 0, 0, EntryFlags.Folder));
        }
        else if (tree == null && _unfinished.Remove(target, out var begun))
        {
            journal.Folder(source, target, true, true);
            Actions.Remove(begun);
            _trees.Add(own = tree = new Tree(source, target) { Digest = begun.Digest });
        }
        if (_move) _touched.Add(folder);

        // A new folder is empty, so names can only meet when the drive takes two of them for one.
        var names = isNew && !Facts(target).CapitalsCount ? new HashSet<string>(list.Count, StringComparer.OrdinalIgnoreCase) : null;
        // Files first: then one batch holds neighbors, and the folder is finished early.
        foreach (var child in list.OrderBy(e => e.IsRealFolder))
        {
            string path = Paths.Join(source, child.Name);
            var retry = new Item(path, target);
            bool taken = !isNew || names?.Add(child.Name) == false;
            if (taken && isNew) RunBatch();   // so that the first of the two is really there
            try { CopyEntry(path, child, target, child.Name, tree, taken, retry, false); }
            catch (IOException e) { Fail(e, path, retry); }
        }
        // The dates of the folder last: every file that comes in changes them.
        _afterBatch.Add(() =>
        {
            string? lost = null;
            try { if (isNew) lost = _disk.CopyFolderLook(source, target); } catch (DiskException e) { lost = e.Kind.ToString(); if (e.Kind == ProblemKind.DriveGone) Fail(e, source, again); }
            if (lost != null && lost != nameof(ProblemKind.Gone)) job.Add(new Problem(source, ProblemKind.LostParts, null, lost) { IsNote = true });
            _begun.RemoveAll(b => b.Target == target);
            if (own != null) RecordTree(own);
            if (_move) _emptied.Add((source, again, tree != null));
            job.Progress(1, 0);
        });
        if (_batch.Count == 0) RunBatch();
    }

    private void AddFile(FileCopy file)
    {
        if ((file.Entry.Flags & EntryFlags.OnlineOnly) != 0 && !_mayDownload)
        {
            if (!_skipOnline) throw new DiskException(ProblemKind.OnlineOnly, 0, file.Source);
            LeaveOut(file.Source, file.Entry);
            return;
        }
        if (file.Entry.Size > Facts(file.Folder).LargestFile) throw new DiskException(ProblemKind.TooLargeForDrive, 0, file.Source);
        bool large = file.Entry.Size >= Large;
        if (large) RunBatch();
        _batch.Add(file);
        _batchTargets.Add(Key(file.Target));
        _batchBytes += file.Entry.Size;
        if (large || _batch.Count >= (_move ? BatchFiles : StraightFiles) || _batchBytes >= (_move ? BatchBytes : StraightBytes)) RunBatch();
    }

    private void RunBatch()
    {
        if (_batch.Count > 0)
        {
            var files = _batch.ToList();
            _batch.Clear();
            _batchTargets.Clear();
            _batchBytes = 0;
            CopyFiles(files);
        }
        var after = _afterBatch.ToList();
        _afterBatch.Clear();
        foreach (var action in after) action();
    }

    private void SideBy(List<FileCopy> files, Action<FileCopy> work)
    {
        void One(FileCopy file)
        {
            try { work(file); }
            catch (IOException e) { file.Error = e; file.Part?.Dispose(); file.Part = null; }
        }
        if (files.Count == 1) { One(files[0]); return; }
        _crew.Each(files, One);
    }

    /// <summary>
    /// The original stays and nothing makes room for the copy: it gets its name as soon as it is written. The disk is waited for behind the job, and there it is
    /// checked too (Behind). When the power goes away before that, Recovery finds what is not whole and copies it again.
    /// </summary>
    private bool GoesStraight(FileCopy file) => !_move && file.Old == null;

    /// <summary>What goes on behind this job. null: nothing.</summary>
    public Late? Late => _isLate ? _late : null;
    private readonly Late _late = new(job, journal);
    private bool _isLate;

    private void Remember(List<FileCopy> files)
    {
        var fresh = new List<Fresh>();
        foreach (var file in files)
            if (file.Straight && file.After is { } after) fresh.Add(new Fresh(file.Source, file.Target, after, file.Read, file.Hash, file.Data, file.Checks, file.Again) { Part = file.PartNumber, Original = file.Before, Drive = Facts(file.Folder).Id });
        journal.Named(fresh.Select(f => (f.Part, _disk.Mark(f.After), f.Original)));
        _isLate |= fresh.Count > 0;
        jobs.Behind.Keep(_late, fresh);
    }

    /// <summary>
    /// Copies some files completely. Those of an ordinary copy: see GoesStraight. The others: all are written, all are on the disk, all are checked,
    /// and only then does each get its name.
    /// </summary>
    private void CopyFiles(List<FileCopy> files)
    {
        try
        {
            _batchIsLarge = files.Count == 1;
            jobs.Behind.TakeInHand(_late, [.. files.Where(GoesStraight).Select(f => (f.Source, f.Target))]);
            foreach (var file in files)
            {
                file.PartPath = Paths.Join(file.Folder, Parts.Name(file.Name, journal.Token, ++_number, Parts.PartEnd));
                file.PartNumber = journal.Part(file.PartPath, file.Source, file.Target, file.Old != null, GoesStraight(file) ? file.Entry : null);
            }
            journal.Flush();
            job.CurrentPath = files[^1].Source;
            Write(files);
            // A full disk is no reason to lose the files that did fit.
            foreach (var file in files.Where(f => f.Error is DiskException { Kind: ProblemKind.NoSpace }).ToList()) TryWithMoreRoom(file);

            foreach (var file in files) if (file.Straight) _made.Add(Key(file.Target));
            var good = files.Where(f => f.Part != null).ToList();
            SideBy([.. good.Where(f => f.Old == null)], f => f.Part!.Place(f.Target));   // a name that is taken by now: see below
            // Closed at once: a question can stay open for long, and what has its name should be usable meanwhile.
            SideBy([.. good.Where(f => f.Part?.Placed == true)], f => f.Part!.Dispose());
            foreach (var file in good) if (file.Part?.Placed == true) _made.Add(Key(file.Target));
            foreach (var file in good.Where(f => f.Part != null && !f.Part.Placed))
                try { PlaceCarefully(file); if (file.Part!.Placed) { file.Part.Dispose(); _made.Add(Key(file.Target)); } }
                catch (IOException e) { file.Error = e; }
            SideBy(good, f => f.Part?.Dispose());   // from here on it is an ordinary file
            SideBy([.. good.Where(f => f.Part?.Placed == true)], f => f.After = _disk.Need(f.Target));
        }
        finally
        {
            foreach (var file in files) file.Part?.Dispose();
            // Also after Cancel. First all that is there now, because a problem can end the job, and Undo has to know of them.
            foreach (var file in files) if (file.After is { } made) MadeOne(file.Source, file.Target, made.Entry, file.Tree);
            Remember(files);
        }
        foreach (var file in files)
        {
            job.Progress(1, file.LeftOut || file.After != null || file.Error != null ? Math.Max(0, file.Entry.Size) - file.Counted : 0);
            if (file.After is { } after && file.Error == null)
            {
                if (after.Size != file.Read) { Fail(new DiskException(ProblemKind.Changed, 0, file.Target), file.Source, file.Again); continue; }
                if (file.Lost != null) job.Add(new Problem(file.Source, ProblemKind.LostParts, null, file.Lost) { IsNote = !_move });   // in a move the original stays
                if (_move) { _touched.Add(file.Folder); if (file.Lost == null) _arrived.Add(new Arrival(file.Source, file.Before, file.Target, after, file.Again)); }
            }
            else if (file.Error is not (null or SkippedException)) Fail(file.Error, file.Source, file.Again);
        }
    }

    /// <summary>Everything up to the moment before the name: written, settled on the disk, checked.</summary>
    private void Write(List<FileCopy> files)
    {
        SideBy(files, CopyContent);
        var written = files.Where(f => f.Part != null).ToList();
        if (written.Count == 0) return;
        bool isLarge = written is [{ Entry.Size: >= Slow }];
        if (isLarge) job.SetState(JobState.Finishing);
        Settle(written);
        if (isLarge) job.SetState(JobState.Running);
        var toCheck = written.Where(f => f.Part != null && MustCheck(f)).ToList();
        if (toCheck.Count == 0) return;
        bool slow = files.Count == 1 && files[0].Entry.Size > Slow;
        if (slow) job.SetState(JobState.Checking);
        SideBy(toCheck, CheckContent);
        // What did not arrive as it was sent gets one more chance: a cable that is not quite in, a bad block.
        var again = toCheck.Where(f => f.Error is DiskException { Kind: ProblemKind.CheckFailed }).ToList();
        if (again.Count > 0)
        {
            foreach (var file in again) { file.Error = null; job.Progress(0, -file.Counted); file.Counted = 0; }
            SideBy(again, CopyContent);
            var second = again.Where(f => f.Part != null).ToList();
            if (second.Count > 0) { Settle(second); SideBy([.. second.Where(f => f.Part != null)], CheckContent); }
        }
        if (slow) job.SetState(JobState.Running);

        void Settle(List<FileCopy> all)
        {
            // Only when all are written: a disk that has to end one file before the next is begun takes eight times as long (CopySpeedTests.Ways_to_the_disk).
            foreach (var drive in all.GroupBy(f => Facts(f.Folder).Id).ToList())
            {
                bool together = drive.Count() > 1 && Facts(drive.First().Folder).SettlesTogether;
                if (drive.Count() > 1) SideBy([.. drive], f =>
                {
                    // Read-only files cannot be opened for this afterwards.
                    if (!together || OperatingSystem.IsWindows() && (f.Before.Mode & 1) != 0) { f.Part!.Flush(false); return; }
                    f.Part!.Rest();
                    _disk.FlushContent(f.PartPath, false);
                });
                var some = drive.Where(f => f.Part != null).ToList();
                if (some.Count == 0) continue;
                // One wait for all of them. When it fails nobody knows which one it was, so none counts.
                try { if (together) _disk.SettleAll(some[^1].Folder); else some[^1].Part!.Flush(true, some.Count > 1); }
                catch (DiskException e) { foreach (var file in some) { file.Error = e; file.Part!.Dispose(); file.Part = null; } }
            }
        }
    }

    private bool MustCheck(FileCopy file)
    {
        if (file.Part?.IsWhole == true) return false;
        // The originals of a move go away, so there it is no matter of taste.
        if (_move) return true;
        return job.Options.Verify && jobs.Options.Verify && file.Before.Volume != Facts(file.Folder).Id;
    }

    private void TryWithMoreRoom(FileCopy file)
    {
        while (file.Error is DiskException { Kind: ProblemKind.NoSpace } && !_skipNoSpace)
        {
            long free = 0;
            try { free = _disk.Facts(file.Folder).Free; } catch (DiskException) { }
            var reply = job.Ask(new Question(QuestionKind.NoSpace, file.Entry, file.Source, null, file.Target, null, 0) { Bytes = Math.Max(0, file.Entry.Size - free) });
            if (reply.Choice != Choice.Continue) { _skipNoSpace = reply.ForAll; return; }
            file.Error = null;
            job.Progress(0, -file.Counted);
            file.Counted = 0;
            Write([file]);
        }
    }

    // ---- One file ----

    private void CopyContent(FileCopy file)
    {
        job.Check();
        if (file.Entry.Size >= Large) job.TakeSkip();   // an old wish was for another file
        for (int attempt = 0; ; attempt++)
        {
            using var source = _disk.Open(file.Source);
            file.Before = source.Info;
            if ((source.Info.Entry.Flags & EntryFlags.OnlineOnly) != 0 && !_mayDownload) throw new DiskException(ProblemKind.OnlineOnly, 0, file.Source);
            ProveApart(file);
            var facts = Facts(file.Folder);
            Part? part = null;
            bool cloned = false;
            if (facts.Clones && source.Info.Volume == facts.Id && source.Info.Size > 0) cloned = (part = _disk.Clone(source, file.PartPath, job.Token)) != null;
            part ??= _disk.Create(file.PartPath, source);
            file.Part = part;
            try
            {
                bool check = MustCheck(file), straight = GoesStraight(file);
                if (cloned) { file.Read = source.Info.Size; file.Data = []; file.Hash = new ContentHash(0).Value; Counted(file, file.Read, 1); }
                else CopyData(file, source, part, check, check && !straight ? 2 : 1);
                // With the last byte it is not over for the system: some drives write everything when the file is closed, and a virus scanner reads it then.
                if (straight && file.Entry.Size >= Slow) job.SetState(JobState.Finishing);
                file.Lost = part.CopyLook(source);
                var now = source.Now();
                bool changed = now.Size != source.Info.Size || now.Modified != source.Info.Modified;
                if (!changed && file.Read != source.Info.Size && !(source.Info.Size == 0 && !OperatingSystem.IsWindows()))
                    throw new DiskException(ProblemKind.ReadError, 0, file.Source, $"{file.Read} of {source.Info.Size} bytes");
                if (!changed)
                {
                    if (straight)
                    {
                        // Read-only files cannot be opened for this afterwards.
                        if (OperatingSystem.IsWindows() && (file.Before.Mode & 1) != 0) part.Flush(false);
                        if (part.Place(file.Target))
                        {
                            // It has its name, so it has to get to the disk and into Undo, also when it cannot be looked at now: then this is what it must be.
                            var was = source.Info;
                            file.After = was with { Entry = was.Entry with { Size = file.Read }, Volume = facts.Id, Id = 0 };
                            (file.Straight, file.Checks) = (true, check);
                            file.Part = null;
                            part.Dispose();
                            for (int look = 1; ; look++)
                                try { file.After = _disk.Need(file.Target); return; }
                                catch (DiskException) when (look < 3) { Thread.Sleep(20 * look); }   // a drive that does not answer for a moment is no reason to trouble anybody
                        }
                    }
                    return;   // also when the name is taken by now, which is asked about when the others are done
                }
                // Somebody is writing to it. Once more from the start; a file that never rests is told, not copied half.
                part.Dispose();
                file.Part = null;
                job.Progress(0, -file.Counted);
                file.Counted = 0;
                if (attempt > 0) throw new DiskException(ProblemKind.Changed, 0, file.Source);
            }
            catch { part.Dispose(); file.Part = null; throw; }
            finally { if (file.Entry.Size >= Slow && GoesStraight(file)) job.SetState(JobState.Running); }
        }
    }

    /// <summary>
    /// Before the first file goes from one folder to another in a move: are these really two folders? A server can be reached under two names,
    /// and when it gives no file numbers only this shows it: whether the new part also appears beside the original.
    /// </summary>
    private void ProveApart(FileCopy file)
    {
        if (!_move) return;
        string from = Paths.Parent(file.Source)!;
        lock (_provenApart) if (_provenApart.Contains((from, file.Folder))) return;
        var one = _disk.LookThrough(from); var other = _disk.LookThrough(file.Folder);
        bool same;
        if (one is { } x && other is { } y && x.Id != 0 && y.Id != 0 && !Facts(file.Folder).IsNetwork && !_disk.IsNetwork(from)) same = x.IsSameFile(y);
        else
        {
            string probe = Parts.Name("probe", journal.Token, Interlocked.Increment(ref _number), Parts.PartEnd);
            using var part = _disk.Create(Paths.Join(file.Folder, probe));
            same = _disk.Look(Paths.Join(from, probe)) != null;
        }
        if (same) throw new DiskException(ProblemKind.IntoItself, 0, file.Source);
        lock (_provenApart) _provenApart.Add((from, file.Folder));
    }

    /// <summary>Counts bytes as done: half of them when they are written, the other half when they are checked.</summary>
    private void Counted(FileCopy file, long bytes, int share)
    {
        bytes /= share;
        Interlocked.Add(ref file.Counted, bytes);
        job.Progress(0, bytes);
    }

    /// <param name="share">2: half of the work is still to come, when it is read back.</param>
    private void CopyData(FileCopy file, Source source, Part part, bool check, int share)
    {
        long size = source.Info.Size;
        var ranges = file.Data = source.Data();
        var hash = new ContentHash(0);
        file.Read = 0;
        if (ranges != null)
        {
            // A file with holes: only the parts with data are read and written, the rest stays a hole.
            part.Reserve(size, true);
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(Block);
            try
            {
                long done = 0;
                foreach (var (offset, length) in ranges)
                {
                    Counted(file, offset - done, share);
                    for (long at = offset; at < offset + length;)
                    {
                        CheckLarge();
                        int read = source.Read(at, buffer.AsSpan(0, (int)Math.Min(Block, offset + length - at)));
                        if (read == 0) throw new DiskException(ProblemKind.Changed, 0, file.Source);   // it got shorter
                        if (check) hash.Add(buffer.AsSpan(0, read));
                        part.Write(at, buffer.AsSpan(0, read));
                        at += read;
                        Counted(file, read, share);
                        WriteOutNowAndThen(file, part, read);
                    }
                    done = offset + length;
                }
                Counted(file, size - done, share);
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
            file.Read = size;
            file.Hash = hash.Value;
            return;
        }
        if (size > Block)
        {
            part.Reserve(size, false);
            hash = CopyAhead(file, source, part, check, share);
        }
        else
        {
            // To the end of the file, whatever the size says: files of the Linux kernel say 0 and hold text.
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent((int)Math.Max(4096, size + 1));
            try
            {
                for (int read; (read = source.Read(file.Read, buffer)) > 0;)
                {
                    if (check) hash.Add(buffer.AsSpan(0, read));
                    part.Write(file.Read, buffer.AsSpan(0, read));
                    file.Read += read;
                    Counted(file, read, share);
                    if (file.Read > size) job.Check();
                }
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        }
        file.Hash = hash.Value;
    }

    /// <summary>
    /// A large file that has to be on the disk before it gets its name. Without this all of it would be waited for at the end: at 100 %, for many seconds, and
    /// nobody could cancel it. So the disk is waited for in portions, each about as large as it takes in a second.
    /// </summary>
    private void WriteOutNowAndThen(FileCopy file, Part part, int bytes)
    {
        if (file.Entry.Size < Slow || GoesStraight(file) || (file.Loose += bytes) < file.MostLoose) return;
        long began = Environment.TickCount64;
        part.WriteOut();
        long took = Environment.TickCount64 - began;
        file.Loose = 0;
        if (took < 300) file.MostLoose = Math.Min(file.MostLoose * 2, 1L << 30); else if (took > 1000) file.MostLoose = Math.Max(file.MostLoose / 2, 8 << 20);
    }

    /// <summary>One block is read while the one before is written.</summary>
    private ContentHash CopyAhead(FileCopy file, Source source, Part part, bool check, int share)
    {
        var hash = new ContentHash(0);
        byte[] now = System.Buffers.ArrayPool<byte>.Shared.Rent(Block), next = System.Buffers.ArrayPool<byte>.Shared.Rent(Block);
        Task<int>? ahead = null;
        try
        {
            int count = Fill(source, 0, now.AsSpan(0, Block));
            while (count > 0)
            {
                CheckLarge();
                long at = file.Read + count;
                byte[] into = next;
                ahead = count < Block ? null : _crew.Start(() => Fill(source, at, into.AsSpan(0, Block)));
                if (check) hash.Add(now.AsSpan(0, count));
                part.Write(file.Read, now.AsSpan(0, count));
                file.Read += count;
                Counted(file, count, share);
                WriteOutNowAndThen(file, part, count);
                count = ahead == null ? 0 : ahead.GetAwaiter().GetResult();
                ahead = null;
                (now, next) = (next, now);
            }
        }
        finally
        {
            // Nobody may still be reading into a buffer that is given back.
            if (ahead != null) try { ahead.Wait(); } catch (AggregateException) { }
            System.Buffers.ArrayPool<byte>.Shared.Return(now);
            System.Buffers.ArrayPool<byte>.Shared.Return(next);
        }
        return hash;
    }

    private sealed class SkippedException() : IOException("Skipped");

    private void CheckLarge()
    {
        job.Check();
        if (_batchIsLarge && job.TakeSkip()) throw new SkippedException();
    }
    private bool _batchIsLarge;

    /// <summary>Reads what is on the disk now and compares it with what was read from the original.</summary>
    private void CheckContent(FileCopy file)
    {
        using (var back = file.Part!.ReadBack())
            if (Renewal.IsWhole(back, file.Read, file.Data, file.Hash, CheckLarge, count => Counted(file, count, 2))) return;
        throw new DiskException(ProblemKind.CheckFailed, 0, file.Target);
    }

    // ---- Its name ----

    private void PlaceCarefully(FileCopy file)
    {
        while (true)
        {
            if (file.Old == null)
            {
                var way = Resolve(file.Source, file.Entry, file.Folder, file.Name);
                file.Name = way.Name;
                if (way.Way is not (Way.Go or Way.Replace)) { file.LeftOut = true; return; }
                file.Old = way.Old;
                if (file.Old == null) { if (file.Part!.Place(file.Target)) return; continue; }
            }
            // The copy is complete, on the disk and checked. Only now does the old file have to go.
            journal.Replacing(file.PartPath, file.Target);
            var away = PutAway(file.Target, file.Old.Value);
            file.Old = null;
            if (away == null) continue;   // it changed since the question: ask again
            bool placed;
            try { placed = file.Part!.Place(file.Target); }
            catch (DiskException) { BringBack(away.Value); throw; }
            if (!placed) { BringBack(away.Value); continue; }
            Settle(away.Value);
            if (file.Tree != null)
            {
                // Inside a folder that is new as a whole, the file that made room was one of this job too: Undo takes the folder, and that is all.
                file.Tree.Digest.Take(file.Tree.Relative(file.Target), away.Value.Old.Entry);
                if (Actions.Count > 0 && Actions[^1] is { What: Did.Trashed or Did.Final } last && last.Path == file.Target) { Actions.RemoveAt(Actions.Count - 1); journal.DidNot(); }
            }
            return;
        }
    }

    // ---- The end of a move to another drive ----

    private void RemoveOriginals()
    {
        job.SetState(JobState.Checking);
        // First the new names must be on the disk for certain; only then may the old files go.
        foreach (var drive in _touched.GroupBy(f => Facts(f).Id))
        {
            job.Check();
            if (Facts(drive.First()).SettlesTogether)
                try { _disk.SettleAll(drive.First()); continue; }
                catch (DiskException e) when (e.Kind is ProblemKind.NoAccess or ProblemKind.Gone) { }   // one by one then
            foreach (string folder in drive) { job.Check(); _disk.FlushFolder(folder); }
        }
        var gone = new List<Arrival>(_arrived);
        var twice = gone.GroupBy(a => Key(a.Target)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var problems = new System.Collections.Concurrent.ConcurrentQueue<(DiskException, Arrival)>();
        _crew.Each(gone, one =>
        {
            job.Check();
            try { RemoveOriginal(one, twice.Contains(Key(one.Target))); }
            catch (DiskException e) { problems.Enqueue((e, one)); }
        });
        foreach (var (error, one) in problems) Fail(error, one.Source, one.Again);
        // From the inside out. A folder with something left in it stays.
        foreach (var (path, again, inTree) in _emptied.OrderByDescending(e => e.Path.Length).ToList())
        {
            job.Check();
            try { if (!RemoveEmptied(path, !inTree)) Leftover.Add(path); }
            catch (DiskException e) { Fail(e, path, again); }
        }
        _emptied.Clear();
    }

    /// <param name="twice">Another file of this job got the same name later.</param>
    private void RemoveOriginal(Arrival one, bool twice = false)
    {
        // The copy must still be there, as it was when it was checked.
        if (_disk.Look(one.Target) is not { } there || there.Size != one.After.Size || there.Modified != one.After.Modified || there.Entry.IsLink != one.After.Entry.IsLink)
            throw new DiskException(ProblemKind.Changed, 0, one.Target);
        if (_disk.Look(one.Source) is not { } now) return;   // somebody else removed it
        if (now.IsSameFile(there)) throw new DiskException(ProblemKind.IntoItself, 0, one.Source);
        // Size and date can be the same and it is another file all the same, one that took its place. Some drives give a file a new
        // number now and then (FAT), and some give none, so the content decides.
        bool isMine = there.Id != 0 || one.After.Id != 0 ? there.IsSameFile(one.After) : !twice;
        if (!isMine && Same(one.Source, now.Entry, one.Target, there.Entry, true) != true) throw new DiskException(ProblemKind.Changed, 0, one.Target);
        var expected = one.Before;
        if (!now.IsUnchanged(expected))
        {
            // Size and date are the same, but something touched it. Byte for byte, then.
            if (now.Size != expected.Size || now.Modified != expected.Modified || Same(one.Source, now.Entry, one.Target, there.Entry, true) != true) throw new DiskException(ProblemKind.Changed, 0, one.Source);
            expected = now;
        }
        if (now.Entry.IsLink && now.Entry.IsFolder && OperatingSystem.IsWindows()) { _disk.DeleteEmptyFolder(one.Source); return; }
        _disk.DeleteFile(one.Source, expected);
    }
}

/// <summary>Memory that begins where a sector could: reading past the system's own memory needs that.</summary>
internal sealed unsafe class Aligned
{
    private static readonly System.Collections.Concurrent.ConcurrentBag<Aligned> Free = [];
    private const int Size = 1 << 20;
    private readonly void* _start = System.Runtime.InteropServices.NativeMemory.AlignedAlloc(Size, 4096);
    public Span<byte> Span => new(_start, Size);
    ~Aligned() => System.Runtime.InteropServices.NativeMemory.AlignedFree(_start);
    public static Aligned Rent(int size) => Free.TryTake(out var one) ? one : new Aligned();
    public static void Return(Aligned one) { if (Free.Count < 16) Free.Add(one); }
}
