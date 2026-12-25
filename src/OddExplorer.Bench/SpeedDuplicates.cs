using System.Diagnostics;
using OddExplorer.Engine;

namespace OddExplorer.Bench;

// Finding files that are there more than once, on made-up files as a computer has them: most of them small and in the
// folders of the system and of the apps, a few large ones in the folders of the person.
internal static partial class Program
{
    private static void MakeCopies(int count, string folder)
    {
        var random = new Random(4711);
        byte[] bytes = new byte[8 * 1024 * 1024];
        random.NextBytes(bytes);
        string[] places = ["Windows/WinSxS", "Windows/System32", "Program Files/Office", "Users/me/AppData/Local/Browser", "Users/me/Documents", "Users/me/Pictures"];
        int[] share = [35, 15, 15, 20, 10, 5];
        int made = 0;
        for (int place = 0; place < places.Length; place++)
        {
            int here = count * share[place] / 100;
            for (int i = 0; i < here; i++, made++)
            {
                string into = Path.Combine(folder, places[place], "part" + i / 200);
                if (i % 200 == 0) Directory.CreateDirectory(into);
                // Sizes of small files meet by chance. One in ten really is a copy of the one before.
                int size = 1024 + (int)(Math.Pow(random.NextDouble(), 2) * 60_000);
                int from = random.Next(bytes.Length - size - 16);
                using FileStream file = File.Create(Path.Combine(into, $"{i}.dat"));
                file.Write(bytes, from, size);
                if (i % 10 != 0) continue;
                using FileStream copy = File.Create(Path.Combine(into, $"{i} copy.dat"));
                copy.Write(bytes, from, size);
            }
        }
        // 24 videos of 24 MB: 8 of them twice, and 8 of the same size that differ from the second MB on.
        string videos = Path.Combine(folder, "Users", "me", "Videos");
        Directory.CreateDirectory(videos);
        for (int i = 0; i < 24; i++)
        {
            int kind = i / 8, which = kind == 1 ? i - 8 : i;
            using FileStream file = File.Create(Path.Combine(videos, $"{i}.mp4"));
            for (int part = 0; part < 3; part++)
            {
                bytes[0] = (byte)(kind == 2 ? 200 : which);
                bytes[1024 * 1024 + 1] = (byte)which;
                file.Write(bytes);
            }
            file.SetLength(24 * 1024 * 1024 - (kind == 2 ? 100 : which));
        }
    }

    /// <summary>So that they come from the drive: Windows lets go what it kept of a file that is opened past its memory.</summary>
    private static void Forget(string folder)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            using (File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, (FileOptions)0x20000000)) { }
    }

    private static void SpeedDuplicates(int count, string folder, int rounds)
    {
        if (!Directory.Exists(folder)) MakeCopies(count, folder);
        Remove(folder + "-data");
        using var engine = SearchEngine.Open(folder + "-data", new EngineOptions { Watch = false, BackgroundRefresh = false });
        engine.AddRoot(folder);
        engine.Start();
        engine.WhenIdleAsync().Wait();
        Row("files", engine.Status.Files, "", "0");
        SystemPlaces.Current = new SystemPlaces([Path.Combine(folder, "Windows"), Path.Combine(folder, "Program Files")], apps: [Path.Combine(folder, "Users", "me", "AppData")]);
        foreach ((bool everything, bool kept) in ((bool, bool)[])[(true, false), (true, true), (false, false), (false, true)])
        {
            var times = new List<double>();
            int groups = 0;
            long read = 0;
            for (int round = 0; round < rounds; round++)
            {
                if (!kept) Forget(folder);
                long start = Stopwatch.GetTimestamp();
                var told = new Told();
                groups = engine.FindDuplicatesAsync([folder], new DuplicateOptions { MinSize = 1024, Everything = everything }, told).GetAwaiter().GetResult().Count;
                times.Add(Stopwatch.GetElapsedTime(start).TotalSeconds);
                read = told.Bytes;
            }
            times.Sort();
            string from = (everything ? "with those of the system and the apps, " : "") + (kept ? "from the memory of the system" : "from the drive");
            Row($"finding the copies, {from}", times[times.Count / 2], $"s ({times[0]:0.##} to {times[^1]:0.##})");
            Row($"read, {from}", read / 1048576.0, "MB", "0");
            Row($"groups, {from}", groups, "", "0");
        }
    }

    private sealed class Told : IProgress<DuplicateProgress>
    {
        public long Bytes;
        public void Report(DuplicateProgress now) => Bytes = Math.Max(Bytes, now.BytesHashed);
    }
}
