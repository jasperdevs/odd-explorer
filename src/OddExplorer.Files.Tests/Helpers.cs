using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace OddExplorer.Files.Tests;

/// <summary>A folder of the test's own in the temp folder, gone at the end.</summary>
public sealed class Temp : IDisposable
{
    public string Root { get; }

    public Temp(string? inFolder = null)
    {
        Root = Path.Combine(inFolder ?? Path.Combine(Path.GetTempPath(), "oddexplorer-files-tests"), Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Root);
        Root = Real(Root);
    }

    /// <summary>On a Mac the temp folder is behind a link (/var → /private/var).</summary>
    private static string Real(string path)
    {
        if (!OperatingSystem.IsMacOS()) return path;
        return path.StartsWith("/var/") ? "/private" + path : path;
    }

    public string this[string name] => Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));

    public string File(string name, string text = "text", DateTime? modified = null) => File(name, Encoding.UTF8.GetBytes(text), modified);

    public string File(string name, byte[] data, DateTime? modified = null)
    {
        string path = this[name];
        Directory.CreateDirectory(Paths.Raw(Paths.Parent(path)!));
        System.IO.File.WriteAllBytes(Paths.Raw(path), data);
        if (modified is { } when) System.IO.File.SetLastWriteTimeUtc(Paths.Raw(path), when);
        return path;
    }

    public string Folder(string name) { string path = this[name]; Directory.CreateDirectory(Paths.Raw(path)); return path; }
    public string Text(string name) => System.IO.File.ReadAllText(Paths.Raw(this[name]));
    public bool Has(string name) => Disk.Real.Look(this[name]) != null;

    /// <summary>Every file below a folder with its content, every folder with "/".</summary>
    public SortedDictionary<string, string> Tree(string name = "")
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var files = new List<(string Name, string Path)>();
        void Walk(string folder, string start) => Disk.Real.List(folder, e =>
        {
            string path = Paths.Join(folder, e.Name), relative = start + e.Name;
            if (e.IsLink) all[relative] = "→" + Disk.Real.LinkText(path);
            else if (relative == "_journal") return;   // held open by whoever is at work
            else if (e.IsFolder) { all[relative + "/"] = ""; Walk(path, relative + "/"); }
            else files.Add((relative, path));
        });
        Walk(name == "" ? Root : this[name], "");
        // Opening is slow where a virus scanner looks at each file: many at once then.
        var texts = new string[files.Count];
        if (files.Count < 500) for (int i = 0; i < files.Count; i++) texts[i] = ReadShort(files[i].Path);
        else Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => texts[i] = ReadShort(files[i].Path));
        for (int i = 0; i < files.Count; i++) all[files[i].Name] = texts[i];
        return all;
    }

    private static string ReadShort(string path)
    {
        using var file = new FileStream(Paths.Raw(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 100_000) return file.Length + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return Encoding.Latin1.GetString(data);
    }

    public string[] Names(string name = "")
    {
        var list = new List<string>();
        Disk.Real.List(name == "" ? Root : this[name], e => list.Add(e.Name));
        return [.. list.Order(StringComparer.Ordinal)];
    }

    /// <summary>Nothing of ours may be left anywhere.</summary>
    public void NoLeftovers() => Assert.DoesNotContain(Tree().Keys, k => k.Contains("oddexplorer-part") || k.Contains("oddexplorer-kept"));

    public void Dispose()
    {
        for (int i = 0; ; i++)
            try
            {
                if (!OperatingSystem.IsWindows()) foreach (string folder in Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories)) if (new DirectoryInfo(folder).LinkTarget == null) System.IO.File.SetUnixFileMode(folder, (UnixFileMode)0x1C0);
                FreedesktopTrash.Wipe(Disk.Real, Root);
                return;
            }
            catch (IOException) when (i < 20) { Thread.Sleep(100); }
            catch (IOException) { return; }
    }
}

