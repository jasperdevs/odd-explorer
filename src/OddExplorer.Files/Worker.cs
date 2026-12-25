namespace OddExplorer.Files;

/// <summary>The job cannot go on at all: the drive is gone. The reason is in its problems already.</summary>
internal sealed class StoppedException : Exception;

/// <summary>Does one job, on a thread of its own. What it did is in Actions, in the order in which it happened.</summary>
internal sealed partial class Worker(FileJobs jobs, Job job, Journal journal) : IDisposable
{
    public void Dispose() => _crew.Dispose();

    private readonly Disk _disk = jobs.Options.Disk;
    private readonly ITrash _trash = jobs.Options.Trash;
    private int _number;
    public List<Done> Actions { get; } = [];
    /// <summary>For Undo: the actions of the step that were taken back.</summary>
    public HashSet<int> Undone { get; } = [];
    /// <summary>Those of them of which nothing was there any more.</summary>
    public HashSet<int> Lost { get; } = [];
    /// <summary>For Undo: the step can never be taken back, so it should not stand in the way of older ones.</summary>
    public bool StepIsDead { get; private set; }
    /// <summary>For Undo: somebody said no to a part of it. That can still be taken back later.</summary>
    private bool _refused;
    public Dictionary<string, bool> Folders { get; } = [];
    /// <summary>Something was deleted for good, or that had begun.</summary>
    public bool HasFinal { get; private set; }

    public void Run()
    {
        switch (job.Kind)
        {
            case JobKind.Copy: CopyOrMove(job.Work, false); break;
            case JobKind.Move: CopyOrMove(job.Work, true); break;
            case JobKind.Delete: Delete(job.Work, false); break;
            case JobKind.DeleteForever: Delete(job.Work, true); break;
            case JobKind.Rename: RenameAll([.. job.Work.Select(w => new Renamer(w.Source, Paths.Join(Paths.Parent(w.Source)!, w.Name!), w))]); break;
            case JobKind.New: MakeNew(job.Work[0]); break;
            case JobKind.Link: MakeLinks(); break;
            case JobKind.Restore: PutBack(); break;
            case JobKind.Compress: Compress(); break;
            case JobKind.AddToZip: AddToZip(); break;
            case JobKind.Extract: Extract(); break;
            case JobKind.Undo or JobKind.Redo: TakeBack(job.Step!); break;
        }
    }

    /// <summary>What an interrupted run had done already.</summary>
    public void Adopt(Done done)
    {
        Record(done);
        if (done.What is Did.Made or Did.Carried && done.Other is var other && job.Accepted.TryGetValue(other ?? done.Path, out bool isNew) && isNew) _unfinished[other ?? done.Path] = done;
    }
    /// <summary>New folders that an interrupted run had begun. What goes on arriving in them belongs to the same action.</summary>
    private readonly Dictionary<string, Done> _unfinished = [];

    private void Record(Done done)
    {
        Actions.Add(done);
        journal.Did(done);
        if (done.What is Did.Moved or Did.Renamed or Did.Carried or Did.Trashed or Did.Restored && done.Other != null) jobs.Behind.HasMoved(done.Path, done.Other!);
    }

    private readonly List<(string Name, string Path, bool IsFolder)> _came = [];

    /// <summary>One of the things that were chosen is at this path, or will be if nothing goes wrong.</summary>
    private void Came(string source, string target, Entry entry)
    {
        job.AddResult(target);
        _came.Add((Paths.Name(source), target, entry.IsFolder));
    }

    /// <summary>How many of the chosen things something was really done with. null: this kind of work does not count them.</summary>
    public (int Count, int Folders, string First)? Sum()
    {
        if (_came.Count == 0) return null;
        // Where something was done, and all folders above.
        var places = new HashSet<string>();
        foreach (var done in Actions)
            for (string? at = done.What is Did.Trashed or Did.Final or Did.Emptied or Did.Refilled ? done.Path : done.Other ?? done.Path; at != null && places.Add(at); at = Paths.Parent(at)) { }
        var all = _came.Where(c => places.Contains(c.Path)).DistinctBy(c => c.Path).ToList();
        return all.Count == 0 ? null : (all.Count, all.Count(c => c.IsFolder), all[0].Name);
    }

    // ---- Problems ----

    private string? _sourceDrive, _targetDrive;
    private ulong _sourceId, _targetId;

    private void RememberDrives(string? source, string? target)
    {
        try { if (source != null) { var facts = _disk.Facts(source); (_sourceDrive, _sourceId) = (facts.Root, facts.Id); } } catch (DiskException) { }
        try { if (target != null) { var facts = _disk.Facts(target); (_targetDrive, _targetId) = (facts.Root, facts.Id); } } catch (DiskException) { }
    }

    private bool DrivesAreThere() => IsThere(_sourceDrive, _sourceId) && IsThere(_targetDrive, _targetId);

