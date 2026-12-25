using System.Diagnostics;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

/// <summary>
///   speed index &lt;count&gt; [rounds]             the index in C# beside the index in Rust, on the same made-up entries:
///                                         filling, memory, finding a name, saving, loading, pressing out removed ones
///   speed index-tree &lt;folder&gt; [rounds]      the same two on the made-up files that `speed make` made: reading all of them
///                                         into the index, and catching up when nothing changed
/// Rust is asked through the border, as the engine asks it. What the index in Rust takes by itself, without the way
/// there, is measured by core/engine/examples/index.rs on entries that `speed index` can write into a file.
/// </summary>
internal static partial class Program
{
    private readonly record struct Entry(int Parent, string Name, long Size, long Mtime, ushort Flags);

    /// <summary>The entries that MakeIndex puts into an index, as a list. The root is entry 0 and is not in it.</summary>
    private static (string Root, List<Entry> Entries) MakeEntries(int count, int seed = 12345)
    {
        var r = new Random(seed);
        string rootPath = OperatingSystem.IsWindows() ? @"X:\made-up" : "/made-up";
        var entries = new List<Entry>(count);
        var folders = new List<(int Id, int Depth)> { (0, 0) };
        var used = new HashSet<(int, string)>();
        long day = TimeSpan.TicksPerDay, now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        int folderTarget = Math.Max(8, count / 13);
        while (entries.Count < count)
        {
            bool folder = folders.Count < folderTarget && r.Next(13) == 0;
            (int parent, int depth) = r.Next(4) == 0 ? folders[r.Next(folders.Count)] : folders[Math.Max(0, folders.Count - 1 - r.Next(Math.Min(folders.Count, 400)))];
            long mtime = now - (long)(Math.Pow(r.NextDouble(), 3) * 3000) * day;
            if (folder)
            {
                if (depth >= 12) continue;
                string name = r.Next(3) == 0 ? s_words[r.Next(s_words.Length)] + (r.Next(4) == 0 ? "-" + r.Next(100) : "") : s_folders[r.Next(s_folders.Length)];
                if (!used.Add((parent, name))) continue;
                entries.Add(new Entry(parent, name, 0, mtime, (ushort)(F.Folder | F.Listed)));
                folders.Add((entries.Count, depth + 1));
            }
            else
            {
                string name = MakeName(r);
                if (!used.Add((parent, name))) continue;
                long size = (long)(Math.Pow(r.NextDouble(), 6) * 2_000_000_000) + r.Next(4096);
                entries.Add(new Entry(parent, name, size, mtime, 0));
            }
        }
        return (rootPath, entries);
    }

    /// <summary>The entries as a file for core/engine/examples/index.rs: made-up names only.</summary>
    private static void WriteEntries(string file, string root, List<Entry> entries)
    {
        using var to = new BinaryWriter(File.Create(file));
        void Name(string name)
        {
            to.Write((ushort)name.Length);
            foreach (char letter in name) to.Write((ushort)letter);
        }
        to.Write(entries.Count);
        Name(root);
        foreach (Entry entry in entries)
        {
            to.Write(entry.Parent);
            to.Write(entry.Size);
            to.Write(entry.Mtime);
            to.Write(entry.Flags);
            Name(entry.Name);
        }
    }

