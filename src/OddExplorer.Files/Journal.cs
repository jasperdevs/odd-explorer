using System.Globalization;
using System.Text;

namespace OddExplorer.Files;

internal enum Did
{
    /// <summary>Path is new (copy, new file or folder, shortcut). Undo: to the trash, when it is unchanged.</summary>
    Made,
    /// <summary>Path went to the trash as Other. Undo: restore.</summary>
    Trashed,
    /// <summary>Path became Other, inside a drive. Undo: back, with a question when something is in the way.</summary>
    Moved,
    /// <summary>The same through Rename: many of these can form circles, so they are taken back together.</summary>
    Renamed,
    /// <summary>Path was copied to Other on another drive, and is removed at its old place or about to be. Undo: move it back.</summary>
    Carried,
    /// <summary>The empty folder Path was removed after everything in it had moved. Undo: make it again.</summary>
    Emptied,
    /// <summary>The opposite: Path was made again, for things to come back into it. Redo: it goes, when it is empty.</summary>
    Refilled,
    /// <summary>Path in the trash was put back as Other. Undo: to the trash again, when it is unchanged.</summary>
    Restored,
    /// <summary>It was Trashed, and another job has put it back since. Nothing to do; when that job is taken back, it is Trashed again.</summary>
    Back,
    /// <summary>Path was deleted or replaced for good, on a drive without a trash. Undo can only say so.</summary>
    Final,
}

/// <param name="From">Made: what it is a copy of, so that a copy that was cut off goes on in the same place.</param>
/// <param name="Time">Trashed: the date of the file, because the trash may give its name there to another one later. 0: not known, or a folder.</param>
internal sealed record Done(Did What, string Path, string? Other = null, Digest Digest = default, long Time = 0, string? From = null)
{
    public static Done Trashed(string path, TrashedItem item) => new(Did.Trashed, path, item.Path, default, item.Entry.IsFolder || item.Entry.IsLink ? 0 : item.Entry.ModifiedTicksUtc);
}

/// <summary>Something that can be undone, in memory and as a file.</summary>
internal sealed class StoredStep
{
    public required JobKind Kind;
    public List<Item> Work = [];
    public List<Done> Actions = [];
    public DateTime StartedUtc;
    public int Count, FolderCount;
    public string FirstName = "";
    /// <summary>See UndoStep.</summary>
    public string? Folder, From;
    /// <summary>It came from Undo, so it belongs to Redo.</summary>
    public bool ForRedo;
    /// <summary>Folders at the target that were new or that somebody agreed to merge into. true: new, with everything below.</summary>
    public Dictionary<string, bool> Folders = [];
    /// <summary>"number-token.step": its place among the others, and who it is for all apps.</summary>
    public string Name = "";
    /// <summary>Where it is now, claimed or not. null: it could not be saved, and only this app knows it.</summary>
    public string? File;
    /// <summary>Nothing is left to take back: see Did.Back.</summary>
    public bool IsBack => Actions.Count > 0 && Actions.All(a => a.What == Did.Back);
    /// <summary>What an Undo or Redo of this step had moved only half when it was cut off. Taking this back cleans that up.</summary>
    public string? HalfOf;
    /// <summary>Newer ones that other apps (the values) were working on when this one was taken. If such an app dies, it is their turn first.</summary>
    public Dictionary<string, string> Newer = [];
    /// <summary>The same as the file says it, when only the head was read.</summary>
    public bool WasBack;
    /// <summary>Something was deleted for good, or that had begun.</summary>
    public bool HasFinal;
    /// <summary>See Job.</summary>
    public bool TakesOver;
}

/// <summary>
/// The diary of one job: lines that are only ever added. Every line ends with a check number, so that a half written last line is seen.
/// What a line promises is on the disk before the step it is about, wherever a lost line could cost a file (Flush).
/// A finished job becomes a short ".step" file for Undo; a ".job" file that nobody has open belongs to a job that was cut off.
/// </summary>
internal sealed class Journal : IDisposable
{
    private readonly FileStream? _file;      // null: the folder of the app cannot be written to
    private readonly StringBuilder _lines = new();
    private readonly object _gate = new();
    private string? _folder, _sourceFolder;
    private bool _isClosed;
    private readonly HashSet<string> _kept = [];
    private readonly Func<bool>? _isCut;
    public string Token { get; } = Parts.NewToken();
    public string Path { get; private set; }
    /// <summary>How many lines of Part there are.</summary>
    public int PartCount { get; private set; }