    private bool IsThere(string? root, ulong id)
    {
        if (root == null) return true;
        // On Linux the empty folder of a stick stays for a while, but then it is on another drive.
        try { return _disk.LookThrough(root) is { } info && (id == 0 || info.Volume == 0 || info.Volume == id); } catch (DiskException e) { return e.Kind is ProblemKind.NoAccess or ProblemKind.Locked; }
    }

    /// <summary>Notes what went wrong and goes on with the rest, unless the drive is gone.</summary>
    private void Fail(IOException error, string path, Item? again)
    {
        // Nobody knows the hidden folder, and it is gone in a moment.
        if (_staged is { } staged && path.StartsWith(staged.At + Paths.Separator, StringComparison.Ordinal)) (path, again) = (staged.Archive + path[staged.At.Length..], null);
        var problem = Explain(error, path) with { Again = again };
        job.Add(problem);
        if (problem.Kind == ProblemKind.DriveGone) throw new StoppedException();
    }

    private Problem Explain(IOException error, string path)
    {
        if (error is not DiskException e) return new Problem(path, ProblemKind.Other, null, error.Message);
        var kind = e.Kind;
        if (kind is ProblemKind.Gone or ProblemKind.ReadError or ProblemKind.WriteError or ProblemKind.Other or ProblemKind.NoAccess && !DrivesAreThere()) kind = ProblemKind.DriveGone;
        string? by = null;
        if (kind == ProblemKind.Locked) by = _disk.WhoLocks(e.Path.Contains(Parts.PartEnd) ? path : e.Path);
        return new Problem(path, kind, by, e.Detail ?? (kind == ProblemKind.Other && e.Code != 0 ? new System.ComponentModel.Win32Exception(e.Code).Message : null));
    }

    /// <summary>Removes a folder from which everything was moved. false: something is still in it.</summary>
    private bool RemoveEmptied(string folder, bool record = true)
    {
        if (record) journal.AboutToEmpty(folder);
        if (!_disk.DeleteEmptyFolder(folder)) return false;
        if (record) Record(new Done(Did.Emptied, folder));
        return true;
    }

    /// <summary>Undo puts something back into a folder that is gone by now: then the folder comes back too.</summary>
    private void NeedFolder(string? folder)
    {
        if (folder == null || Paths.IsRoot(folder) || _disk.LookThrough(folder) != null) return;
        NeedFolder(Paths.Parent(folder));
        if (_disk.MakeFolder(folder)) Record(new Done(Did.Refilled, folder));
    }

    /// <summary>Surely. When the disk does not answer, nobody knows.</summary>
    private bool IsGone(string path) { try { return _disk.Look(path) == null; } catch (DiskException) { return false; } }

    private Info? TryLook(string path) { try { return _disk.Look(path); } catch (DiskException) { return null; } }

    /// <summary>Leaves out what is inside another one of the list, and doubles.</summary>
    private static List<Item> TopOnly(IReadOnlyList<Item> items)
    {
        var all = new HashSet<string>(items.Select(i => i.Source));
        var result = new List<Item>(items.Count);
        foreach (var item in items)
        {
            bool inside = false;
            for (string? up = Paths.Parent(item.Source); up != null && !inside; up = Paths.Parent(up)) inside = all.Contains(up);
            if (!inside) result.Add(item);
        }
        return [.. result.DistinctBy(i => i.Source)];
    }

    // ---- Putting something away ----

    /// <param name="Kept">On a drive without a trash: the name that the old file has until the new one is in place.</param>
    private readonly record struct Away(TrashedItem? Item, string? Kept, string Target, Info Old);

    private bool _replaceForGood;

    /// <summary>Makes room for a file that replaces another one. The old one is never deleted here. null: it is not the file anymore that the question was about.</summary>
    private Away? PutAway(string target, Info old)
    {
        var now = _disk.Look(target);
        if (now == null) return new Away(null, null, target, old);
        if (!now.Value.IsUnchanged(old)) return null;
        jobs.Behind.WaitForCopiesOf(target, job.Check, _late);
        if (_trash.Works(target))
        {
            journal.AboutToTrash(target);
            if (_trash.Put(target) is { } item) { Record(Done.Trashed(target, item)); return new Away(item, null, target, old); }
            // Whoever said "replace" counted on the trash. That it did not work this time must not make it final.
            if (!_replaceForGood)
            {
                var reply = job.Ask(new Question(QuestionKind.CannotTrash, old.Entry, target, null, null, null, 0));
                if (reply.Choice != Choice.Continue) throw new DiskException(ProblemKind.CannotTrash, 0, target);
                _replaceForGood = reply.ForAll;
                if (!_disk.Need(target).IsUnchanged(old)) return null;
            }
        }
        if (old.Entry.IsRealFolder) throw new DiskException(ProblemKind.CannotTrash, 0, target);
        string kept = Paths.Join(Paths.Parent(target)!, Parts.Name(Paths.Name(target), journal.Token, ++_number, Parts.KeptEnd));
        journal.Keep(kept, target, target, old);
        if (_disk.Rename(target, kept) != Renaming.Done) throw new DiskException(ProblemKind.WriteError, 0, target);
        return new Away(null, kept, target, old);
    }

