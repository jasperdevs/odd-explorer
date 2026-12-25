using System.Globalization;

namespace OddExplorer.Files;

/// <summary>
/// Reads the journal of a job that was cut off and brings the disk into a clean state. The rule: what exists only once is never removed.
/// A half copy goes only when its original is still there; a file of the person that stands under a strange name gets a real one again.
/// </summary>
/// <param name="lines">Of the diary.</param>
/// <param name="diary">Open, at the end of the last good line: for what is done now.</param>
/// <param name="wasOff">The power was gone since then, or may have been.</param>
/// <param name="trail">Where files went that somebody moved after they were copied.</param>
internal sealed class Recovery(Disk disk, ITrash trash, List<string[]> lines, FileStream? diary = null, bool wasOff = false, Trail? trail = null)
{
    public StoredStep Step { get; private set; } = null!;
    /// <summary>For an Undo that was cut off: the file of the step it was taking back.</summary>
    public string? Undoes { get; private set; }
    public HashSet<int> Undone { get; } = [];
    /// <summary>See Journal.Joins.</summary>
    public HashSet<(string Path, string Other)> Joins { get; } = [];
    /// <summary>How many actions that step had then. -1: not known.</summary>
    public int UndoesCount { get; private set; } = -1;
    /// <summary>The job had ended in good order, except that its drive was gone.</summary>
    public bool OnlyLeftovers { get; private set; }

    /// <summary>What a person should know: copies that are not whole, or may not be.</summary>
    public List<Problem> Problems { get; } = [];

    /// <param name="Size">Of the original, and its date. -1: not one that got its name before the disk had it.</param>
    internal sealed record HalfCopy(string At, string Source, string Target, bool IsTaken, long Size = -1, long Modified = 0);
    private static HalfCopy ToHalf(string[] f, string folder, string sourceFolder) => new(Paths.Join(folder, f[1]), Paths.Join(sourceFolder, f[2]), Paths.Join(folder, f[3]), f[4] == "1",
        f.Length > 6 ? long.Parse(f[5], CultureInfo.InvariantCulture) : -1, f.Length > 6 ? long.Parse(f[6], CultureInfo.InvariantCulture) : 0);

    /// <summary>The copies that may not be on the disk yet.</summary>
    public static List<HalfCopy> Unsettled(List<string[]> lines)
    {
        var all = new List<HalfCopy>();
        string folder = "", sourceFolder = "";
        int settled = 0;
        foreach (string[] f in lines)
            if (f[0] == "D") (folder, sourceFolder) = (f[1], f[2]);
            else if (f[0] == "P") all.Add(ToHalf(f, folder, sourceFolder));
            else if (f[0] == "Y") settled = int.Parse(f[1], CultureInfo.InvariantCulture);
        return [.. all.Skip(settled).Where(p => !p.IsTaken)];
    }