    /// <summary>
    /// When this computer was started, more or less. It is in the first line of a diary: only when the power was gone since then can a file have lost
    /// its content, and has to be looked at.
    /// </summary>
    public static long BootTime() => DateTime.UtcNow.Ticks - Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
    /// <summary>Doubt counts as yes: a clock that was set anew looks the same.</summary>
    public static bool WasOff(string[] head, long boot) => head.Length < 8 || !long.TryParse(head[7], out long then) || Math.Abs(then - boot) > 30 * TimeSpan.TicksPerSecond;

    public Journal(string folder, JobKind kind, JobKind original, bool forRedo, IReadOnlyList<Item> work, string? undoes, Func<bool>? isCut = null, string session = "", bool takesOver = false, long? boot = null)
    {
        _isCut = isCut;
        Path = System.IO.Path.Combine(folder, $"{NextNumber()}-{Token}-{session}.job");
        // Nobody else may open it for writing: that is how another running app sees that this job is alive.
        try { _file = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, 1); }   // Delete: it can get another name while it is open (Outlive)
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Line("H", "1", kind.ToString(), original.ToString(), forRedo ? "1" : "0", DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture), undoes ?? "", (boot ?? BootTime()).ToString(CultureInfo.InvariantCulture));
        foreach (var item in work) Line("W", item.Source, item.ToFolder ?? "", item.Name ?? "");
        if (takesOver) Line("Q");
        Write();
        Parts.Begin(Token);
    }

    private static long _last;
    /// <summary>Later files have larger numbers, also after the clock was set back within this run.</summary>
    public static string NextNumber()
    {
        long last, next;
        do { last = Interlocked.Read(ref _last); next = Math.Max(last + 1, DateTime.UtcNow.Ticks); } while (Interlocked.CompareExchange(ref _last, next, last) != last);
        return next.ToString("d19", CultureInfo.InvariantCulture);
    }

    /// <summary>The numbers of a new run are behind all that are there, even when the clock was set back in between.</summary>
    public static void StartAfter(long number) { long last; while ((last = Interlocked.Read(ref _last)) < number && Interlocked.CompareExchange(ref _last, number, last) != last) { } }

    // ---- Lines ----

    private void Line(params string[] fields) { lock (_gate) _lines.Append(Encode(fields)); }

    internal static string Encode(params string[] fields)
    {
        var line = new StringBuilder();
        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0) line.Append('\t');
            // Names may hold line breaks and halves of letters that UTF-8 cannot write.
            foreach (char c in fields[i])
                if (c < 32 || c == '\\' || char.IsSurrogate(c)) line.Append('\\').Append(((int)c).ToString("x4")); else line.Append(c);
        }
        string text = line.ToString();
        return text + "\t" + ((uint)ContentHash.Of(text)).ToString("x8") + "\n";
    }

    /// <summary>null: this line is not whole.</summary>
    internal static string[]? Decode(string line)
    {
        int cut = line.LastIndexOf('\t');
        if (cut < 0 || line[(cut + 1)..] != ((uint)ContentHash.Of(line[..cut])).ToString("x8")) return null;
        string[] fields = line[..cut].Split('\t');
        for (int i = 0; i < fields.Length; i++)
        {
            if (!fields[i].Contains('\\')) continue;
            var text = new StringBuilder();
            for (int at = 0; at < fields[i].Length; at++)
                if (fields[i][at] == '\\') { text.Append((char)Convert.ToInt32(fields[i].Substring(at + 1, 4), 16)); at += 4; } else text.Append(fields[i][at]);
            fields[i] = text.ToString();
        }
        return fields;
    }

    /// <summary>
    /// To the system: survives the end of the app. false: it could not be written, because the disk is full, say.
    /// The work goes on without: on a full disk it must still be possible to delete something or to move it away.
    /// What is missing then, after the app was cut off as well, is Undo and the removal of a half copy, never a file. Only Keep insists.
    /// </summary>
    public bool Write(bool toDisk = false)
    {
        lock (_gate)
        {
            if (_file == null || _isClosed || _isCut?.Invoke() == true) { _lines.Clear(); return false; }
            long good = _file.Position;
            try
            {
                if (_lines.Length > 0) _file.Write(Encoding.UTF8.GetBytes(_lines.ToString()));
                if (toDisk && _isCut == null) _file.Flush(true);   // the tests end the app, not the power, and have no time to wait for the disk
                _lines.Clear();
                return true;
            }
            catch (IOException)
            {
                // No half line may stay in the middle. The lines come again with the next ones.
                try { _file.SetLength(good); _file.Position = good; } catch (IOException) { }
                return false;
            }
        }
    }

    /// <summary>To the disk: survives the end of the power too.</summary>
    public bool Flush() => Write(true);

    /// <summary>A line of Renewal, to the disk.</summary>
    public void Note(string[] line)
    {
        if (line[0] == "D") (_folder, _sourceFolder) = (line[1], line[2]);
        if (line[0] == "P") PartCount++;
        Line(line);
        Flush();
    }

    /// <summary>A part is about to be made. Write or Flush before it is.</summary>
    /// <param name="isTaken">Another file has the name now, and is to be replaced. Then the target counts as ours only after Replacing.</param>
    /// <param name="straight">The original, when the copy gets its name before the disk has it. After a power cut this tells how it should be.</param>
    /// <returns>Its number.</returns>
    public int Part(string part, string source, string target, bool isTaken = false, Entry? straight = null)
    {
        string folder = Paths.Parent(part)!, sourceFolder = Paths.Parent(source)!;
        if (folder != _folder || sourceFolder != _sourceFolder) Line("D", _folder = folder, _sourceFolder = sourceFolder);
        if (straight is { } whole) Line("P", Paths.Name(part), Paths.Name(source), Paths.Name(target), "", whole.Size.ToString(CultureInfo.InvariantCulture), whole.ModifiedTicksUtc.ToString(CultureInfo.InvariantCulture));
        else Line("P", Paths.Name(part), Paths.Name(source), Paths.Name(target), isTaken ? "1" : "");
        return PartCount++;
    }

    /// <summary>
    /// Copies that have their names now, what only they have (Disk.Mark), and what their originals were like when they were read. The line "P" is older: in the same job an
    /// original can have been replaced since.
    /// </summary>
    public void Named(IEnumerable<(int Part, string Mark, Info Original)> copies)
    {
        foreach (var (part, mark, original) in copies) Line("n", part.ToString(CultureInfo.InvariantCulture), mark, original.Size.ToString(CultureInfo.InvariantCulture), original.Modified.ToString(CultureInfo.InvariantCulture));
        Write();
    }

    /// <summary>Of the first so many parts, all that got their names are on the disk. Before this line a file can lose its content with the power, though its name is there.</summary>
    /// <param name="open">Except these. true: the disk could not take it.</param>
    public void Settled(int parts, IReadOnlyDictionary<int, bool> open)
    {
        Line(Settling(parts, open));
        Flush();
    }
    internal static string[] Settling(int parts, IReadOnlyDictionary<int, bool> open) =>
        ["Y", parts.ToString(CultureInfo.InvariantCulture), string.Join(' ', open.Select(o => o.Key.ToString(CultureInfo.InvariantCulture) + (o.Value ? "!" : "")))];
    /// <summary>The part is complete and on the disk, and what has its name now is about to be put away.</summary>
    public void Replacing(string part, string target) { Line("R", part, target); Flush(); }
    /// <summary>A file of the person gets a name for a moment.</summary>
    /// <param name="replaced">It makes room for another file, and somebody agreed that it goes when that one is there. As it was then.</param>
    public void Keep(string kept, string original, string final, Info? replaced = null)
    {
        Line("K", kept, original, final, replaced == null ? "" : replaced.Value.Size + " " + replaced.Value.Modified);
        if (!Flush()) throw new DiskException(ProblemKind.WriteError, 0, Path);   // nobody would find it again
        _kept.Add(kept);
    }
    public void Kept(string kept) { _kept.Remove(kept); Line("k", kept); Write(); }
    public void AboutToMove(string from, string to, bool rename) { Line("I", rename ? "r" : "m", from, to); Write(); }
    /// <summary>What was in this folder has moved, and the empty folder goes now.</summary>
    public void AboutToEmpty(string folder) { Line("Z", folder); Write(); }
    /// <summary>For good, with everything in it.</summary>
    public void AboutToDelete(string path) { Line("F", path); Write(); }
    /// <summary>Out of the trash, to a name that is free.</summary>
    public void AboutToRestore(string item, string to, Info info) { Line("G", item, to, info.Size + " " + info.Modified); Write(); }
    /// <summary>A folder with a strange name is about to be made, for what comes out of the archive.</summary>
    public void Stage(string folder, string archive) { _kept.Add(folder); Line("S", folder, archive); Flush(); }
    public void Unstaged(string folder) { _kept.Remove(folder); Line("s", folder); Write(); }
    public void AboutToTrash(string path) { Line("T", path); Write(); }
    /// <summary>A new folder at the target, or one that may be merged into.</summary>
    public void Folder(string from, string to, bool isNew, bool top) { Line("B", from, to, isNew ? "1" : "0", top ? "1" : "0"); Write(); }
    public void Did(Done done) { Line(Fields(done)); Write(); }
    private static string[] Fields(Done done) => ["A", done.What.ToString(), done.Path, done.Other ?? "", done.Digest.ToString(), done.Time.ToString(CultureInfo.InvariantCulture), done.From ?? ""];
    /// <summary>The last action was taken back at once, because the step after it failed.</summary>
    public void DidNot() { Line("X"); Write(); }
    /// <summary>For Undo: how many actions the step has, because the numbers in Undid count from there.</summary>
    public void Undoing(int count) { Line("V", count.ToString(CultureInfo.InvariantCulture)); Write(); }
    /// <summary>For Undo: what an earlier try had brought half, and nobody has changed since. After the first file of this try that cannot be seen any more.</summary>
    public void Joins(List<Done> halves) { if (halves.Count == 0) return; foreach (var a in halves) Line("J", a.Path, a.Other!); Write(); }
    /// <summary>For going on after a cut: until HasTakenOver this file still says it all, and nothing was done.</summary>
    public void TakesOver(string name) { Line("O", name); Write(); }
    public void HasTakenOver() { Line("o"); Write(); }
    /// <summary>For Undo: this action of the original step is taken back.</summary>
    public void Undid(int index) { Line("U", index.ToString(CultureInfo.InvariantCulture)); Write(); }

    /// <summary>
    /// The job has finished, and what Undo needs is saved. true: this file can go. Not when the drive was pulled out: then half copies are left on it,
    /// or even a file under a strange name, and a later start of the app puts that right when the drive is there again.
    /// </summary>
    public bool End(bool driveIsGone)
    {
        bool clean = _kept.Count == 0 && !driveIsGone;
        Line(clean ? "E" : "C");
        Write();
        return clean;
    }

    /// <summary>The job is over, but not all that it made is certainly on the disk: a ".late" file, which is none of the things that people are asked about.</summary>
    public void Outlive()
    {
        string late = System.IO.Path.ChangeExtension(Path, ".late");
        try { if (_file != null) { System.IO.File.Move(Path, late); Path = late; } }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // under the old name it says the same
    }

    public void Dispose()
    {
        Write();
        lock (_gate) { _isClosed = true; try { _file?.Dispose(); } catch (IOException) { } }
        Parts.End(Token);
    }

    // ---- Finished steps ----

    /// <summary>Writes a step into its file, which is replaced as a whole.</summary>
    public static void Save(Shelf shelf, string path, StoredStep step)
    {
        bool isCut = System.IO.Path.GetFileName(path).Contains(".cut", StringComparison.Ordinal);
        var text = new StringBuilder();
        text.Append(Encode("H", "1", step.Kind.ToString(), step.Kind.ToString(), step.ForRedo ? "1" : "0", step.StartedUtc.Ticks.ToString(CultureInfo.InvariantCulture), ""));
        text.Append(Encode("N", step.Count.ToString(CultureInfo.InvariantCulture), step.FirstName, step.IsBack ? "1" : "", step.HalfOf ?? "", step.Folder ?? "", step.From ?? "", step.FolderCount.ToString(CultureInfo.InvariantCulture)));
        if (isCut) foreach (var item in step.Work) text.Append(Encode("W", item.Source, item.ToFolder ?? "", item.Name ?? ""));
        if (isCut) foreach (var (path2, isNew) in step.Folders) text.Append(Encode("M", path2, isNew ? "1" : "0"));
        foreach (var done in step.Actions) text.Append(Encode(Fields(done)));
        if (step.HasFinal) text.Append(Encode("L"));
        if (isCut && step.TakesOver) text.Append(Encode("Q"));
        text.Append(Encode("E"));
        shelf.Write(path, text.ToString());
        step.File = path;
    }

    /// <summary>The job is over in good order, and what Undo needs is saved.</summary>
    public static bool HasEnded(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            string end = Encode("E");
            byte[] last = new byte[end.Length + 1];
            if (file.Length < last.Length) return false;
            file.Position = file.Length - last.Length;
            file.ReadExactly(last);
            return Encoding.ASCII.GetString(last) == "\n" + end;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>All good lines. More can be written after the last of them.</summary>
    public static List<string[]> ReadLines(FileStream file)
    {
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        var lines = ReadLines(Encoding.UTF8.GetString(data));
        int good = 0;
        for (int i = 0; i < lines.Count && good < data.Length; good++) if (data[good] == '\n') i++;
        file.Position = good;
        if (good < data.Length && file.CanWrite) file.SetLength(good);
        return lines;
    }

    public static List<string[]> ReadLines(string text)
    {
        var lines = new List<string[]>();
        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0) continue;
            if (Decode(line) is not { } fields) break;   // cut off here: whatever it was about has not begun
            lines.Add(fields);
        }
        return lines;
    }

    public static Done ToDone(string[] f) => new(Enum.Parse<Did>(f[1]), f[2], f[3] == "" ? null : f[3], Digest.Parse(f[4]), long.Parse(f[5], CultureInfo.InvariantCulture), f.Length > 6 && f[6] != "" ? f[6] : null);
    public static Item ToItem(string[] f) => new(f[1], f[2] == "" ? null : f[2], f[3] == "" ? null : f[3]);

    /// <summary>null: not a whole step.</summary>
    /// <param name="onlyHead">What it is about, without the actions: those can be very many.</param>
    public static StoredStep? Load(string path, string name, bool onlyHead = false)
    {
        try
        {
            var lines = ReadLines(Shelf.Text(path, onlyHead ? 8192 : int.MaxValue));
            if (lines.Count < 2 || lines[0][0] != "H" || lines[1][0] != "N" || !onlyHead && lines[^1][0] != "E") return null;
            var step = new StoredStep { Kind = Enum.Parse<JobKind>(lines[0][2]), ForRedo = lines[0][4] == "1", StartedUtc = new DateTime(long.Parse(lines[0][5], CultureInfo.InvariantCulture), DateTimeKind.Utc), File = path, Name = name };
            foreach (string[] f in onlyHead ? lines.Take(2) : lines)
                switch (f[0])
                {
                    case "N": step.Count = int.Parse(f[1], CultureInfo.InvariantCulture); step.FolderCount = int.Parse(f[7], CultureInfo.InvariantCulture); step.FirstName = f[2]; step.WasBack = f[3] == "1"; step.HalfOf = f[4] != "" ? f[4] : null; step.Folder = f[5] != "" ? f[5] : null; step.From = f[6] != "" ? f[6] : null; break;
                    case "W": step.Work.Add(ToItem(f)); break;
                    case "M": step.Folders[f[1]] = f[2] == "1"; break;
                    case "A": step.Actions.Add(ToDone(f)); break;
                    case "L": step.HasFinal = true; break;
                    case "Q": step.TakesOver = true; break;
                }
            return step;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or IndexOutOfRangeException or OverflowException) { return null; }
    }
}