    /// <summary>The new file is in place. Without a trash the old one goes now, as the person said.</summary>
    private void Settle(Away away)
    {
        if (away.Kept == null) return;
        try
        {
            _disk.FlushFolder(Paths.Parent(away.Target)!);
            var now = _disk.Need(away.Kept);
            if (now.Size == away.Old.Size && now.Modified == away.Old.Modified)
            {
                _disk.DeleteFile(away.Kept, now);
                journal.Kept(away.Kept);
                Record(new Done(Did.Final, away.Target));
                return;
            }
        }
        catch (DiskException) { }
        // It cannot be deleted, or a program that had it open wrote into it: that is new work, and nobody agreed to lose it.
        string beside = away.Target;
        do beside = Paths.Join(Paths.Parent(beside)!, Names.Free(_disk, Paths.Parent(beside)!, Paths.Name(beside), false, null)); while (_disk.Rename(away.Kept, beside) == Renaming.Exists);
        journal.Kept(away.Kept);
        Record(new Done(Did.Renamed, away.Target, beside));
    }

    /// <summary>The new file could not get its place: the old one comes back.</summary>
    private void BringBack(Away away)
    {
        if (away.Item != null)
        {
            _trash.Restore(away.Item, away.Target);
            Actions.RemoveAt(Actions.Count - 1);
            journal.DidNot();
        }
        else if (away.Kept != null)
        {
            string back = away.Target;
            while (_disk.Rename(away.Kept, back) == Renaming.Exists) back = Paths.Join(Paths.Parent(back)!, Names.Free(_disk, Paths.Parent(back)!, Paths.Name(back), false, null));
            journal.Kept(away.Kept);
        }
    }

    // ---- Delete ----

    private void Delete(IReadOnlyList<Item> work, bool forever)
    {
        var items = TopOnly(work);
        job.Items = items.Count;
        RememberDrives(job.FromFolder, null);
        _rest = items;
        job.SetState(JobState.Running);
        if (forever && !job.Confirmed && items.Count > 0)
        {
            var first = TryLook(items[0].Source)?.Entry ?? new Entry(Paths.Name(items[0].Source), 0, 0, 0, EntryFlags.Unreadable);
            var reply = job.Ask(new Question(QuestionKind.DeleteForever, first, items[0].Source, null, null, null, items.Count - 1));
            if (reply.Choice != Choice.Continue) { job.Cancel(); job.Check(); }
            job.Confirmed = true;
        }
        if (forever)
        {
            job.SetState(JobState.Counting);
            foreach (var item in items) if (TryLook(item.Source) is { Entry.IsRealFolder: true }) Count(item.Source, _ => { });
            job.SetState(JobState.Running);
        }
        Choice? forAll = null;
        var gone = new HashSet<int>();
        if (!forever)
        {
            _rest = items.Where((_, n) => !gone.Contains(n));
            PutTogether([.. items.Select(i => i.Source)], n => _disk.Look(items[n].Source) != null, n => gone.Add(n));
        }
        for (int i = 0; i < items.Count; i++)
        {
            if (gone.Contains(i)) continue;
            var item = items[i];
            int from = i;
            _rest = items.Where((_, n) => n >= from && !gone.Contains(n));
            job.Check();
            job.CurrentPath = item.Source;
            try
            {
                var info = _disk.Need(item.Source);
                if (forever) { _came.Add((Paths.Name(item.Source), item.Source, info.Entry.IsFolder)); DeleteTree(item.Source, info.Entry, item); continue; }
                bool works = _trash.Works(item.Source);
                if (works)
                {
                    jobs.Behind.WaitForCopiesOf(item.Source, job.Check, _late);
                    journal.AboutToTrash(item.Source);
                    if (_trash.Put(item.Source) is { } trashed)
                    {
                        Record(Done.Trashed(item.Source, trashed));
                        _came.Add((Paths.Name(item.Source), item.Source, info.Entry.IsFolder));
                        job.Progress(1, 0);
                        continue;
                    }
                }
                // "For all" was said about things that have no trash. When the trash only failed for this one, that is another question.
                var choice = forAll ?? Choice.Skip;
                if (forAll == null || works)
                {
                    int more = items.Where((o, n) => n > from && !gone.Contains(n) && !Works(o.Source)).Count();
                    var reply = job.Ask(new Question(QuestionKind.CannotTrash, info.Entry, item.Source, null, null, null, more));
                    choice = reply.Choice == Choice.Continue ? Choice.Continue : Choice.Skip;
                    if (reply.ForAll && !works) forAll = choice;
                }
                if (choice == Choice.Continue)
                {
                    // The question may have been open for a long time.
                    if (!_disk.Need(item.Source).IsSameFile(info) && info.Id != 0) throw new DiskException(ProblemKind.Changed, 0, item.Source);
                    _came.Add((Paths.Name(item.Source), item.Source, info.Entry.IsFolder));
                    DeleteTree(item.Source, info.Entry, item);
                }
                else job.Progress(1, 0);
            }
            catch (IOException e) { Fail(e, item.Source, item); }
        }
        _rest = [];
    }