/// <summary>
/// A clock for "this takes too long". The tests run at low priority, and beside a busy program each of their threads may have to wait for seconds
/// for its turn, though nothing hangs. So this counts how long a thread of ours got on, not what the clock on the wall says: when it is slow
/// here, everything is, and something that really hangs is still found.
/// </summary>
internal readonly struct Fair
{
    private static long _beats;
    static Fair() => new Thread(() =>
    {
        while (true)
        {
            long at = Stopwatch.GetTimestamp();
            Thread.Sleep(10);
            Interlocked.Add(ref _beats, (long)Math.Min(Stopwatch.GetElapsedTime(at).TotalMilliseconds, 30));
        }
    }) { IsBackground = true, Name = "Fair" }.Start();

    private readonly long _since;
    private Fair(long since) => _since = since;
    public static Fair Start() => new(Interlocked.Read(ref _beats));
    public double Seconds => (Interlocked.Read(ref _beats) - _since) / 1000.0;

    public static bool Wait(Task task, double seconds)
    {
        var clock = Start();
        while (!task.Wait(20)) if (clock.Seconds > seconds) return task.IsCompleted;
        return true;
    }
}

/// <summary>Jobs with a trash and a journal of their own, on a disk that can be told to fail.</summary>
internal sealed class Bench : IDisposable
{
    public readonly Temp Temp = new();
    public readonly FaultDisk Disk = new();
    public FreedesktopTrash Trash;
    public FileJobs Jobs;
    public readonly ConcurrentQueue<Question> Asked = new();

    private readonly int _patience;

    public Bench(bool verify = true, int patience = 10_000)
    {
        _patience = patience;
        Trash = new FreedesktopTrash(Disk, Temp["_trash"], true);
        Jobs = Open(verify);
    }

    public FileJobs Open(bool verify = true) => new(new FileJobsOptions { JournalFolder = Temp["_journal"], Trash = Trash, Disk = Disk, Verify = verify, Patience = _patience, IsCut = () => Disk.IsCut, BeforeShelf = Disk.ShelfStep, BootTime = Disk.BootTime });

    /// <summary>As if the app had been closed and started again.</summary>
    public void Restart()
    {
        Jobs.DisposeAsync().AsTask().Wait();
        Disk.IsCut = false;
        Disk.CutAt = 0;
        Jobs = Open();
        Jobs.Ready.Wait();
        Quiet();
    }

    /// <summary>The next start, without waiting for what it still has to do.</summary>
    public void Reopen() { Disk.IsCut = false; Disk.CutAt = 0; Jobs = Open(); Jobs.Ready.Wait(); }

    /// <summary>Until nothing goes on behind the jobs. Reading back lets everybody else use the disk first, so on a busy computer it can take minutes.
    /// What must not happen is that it stands still.</summary>
    public void Quiet()
    {
        Fair clock = Fair.Start(), all = clock;
        int steps = Disk.StepCount;
        while (!Jobs.Behind.IsQuiet || !Jobs.IsBusy && Jobs.All.Any(j => j.IsChecking)) { Thread.Sleep(0); if (steps != Disk.StepCount) (steps, clock) = (Disk.StepCount, Fair.Start()); if (clock.Seconds > 60 || all.Seconds > 600) throw new TimeoutException($"Something is still going on behind the jobs.\n{Disk.Trail()}"); }
    }

    /// <summary>Makes a folder that behaves like a drive of its own.</summary>
    public string Drive(string name, bool capitals = false, long free = long.MaxValue)
    {
        string path = Temp.Folder(name);
        Disk.Drives.Add(new FaultDisk.FakeDrive(path, (ulong)(Disk.Drives.Count + 1000), free) { CapitalsCount = capitals });
        return path;
    }

    /// <param name="waits">Also for what goes on behind it.</param>
    public Job Run(Job job, Func<Question, Choice>? answer = null, bool forAll = false, string? newName = null, bool waits = true)
    {
        var clock = Fair.Start();
        while (!job.Completion.Wait(1))
        {
            if (clock.Seconds > 60) throw new TimeoutException($"{job.Kind} is still {job.State}: {job.CurrentPath}\n{Disk.Trail()}");
            if (job.Question is not { } question) continue;
            Asked.Enqueue(question);
            if (answer == null) { question.Answer(Choice.Cancel); throw new InvalidOperationException($"Nobody expected a question: {question.Kind} {question.SourcePath} → {question.TargetPath}"); }
            question.Answer(answer(question), forAll, newName);
            while (job.Question == question) Thread.Sleep(0);
        }
        if (waits) Quiet();
        return job;
    }