    private static void SpeedIndex(int count, int rounds, string? entriesFile)
    {
        Row("repetitions of each measurement", rounds, "", "0");
        if (!Core.Use) throw new InvalidOperationException("The Rust library is not beside the program.");
        (string rootPath, List<Entry> entries) = MakeEntries(count);
        if (entriesFile is not null)
        {
            WriteEntries(entriesFile, rootPath, entries);
            Text("entries written for core/engine/examples/index.rs", entriesFile);
        }
        bool caseSensitive = NameIndex.DefaultCaseSensitive;

        NameIndex Fill()
        {
            var ix = new NameIndex(caseSensitive, count + count / 10);
            ix.AddRoot(rootPath);
            foreach (Entry entry in entries) ix.Add(entry.Parent, entry.Name, entry.Size, entry.Mtime, entry.Flags);
            ix.TrimExcess();
            return ix;
        }
        CoreIndex FillRust()
        {
            // In pieces, as a scan gives them, and so that the question never gets bigger than a few megabytes.
            CoreIndex ix = CoreIndex.New(caseSensitive);
            var changes = new CoreIndex.Changes().AddRoot(rootPath);
            foreach (Entry entry in entries)
            {
                changes.Add(entry.Parent, entry.Name, entry.Size, entry.Mtime, entry.Flags);
                if (changes.Count < 50_000) continue;
                ix.Do(changes);
                changes = new CoreIndex.Changes();
            }
            ix.Do(changes.TrimExcess());
            return ix;
        }

        NameIndex? csharp = null;
        CoreIndex? rust = null;
        var fills = new[] { new List<double>(), new List<double>() };
        for (int round = 0; round < rounds; round++)
        {
            csharp = null;
            fills[0].Add(Quiet(() => Seconds(() => csharp = Fill())));
            rust?.Dispose();
            rust = null;
            fills[1].Add(Quiet(() => Seconds(() => rust = FillRust())));
        }
        NameIndex index = csharp!;
        CoreIndex.Facts facts = rust!.Now();
        if ((index.Count, index.Live, index.FolderCount) != (facts.Count, facts.Live, facts.Folders)) throw new InvalidOperationException("The two indexes differ.");
        Row("entries (files and folders)", index.Live, "", "N0");
        Row("folders among them", index.FolderCount, "", "N0");
        Rounds("filling the index: C#", fills[0], "s", "0.###");
        Rounds("filling the index: Rust, every entry handed over by C#", fills[1], "s", "0.###");
        Row("memory of the index per entry: C#", (double)index.MemoryBytes / index.Live, "bytes", "0.0");
        Row("memory of the index per entry: Rust", (double)facts.MemoryBytes / facts.Live, "bytes", "0.0");
        Row("memory of the index per million entries: C#", (double)index.MemoryBytes / index.Live * 1_000_000 / 1048576.0, "MB", "0.0");
        Row("memory of the index per million entries: Rust", (double)facts.MemoryBytes / facts.Live * 1_000_000 / 1048576.0, "MB", "0.0");

        // Is this name in this folder? Every tenth entry, by its own name, as catching up asks.
        var asked = new List<Entry>();
        for (int i = 0; i < entries.Count; i += 10) asked.Add(entries[i]);
        var finds = new[] { new List<double>(), new List<double>() };
        for (int round = 0; round < rounds; round++)
        {
            finds[0].Add(Quiet(() => Seconds(() =>
            {
                int found = 0;
                foreach (Entry entry in asked) found += index.Find(entry.Parent, entry.Name) >= 0 ? 1 : 0;
                if (found != asked.Count) throw new InvalidOperationException("C# did not find every name.");
            }) * 1e9 / asked.Count));
            finds[1].Add(Quiet(() => Seconds(() =>
            {
                var questions = new CoreIndex.Changes();
                foreach (Entry entry in asked) questions.Find(entry.Parent, entry.Name);
                if (rust.Do(questions).Any(id => id < 0)) throw new InvalidOperationException("Rust did not find every name.");
            }) * 1e9 / asked.Count));
        }
        Rounds("finding a name in its folder: C#", finds[0], "ns", "0");
        Rounds("finding a name in its folder: Rust, every question handed over by C#", finds[1], "ns", "0");

        string folder = Path.Combine(Path.GetTempPath(), "oddexplorer-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string old = Path.Combine(folder, "index-csharp.odx"), now = Path.Combine(folder, "index-rust.odx");
            var saves = new[] { new List<double>(), new List<double>() };
            var loads = new[] { new List<double>(), new List<double>() };
            for (int round = 0; round < rounds; round++)
            {
                saves[0].Add(Quiet(() => Seconds(() => IndexFile.Save(index, old, new Dictionary<string, string>())) * 1000));
                saves[1].Add(Quiet(() => Seconds(() => rust.Save(now, [])) * 1000));
            }
            for (int round = 0; round < rounds; round++)
            {
                loads[0].Add(Quiet(() =>
                {
                    var fresh = new NameIndex(caseSensitive);
                    bool ok = false;
                    double ms = Seconds(() => ok = IndexFile.TryLoad(fresh, old, out _)) * 1000;
                    if (!ok || fresh.Live != index.Live) throw new InvalidOperationException("The saved index did not load in C#.");
                    return ms;
                }));
                loads[1].Add(Quiet(() =>
                {
                    CoreIndex? fresh = null;
                    string why = "";
                    double ms = Seconds(() => fresh = CoreIndex.Load(now, out _, out why)) * 1000;
                    using CoreIndex loaded = fresh ?? throw new InvalidOperationException("The saved index did not load in Rust: " + why);
                    if (loaded.Now().Live != index.Live) throw new InvalidOperationException("The index that Rust loaded is another one.");
                    return ms;
                }));
            }
            Rounds("saving the index: C#", saves[0], "ms", "0");
            Rounds("saving the index: Rust", saves[1], "ms", "0");
            Row("index file per entry: C#", (double)new FileInfo(old).Length / index.Live, "bytes", "0.0");
            Row("index file per entry: Rust", (double)new FileInfo(now).Length / index.Live, "bytes", "0.0");
            Rounds("loading the index file (in the system's cache, sums checked): C#", loads[0], "ms", "0");
            Rounds("loading the index file (in the system's cache, sums checked): Rust", loads[1], "ms", "0");
        }
        finally
        {
            Remove(folder);
        }

        // Every tenth file leaves, then the holes are pressed out. Once: afterwards the index is another one.
        var removes = new CoreIndex.Changes();
        double removing = Quiet(() => Seconds(() =>
        {
            for (int i = 0; i < entries.Count; i += 10)
                if ((entries[i].Flags & F.Folder) == 0) index.Remove(i + 1);
        }) * 1000);
        for (int i = 0; i < entries.Count; i += 10)
            if ((entries[i].Flags & F.Folder) == 0) removes.Remove(i + 1);
        double removingRust = Quiet(() => Seconds(() => rust.Do(removes)) * 1000);
        Row("removing every tenth file: C#", removing, "ms", "0");
        Row("removing every tenth file: Rust, handed over by C#", removingRust, "ms", "0");
        Row("pressing out the removed ones: C#", Quiet(() => Seconds(() => index.Compact()) * 1000), "ms", "0");
        Row("pressing out the removed ones: Rust", Quiet(() => Seconds(() => rust.Do(new CoreIndex.Changes().Compact())) * 1000), "ms", "0");
        facts = rust.Now();
        if ((index.Count, index.Live) != (facts.Count, facts.Live)) throw new InvalidOperationException("The two indexes differ after pressing out.");
        rust.Dispose();
        OthersRow();
        GC.KeepAlive(index);
    }