    /// <summary>To the trash, as many as go without a word. All others are still there, and are asked about or told one by one.</summary>
    private void PutTogether(IReadOnlyList<string> paths, Func<int, bool> isRight, Action<int> gone)
    {
        if (paths.Count < 2) return;
        try
        {
            _trash.PutAll(paths, n =>
            {
                job.Check();
                try { if (!isRight(n)) return false; } catch (DiskException) { return false; }
                job.CurrentPath = paths[n];
                jobs.Behind.WaitForCopiesOf(paths[n], job.Check, _late);
                journal.AboutToTrash(paths[n]);
                return true;
            }, (n, item) =>
            {
                Record(Done.Trashed(paths[n], item));
                _came.Add((Paths.Name(paths[n]), paths[n], item.Entry.IsFolder));
                gone(n);
                job.Progress(1, 0);
            });
        }
        catch (IOException) { }
    }

    private bool Works(string path) { try { return _trash.Works(path); } catch (IOException) { return false; } }

    /// <summary>For good. Links are removed as links; what they lead to is never touched. Returns whether all of it is gone.</summary>
    private bool DeleteTree(string path, Entry entry, Item root, bool isTop = true)
    {
        job.Check();
        if (isTop) { jobs.Behind.WaitForCopiesOf(path, job.Check, _late); journal.AboutToDelete(path); HasFinal = true; }
        if (!entry.IsRealFolder)
        {
            try
            {
                // On Windows a link to a folder is removed like an empty folder; both ways take only the link.
                if (entry.IsLink && entry.IsFolder && OperatingSystem.IsWindows()) _disk.DeleteEmptyFolder(path); else _disk.DeleteFile(path, null);
            }
            catch (DiskException e) { if (isTop) throw; Fail(e, path, root); return false; }
            job.Progress(1, 0);
            if (isTop) Record(new Done(Did.Final, path));
            return true;
        }
        job.CurrentPath = path;
        bool all = true;
        try
        {
            if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new DiskException(ProblemKind.TooLong, 0, path);
            // Between the list and now somebody could have put a link in its place.
            if (!_disk.Need(path).Entry.IsRealFolder) throw new DiskException(ProblemKind.Changed, 0, path);
            var list = new List<Entry>();
            _disk.List(path, list.Add, job.Token);
            foreach (var child in list) all &= DeleteTree(Paths.Join(path, child.Name), child, root, false);
            if (all && !_disk.DeleteEmptyFolder(path)) throw new DiskException(ProblemKind.Changed, 0, path);   // something new came in
        }
        catch (DiskException e) { if (isTop && all) throw; Fail(e, path, root); return false; }
        if (all) job.Progress(1, 0);
        if (all && isTop) Record(new Done(Did.Final, path));
        return all;
    }

    // ---- Put back ----

    private void PutBack()
    {
        job.SetState(JobState.Running);
        for (int i = 0; i < job.Work.Count; i++)
        {
            var item = job.Work[i];
            _rest = job.Work.Skip(i);
            job.Check();
            string path = item.ToFolder == null ? item.Source : Paths.Join(item.ToFolder, item.Name!);
            job.CurrentPath = path;
            try
            {
                if (_disk.Look(item.Source) is not { } info) throw new DiskException(ProblemKind.NotInTrash, 0, path);
                if (item.ToFolder == null) throw new DiskException(ProblemKind.PlaceUnknown, 0, path);
                NeedFolder(item.ToFolder);
                while (true)
                {
                    string to = Paths.Join(item.ToFolder, Names.Free(_disk, item.ToFolder, item.Name!, info.Entry.IsFolder, null));
                    try { TakeOut(item.Source, item.ToFolder, info, to); break; }
                    catch (DiskException e) when (e.Kind == ProblemKind.Exists) { }   // taken since the look: the next number
                }
                job.Progress(1, 0);
            }
            catch (IOException e) { Fail(e, path, item); }
        }
        _rest = [];
    }

    /// <summary>Out of the trash, and written down so that it can go there again.</summary>
    private void TakeOut(string item, string from, Info info, string to)
    {
        journal.AboutToRestore(item, to, info);
        _trash.Restore(new TrashedItem(item, from, default, info.Entry with { Name = Paths.Name(to) }), to);
        // It is back, also when it cannot be read right now. Undo leaves it alone then.
        Digest digest = default;
        try { digest = Digest.Of(_disk, to) ?? default; } catch (DiskException) { }
        Record(new Done(Did.Restored, item, to, digest));
        Came(from, to, info.Entry);
    }