    /// <summary>Runs it, and nothing may go wrong.</summary>
    public Job Fine(Job? job, Func<Question, Choice>? answer = null, bool forAll = false)
    {
        Run(job!, answer, forAll);
        Assert.True(job!.State == JobState.Done, $"{job.State}: {string.Join("; ", job.Problems)}");
        return job;
    }

    public SortedDictionary<string, string> Tree()
    {
        var all = Temp.Tree();
        foreach (string key in all.Keys.Where(k => k.StartsWith("_trash") || k.StartsWith("_journal")).ToList()) all.Remove(key);
        return all;
    }

    public void Dispose()
    {
        Disk.Fault = null;
        Jobs.DisposeAsync().AsTask().Wait();
        Temp.Dispose();
    }
}

/// <summary>The real disk with a layer in front: any step can fail, folders can be drives, drives can be full, bytes can get lost.</summary>
internal sealed class FaultDisk : Disk
{
    public sealed class FakeDrive(string root, ulong id, long free)
    {
        public readonly string Root = root; public readonly ulong Id = id; public long Free = free;
        public bool CapitalsCount, NoStreams; public bool Gone; public long LargestFile = long.MaxValue;
        public bool Holds(string path) => path == Root || path.StartsWith(Root + Paths.Separator);
    }

    private readonly Disk _real = Real;
    public readonly List<FakeDrive> Drives = [];
    /// <summary>Called before every step with its name and path; what it returns is thrown.</summary>
    public Func<string, string, DiskException?>? Fault;
    /// <summary>The same, only for what goes on behind the jobs.</summary>
    public Func<string, string, DiskException?>? FaultBehind;
    /// <summary>Changes what is written: a bad cable.</summary>
    public Action<string, long, byte[]>? Spoil;
    public Action<string, long>? OnRead;
    /// <summary>Waiting for the disk is most of the time of a small job, and says nothing about whether the steps are right.</summary>
    public bool RealFlush;

    public FakeDrive? On(string path) => Drives.FirstOrDefault(d => d.Holds(path));

    /// <summary>The app is "killed" at this step: just before it, or right after it and before anything about it can be written down.</summary>
    public int CutAt, StepCount;
    public bool CutAfter;
    public volatile bool IsCut;
    private sealed class CutException : Exception;

    private readonly ConcurrentQueue<(long At, string What)> _trail = new();
    /// <summary>The last steps, each with how long it is ago: where a job stands that does not come to an end.</summary>
    public string Trail() => string.Join("\n", _trail.Select(t => $"  {Stopwatch.GetElapsedTime(t.At).TotalMilliseconds,8:0} ms ago: {t.What}"));

    private void Step(string name, string path)
    {
        _trail.Enqueue((Stopwatch.GetTimestamp(), $"{name} {path} ({Thread.CurrentThread.Name})"));
        if (_trail.Count > 40) _trail.TryDequeue(out _);
        if (IsCut) throw new CutException();
        if (Interlocked.Increment(ref StepCount) == CutAt) { IsCut = true; if (!CutAfter) throw new CutException(); }
        if (name == "shelf") return;
        if (On(path) is { Gone: true }) throw new DiskException(name is "look" or "list" ? ProblemKind.Gone : ProblemKind.DriveGone, 1167, path);
        if (Thread.CurrentThread.Name == "Files behind" && FaultBehind?.Invoke(name, path) is { } late) throw late;
        if (Fault?.Invoke(name, path) is { } error) throw error;
    }

    /// <summary>A change in the journal folder is a step too, after which the app may be gone.</summary>
    public void ShelfStep() { try { Step("shelf", ""); } catch (CutException) { throw new IOException("The app is gone."); } }

    private Info? Move(string path, Info? info)
    {
        if (info is not { } i) return info;
        if (On(path) is { } drive) i = i with { Volume = drive.Id };
        return Ids.TryGetValue(path, out var id) ? i with { Id = id } : i;
    }
    /// <summary>The number that a file has, whatever the system says.</summary>
    public readonly ConcurrentDictionary<string, UInt128> Ids = new();

