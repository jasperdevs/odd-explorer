using System.Diagnostics;

namespace OddExplorer.Engine.Tests;

/// <summary>
/// Reading folders moved from C# to Rust (core/engine). Both ways read the same made-up files here, and the index
/// has to be the same afterwards, entry for entry: names, sizes, times, what each entry is, and which folders
/// nobody enters. The C# way stays in the code for as long as a program can start without the Rust library.
/// </summary>
[Collection(OneWay)]
public class ReadingFoldersTests
{
    /// <summary>
    /// Core.Allowed is one switch for the whole program. Tests that turn it, or that need Rust to be on, are in this
    /// one collection, so that they run one after the other: beside each other, one would turn it back under the
    /// other, "Rust" would be compared with "Rust", and the switch could stay off for the rest of the run.
    /// </summary>
    internal const string OneWay = "Rust or C#: one at a time";

    /// <summary>Everything in the index after a scan, one line for each entry, in the order of the paths.</summary>
    internal static List<string> Scan(TempFolder tree, bool rust, int threads, string[] excluded, string[] otherRoots,
        NameIndex? index = null, ScanMode mode = ScanMode.Full)
    {
        bool before = Core.Allowed;
        Core.Allowed = rust;
        try
        {
            NameIndex ix = index ?? new NameIndex(NameIndex.DefaultCaseSensitive);
            int root = ix.AddRoot(tree.Path);
            foreach (string other in otherRoots) ix.AddRoot(other);
            var scanner = new Scanner(ix, new ExcludeList(excluded, ix.CaseSensitive));
            scanner.ScanRoot(root, tree.Path, mode, threads, ThreadPriority.Normal, default);
            var lines = new List<string>();
            for (int id = 0; id < ix.Count; id++)
            {
                if (!ix.IsValid(id)) continue;
                string path = ix.GetPath(id);
                if (!path.StartsWith(tree.Path, StringComparison.Ordinal)) continue;
                // Letter by letter as numbers too: a name that is no proper text must not look right by accident.
                string name = string.Join(' ', ix.GetName(id).Select(letter => ((int)letter).ToString("x")));
                lines.Add($"{path[tree.Path.Length..]} | {name} | {ix.Size[id]} | {TimeOf(ix.GetName(id), ix.Mtime[id])} | {ix.Flags[id]}");
            }
            lines.Sort(StringComparer.Ordinal);
            lines.Add($"unreadable folders: {scanner.Unreadable}, folders in a cloud: {scanner.CloudFoldersNotEntered}");
            return lines;
        }
        finally
        {
            Core.Allowed = before;
        }
    }

    /// <summary>
    /// The time of an entry for comparing the two ways. On Linux a name can be bytes that are no text. .NET gets
    /// such a name with replacement signs and then cannot ask the file for its time (it gives the year 1601). Rust
    /// asks with the bytes as they are and gets the real time, so the two differ there and Rust is right:
    /// On_linux_a_name_that_is_no_text_has_its_real_time looks at that.
    /// </summary>
    internal static string TimeOf(string name, long ticks) => name.Contains('\uFFFD') ? "not compared" : ticks.ToString();

    /// <summary>A name with a byte that can never be in UTF-8, as the path that Linux itself is asked with.</summary>
    private static byte[] NoTextFile(TempFolder tree) =>
        [.. System.Text.Encoding.UTF8.GetBytes(tree.Sub("no text ")), 0xFF, 0xFE, (byte)'.', (byte)'t', (byte)'x', (byte)'t', 0];