    // ---- New ----

    private void MakeNew(Item item)
    {
        string folder = item.ToFolder!, name = item.Name!;
        job.SetState(JobState.Running);
        RememberDrives(null, folder);
        try
        {
            if (NameTrouble(folder, name) is { } trouble) throw trouble;
            while (true)
            {
                job.Check();
                name = Names.Free(_disk, folder, name, job.NewContent == null, null);
                string path = Paths.Join(folder, name);
                if (job.NewContent is not { } content)
                {
                    if (!_disk.MakeFolder(path)) continue;   // taken since the look: the next number
                }
                else
                {
                    string at = Paths.Join(folder, Parts.Name(name, journal.Token, ++_number, Parts.PartEnd));
                    journal.Part(at, path, path); journal.Write();
                    using var part = _disk.Create(at, null, plain: true);
                    part.Write(0, content.Span);
                    part.Flush(true);
                    if (!part.Place(path)) continue;
                }
                RecordMade(path);
                job.AddResult(path);
                job.Progress(1, 0);
                return;
            }
        }
        catch (IOException e) { Fail(e, Paths.Join(folder, name), item); }
    }

    private void RecordMade(string path)
    {
        // Looked at after it was closed, so that the dates are the final ones.
        if (Digest.Of(_disk, path) is { } digest) Record(new Done(Did.Made, path, null, digest));
    }

    private static DiskException? NameTrouble(string folder, string name) => Names.Rules.For(folder).Check(folder, name) switch
    {
        null => null,
        NameProblem.TooLong => new DiskException(ProblemKind.TooLong, 0, Paths.Join(folder, name)),
        _ => new DiskException(ProblemKind.NameNotAllowed, 0, Paths.Join(folder, name)),
    };

    private void MakeLinks()
    {
        job.SetState(JobState.Running);
        var shortcuts = jobs.Options.Shortcuts ?? (OperatingSystem.IsWindows() ? new WindowsShortcuts() : null);
        for (int i = 0; i < job.Work.Count; i++)
        {
            var item = job.Work[i];
            _rest = job.Work.Skip(i);
            job.Check();
            job.CurrentPath = item.Source;
            try
            {
                var info = _disk.Need(item.Source);
                string start = Paths.Name(item.Source).Trim('\\', '/', ':'), folder = item.ToFolder!;
                if (Paths.IsRoot(item.Source)) start = start.Replace(":", "").Replace("\\", " ").Replace("/", " ").Trim() is { Length: > 0 } root ? root : "Computer";
                while (true)
                {
                    string name = Names.Free(_disk, folder, start + (shortcuts?.Extension ?? ""), shortcuts == null && info.Entry.IsFolder, null), path = Paths.Join(folder, name);
                    if (shortcuts != null)
                    {
                        // Under a strange name first: whatever makes shortcuts might write over a file that came in between.
                        string at = Paths.Join(folder, Parts.Name(start, journal.Token, ++_number, Parts.PartEnd) + shortcuts.Extension);
                        journal.Part(at, item.Source, path); journal.Write();
                        try { shortcuts.Make(item.Source, at); }
                        catch (IOException) { if (TryLook(at) != null) _disk.DeleteFile(at, null); throw; }
                        if (_disk.Rename(at, path) != Renaming.Done) { _disk.DeleteFile(at, null); continue; }
                    }
                    else if (!_disk.MakeLink(item.Source, path, info.Entry.IsFolder)) continue;
                    RecordMade(path);
                    job.AddResult(path);
                    break;
                }
                job.Progress(1, 0);
            }
            catch (IOException e) { Fail(e, item.Source, item); }
        }
        _rest = [];
    }

    // ---- Rename, also many at once ----

    private sealed class Renamer(string from, string to, Item? item)
    {
        public string From = from;             // changes when it is moved out of the way
        public readonly string Original = from, To = to;
        public readonly Item? Item = item;
        public int Index = -1;                 // for undo: the action that this takes back
        public bool Ended, OnPath;
    }

