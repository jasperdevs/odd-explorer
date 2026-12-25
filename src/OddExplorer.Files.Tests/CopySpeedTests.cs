using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OddExplorer.Files.Tests;

/// <summary>
/// Our copy beside the ones that people know: Explorer's own (IFileOperation) and robocopy, cp and ditto. Only with ODDEXPLORER_SPEED=1, and best alone.
/// ODDEXPLORER_SPEED_OUT: a file for the table, as Markdown. ODDEXPLORER_SPEED_SCALE=0.1: a tenth of everything, to try it out.
/// </summary>
public class CopySpeedTests
{
    private static readonly double Scale = double.Parse(Environment.GetEnvironmentVariable("ODDEXPLORER_SPEED_SCALE") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
    private static int Some(int count) => Math.Max(1, (int)(count * Scale));

    private static void Say(string text)
    {
        TestContext.Current.TestOutputHelper!.WriteLine(text);
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_SPEED_OUT") is { Length: > 0 } path) File.AppendAllText(path, text + "\n");
    }

    private static readonly (string Name, Action<Temp> Make)[] Trees =
    [
        ("2,000 files of 4 KB", temp => Small(temp, Some(2000), 200)),
        ("10,000 files of 4 KB", temp => Small(temp, Some(10_000), 100)),
        ("1 file of 1 GB", temp => { temp.Folder("from"); Write(temp["from/big"], Math.Max(1 << 20, (long)((1L << 30) * Scale)), new Random(1)); }),
        ("mixed, 3,000 files", temp =>
        {
            // About what a folder with work in it is: mostly small, some pictures, a few large ones.
            var random = new Random(2);
            for (int i = 0; i < Some(3000); i++)
            {
                if (i % 30 == 0) temp.Folder($"from/{i / 300}/{i / 30}");
                long size = i % 100 == 0 ? random.Next(5 << 20, 20 << 20) : i % 10 == 0 ? random.Next(200_000, 4 << 20) : random.Next(100, 60_000);
                Write(temp[$"from/{i / 300}/{i / 30}/{i}.bin"], size, random);
            }
        }),
    ];

    private static void Small(Temp temp, int count, int each)
    {
        var random = new Random(1);
        for (int i = 0; i < count; i++) { if (i % each == 0) temp.Folder("from/" + i / each); Write(temp[$"from/{i / each}/{i}.bin"], 4096, random); }
    }

    private static void Write(string path, long size, Random random)
    {
        byte[] block = new byte[Math.Min(size, 1 << 20)];
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
        for (long at = 0; at < size; at += block.Length) { random.NextBytes(block); file.Write(block, 0, (int)Math.Min(block.Length, size - at)); }
    }

    private static void Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode < 8, $"{program}: {process.ExitCode}");   // robocopy says with 1 to 7 what it did
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid kind, out nint item);

    /// <summary>What Explorer does when somebody pastes, without its window.</summary>
    private static void Explorer(string from, string toFolder, bool moves = false)
    {
        // An extension of some program in the shell can wait for ever, and then only this row is missing.
        var copy = Task.Run(() => RecycleBin.OnShellThread(() => Shell(from, toFolder, moves)));
        if (!copy.Wait(TimeSpan.FromMinutes(3))) throw new TimeoutException("The shell did not end");
    }

    private static int Shell(string from, string toFolder, bool moves)
    {
        var operation = (RecycleBin.IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
        operation.SetOperationFlags(0x4 | 0x10 | 0x200 | 0x400 | 0x100000 | 0x800000);   // no windows, no questions, no extensions of other programs
        var kind = typeof(RecycleBin.IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(from, 0, kind, out nint item));
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(toFolder, 0, kind, out nint folder));
        if (moves) operation.MoveItem(item, folder, null, 0); else operation.CopyItem(item, folder, null, 0);
        Marshal.ThrowExceptionForHR(operation.PerformOperations());
        Marshal.Release(item); Marshal.Release(folder);
        Marshal.FinalReleaseComObject(operation);
        return 0;
    }

    [DllImport("ntdll")] private static extern int NtFlushBuffersFileEx(Microsoft.Win32.SafeHandles.SafeFileHandle file, uint flags, nint parameters, uint size, long[] status);

    /// <summary>What it costs to have small files on the disk, in the ways there are. The one that the library uses is chosen by this.</summary>
    [Fact]
    public void Ways_to_the_disk()
    {
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_SPEED") != "1") Assert.Skip("Only with ODDEXPLORER_SPEED=1");
        int count = Some(2000);
        byte[] data = new byte[4096];
        new Random(3).NextBytes(data);
        static void Flush(FileStream file, uint how) => Assert.Equal(0, NtFlushBuffersFileEx(file.SafeFileHandle, how, 0, 0, new long[2]));
        static FileStream Open(string path) => new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 0);
        void Each(int threads, Action<int> work) => Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = threads }, work);
        Say($"| {count:N0} files of 4 KB, written | 8 at a time | 1 at a time |\n|---|---|---|");
        var ways = new List<(string, Action<string, int>)>
        {
            ("not flushed", (folder, threads) => Each(threads, i => { using var file = Open(folder + "/" + i); file.Write(data); })),
            ("each flushed completely", (folder, threads) => Each(threads, i => { using var file = Open(folder + "/" + i); file.Write(data); file.Flush(true); })),
        };
        if (OperatingSystem.IsWindows())
        {
            void Last(string folder) { using var last = Open(folder + "/last"); last.Write(data); last.Flush(true); }
            ways.Add(("each to the drive (2), one wait", (folder, threads) => { Each(threads, i => { using var file = Open(folder + "/" + i); file.Write(data); Flush(file, 2); }); Last(folder); }));
            ways.Add(("only the content to the drive (1), one wait", (folder, threads) => { Each(threads, i => { using var file = Open(folder + "/" + i); file.Write(data); Flush(file, 1); }); Last(folder); }));
            ways.Add(("all written, then the content of all (1), one wait", (folder, threads) =>
            {
                Each(threads, i => { using var file = Open(folder + "/" + i); file.Write(data); });
                Each(threads, i => { using var file = new FileStream(folder + "/" + i, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 0); Flush(file, 1); });
                Last(folder);
            }));
            ways.Add(("all written and left open, then all to the drive (2), one wait", (folder, threads) =>
            {
                for (int start = 0; start < count; start += 256)
                {
                    var open = new FileStream[Math.Min(256, count - start)];
                    var many = new ParallelOptions { MaxDegreeOfParallelism = threads };
                    Parallel.For(0, open.Length, many, i => { open[i] = Open(folder + "/" + (start + i)); open[i].Write(data); });
                    Parallel.For(0, open.Length, many, i => Flush(open[i], 2));
                    open[^1].Flush(true);
                    Parallel.For(0, open.Length, many, i => open[i].Dispose());
                }
            }));
            ways.Add(("past the memory of the system, one wait", (folder, threads) =>
            {
                Each(threads, i =>
                {
                    var memory = Aligned.Rent(4096);
                    using (var file = new FileStream(folder + "/" + i, FileMode.Create, FileAccess.Write, FileShare.Read, 0, (FileOptions)0x20000000)) file.Write(memory.Span[..4096]);
                    Aligned.Return(memory);
                });
                Last(folder);
            }));
        }
        foreach (var (name, work) in ways)
        {
            string text = $"| {name} |";
            foreach (int threads in new[] { 8, 1 })
            {
                using var temp = new Temp();
                temp.Folder("a"); temp.Folder("b");
                work(temp["a"], threads);   // warms up
                var clock = Stopwatch.StartNew();
                work(temp["b"], threads);
                text += $" {clock.Elapsed.TotalSeconds:0.00} |";
            }
            Say(text);
        }
        Say("");
    }

    [Fact]
    public void Copying_beside_the_system()
    {
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_SPEED") != "1") Assert.Skip("Only with ODDEXPLORER_SPEED=1");
        const int rounds = 3;
        Say($"### Copying, {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} processors, the middle of {rounds} rounds (lowest to highest), in seconds\n");
        foreach (var (name, make) in Trees)
        {
            using var temp = new Temp();
            make(temp);
            temp.Folder("other");
            var timed = new TimedDisk();
            FileJobs Open(Disk disk, string journal) => new(new FileJobsOptions { JournalFolder = temp[journal], Trash = new FreedesktopTrash(Disk.Real, temp["_trash"], true), Disk = disk });
            var jobs = Open(Disk.Real, "_a");
            var watched = Open(timed, "_b");
            var checks = Open(new OtherDrive(temp["other"]), "_c");
            var moved = new OtherDrive(temp["other"]);
            var moving = Open(moved, "_d");
            foreach (var one in new[] { jobs, watched, checks, moving }) one.Ready.Wait();
            string from = temp["from"];
            var behind = Task.CompletedTask;
            void Ours(FileJobs with, string to, bool moves = false)
            {
                var job = moves ? with.Move([temp["to/from"]], temp[to]) : with.Copy([from], temp[to]);
                job.Completion.Wait();
                behind = job.Checked;
                Assert.True(job.State == JobState.Done, string.Join("; ", job.Problems.Take(3)));
            }
            var ways = new List<(string Name, string To, Action Copy)>
            {
                ("ours", "to", () => Ours(jobs, "to")),
                ("ours, checked", "other", () => Ours(checks, "other")),
            };
            if (OperatingSystem.IsWindows())
            {
                ways.Add(("Explorer (IFileOperation)", "to", () => Explorer(from, temp["to"])));
                ways.Add(("robocopy", "to", () => Run("robocopy", from, temp["to/from"], "/E", "/NFL", "/NDL", "/NP")));
                ways.Add(("robocopy /MT:8", "to", () => Run("robocopy", from, temp["to/from"], "/E", "/NFL", "/NDL", "/NP", "/MT:8")));
            }
            else if (OperatingSystem.IsMacOS())
            {
                ways.Add(("cp -R", "to", () => Run("cp", "-R", from, temp["to"])));
                ways.Add(("cp -Rc (clone, like Finder)", "to", () => Run("cp", "-Rc", from, temp["to"])));
                ways.Add(("ditto", "to", () => Run("ditto", from, temp["to/from"])));
            }
            else
            {
                ways.Add(("cp -r", "to", () => Run("cp", "-r", "--reflink=never", from, temp["to"])));
                ways.Add(("cp -r --reflink=auto", "to", () => Run("cp", "-r", "--reflink=auto", from, temp["to"])));
            }
            var late = new Dictionary<string, double>();
            var times = ways.Select(_ => new List<double>()).ToList();
            for (int round = -1; round < rounds; round++)   // the first one only warms up
                for (int i = 0; i < ways.Count; i++)
                {
                    var way = ways[(i + Math.Max(0, round)) % ways.Count];
                    temp.Folder(way.To);
                    Quiet();
                    var clock = Stopwatch.StartNew();
                    way.Copy();
                    double seconds = clock.Elapsed.TotalSeconds;
                    behind.Wait();   // on the disk and checked. Nobody has to wait for that
                    if (round >= 0 && way.Name.StartsWith("ours")) late[way.Name] = clock.Elapsed.TotalSeconds;
                    if (round >= 0) times[ways.IndexOf(way)].Add(seconds);
                    else if (Scale < 1) TestContext.Current.TestOutputHelper!.WriteLine($"{name}, {way.Name}: {seconds:0.00} s");
                    Directory.Delete(temp[way.To + "/from"], true);
                }
            temp.Folder("to");
            Quiet();
            var whole = Stopwatch.StartNew();
            Ours(watched, "to");
            double all = whole.Elapsed.TotalSeconds;
            behind.Wait();
            temp.Folder("other");
            Quiet();
            var move = Stopwatch.StartNew();
            Ours(moving, "other", true);
            late["a move to another drive"] = move.Elapsed.TotalSeconds;
            Directory.Delete(temp["other/from"], true);
            Say($"| {name} | | |\n|---|---|---|");
            for (int i = 0; i < ways.Count; i++) { times[i].Sort(); Say($"| {ways[i].Name} | {times[i][rounds / 2]:0.00} | {times[i][0]:0.00} to {times[i][^1]:0.00} |"); }
            Say("\nUntil all is on the disk too, and checked: " + string.Join(", ", late.Select(l => $"{l.Key} {l.Value:0.00}")) + ".");
            Say($"\nWhere ours spends it (one more round, {all:0.00} s; the seconds of all its threads together): {timed.Told()}");
            Say($"\nWhere the move spends it: {moved.Told()}\n");
            foreach (var one in new[] { jobs, watched, checks, moving }) one.DisposeAsync().AsTask().Wait();
        }
    }

    /// <summary>To a drive that really is another one: ODDEXPLORER_OTHER is a folder there. All of it has to be copied and then deleted.</summary>
    [Fact]
    public void Moving_beside_the_system()
    {
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_SPEED") != "1" || Environment.GetEnvironmentVariable("ODDEXPLORER_OTHER") is not { Length: > 0 } elsewhere) { Assert.Skip("Only with ODDEXPLORER_SPEED=1 and ODDEXPLORER_OTHER"); return; }
        const int rounds = 3;
        Say($"### Moving to another drive, {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} processors, the middle of {rounds} rounds (lowest to highest), in seconds\n");
        foreach (var (name, make) in Trees)
        {
            using var temp = new Temp();
            using var other = new Temp(elsewhere);
            Assert.NotEqual(Disk.Real.Look(temp.Root)!.Value.Volume, Disk.Real.Look(other.Root)!.Value.Volume);
            make(temp);
            var timed = new TimedDisk();
            FileJobs Open(Disk disk, string journal) => new(new FileJobsOptions { JournalFolder = temp[journal], Trash = new FreedesktopTrash(Disk.Real, temp["_trash"], true), Disk = disk });
            var jobs = Open(Disk.Real, "_a");
            var watched = Open(timed, "_b");
            string here = temp["here/from"];
            void Ours(FileJobs with)
            {
                var job = with.Move([here], other.Root);
                job.Completion.Wait();
                Assert.True(job.State == JobState.Done, string.Join("; ", job.Problems.Take(3)));
            }
            var ways = new List<(string Name, Action Move)> { ("ours", () => Ours(jobs)) };
            if (OperatingSystem.IsWindows())
            {
                ways.Add(("Explorer (IFileOperation)", () => Explorer(here, other.Root, true)));
                ways.Add(("robocopy /MOVE", () => Run("robocopy", here, other["from"], "/E", "/MOVE", "/NFL", "/NDL", "/NP")));
            }
            else ways.Add(("mv", () => Run("mv", here, other.Root)));
            double One(Action move)
            {
                jobs.Copy([temp["from"]], temp.Folder("here")).Checked.Wait();
                Quiet();
                var clock = Stopwatch.StartNew();
                move();
                double seconds = clock.Elapsed.TotalSeconds;
                Assert.False(Directory.Exists(here));
                Directory.Delete(other["from"], true);
                return seconds;
            }
            var times = ways.Select(_ => new List<double>()).ToList();
            for (int round = -1; round < rounds; round++)
                for (int i = 0; i < ways.Count; i++)
                {
                    int which = (i + Math.Max(0, round)) % ways.Count;
                    double seconds = One(ways[which].Move);
                    if (round >= 0) times[which].Add(seconds);
                }
            double all = One(() => Ours(watched));
            Say($"| {name} | | |\n|---|---|---|");
            for (int i = 0; i < ways.Count; i++) { times[i].Sort(); Say($"| {ways[i].Name} | {times[i][rounds / 2]:0.00} | {times[i][0]:0.00} to {times[i][^1]:0.00} |"); }
            Say($"\nWhere ours spends it (one more round, {all:0.00} s; the seconds of all its threads together): {timed.Told()}\n");
            foreach (var one in new[] { jobs, watched }) one.DisposeAsync().AsTask().Wait();
        }
    }

    // What the one before has left to write must not be counted for the next.
    private static void Quiet() { if (OperatingSystem.IsWindows()) Thread.Sleep(1500); else { Run("sync"); Thread.Sleep(300); } }

    /// <summary>The real disk, and one folder of it counts as another drive: then what arrives is read back and compared.</summary>
    private sealed class OtherDrive(string root) : TimedDisk
    {
        protected override Info? Seen(string path, Info? info) => info is { } i && Paths.IsInside(path, root) ? i with { Volume = 12345 } : info;
        public override DriveFacts Facts(string folder) => Paths.IsInside(folder, root) ? base.Facts(folder) with { Id = 12345, Clones = false } : base.Facts(folder);
    }

    /// <summary>The real disk with a watch on each kind of step.</summary>
    private class TimedDisk : Disk
    {
        private readonly ConcurrentDictionary<string, (long Ticks, int Count)> _spent = new();
        public string Told() => string.Join(", ", _spent.OrderByDescending(s => s.Value.Ticks).Take(12).Select(s => $"{s.Key} {(double)s.Value.Ticks / Stopwatch.Frequency:0.00} ({s.Value.Count:N0})"));
        protected virtual Info? Seen(string path, Info? info) => info;

        private T Watch<T>(string name, Func<T> work)
        {
            long since = Stopwatch.GetTimestamp();
            try { return work(); }
            finally { long spent = Stopwatch.GetTimestamp() - since; _spent.AddOrUpdate(name, (spent, 1), (_, old) => (old.Ticks + spent, old.Count + 1)); }
        }
        private void Watch(string name, Action work) => Watch(name, () => { work(); return 0; });

        public override void List(string folder, Action<Entry> each, CancellationToken ct = default) => Watch("list", () => Real.List(folder, each, ct));
        public override Entry? Get(string path) => Watch("get", () => Real.Get(path));
        public override Info? Look(string path) => Watch("look", () => Seen(path, Real.Look(path)));
        public override Info? LookThrough(string path) => Watch("look", () => Seen(path, Real.LookThrough(path)));
        public override void CheckFolder(string path) => Real.CheckFolder(path);
        public override bool IsNetwork(string path) => Real.IsNetwork(path);
        public override DriveFacts Facts(string folder) => Watch("facts", () => Real.Facts(folder));
        public override Renaming Rename(string from, string to) => Watch("rename", () => Real.Rename(from, to));
        public override bool MakeFolder(string path) => Watch("make folder", () => Real.MakeFolder(path));
        public override void DeleteFile(string path, Info? expected) => Watch("delete", () => Real.DeleteFile(path, expected));
        public override bool DeleteWhen(string path, Func<Source, bool> check) => Watch("delete", () => Real.DeleteWhen(path, check));
        public override bool DeleteEmptyFolder(string path) => Watch("delete", () => Real.DeleteEmptyFolder(path));
        public override bool CopyLink(string from, string to) => Real.CopyLink(from, to);
        public override bool MakeLink(string target, string path, bool toFolder) => Real.MakeLink(target, path, toFolder);
        public override string? CopyFolderLook(string from, string to) => Watch("folder look", () => Real.CopyFolderLook(from, to));
        public override void FlushFolder(string path) => Watch("flush folder", () => Real.FlushFolder(path));
        public override void FlushContent(string path, bool alone, Func<bool>? hurry = null) => Watch("flush content", () => Real.FlushContent(path, alone, hurry));
        public override Source OpenPastMemory(string path) => Watch("read back", () => new TimedSource(this, Real.OpenPastMemory(path)));
        public override void SettleAll(string folder) => Watch("settle all", () => Real.SettleAll(folder));
        public override Source Open(string path) => Watch("open", () => new TimedSource(this, Real.Open(path)));
        public override Part Create(string path, Source? like = null, bool plain = false) => Watch("create", () => new TimedPart(this, Real.Create(path, (like as TimedSource)?.Inner, plain)));
        public override string Extras(string path) => Real.Extras(path);
        public override string? LinkText(string path) => Real.LinkText(path);
        public override Part? Clone(Source source, string path, CancellationToken ct) => Watch("clone", () => Real.Clone(((TimedSource)source).Inner, path, ct) is { } part ? new TimedPart(this, part) { IsWhole = part.IsWhole } : null);

        private sealed class TimedSource(TimedDisk disk, Source inner) : Source(inner.Path)
        {
            public Source Inner => inner;
            public override Info Info => disk.Seen(Path, inner.Info)!.Value;
            public override Info Now() => disk.Watch("look", () => disk.Seen(Path, inner.Now())!.Value);
            public override unsafe int Read(long offset, Span<byte> buffer)
            {
                int length = buffer.Length;
                fixed (byte* p = buffer) { nint at = (nint)p; return disk.Watch("read", () => inner.Read(offset, new Span<byte>((void*)at, length))); }
            }
            public override IReadOnlyList<(long Offset, long Length)>? Data() => disk.Watch("data", inner.Data);
            public override void Dispose() => disk.Watch("close original", inner.Dispose);
        }

        private sealed class TimedPart(TimedDisk disk, Part inner) : Part(inner.Path)
        {
            public override void Reserve(long size, bool holes) => disk.Watch("reserve", () => inner.Reserve(size, holes));
            public override unsafe void Write(long offset, ReadOnlySpan<byte> data)
            {
                int length = data.Length;
                fixed (byte* p = data) { nint at = (nint)p; disk.Watch("write", () => inner.Write(offset, new ReadOnlySpan<byte>((void*)at, length))); }
            }
            public override string? CopyLook(Source source) => disk.Watch("copy look", () => inner.CopyLook(((TimedSource)source).Inner));
            public override void Flush(bool settle, bool others = false) => disk.Watch(settle ? "settle" : "flush", () => inner.Flush(settle, others));
            public override void Rest() => disk.Watch("close copy", inner.Rest);
            public override Source ReadBack() => disk.Watch("read back", () => new TimedSource(disk, inner.ReadBack()));
            public override bool Place(string target) { bool done = disk.Watch("place", () => inner.Place(target)); if (done) Keep(); return done; }
            public override void Dispose() => disk.Watch("close copy", inner.Dispose);
        }
    }
}
