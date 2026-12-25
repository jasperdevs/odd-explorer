using System.Diagnostics;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

/// <summary>
///   speed index &lt;count&gt; [rounds]             the index on made-up entries: filling, memory, finding a name, saving,
///                                         loading, pressing out removed ones
///   speed index-tree &lt;folder&gt; [rounds]      the index on the made-up files that `speed make` made: reading all of them
///                                         into it, and catching up when nothing changed
/// Until the engine moved to Rust these two measured the index in C# beside the one in Rust; those numbers are in
/// docs-internal/SPEED.md.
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
        (string rootPath, List<Entry> entries) = MakeEntries(count);
        if (entriesFile is not null)
        {
            WriteEntries(entriesFile, rootPath, entries);
            Text("entries written for core/engine/examples/index.rs", entriesFile);
        }
        bool caseSensitive = NameRules.DefaultCaseSensitive;
        CoreIndex? made = null;
        var fills = new List<double>();
        for (int round = 0; round < rounds; round++)
        {
            made?.Dispose();
            made = null;
            fills.Add(Quiet(() => Seconds(() => made = Fill(rootPath, entries, caseSensitive))));
        }
        using CoreIndex index = made!;
        CoreIndex.Facts facts = index.Now();
        if (facts.Live != entries.Count + 1) throw new InvalidOperationException("Not every entry is in the index.");
        Row("entries (files and folders)", facts.Live, "", "N0");
        Row("folders among them", facts.Folders, "", "N0");
        Rounds("filling the index, every entry handed over by C#", fills, "s", "0.###");
        Row("memory of the index per entry", (double)facts.MemoryBytes / facts.Live, "bytes", "0.0");
        Row("memory of the index per million entries", (double)facts.MemoryBytes / facts.Live * 1_000_000 / 1048576.0, "MB", "0.0");

        // Is this name in this folder? Every tenth entry, by its own name, as catching up asks.
        var asked = new List<Entry>();
        for (int i = 0; i < entries.Count; i += 10) asked.Add(entries[i]);
        var finds = new List<double>();
        for (int round = 0; round < rounds; round++)
        {
            finds.Add(Quiet(() => Seconds(() =>
            {
                var questions = new CoreIndex.Changes();
                foreach (Entry entry in asked) questions.Find(entry.Parent, entry.Name);
                if (index.Do(questions).Any(id => id < 0)) throw new InvalidOperationException("Not every name was found.");
            }) * 1e9 / asked.Count));
        }
        Rounds("finding a name in its folder, every question handed over by C#", finds, "ns", "0");

        string folder = Path.Combine(Path.GetTempPath(), "oddexplorer-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "index.odx");
            var saves = new List<double>();
            var loads = new List<double>();
            for (int round = 0; round < rounds; round++) saves.Add(Quiet(() => Seconds(() => index.Save(file, [])) * 1000));
            for (int round = 0; round < rounds; round++)
            {
                loads.Add(Quiet(() =>
                {
                    CoreIndex? fresh = null;
                    string why = "";
                    double ms = Seconds(() => fresh = CoreIndex.Load(file, out _, out why)) * 1000;
                    using CoreIndex loaded = fresh ?? throw new InvalidOperationException("The saved index did not load: " + why);
                    if (loaded.Now().Live != facts.Live) throw new InvalidOperationException("The index that was loaded is another one.");
                    return ms;
                }));
            }
            Rounds("saving the index", saves, "ms", "0");
            Row("index file per entry", (double)new FileInfo(file).Length / facts.Live, "bytes", "0.0");
            Rounds("loading the index file (in the system's cache, sums checked)", loads, "ms", "0");
        }
        finally
        {
            Remove(folder);
        }

        // Every tenth file leaves, then the holes are pressed out. Once: afterwards the index is another one.
        var removes = new CoreIndex.Changes();
        int removed = 0;
        for (int i = 0; i < entries.Count; i += 10)
        {
            if ((entries[i].Flags & F.Folder) != 0) continue;
            removes.Remove(i + 1);
            removed++;
        }
        Row("removing every tenth file, handed over by C#", Quiet(() => Seconds(() => index.Do(removes)) * 1000), "ms", "0");
        Row("pressing out the removed ones", Quiet(() => Seconds(() => index.Do(new CoreIndex.Changes().Compact())) * 1000), "ms", "0");
        CoreIndex.Facts after = index.Now();
        if ((after.Count, after.Live) != (facts.Live - removed, facts.Live - removed)) throw new InvalidOperationException("Pressing out left something behind.");
        OthersRow();
    }

    private static void SpeedIndexTree(string folder, int rounds)
    {
        if (!Directory.Exists(folder)) throw new ArgumentException("Run `speed make <count> <folder>` first: it makes the files.");
        Row("repetitions of each measurement", rounds, "", "0");
        HashSet<string> mounts = Volumes.MountPoints();
        long entries = 0;
        foreach (int threads in new[] { 1, 8 })
        {
            var first = new List<double>();
            var again = new List<double>();
            var full = new List<double>();
            // One round more than counted: the first one warms the system's cache.
            for (int round = 0; round <= rounds; round++)
            {
                using CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive);
                int root = (int)index.Do(new CoreIndex.Changes().AddRoot(folder))[0];
                double seconds = Quiet(() => Seconds(() => index.Scan([(root, folder, true)], ScanMode.Full, threads, [], mounts)));
                if (round > 0) first.Add(seconds);
                seconds = Quiet(() => Seconds(() => index.Scan([(root, folder, false)], ScanMode.CatchUp, threads, [], mounts)));
                if (round > 0) again.Add(seconds);
                seconds = Quiet(() => Seconds(() => index.Scan([(root, folder, true)], ScanMode.Full, threads, [], mounts)));
                if (round > 0) full.Add(seconds);
                entries = index.Now().Live;
            }
            string with = $"{threads} thread{(threads == 1 ? "" : "s")}";
            Rounds($"all files into an empty index, nothing saved, {with}", first, "s", "0.###");
            Rounds($"catching up when nothing changed, {with}", again, "s", "0.###");
            Rounds($"reading everything again and comparing, {with}", full, "s", "0.###");
        }
        Row("files and folders", entries, "", "N0");
        OthersRow();
    }
}