    private void RenameAll(List<Renamer> list)
    {
        job.SetState(JobState.Running);
        if (list.Count == 0) return;
        RememberDrives(Paths.Parent(list[0].From), null);
        bool capitals;
        try { capitals = _disk.Facts(Paths.Parent(list[0].From)!).CapitalsCount; } catch (DiskException) { capitals = OperatingSystem.IsLinux(); }
        string Key(string path) => capitals ? path : Paths.Fold(path);
        // What is inside a folder comes before the folder, whose new name would change all paths below it.
        list = [.. list.OrderByDescending(r => Depth(r.From))];
        var byName = new Dictionary<string, Renamer>();
        foreach (var one in list)
            if (!byName.TryAdd(Key(one.From), one)) { one.Ended = true; Fail(new DiskException(ProblemKind.Exists, 0, one.From), one.From, one.Item); }

        _rest = list.Where(r => !r.Ended && r.Item != null).Select(r => r.Item!);   // looked at when the job ends
        Renamer? aside = null;
        var path = new Stack<Renamer>();
        foreach (var start in list)
        {
            if (start.Ended) continue;
            path.Push(start);
            // "1 → 2" has to wait for "2 → 3", and so on, to the first name that is free. The path has no recursion because it can be long.
            while (path.TryPeek(out var one))
            {
                if (aside == null) job.Check();   // nothing may stop here while a file stands under a strange name
                one.OnPath = true;
                if (byName.TryGetValue(Key(one.To), out var blocker) && blocker != one && !blocker.Ended && blocker.From == blocker.Original)
                {
                    if (!blocker.OnPath) { path.Push(blocker); continue; }
                    // A circle: this one steps aside, and the others can move up.
                    try { StepAside(blocker); aside = blocker; } catch (IOException e) { Give(blocker, e); }
                }
                path.Pop();
                one.OnPath = false;
                if (one.Ended) continue;
                job.CurrentPath = one.Original;
                try { RenameOne(one); End(one); }
                catch (IOException e) { Give(one, e); }
            }
        }

        void End(Renamer one)
        {
            one.Ended = true;
            if (one == aside) aside = null;
            if (one.Original != one.To) Record(new Done(Did.Renamed, one.Original, one.To));
            if (one.Index >= 0) { Undone.Add(one.Index); journal.Undid(one.Index); }
            if (one.Index < 0 && TryLook(one.To) is { } info) Came(one.Original, one.To, info.Entry); else job.AddResult(one.To);
            job.Progress(1, 0);
        }

        void Give(Renamer one, IOException error)
        {
            one.Ended = true;
            if (one == aside) aside = null;
            if (one.From != one.Original)
            {
                // It stands aside under a strange name. Its own name first, else one like it: never hidden.
                string back = one.Original;
                while (_disk.Rename(one.From, back) == Renaming.Exists) back = Paths.Join(Paths.Parent(back)!, Names.Free(_disk, Paths.Parent(back)!, Paths.Name(back), false, null));
                journal.Kept(one.From);
                if (back != one.Original) Record(new Done(Did.Renamed, one.Original, back));
                one.From = back;
            }
            Fail(error, one.Original, one.Item);
        }
    }

    private void StepAside(Renamer one)
    {
        string kept = Paths.Join(Paths.Parent(one.From)!, Parts.Name(Paths.Name(one.From), journal.Token, ++_number, Parts.KeptEnd));
        journal.Keep(kept, one.Original, one.To);
        if (_disk.Rename(one.From, kept) != Renaming.Done) throw new DiskException(ProblemKind.WriteError, 0, one.From);
        one.From = kept;
    }

    private void RenameOne(Renamer one)
    {
        if (one.From == one.To) return;
        string folder = Paths.Parent(one.To)!, name = Paths.Name(one.To);
        if (one.Index < 0 && NameTrouble(folder, name) is { } trouble) throw trouble;   // an undo may bring an odd name back
        journal.AboutToMove(one.From, one.To, true);
        var result = _disk.Rename(one.From, one.To);
        if (result == Renaming.Exists && one.From == one.Original && Paths.Fold(one.From) == Paths.Fold(one.To)
            && _disk.Look(one.From) is { } mine && _disk.Look(one.To) is { } there && mine.IsSameFile(there) && !HasBoth(one.From, one.To))
        {
            // Only capitals or the form of the letters change, and this drive takes that for a name that is taken: in two steps.
            StepAside(one);
            result = _disk.Rename(one.From, one.To);
        }
        if (result == Renaming.Exists) throw new DiskException(ProblemKind.Exists, 0, one.To);
        if (result == Renaming.OtherDrive) throw new DiskException(ProblemKind.Other, 0, one.To);
        if (one.From != one.Original) journal.Kept(one.From);
    }

    /// <summary>Both names stand in the folder: two hard links, not one file under two spellings.</summary>
    private bool HasBoth(string a, string b)
    {
        int found = 0;
        string one = Paths.Name(a), other = Paths.Name(b);
        _disk.List(Paths.Parent(a)!, e => { if (e.Name == one || e.Name == other) found++; });
        return found > 1;
    }

    // ---- Undo and Redo: every action has an opposite, and doing that is again an action ----

    private static int Depth(string path) => path.AsSpan().Count(Paths.Separator);