    private static bool Try(Action make)
    {
        try
        {
            make();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Folders and files of every awkward kind. Gives what has to be taken away by hand at the end.</summary>
    internal static Action MakeAwkward(TempFolder tree, TempFolder outside)
    {
        var undo = new List<Action>();
        tree.File("a/one.txt", "12345");
        tree.File("a/b/two with a long name " + new string('x', 150) + ".bin", "1");
        tree.File("a/b/c/" + new string('y', 120) + "/" + new string('z', 120) + "/deep.txt", "123"); // a path over 260 letters
        tree.Dir("empty");
        tree.File("nothing in it.txt", "");
        for (int i = 0; i < 700; i++) tree.File($"many/file {i:000}.dat", new string('q', i % 7)); // more than one block of 64 KB

        // Other alphabets, signs made of two parts, and the same letters in both forms.
        tree.File("Ünïcödé/файл.txt", "12");
        tree.File("日本語/ファイル がっこう.txt");
        tree.File("Ελληνικά/κείμενο.txt");
        tree.File("عربى/مرحبا.txt");
        tree.File("emoji 👍🏽/family 👨‍👩‍👧.png");
        tree.File("forms/cafe\u0301.txt");
        tree.File("forms/caf\u00e9 one sign.txt");

        // Capitals: two names where the system tells them apart, one where it does not.
        tree.File("case/Readme.TXT");
        if (!NameIndex.DefaultCaseSensitive) tree.File("case/UPPER lower.txt");
        else
        {
            tree.File("case/README.txt");
            tree.File("case/readme.txt");
        }

        // Times with parts of a second, and an old one.
        File.SetLastWriteTimeUtc(tree.File("times/exact.txt"), new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567));
        File.SetLastWriteTimeUtc(tree.File("times/old.txt"), new DateTime(1985, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(tree.Dir("times/old folder"), new DateTime(1999, 12, 31, 23, 59, 59, DateTimeKind.Utc));

        // Hidden.
        tree.File(".hidden/x");
        tree.File("shown/.dot file");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(tree.File("shown/hidden by attribute.txt"), FileAttributes.Hidden);
            File.SetAttributes(tree.File("shown/system.sys"), FileAttributes.Hidden | FileAttributes.System);
            new DirectoryInfo(tree.Dir("shown/hidden folder")).Attributes |= FileAttributes.Hidden;
            tree.File("shown/hidden folder/inside.txt");
        }

        // Folders the rules keep closed: by name, by pattern, by path, and a root of its own.
        tree.File("project/node_modules/lib/index.js");
        tree.File("project/build.cache/cached.bin");
        tree.File("project/src/main.cs");
        tree.File("private/secret.txt");
        tree.File("other root/of its own.txt");

        // Folders that end in a dot or a blank. Windows only makes them when the path is written its long way.
        string prefix = OperatingSystem.IsWindows() ? @"\\?\" : "";
        foreach (string name in new[] { "dot.", "blank ", "dots..." })
        {
            string folder = prefix + tree.Sub("ends", name);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Join(folder, "inside " + name.Trim('.', ' ') + ".txt"), "1");
            if (OperatingSystem.IsWindows()) undo.Add(() => Directory.Delete(folder, true));
        }
        tree.File("ends/dot/the plain one.txt");

        // Names that are no proper text: half of a pair of UTF-16. Only Windows lets a program make them.
        if (OperatingSystem.IsWindows())
        {
            Try(() => File.WriteAllText(tree.Sub("no text \uD83D here.txt"), "1"));
            Try(() =>
            {
                Directory.CreateDirectory(tree.Sub("no text \uDC00 folder"));
                File.WriteAllText(Path.Join(tree.Sub("no text \uDC00 folder"), "in \uD800\uD800 it.txt"), "22");
            });
        }

        if (OperatingSystem.IsLinux())
        {
            // On Linux a name is any bytes. .NET can't write such a name, so the system is asked directly.
            // A byte that can never be in UTF-8, and a sign of three bytes that ends after two.
            byte[] file = NoTextFile(tree);
            byte[] folder = [.. System.Text.Encoding.UTF8.GetBytes(tree.Sub("no text folder ")), 0xE2, 0x82, 0];
            try
            {
                int handle = open(file, 0x41 /* make it, for writing */, 0x1A4 /* rw-r--r-- */);
                if (handle >= 0)
                {
                    close(handle);
                    undo.Add(() => unlink(file));
                }
                if (mkdir(folder, 0x1ED /* rwxr-xr-x */) == 0) undo.Add(() => rmdir(folder));
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }

        // Links: a circle, one out of the tree, one to a file, a dead one.
        outside.File("secret outside.txt");
        Try(() => Directory.CreateSymbolicLink(tree.Sub("a", "b", "up"), tree.Sub("a")));
        Try(() => Directory.CreateSymbolicLink(tree.Sub("out"), outside.Path));
        Try(() => File.CreateSymbolicLink(tree.Sub("link to one.txt"), tree.Sub("a", "one.txt")));
        Try(() => File.CreateSymbolicLink(tree.Sub("dead.txt"), tree.Sub("nowhere.txt")));
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no special rights.
            string junction = tree.Sub("a", "loop");
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{tree.Path}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using Process process = Process.Start(start)!;
            // On a busy computer starting a program can take long. One that never ends counts as "no junction".
            if (process.WaitForExit(60_000) && process.ExitCode == 0) undo.Add(() => Directory.Delete(junction)); // the junction, not what it points to
        }
        else
        {
            // A folder that may not be read. An administrator may read everything, so there this shows nothing.
            string locked = tree.Dir("locked");
            tree.File("locked/unseen.txt");
            Rights(locked, UnixFileMode.None);
            undo.Add(() => Rights(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        }
        return () =>
        {
            foreach (Action action in undo) Try(action);
        };
    }

#pragma warning disable CA2101, SYSLIB1054 // the names are bytes on purpose, and this is a test
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] private static extern int open(byte[] path, int flags, uint mode);
    [System.Runtime.InteropServices.DllImport("libc")] private static extern int close(int handle);
    [System.Runtime.InteropServices.DllImport("libc")] private static extern int unlink(byte[] path);
    [System.Runtime.InteropServices.DllImport("libc")] private static extern int mkdir(byte[] path, uint mode);
    [System.Runtime.InteropServices.DllImport("libc")] private static extern int rmdir(byte[] path);
#pragma warning restore CA2101, SYSLIB1054

    private static void Rights(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }

    internal static string[] Excluded(TempFolder tree) => ["node_modules", " *.CACHE ", tree.Sub("private") + Path.DirectorySeparatorChar, ""];

    [Fact]
    public void The_rust_library_is_beside_the_tests()
    {
        // Without it everything still works, the old way, and every test here would compare C# with C#.
        Assert.True(Core.Use, "odd_engine is missing beside the tests. They import core/csharp/Native.targets for it.");
    }

    [Fact]
    public void Rust_and_csharp_read_the_same_from_awkward_files()
    {
        using var tree = new TempFolder("read");
        using var outside = new TempFolder("outside");
        Action undo = MakeAwkward(tree, outside);
        try
        {
            string[] roots = [tree.Sub("other root")];
            List<string> old = Scan(tree, rust: false, 4, Excluded(tree), roots);
            foreach (int threads in new[] { 1, 8 })
                Assert.Equal(old, Scan(tree, rust: true, threads, Excluded(tree), roots));

            // What must be true of both, so that "the same" is not "the same mistake".
            string all = string.Join('\n', old);
            char s = Path.DirectorySeparatorChar;
            Assert.Contains($"{s}many{s}file 699.dat | ", all);
            Assert.Contains($"{s}project{s}src{s}main.cs | ", all);
            Assert.DoesNotContain("index.js", all);          // closed by name
            // Closed by a pattern in other capitals: only where the system does not mind capitals.
            if (NameIndex.DefaultCaseSensitive) Assert.Contains("cached.bin", all);
            else Assert.DoesNotContain("cached.bin", all);
            Assert.DoesNotContain("secret", all);            // closed by path, and outside the tree
            Assert.DoesNotContain("of its own.txt", all);    // a root of its own
            Assert.Contains($"{s}private | ", all);
            Assert.Contains($"{s}ends{s}dot.{s}inside dot.txt | ", all);
            Assert.Contains($"{s}ends{s}blank {s}inside blank.txt | ", all);
            Assert.Contains($"{s}ends{s}dot{s}the plain one.txt | ", all);
            Assert.Contains($"{s}times{s}exact.txt | ", all);
            Assert.Contains($" | {new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567).Ticks} | ", all);
            Assert.Contains($" | {new DateTime(1985, 1, 2, 3, 4, 5, DateTimeKind.Utc).Ticks} | ", all);
            Assert.Contains($" | {new DateTime(1999, 12, 31, 23, 59, 59, DateTimeKind.Utc).Ticks} | ", all);
            if (OperatingSystem.IsWindows()) Assert.Contains("d83d", all); // the half sign is still half a sign
            if (OperatingSystem.IsLinux()) Assert.Contains("fffd", all);   // bytes that are no text show as the sign for that
            // A Mac cannot have a few of the names.
            Assert.True(old.Count > 740, $"Only {old.Count} lines.");
        }
        finally
        {
            undo();
        }
    }

    [Fact]
    public void On_linux_a_name_that_is_no_text_has_its_real_time()
    {
        if (!OperatingSystem.IsLinux()) return; // only there a program can make such a name
        using var tree = new TempFolder("notext");
        byte[] file = NoTextFile(tree);
        int handle;
        try { handle = open(file, 0x41 /* make it, for writing */, 0x1A4 /* rw-r--r-- */); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return; }
        if (handle < 0) return; // a file system that takes no such name
        close(handle);
        try
        {
            tree.File("plain.txt");
            var listing = new Scanner.Listing();
            Assert.Equal(Core.Read, Core.List(tree.Path, -1, listing, out _));
            Assert.Equal(2, listing.Entries.Count);
            long now = DateTime.UtcNow.Ticks, hour = TimeSpan.TicksPerHour;
            foreach (Scanner.DirEntry entry in listing.Entries)
            {
                string name = listing.Name(entry).ToString();
                // Both were made just now. The year 1601, which .NET gives for the one it cannot ask, is far from that.
                Assert.True(entry.Mtime > now - hour && entry.Mtime < now + hour, $"{name}: {new DateTime(entry.Mtime, DateTimeKind.Utc):o}");
                Assert.Equal(name != "plain.txt", name.Contains('\uFFFD'));
            }
        }
        finally
        {
            unlink(file);
        }
    }

    [Fact]
    public void Rust_and_csharp_find_the_same_changes()
    {
        // Two copies of the index, one kept by each way, through the same changes on disk.
        using var tree = new TempFolder("change");
        using var outside = new TempFolder("outside");
        Action undo = MakeAwkward(tree, outside);
        try
        {
            string[] excluded = Excluded(tree);
            var csharp = new NameIndex(NameIndex.DefaultCaseSensitive);
            var rust = new NameIndex(NameIndex.DefaultCaseSensitive);
            Assert.Equal(Scan(tree, false, 4, excluded, [], csharp), Scan(tree, true, 4, excluded, [], rust));

            // New, gone, renamed, a file where a folder was and the other way round, a folder that is closed now.
            tree.File("a/new.txt", "new");
            tree.File("new folder/deep/er/file.txt");
            File.Delete(tree.Sub("a", "one.txt"));
            Directory.Delete(tree.Sub("many"), true);
            File.Move(tree.Sub("project", "src", "main.cs"), tree.Sub("project", "src", "Main2.cs"));
            Directory.Delete(tree.Sub("empty"));
            File.WriteAllText(tree.Sub("empty"), "a file now");
            File.Delete(tree.Sub("nothing in it.txt"));
            tree.File("nothing in it.txt/but now there is.txt");
            File.WriteAllText(tree.Sub("times", "exact.txt"), "longer than before");
            string[] more = [.. excluded, "src"];

            foreach (ScanMode mode in new[] { ScanMode.CatchUp, ScanMode.Full })
            {
                List<string> old = Scan(tree, false, 4, more, [], csharp, mode);
                Assert.Equal(old, Scan(tree, true, 4, more, [], rust, mode));
                string all = string.Join('\n', old);
                char s = Path.DirectorySeparatorChar;
                Assert.Contains($"{s}a{s}new.txt | ", all);
                Assert.Contains($"{s}new folder{s}deep{s}er{s}file.txt | ", all);
                Assert.DoesNotContain($"{s}a{s}one.txt | ", all);
                Assert.DoesNotContain("file 001.dat", all);
                Assert.Contains($"{s}nothing in it.txt{s}but now there is.txt | ", all);
                // Catching up only looks at folders whose own time changed: the file that only grew waits for the full scan.
                if (mode == ScanMode.Full)
                {
                    Assert.DoesNotContain("Main2.cs", all); // src is closed now, and what was in it left the index
                    Assert.Contains($"{s}times{s}exact.txt | 65 78 61 63 74 2e 74 78 74 | 18 | ", all);
                }
                // One more change between the two rounds, so that the full scan has something to find as well.
                tree.File("a/second round.txt");
            }
        }
        finally
        {
            undo();
        }
    }

    [Fact]
    public async Task Questions_get_the_same_answers_in_the_same_order_both_ways()
    {
        // The whole engine twice on the same files, once read by C# and once by Rust: what a search gives, and
        // in which order, must not depend on who read the folders. With one thread, because results that are
        // equally good come in the order in which their folders were read, and several threads read in an order
        // that is new every time, in C# as in Rust.
        using var tree = new TempFolder("ask");
        using var outside = new TempFolder("outside");
        Action undo = MakeAwkward(tree, outside);
        // Without the file whose name is no text: .NET cannot ask it for its time, Rust can, and a time counts in the
        // order of the answers. That the two read everything else of it the same is compared in the tests above.
        if (OperatingSystem.IsLinux()) Try(() => unlink(NoTextFile(tree)));
        string[] questions =
        [
            "file", "FILE 01", "fiel", "raedme", "readme", "README", "Readme.TXT", "файл", "ФАЙЛ", "фаил", "κείμενο", "ΚΕΊΜΕΝΟ",
            "がっこう", "ファイル", "مرحبا", "café", "cafe", "CAFÉ", "👍🏽", "family", "deep", "inside", "one", "two with", ".dat", "txt",
            "a", "e", "up", "out", "loop", "dead", "hidden", "system", "times old", "file 699", "yyyy zzzz", "nothing here to find",
        ];
        try
        {
            var answers = new List<Dictionary<string, List<string>>>();
            foreach (bool rust in new[] { false, true })
            {
                using var data = new TempFolder("data");
                bool before = Core.Allowed;
                Core.Allowed = rust;
                try
                {
                    using SearchEngine engine = await EngineTests.Started(data, new EngineOptions { Watch = false, BackgroundRefresh = false, ScanThreads = 1 }, tree.Path);
                    var given = new Dictionary<string, List<string>>();
                    foreach (SortBy sort in new[] { SortBy.Relevance, SortBy.Path, SortBy.Size })
                    {
                        foreach (string question in questions)
                        {
                            SearchResults results = engine.Search(question, new SearchOptions { Count = 2000, Sort = sort });
                            given[$"{question} by {sort}"] =
                            [
                                $"{results.Total} found",
                                .. results.Rows.Select(row => $"{row.Path[tree.Path.Length..]} | {row.Size} | {row.ModifiedUtc.Ticks} | {row.Flags} | {row.Kind}"),
                            ];
                        }
                    }
                    answers.Add(given);
                }
                finally
                {
                    Core.Allowed = before;
                }
            }
            foreach ((string question, List<string> read) in answers[0])
            {
                List<string> other = answers[1][question];
                int differs = Enumerable.Range(0, Math.Min(read.Count, other.Count)).FirstOrDefault(i => read[i] != other[i], -1);
                Assert.True(differs < 0 && read.Count == other.Count,
                    $"\"{question}\" differs at line {differs}. Read by C#:\n{string.Join('\n', read.Skip(Math.Max(0, differs - 2)).Take(5))}\nRead by Rust:\n{string.Join('\n', other.Skip(Math.Max(0, differs - 2)).Take(5))}");
            }
            // And they are answers: other alphabets, capitals, typing mistakes and links are found.
            Dictionary<string, List<string>> byRust = answers[1];
            Assert.Equal("1 found", byRust["файл by Relevance"][0]);
            Assert.Equal("1 found", byRust["ФАЙЛ by Relevance"][0]);
            Assert.Equal("1 found", byRust["фаил by Relevance"][0]);
            Assert.NotEqual("0 found", byRust["raedme by Relevance"][0]);
            Assert.NotEqual("0 found", byRust["file 699 by Path"][0]);
            Assert.Equal("0 found", byRust["nothing here to find by Relevance"][0]);
            Assert.Contains(byRust["deep by Size"], line => line.Contains("deep.txt | 3 | "));
            // Where the system let the test make a link or a junction.
            if (Directory.Exists(tree.Sub("a", "loop")) || Directory.Exists(tree.Sub("out")))
                Assert.Contains(byRust["loop by Relevance"].Concat(byRust["out by Relevance"]), line => line.Contains("Link"));
        }
        finally
        {
            undo();
        }
    }

    [Fact]
    public void Folders_that_are_gone_leave_the_index_both_ways()
    {
        using var tree = new TempFolder("gone");
        for (int i = 0; i < 40; i++) tree.File($"d{i}/f.txt");
        foreach (bool rust in new[] { false, true })
        {
            var ix = new NameIndex(NameIndex.DefaultCaseSensitive);
            List<string> first = Scan(tree, rust, 4, [], [], ix);
            Assert.Equal(82, first.Count);
            // Folders that are gone leave the index with what was in them.
            for (int i = 0; i < 40; i += 2) Directory.Delete(tree.Sub($"d{i}"), true);
            Assert.Equal(42, Scan(tree, rust, 4, [], [], ix).Count);
            for (int i = 0; i < 40; i += 2) tree.File($"d{i}/f.txt");
        }
    }
}