    /// <summary>false: a drive that it needs is not there now.</summary>
    public bool Run()
    {
        if (lines.Count == 0 || lines[0][0] != "H") { Step = new StoredStep { Kind = JobKind.Copy }; return true; }   // cut off before it began
        string[] head = lines[0];
        OnlyLeftovers = lines[^1][0] == "C" || lines.Any(l => l[0] is "E" or "C");
        var running = Enum.Parse<JobKind>(head[2]);
        Undoes = head[6] == "" ? null : head[6];
        Step = new StoredStep { Kind = Enum.Parse<JobKind>(head[3]), ForRedo = head[4] == "1", StartedUtc = new DateTime(long.Parse(head[5], CultureInfo.InvariantCulture), DateTimeKind.Utc) };

        var parts = new List<HalfCopy>();
        var replacing = new HashSet<string>();
        var kept = new Dictionary<string, (string Original, string Final, int Since, string Replaced)>();
        var undoneBy = new Dictionary<int, int>();
        var moves = new List<(bool Rename, string From, string To)>();
        var wasKept = new HashSet<string>();
        var emptied = new List<string>();
        var trashed = new List<string>();
        var folders = new List<(string From, string To)>();
        var deleted = new List<string>();
        var restored = new List<(string Item, string To, string As)>();
        var staged = new Dictionary<string, string>();
        string folder = "", sourceFolder = "";
        foreach (string[] f in lines)
            switch (f[0])
            {
                case "W": Step.Work.Add(Journal.ToItem(f)); break;
                case "Q": Step.TakesOver = true; break;
                case "D": (folder, sourceFolder) = (f[1], f[2]); break;
                case "P":
                    string here = Paths.Join(folder, f[1]);
                    parts.RemoveAll(p => p.At == here);   // it got another name to go to
                    parts.Add(ToHalf(f, folder, sourceFolder));
                    break;
                case "R": replacing.Add(f[1]); break;
                case "Z": emptied.Add(f[1]); break;
                case "K": wasKept.Add(f[1]); kept[f[1]] = (f[2], f[3], Step.Actions.Count, f[4]); break;
                case "k": kept.Remove(f[1]); break;
                case "S": staged[f[1]] = f[2]; break;
                case "s": staged.Remove(f[1]); break;
                case "I": moves.Add((f[1] == "r", f[2], f[3])); break;
                case "T": trashed.Add(f[1]); break;
                case "F": deleted.Add(f[1]); break;
                case "G": restored.Add((f[1], f[2], f[3])); break;
                case "B":
                    Step.Folders[f[2]] = f[3] == "1";
                    if (f[4] != "1") break;
                    folders.Add((f[1], f[2]));
                    Step.Actions.RemoveAll(a => a.What == Files.Did.Made && a.Path == f[2] || a.What == Files.Did.Carried && a.Other == f[2]);   // begun before, and going on now
                    break;
                case "A": Step.Actions.Add(Journal.ToDone(f)); break;
                case "X": if (Step.Actions.Count > 0) Step.Actions.RemoveAt(Step.Actions.Count - 1); break;
                case "J": Joins.Add((f[1], f[2])); break;
                case "V": UndoesCount = int.Parse(f[1], CultureInfo.InvariantCulture); break;
                case "U": int index = int.Parse(f[1], CultureInfo.InvariantCulture); Undone.Add(index); undoneBy[Step.Actions.Count - 1] = index; break;
            }
        if (DateTime.UtcNow - Step.StartedUtc < TimeSpan.FromDays(60)
            && parts.Select(p => Paths.Parent(p.At)!).Concat(kept.Keys.Concat(staged.Keys).Select(k => Paths.Parent(k)!)).Distinct().Any(IsAway)) return false;

        // A circle of names that was cut in the middle: the others have moved up already, and both names of the one that stands aside are taken.
        // They go back, the last one first, until its own name is free again.
        foreach (var (at, (original, final, since, _)) in kept)
        {
            if (original == final || Look(at) == null || Look(final) == null) continue;
            if (moves.Count > 0 && moves[^1] is { Rename: true } last && !wasKept.Contains(last.From) && Look(last.From) == null && Look(last.To) != null && !Step.Actions.Any(a => a.What == Files.Did.Renamed && a.Path == last.From && a.Other == last.To))
                disk.Rename(last.To, last.From);
            for (int i = Step.Actions.Count - 1; i >= since && Look(original) != null; i--)
            {
                if (Step.Actions[i] is not { What: Files.Did.Renamed, Other: { } to } action || disk.Rename(to, action.Path) != Renaming.Done) break;
                Step.Actions.RemoveAt(i);
                if (undoneBy.TryGetValue(i, out int which)) Undone.Remove(which);
            }
        }

        bool carries = running is JobKind.Move or JobKind.Undo or JobKind.Redo;
        var known = new HashSet<string>(Step.Actions.Where(a => a.What is Files.Did.Made or Files.Did.Carried).Select(a => a.What == Files.Did.Made ? a.Path : a.Other!));
        var renamed = new HashSet<(string, string?)>(Step.Actions.Where(a => a.What is Files.Did.Moved or Files.Did.Renamed).Select(a => (a.Path, a.Other)));
        var inTrash = new HashSet<string>(Step.Actions.Where(a => a.What == Files.Did.Trashed).Select(a => a.Path));
        var newFolders = new HashSet<string>(folders.Select(f => f.To));
        void Did(Done done) { if (!OnlyLeftovers) Step.Actions.Add(done); }

        // Before anything counts what is there.
        if (wasOff) foreach (var part in Unsettled(lines)) if (Look(part.At) == null) Mend(part);

        if (!OnlyLeftovers) FindTrashed();

        foreach (var (item, to, was) in restored)
            if (!OnlyLeftovers && !Step.Actions.Any(a => a.What == Files.Did.Restored && a.Path == item && a.Other == to) && Look(item) == null && Look(to) is { } there && $"{there.Size} {there.Modified}" == was)
                Did(new Done(Files.Did.Restored, item, to, Digest.Of(disk, to)!.Value));

        // Before the names that were kept free for a moment are filled again.
        foreach (var (rename, from, to) in moves)
            if (!wasKept.Contains(from) && !renamed.Contains((from, to)) && !known.Contains(to) && Look(from) == null && Look(to) != null)
                Did(Step.TakesOver || running == JobKind.Extract ? new Done(Files.Did.Made, to, null, Digest.Of(disk, to) ?? default, From: staged.FirstOrDefault(s => Paths.IsInside(from, s.Key)).Value ?? from) : new Done(rename ? Files.Did.Renamed : Files.Did.Moved, from, to));

        foreach (var (at, (original, final, _, replaced)) in kept)
        {
            if (replaced != "" && FinishReplacing(at, final, replaced)) continue;
            if (Look(at) == null)
            {
                // Gone from here, and on its way to the last name: it has arrived.
                if (moves.Any(m => m.From == at && m.To == final) && Look(final) != null) Did(new Done(Files.Did.Renamed, original, final));
                continue;
            }
            // First where it was going, then where it came from, then beside that. When it was to be replaced both are the same.
            string to = final;
            if (disk.Rename(at, to) == Renaming.Exists && disk.Rename(at, to = original) == Renaming.Exists)
                do to = Paths.Join(Paths.Parent(original)!, Names.Free(disk, Paths.Parent(original)!, Paths.Name(original), false, null)); while (disk.Rename(at, to) == Renaming.Exists);
            if (to != original) Did(new Done(Files.Did.Renamed, original, to));
        }

        foreach (var (at, archive) in staged)
        {
            if (Look(at) == null) continue;
            // All of it is still in the archive. If that is gone, it may be all there is, and has to be seen.
            if (Look(archive) != null) FreedesktopTrash.Wipe(disk, at);
            else disk.Rename(at, Paths.Join(Paths.Parent(at)!, Names.Free(disk, Paths.Parent(at)!, Paths.Name(archive) + " files", true, null)));
        }

        foreach (var part in parts)
        {
            if (Look(part.At) is { } half)
            {
                // The old file is in the trash already and the copy is complete: finish what was agreed.
                if (replacing.Contains(part.At) && Look(part.Target) == null && disk.Rename(part.At, part.Target) == Renaming.Done) { }
                else
                {
                    // When the original is gone, whoever took it, this may be all there is.
                    if (running is JobKind.New or JobKind.Compress or JobKind.AddToZip || Look(part.Source) != null) disk.DeleteFile(part.At, half);
                    continue;   // it never got its name, so what has that name is not from this job
                }
            }
            if (part.IsTaken && !replacing.Contains(part.At)) continue;   // the old file is still there, even when it looks the same
            if (OnlyLeftovers || known.Contains(part.Target) || IsBelow(part.Target, newFolders)) continue;
            if (Look(part.Target) is not { } there) continue;
            var source = Look(part.Source);
            if (running is not (JobKind.New or JobKind.Link or JobKind.Compress or JobKind.AddToZip) && source is { } s && (s.Size != there.Size || Math.Abs(s.Modified - there.Modified) > 2 * TimeSpan.TicksPerSecond)) continue;   // not from this job
            if (running == JobKind.AddToZip && !Step.Actions.Any(a => a.What is Files.Did.Trashed or Files.Did.Renamed && a.Path == part.Target))
            {
                // The old one is gone for good, and what was in it is only here now: see Worker.AddTo.
                if (!Step.Actions.Any(a => a.What == Files.Did.Final && a.Path == part.Target)) Did(new Done(Files.Did.Final, part.Target));
                continue;
            }
            var digest = Digest.Of(disk, part.Target)!.Value;
            Did(carries ? new Done(Files.Did.Carried, part.Source, part.Target, digest) : new Done(Files.Did.Made, part.Target, null, digest, From: part.Source));
            known.Add(part.Target);   // a copy that was mended is in the diary twice
        }

        if (OnlyLeftovers) return true;

        foreach (var (from, to) in folders)
            if (!known.Contains(to) && Digest.Of(disk, to) is { } digest) Did(carries ? new Done(Files.Did.Carried, from, to, digest) : new Done(Files.Did.Made, to, null, digest, From: from));

        foreach (string gone in deleted)
        {
            if (Step.Actions.Any(a => a.What == Files.Did.Final && a.Path == gone)) continue;
            if (Look(gone) is not { } still) Did(new Done(Files.Did.Final, gone));
            else if (still.Entry.IsRealFolder) Step.HasFinal = true;   // nobody wrote down how much of it is gone already
        }

        foreach (string gone in emptied)
            if (Look(gone) == null && !Step.Actions.Any(a => a.What == Files.Did.Emptied && a.Path == gone)) Did(new Done(Files.Did.Emptied, gone));

        Step.Count = Math.Max(1, Step.Work.Count);
        Step.FirstName = Step.Work.Count > 0 ? Paths.Name(Step.Work[0].Source) : "";
        return true;

        // Somebody agreed that this file goes when the new one is there, and it is there: whole, with its name, and only the last step is missing.
        bool FinishReplacing(string at, string target, string replaced)
        {
            if (Look(at) is not { } old || $"{old.Size} {old.Modified}" != replaced || Look(target) is not { Entry.IsRealFolder: false } there) return false;
            bool copied = parts.Any(p => p.Target == target && replacing.Contains(p.At) && Look(p.At) == null
                && (running == JobKind.AddToZip || Look(p.Source) is { } s && s.Size == there.Size && Math.Abs(s.Modified - there.Modified) <= 2 * TimeSpan.TicksPerSecond));
            bool moved = moves.Any(m => m.To == target && Look(m.From) == null);
            if (!copied && !moved) return false;
            try { disk.FlushFolder(Paths.Parent(target)!); disk.DeleteFile(at, old); } catch (DiskException) { return false; }
            Did(new Done(Files.Did.Final, target));
            return true;
        }

        // The power went away between the name and the content. Such a file has the date of its original, and what differs is missing: zeros, or the end.
        // So nothing is in it that the original does not have. It is copied again. Both can have another name or place by now.
        void Mend(HalfCopy part)
        {
            foreach (string target in Places(part.Target))
                try
                {
                    if (Look(target) is { Entry: { IsFolder: false, IsLink: false } } there && (target == part.Target || HasDate(there, part.Modified))) MendAt(target, there, part);
                }
                catch (DiskException) { if (part.Size >= 0) Problems.Add(new Problem(target, ProblemKind.MayBeTorn)); }
        }

        void MendAt(string target, Info there, HalfCopy part)
        {
            foreach (string source in Places(part.Source))
            {
                if (source == target || Look(source) is not { Entry: { IsFolder: false, IsLink: false } } whole) continue;
                if (there.IsSameFile(whole) || there.Size > whole.Size || !HasDate(there, whole.Modified) || IsTorn(source, target, there, whole) is not { } torn) continue;
                if (!torn) return;
                string token = Parts.NewToken();
                try { if (Renewal.Do(disk, token, 1, Say, source, target, there, false, CancellationToken.None)) return; } catch (DiskException) { }
                // No room, say. A file that only looks like one is worse than none.
                disk.DeleteFile(target, there);
                Problems.Add(new Problem(source, ProblemKind.CheckFailed));
                return;
            }
            // Without the original it stays as it is: it may be all there is.
            if (part.Size >= 0 && HasDate(there, part.Modified) && (there.Size < part.Size || HasEmptyPart(target, there.Size))) Problems.Add(new Problem(target, ProblemKind.MayBeTorn));
        }

        List<string> Places(string path) => trail?.From(path) ?? [path];

        static bool HasDate(Info there, long date) => Math.Abs(there.Modified - date) <= 2 * TimeSpan.TicksPerSecond;

        // null: something else is in it.
        bool? IsTorn(string source, string target, Info there, Info whole)
        {
            bool torn = there.Size < whole.Size;
            byte[] left = new byte[1 << 16], right = new byte[1 << 16];
            using var original = disk.Open(source);
            using var copy = disk.Open(target);
            for (long at = 0; at < there.Size;)
            {
                int n = original.Read(at, left), m = 0;
                for (int more; m < n && (more = copy.Read(at + m, right.AsSpan(m, n - m))) > 0;) m += more;
                if (n == 0 || m < n && at + m < there.Size) return null;
                for (int i = 0; i < m; i++)
                    if (left[i] != right[i]) { if (right[i] != 0) return null; torn = true; }
                at += n;
            }
            return torn;
        }

        // A sector with nothing in it. Some files have those by right, so this is only "perhaps".
        bool HasEmptyPart(string path, long size)
        {
            byte[] data = new byte[1 << 16];
            using var file = disk.Open(path);
            for (long at = 0; at < size;)
            {
                int n = 0;
                for (int more; n < data.Length && (more = file.Read(at + n, data.AsSpan(n))) > 0;) n += more;
                if (n == 0) return true;
                for (int i = 0; i < n; i += 512) if (!data.AsSpan(i, Math.Min(512, n - i)).ContainsAnyExcept((byte)0)) return true;
                at += n;
            }
            return false;
        }

        void FindTrashed()
        {
            // Before the new files: what was put away made room for one of them, and Undo goes backwards.
            var unknown = trashed.Where(p => !inTrash.Contains(p)).Distinct().ToList();
            if (unknown.Count == 0) return;
            IReadOnlyList<TrashedItem> all = [];
            try { all = trash.List(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            foreach (string gone in unknown)
                if (all.Where(t => t.From == gone && t.DeletedUtc >= Step.StartedUtc.AddSeconds(-5)).MaxBy(t => t.DeletedUtc) is { } item) Did(Done.Trashed(gone, item));
        }
    }

    private Info? Look(string at) => disk.Look(at);

    private void Say(string[] line)
    {
        if (diary == null) return;
        diary.Write(System.Text.Encoding.UTF8.GetBytes(Journal.Encode(line)));
        diary.Flush(true);
    }

    /// <summary>For an Undo that was cut off right after it had taken this back, and before it could write that down.</summary>
    public bool IsTakenBack(Done done)
    {
        try
        {
            return done.What switch
            {
                Files.Did.Made or Files.Did.Refilled => Look(done.Path) == null,
                Files.Did.Trashed or Files.Did.Moved or Files.Did.Renamed or Files.Did.Carried => Look(done.Other!) == null && Look(done.Path) != null,
                Files.Did.Restored => Look(done.Other!) == null,
                Files.Did.Emptied => Look(done.Path) != null,
                _ => false,
            };
        }
        catch (DiskException) { return false; }
    }

    private static bool IsBelow(string target, HashSet<string> folders)
    {
        for (string? up = Paths.Parent(target); up != null; up = Paths.Parent(up)) if (folders.Contains(up)) return true;
        return false;
    }

    /// <summary>The drive is not plugged in, which is something else than a folder that somebody removed.</summary>
    private bool IsAway(string folder)
    {
        try
        {
            if (disk.LookThrough(folder) != null) return false;
            if (OperatingSystem.IsWindows()) return disk.LookThrough(Paths.Root(folder)) == null;
            string[] names = folder.Split('/');
            int depth = folder.StartsWith("/run/media/") ? 5 : folder.StartsWith("/media/") ? 4 : folder.StartsWith("/Volumes/") || folder.StartsWith("/mnt/") ? 3 : 0;
            return depth > 0 && names.Length >= depth && disk.LookThrough(string.Join('/', names.Take(depth))) == null;
        }
        catch (DiskException) { return true; }
    }
}