    private void TakeBack(StoredStep step)
    {
        job.SetState(JobState.Counting);
        // First only looking. When one part cannot be taken back safely, nothing is touched.
        bool dead = false, hasFinal = false;
        // Each deleted thing can come back without the others. What is not in the trash any more must not keep the rest there.
        bool onlyDeleted = step.Actions.All(a => a.What is Did.Trashed or Did.Back or Did.Final or Did.Emptied);
        var lost = new HashSet<int>();
        for (int i = step.Actions.Count - 1; i >= 0; i--)
        {
            job.Check();
            var done = step.Actions[i];
            string at = done.Other ?? done.Path;
            try
            {
                var kind = done.What switch
                {
                    Did.Made => MadeTrouble(done),
                    Did.Restored => MadeTrouble(done with { Path = at }),
                    Did.Trashed => _disk.Look(at) is { } there && (done.Time == 0 || there.Modified == done.Time) ? null : ProblemKind.NotInTrash,
                    Did.Moved or Did.Renamed or Did.Carried => _disk.Look(at) == null ? ProblemKind.Gone : null,
                    _ => (ProblemKind?)null,
                };
                if (done.What == Did.Final) { hasFinal = true; job.Add(new Problem(done.Path, ProblemKind.CannotTrash) { IsNote = true }); }
                if (kind is not { } why) continue;
                // Its folder got another name later in the same job, and will have the old one again when it is its turn.
                if (why == ProblemKind.Gone && step.Actions.Skip(i + 1).Any(a => a.Other != null && at.StartsWith(a.Path + Paths.Separator, StringComparison.Ordinal))) continue;
                // Something else came back into it later in the same job, and goes first.
                if (done.What == Did.Restored && step.Actions.Skip(i + 1).Any(a => a.What == Did.Restored && a.Other!.StartsWith(at + Paths.Separator, StringComparison.Ordinal))) continue;
                // It made room for the next one later in the same job, and comes back first.
                if (step.Actions.Skip(i + 1).Any(a => a.What is Did.Trashed or Did.Final && a.Path == at)) continue;
                job.Add(new Problem(done.What == Did.Trashed ? done.Path : at, why));
                if (onlyDeleted) lost.Add(i); else dead = true;
            }
            catch (DiskException e) { job.Add(Explain(e, at)); StepIsDead = false; return; }
        }
        if (dead || lost.Count > 0 && !step.Actions.Where((a, i) => a.What == Did.Trashed && !lost.Contains(i)).Any()) { StepIsDead = true; return; }
        if (hasFinal && step.Actions.All(a => a.What == Did.Final)) { StepIsDead = true; return; }

        job.Items = step.Actions.Count;
        job.SetState(JobState.Running);
        int tried = step.Actions.Count;
        for (int i = step.Actions.Count - 1; i >= 0; i--)
        {
            job.Check();
            if (i < tried && step.Actions[i].What is Did.Made or Did.Restored)
            {
                int top = i;
                for (tried = i; tried > 0 && step.Actions[tried - 1].What is Did.Made or Did.Restored;) tried--;
                var row = Enumerable.Range(tried, top - tried + 1).Reverse().Select(n => step.Actions[n]).Select(a => a.What == Did.Made ? a : a with { Path = a.Other! }).ToList();
                PutTogether([.. row.Select(a => a.Path)], n => MadeTrouble(row[n]) == null, n => { Undone.Add(top - n); journal.Undid(top - n); });
            }
            if (Undone.Contains(i)) continue;
            var done = step.Actions[i];
            if (lost.Contains(i)) { Lost.Add(i); Undone.Add(i); journal.Undid(i); continue; }   // said above, once
            // Of one that was put back, Path is the place in the trash, which tells nobody anything.
            string place = done.What == Did.Restored ? done.Other! : done.Path;
            job.CurrentPath = place;
            int problems = job.Problems.Count;
            try
            {
                switch (done.What)
                {
                    case Did.Made: TrashMade(done); break;
                    case Did.Restored: TrashMade(done with { Path = place }); break;
                    case Did.Trashed: if (Restore(done)) break; _refused = true; continue;
                    case Did.Moved: if (MoveBack(done)) break; _refused = true; continue;
                    case Did.Emptied: if (_disk.MakeFolder(done.Path)) Record(new Done(Did.Refilled, done.Path)); break;
                    case Did.Refilled: if (_disk.Look(done.Path) != null) RemoveEmptied(done.Path); break;
                    case Did.Renamed:
                    case Did.Carried:
                        // All of one kind in a row together: circles of names, and one copy job instead of a hundred.
                        int first = i;
                        // Only of one depth: a folder must have its old name back before what is in it can be found.
                        while (first > 0 && step.Actions[first - 1].What == done.What && Depth(step.Actions[first - 1].Path) == Depth(done.Path)) first--;
                        if (done.What == Did.Renamed)
                            RenameAll([.. Enumerable.Range(first, i - first + 1).Reverse().Select(n => new Renamer(step.Actions[n].Other!, step.Actions[n].Path, null) { Index = n })]);
                        else CarryBack(step, first, i);
                        i = first;
                        continue;
                }
            }
            catch (IOException e) { Fail(e, place, null); }
            if (job.Problems.Count > problems) continue;
            Undone.Add(i);
            journal.Undid(i);
            job.Progress(1, 0);
        }
        // Trying again would only say the same, for ever, and older steps could not be reached.
        // Not when a name is taken, or somebody said no: that can be put right, and what was not taken back must not be forgotten.
        StepIsDead = Undone.Count == 0 && !_refused && job.Problems.All(p => p.Kind is ProblemKind.Gone or ProblemKind.NotInTrash or ProblemKind.Changed or ProblemKind.CannotTrash);
    }