    public override void List(string folder, Action<Entry> each, CancellationToken ct = default) { Step("list", folder); _real.List(folder, each, ct); }
    public override Entry? Get(string path) { if (On(path) is { Gone: true }) return null; Step("get", path); return _real.Get(path); }
    public override Info? Look(string path) { if (On(path) is { Gone: true }) return null; Step("look", path); return Move(path, _real.Look(path)); }
    public override bool IsAway(string folder) => On(folder) is { Gone: true } || base.IsAway(folder);
    public override Info? LookThrough(string path) { if (On(path) is { Gone: true }) return null; return Move(path, _real.LookThrough(path)); }
    public override void CheckFolder(string path) => _real.CheckFolder(path);
    public override bool IsNetwork(string path) => _real.IsNetwork(path);
    public override string Extras(string path) => _real.Extras(path);
    public override string? LinkText(string path) => _real.LinkText(path);
    public override string? WhoLocks(string path) => _real.WhoLocks(path);
    public override byte[]? Origin(string path) => _real.Origin(path);
    public override void MarkOrigin(string path, byte[] note) => _real.MarkOrigin(path, note);

    public override DriveFacts Facts(string folder)
    {
        Step("facts", folder);
        var facts = _real.Facts(folder);
        return On(folder) is { } drive ? facts with { Id = drive.Id, Root = drive.Root, Free = drive.Free, CapitalsCount = drive.CapitalsCount, LargestFile = drive.LargestFile } : facts;
    }

    public override Renaming Rename(string from, string to)
    {
        Step("rename", from); Step("rename to", to);
        if (On(from) != On(to)) return Renaming.OtherDrive;
        var done = _real.Rename(from, to);
        if (done == Renaming.Done && from != to) Forget(to);
        // A copy that was taken back is not followed for ever: when that cannot be done again any more, no paper says that it went to the trash (FILES-NOTES, Known limits).
        if (ForgetsTrash && done == Renaming.Done && to.Contains("_trash")) foreach (string path in _loose.Keys.Union(_bad.Keys)) if (path == from || Paths.IsInside(path, from)) Forget(path);
        // Another name brings nothing to the disk.
        if (done == Renaming.Done) foreach (string path in _loose.Keys) if ((path == from || Paths.IsInside(path, from)) && _loose.TryRemove(path, out bool handed)) _loose[to + path[from.Length..]] = handed;
        if (done == Renaming.Done) foreach (string path in _bad.Keys) if ((path == from || Paths.IsInside(path, from)) && _bad.TryRemove(path, out _)) _bad[to + path[from.Length..]] = true;
        return done;
    }
    public override bool MakeFolder(string path) { Step("make folder", path); return _real.MakeFolder(path); }
    public override void DeleteFile(string path, Info? expected)
    {
        Step("delete", path);
        if (expected is { } e && (On(path) != null || Ids.ContainsKey(path)) && _real.Look(path) is { } real) expected = e with { Volume = real.Volume, Id = Ids.TryGetValue(path, out var id) && id == e.Id ? real.Id : e.Id };
        _real.DeleteFile(path, expected);
        Forget(path);
    }
    public override bool DeleteWhen(string path, Func<Source, bool> check)
    {
        Step("delete", path);
        if (!_real.DeleteWhen(path, file => check(new FaultSource(this, file)))) return false;
        Forget(path);
        return true;
    }
    public override bool DeleteEmptyFolder(string path) { Step("delete folder", path); return _real.DeleteEmptyFolder(path); }
    public override bool CopyLink(string from, string to) { Step("copy link", to); return _real.CopyLink(from, to); }
    public override bool MakeLink(string target, string path, bool toFolder) { Step("make link", path); return _real.MakeLink(target, path, toFolder); }
    public override string? CopyFolderLook(string from, string to) { Step("folder look", to); return _real.CopyFolderLook(from, to); }
    public override Part? Clone(Source source, string path, CancellationToken ct)
    {
        // A Mac copies inside a drive in one call. A test that wants to look on, or that makes drives, needs a copy piece by piece.
        if (Drives.Count > 0 || Spoil != null || OnRead != null) return null;
        Step("clone", path);
        if (_real.Clone(((FaultSource)source).Inner, path, ct) is not { } part) return null;
        _loose[path] = false;   // nobody promises that a clone is on the disk before it is flushed
        return new FaultPart(this, part) { IsWhole = part.IsWhole };
    }
    public override void FlushFolder(string path) { Step("flush folder", path); if (RealFlush) _real.FlushFolder(path); }
    /// <summary>As on Windows: each file has to be handed over, and then all are waited for.</summary>
    public override void FlushContent(string path, bool alone, Func<bool>? hurry = null)
    {
        Bad("flush content", path, () => _loose.ContainsKey(path) ? [path] : []);   // what is there already does not go
        if (RealFlush) _real.FlushContent(path, alone, hurry); else if (_real.Look(path) == null) throw new DiskException(ProblemKind.Gone, 2, path);
        if (alone) _loose.TryRemove(path, out _); else if (_loose.ContainsKey(path)) _loose[path] = true;
    }
    public override void SettleAll(string folder)
    {
        Bad("settle all", folder, () => _loose.Where(f => f.Value).Select(f => f.Key));
        if (RealFlush) _real.SettleAll(folder);
        SettleHanded();
    }
    private void SettleHanded() { foreach (var (path, handed) in _loose) if (handed) _loose.TryRemove(path, out _); }
    public override Source OpenPastMemory(string path) { Bad("read back", path, () => [path]); return new FaultSource(this, _real.OpenPastMemory(path)) { IsBad = _bad.ContainsKey(path) }; }