    private static void SpeedIndexTree(string folder, int rounds)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException("Run `speed make <count> <folder>` first: it makes the files.");
        if (!Core.Use) throw new InvalidOperationException("The Rust library is not beside the program.");
        Row("repetitions of each measurement", rounds, "", "0");
        bool caseSensitive = NameIndex.DefaultCaseSensitive;
        HashSet<string> mounts = Volumes.MountPoints();
        long entries = 0;
        foreach (int threads in new[] { 1, 8 })
        {
            var first = new[] { new List<double>(), new List<double>() };
            var again = new[] { new List<double>(), new List<double>() };
            var full = new[] { new List<double>(), new List<double>() };
            // One round more than counted: the first one warms the system's cache for both.
            for (int round = 0; round <= rounds; round++)
            {
                var ix = new NameIndex(caseSensitive);
                int root = ix.AddRoot(folder);
                var scanner = new Scanner(ix, new ExcludeList([], caseSensitive));
                double seconds = Quiet(() => Seconds(() => scanner.ScanRoot(root, folder, ScanMode.Full, threads, ThreadPriority.Normal, default)));
                if (round > 0) first[0].Add(seconds);
                seconds = Quiet(() => Seconds(() => scanner.ScanRoot(root, folder, ScanMode.CatchUp, threads, ThreadPriority.Normal, default)));
                if (round > 0) again[0].Add(seconds);
                seconds = Quiet(() => Seconds(() => scanner.ScanRoot(root, folder, ScanMode.Full, threads, ThreadPriority.Normal, default)));
                if (round > 0) full[0].Add(seconds);

                using CoreIndex rust = CoreIndex.New(caseSensitive);
                int rustRoot = (int)rust.Do(new CoreIndex.Changes().AddRoot(folder))[0];
                seconds = Quiet(() => Seconds(() => rust.Scan([(rustRoot, folder, true)], ScanMode.Full, threads, [], mounts)));
                if (round > 0) first[1].Add(seconds);
                seconds = Quiet(() => Seconds(() => rust.Scan([(rustRoot, folder, false)], ScanMode.CatchUp, threads, [], mounts)));
                if (round > 0) again[1].Add(seconds);
                seconds = Quiet(() => Seconds(() => rust.Scan([(rustRoot, folder, true)], ScanMode.Full, threads, [], mounts)));
                if (round > 0) full[1].Add(seconds);
                CoreIndex.Facts facts = rust.Now();
                if ((ix.Live, ix.FolderCount) != (facts.Live, facts.Folders)) throw new InvalidOperationException($"The two indexes differ: {ix.Live} and {facts.Live} entries.");
                entries = ix.Live;
            }
            string with = $"{threads} thread{(threads == 1 ? "" : "s")}";
            Rounds($"all files into an empty index, nothing saved, {with}: Rust reads, C# keeps the index (as it is today)", first[0], "s", "0.###");
            Rounds($"all files into an empty index, nothing saved, {with}: Rust reads and keeps the index", first[1], "s", "0.###");
            Rounds($"catching up when nothing changed, {with}: C#", again[0], "s", "0.###");
            Rounds($"catching up when nothing changed, {with}: Rust", again[1], "s", "0.###");
            Rounds($"reading everything again and comparing, {with}: Rust reads, C# compares", full[0], "s", "0.###");
            Rounds($"reading everything again and comparing, {with}: Rust reads and compares", full[1], "s", "0.###");
        }
        Row("files and folders", entries, "", "N0");
        OthersRow();
    }
}