    /// <summary>null: it is exactly as it was made.</summary>
    private ProblemKind? MadeTrouble(Done done) => Digest.Of(_disk, done.Path) is not { } now ? ProblemKind.Gone : now.Equals(done.Digest) ? null : ProblemKind.Changed;

    private void TrashMade(Done done)
    {
        if (MadeTrouble(done) is { } trouble) throw new DiskException(trouble, 0, done.Path);
        if (_trash.Works(done.Path))
        {
            jobs.Behind.WaitForCopiesOf(done.Path, job.Check, _late);
            journal.AboutToTrash(done.Path);
            if (_trash.Put(done.Path) is { } item) { Record(Done.Trashed(done.Path, item)); return; }
        }
        var entry = _disk.Need(done.Path).Entry;
        var reply = job.Ask(new Question(QuestionKind.CannotTrash, entry, done.Path, null, null, null, 0));
        if (reply.Choice != Choice.Continue) { _refused = true; throw new DiskException(ProblemKind.CannotTrash, 0, done.Path); }
        if (MadeTrouble(done) is { } later) throw new DiskException(later, 0, done.Path);
        DeleteTree(done.Path, entry, new Item(done.Path));
    }

    /// <summary>false: somebody wants it to stay where it is.</summary>
    private bool Restore(Done done)
    {
        var info = _disk.Need(done.Other!);
        var entry = info.Entry with { Name = Paths.Name(done.Path) };
        string? to = FreePlace(done.Other!, entry, done.Path);
        if (to == null) return false;
        NeedFolder(Paths.Parent(to));
        TakeOut(done.Other!, done.Path, info, to);
        return true;
    }

    private bool MoveBack(Done done)
    {
        var info = _disk.Need(done.Other!);
        string? to = done.Path;
        // The same file under the old name already: only its capitals changed.
        if (_disk.Look(to) is { } there && !there.IsSameFile(info)) to = FreePlace(done.Other!, info.Entry, done.Path);
        if (to == null) return false;
        NeedFolder(Paths.Parent(to));
        journal.AboutToMove(done.Other!, to, false);
        if (_disk.Rename(done.Other!, to) != Renaming.Done) throw new DiskException(ProblemKind.Exists, 0, to);
        Record(new Done(Did.Moved, done.Other!, to));
        job.AddResult(to);
        return true;
    }

    /// <summary>Where something may go back to, after a question when its place is taken. null: it stays where it is.</summary>
    private string? FreePlace(string from, Entry entry, string to)
    {
        while (_disk.Look(to) is { } there)
        {
            var reply = job.Ask(new Question(QuestionKind.Exists, entry, from, there.Entry, to, Same(from, entry, to, there.Entry), 0) { IsOurs = IsOurs(to), KindsDiffer = KindsDiffer(entry, there.Entry) });
            if (reply.Choice == Choice.Replace)
            {
                if (!_trash.Works(to)) throw new DiskException(ProblemKind.CannotTrash, 0, to);
                jobs.Behind.WaitForCopiesOf(to, job.Check, _late);
                journal.AboutToTrash(to);
                if (_trash.Put(to) is not { } item) throw new DiskException(ProblemKind.CannotTrash, 0, to);
                Record(Done.Trashed(to, item));
                return to;
            }
            if (reply.Choice != Choice.KeepBoth) return null;
            string folder = Paths.Parent(to)!;
            to = Paths.Join(folder, reply.NewName is { } name && NameTrouble(folder, name) == null ? name : Names.Free(_disk, folder, Paths.Name(to), entry.IsFolder, null));
        }
        return to;
    }

    private void CarryBack(StoredStep step, int first, int last)
    {
        var items = new List<Item>();
        for (int n = last; n >= first; n--) items.Add(new Item(step.Actions[n].Other!, Paths.Parent(step.Actions[n].Path)!, Paths.Name(step.Actions[n].Path)));
        foreach (var item in items) NeedFolder(item.ToFolder);
        try { CopyOrMove(items, true); }
        catch (OperationCanceledException)
        {
            // What is back already is back. Looking for it at the other place the next time would stop everything.
            for (int n = first; n <= last; n++)
                if (IsGone(step.Actions[n].Other!) && TryLook(step.Actions[n].Path) != null) { Undone.Add(n); journal.Undid(n); }
            throw;
        }
        for (int n = first; n <= last; n++)
            if (IsGone(step.Actions[n].Other!)) { Undone.Add(n); journal.Undid(n); } else _refused = true;   // left out, or something of it
    }
}