    /// <summary>
    /// What the disk could not write once stays bad, also when it says the next time that all is well: some systems throw away what they could not write. In their
    /// memory it looks right until the power goes away. Only a new copy helps.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _bad = new(AsHere);
    private void Bad(string step, string path, Func<IEnumerable<string>> files)
    {
        try { Step(step, path); }
        catch (DiskException e) when (step == "read back" ? e.Kind == ProblemKind.ReadError : e.Kind is ProblemKind.WriteError or ProblemKind.NoSpace) { foreach (string file in files().ToList()) if (File.Exists(file)) _bad[file] = true; throw; }
    }
    public bool ForgetsTrash;
    public bool NumbersComeBack = OperatingSystem.IsLinux();
    protected override bool ReusesNumbers => NumbersComeBack;
    /// <summary>Another file has this name now, or none.</summary>
    public void Forget(string path) { _loose.TryRemove(path, out _); _bad.TryRemove(path, out _); }
    /// <summary>The disk has it, whatever happens now.</summary>
    public bool IsSafe(string path) => !_loose.ContainsKey(path) && !_bad.ContainsKey(path);

    /// <summary>Files that have their name, and whose content is only in the memory of the system. true: handed over, but not waited for.</summary>
    private readonly ConcurrentDictionary<string, bool> _loose = new(AsHere);
    /// <summary>As names are compared here: "C.TXT" is written into c.txt.</summary>
    private static readonly StringComparer AsHere = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    public int LooseFiles => _loose.Count;
    private long _boots;
    public long BootTime() => Journal.BootTime() + Interlocked.Read(ref _boots) * TimeSpan.TicksPerDay;
    /// <summary>A minute or so: then the system has written everything by itself, also what somebody had locked when it was to be flushed.</summary>
    public void TimePasses() => _loose.Clear();
    public int Torn;
    /// <summary>The computer was started again, and all was on the disk.</summary>
    public void MoreBoots() { _boots++; _loose.Clear(); _bad.Clear(); }
    /// <summary>The power went away, not only the app: what was not settled lost its content. Zeros, only the beginning, or nothing at all.</summary>
    public void LosePower()
    {
        _boots++;
        foreach (string path in _loose.Keys.Union(_bad.Keys).Order())
        {
            if (!File.Exists(path) || Torn++ % 4 == 3 && !_bad.ContainsKey(path)) continue;   // and some had arrived
            var date = File.GetLastWriteTimeUtc(path);
            byte[] data = File.ReadAllBytes(path);
            // No disk writes half a sector.
            if (Torn % 4 == 0) data = []; else if (data.Length <= 512) Array.Clear(data); else Array.Clear(data, Torn % 4 == 1 ? 0 : data.Length / 2, Torn % 4 == 1 ? data.Length : data.Length - data.Length / 2);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write)) { file.SetLength(0); file.Write(data); }   // parts are hidden, and WriteAllBytes refuses those
            File.SetLastWriteTimeUtc(path, date);
        }
        _loose.Clear();
        _bad.Clear();
    }

    public override Source Open(string path)
    {
        Step("open", path);
        return new FaultSource(this, _real.Open(path));
    }

    public override Part Create(string path, Source? like = null, bool plain = false)
    {
        Step("create", path);
        var part = _real.Create(path, (like as FaultSource)?.Inner, plain);
        _loose[path] = false;
        return new FaultPart(this, part);
    }

    private sealed class FaultSource(FaultDisk disk, Source inner) : Source(inner.Path)
    {
        public Source Inner => inner;
        /// <summary>What the disk has is not what the memory of the system has.</summary>
        public bool IsBad;
        public override Info Info => disk.Move(Path, inner.Info)!.Value;
        public override Info Now() => disk.Move(Path, inner.Now())!.Value;
        public override int Read(long offset, Span<byte> buffer) { disk.Step("read", Path); disk.OnRead?.Invoke(Path, offset); int n = inner.Read(offset, buffer); if (IsBad) buffer[..n].Clear(); return n; }
        public override IReadOnlyList<(long Offset, long Length)>? Data() => inner.Data();
        public override void Dispose() => inner.Dispose();
    }

    private sealed class FaultPart(FaultDisk disk, Part inner) : Part(inner.Path)
    {
        private long _used;
        private void Use(long bytes)
        {
            if (disk.On(Path) is not { } drive) return;
            lock (drive)
            {
                if (drive.Free < bytes) throw new DiskException(ProblemKind.NoSpace, 112, Path);
                if (drive.Free != long.MaxValue) { drive.Free -= bytes; _used += bytes; }
            }
        }
        public override void Reserve(long size, bool holes) { disk.Step("reserve", Path); inner.Reserve(size, holes); }
        public override void Write(long offset, ReadOnlySpan<byte> data)
        {
            disk.Step("write", Path);
            Use(data.Length);
            if (disk.Spoil == null) { inner.Write(offset, data); return; }
            byte[] copy = data.ToArray();
            disk.Spoil(Path, offset, copy);
            inner.Write(offset, copy);
        }
        public override string? CopyLook(Source source)
        {
            disk.Step("copy look", Path);
            string? lost = inner.CopyLook(((FaultSource)source).Inner);
            return disk.On(Path) is { NoStreams: true } && disk._real.Extras(source.Path) is { Length: > 0 } extras ? extras : lost;
        }
        public override void Flush(bool settle, bool others = false)
        {
            disk.Step(settle ? "settle" : "flush", Path);
            if (disk.RealFlush) inner.Flush(settle, others);
            if (settle) disk._loose.TryRemove(Path, out _); else disk._loose[Path] = true;
            if (settle && others) disk.SettleHanded();
        }
        public override void WriteOut() { disk.Step("write out", Path); if (disk.RealFlush) inner.WriteOut(); }
        public override void Rest() { disk.Step("rest", Path); inner.Rest(); }
        public override Source ReadBack() { disk.Step("read back", Path); return new FaultSource(disk, inner.ReadBack()); }
        public override bool Place(string target)
        {
            disk.Step("place", target);
            bool done = inner.Place(target);
            if (done) disk._bad.TryRemove(target, out _);   // another file had that name
            if (done && disk._loose.TryRemove(Path, out bool handed)) disk._loose[target] = handed;
            if (done) Keep();
            return done;
        }
        public override void Dispose()
        {
            if (!Placed && disk.On(Path) is { } drive) lock (drive) { if (drive.Free != long.MaxValue) drive.Free += _used; _used = 0; }
            if (!Placed && !disk.IsCut) disk._loose.TryRemove(Path, out _);
            if (Placed || disk.IsCut) inner.Keep();   // who is killed cannot clean up
            inner.Dispose();
        }
    }
}
