using System.Diagnostics;
using System.IO.Enumeration;

namespace OddExplorer.Engine.Tests;

/// <summary>
/// Reading folders into the index is Rust's (core/engine/src/fill.rs and scan.rs). Here it reads made-up files of
/// every awkward kind, and what is in the index afterwards is held against what .NET's own way of listing a
/// folder sees, entry for entry: names, sizes, times, what each entry is. Then which folders nobody enters, and
/// what later scans find.
/// </summary>
public class ReadingFoldersTests
{
    /// <summary>What a listing says of an entry whatever the rules are: the other flags say what the scan did with it.</summary>
    private const ushort Plain = F.Folder | F.Hidden | F.System | F.Link;

    /// <summary>
    /// Everything in the index below the tree, one line for each entry, in the order of the paths. `plain`: only
    /// what the disk itself says of each entry below the root, for holding it against Disk.
    /// </summary>
    internal static List<string> Lines(CoreIndex index, TempFolder tree, CoreIndex.Scanned scanned, bool plain = false)
    {
        CoreIndex.Row[] rows = index.Rows(0, int.MaxValue);
        var paths = new string?[rows.Length];
        string PathOf(int id)
        {
            if (paths[id] is { } known) return known;
            CoreIndex.Row row = rows[id];
            string name = Wtf8.DecodeToString(row.Raw);
            if (row.Parent < 0) return paths[id] = name;
            string above = PathOf(row.Parent);
            return paths[id] = above.EndsWith(Path.DirectorySeparatorChar) || above.EndsWith('/') ? above + name : above + Path.DirectorySeparatorChar + name;
        }
        var lines = new List<string>();
        for (int id = 0; id < rows.Length; id++)
        {
            CoreIndex.Row row = rows[id];
            if ((row.Flags & F.Deleted) != 0 || (plain && row.Parent < 0)) continue;
            string path = PathOf(id);
            if (!path.StartsWith(tree.Path, StringComparison.Ordinal)) continue;
            string shown = row.Parent < 0 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) : Wtf8.DecodeToString(row.Raw);
            lines.Add(plain
                ? Line(AsDotNetHasIt(path[tree.Path.Length..]), AsDotNetHasIt(shown), (row.Flags & F.Folder) != 0 ? 0 : row.Size, row.Mtime, (ushort)(row.Flags & Plain))
                : Line(path[tree.Path.Length..], shown, row.Size, row.Mtime, row.Flags));
        }
        lines.Sort(StringComparer.Ordinal);
        if (!plain) lines.Add($"unreadable folders: {scanned.Unreadable}, folders in a cloud: {scanned.CloudFolders}");
        return lines;
    }

    // Letter by letter as numbers too: a name that is no proper text must not look right by accident.
    private static string Line(string path, string name, long size, long time, ushort flags) =>
        $"{path} | {string.Join(' ', name.Select(letter => ((int)letter).ToString("x")))} | {size} | {TimeOf(name, time)} | {flags & ~F.JustChanged}";

    /// <summary>Reads the tree (or only one folder of it) into the index and gives its lines.</summary>
    internal static List<string> Scan(CoreIndex index, TempFolder tree, int threads, string[] excluded, string[] otherRoots, ScanMode mode = ScanMode.Full,
        string? only = null, bool plain = false)
    {
        var roots = new CoreIndex.Changes().AddRoot(tree.Path);
        foreach (string other in otherRoots) roots.AddRoot(other);
        if (only is not null) roots.FindPath(only);
        long[] ids = index.Do(roots);
        (int, string, bool)[] seeds = only is null ? [((int)ids[0], tree.Path, mode != ScanMode.CatchUp)] : [((int)ids[^1], only, true)];
        return Lines(index, tree, index.Scan(seeds, mode, threads, excluded, Volumes.MountPoints(), null, default), plain);
    }

    private static readonly EnumerationOptions s_asItIs = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, ReturnSpecialDirectories = false };

    /// <summary>
    /// What .NET's own listing sees below the tree, in the plain lines of Lines. Links are entries and nobody goes
    /// through them. This is the ordinary way to read a folder, and it shares no code with the engine.
    /// </summary>
    private static List<string> Disk(TempFolder tree)
    {
        // Windows only shows folders that end in a dot or a blank when the path is written its long way.
        string prefix = OperatingSystem.IsWindows() ? @"\\?\" : "";
        var lines = new List<string>();
        var open = new Stack<string>();
        open.Push(tree.Path);
        while (open.Count > 0)
        {
            string folder = open.Pop();
            var found = new List<(string Name, long Size, long Time, FileAttributes Attributes)>();
            try
            {
                var entries = new FileSystemEnumerable<bool>(prefix + folder, (ref FileSystemEntry entry) =>
                {
                    long size = 0, time = 0;
                    try
                    {
                        if (!entry.IsDirectory) size = entry.Length;
                        time = entry.LastWriteTimeUtc.UtcTicks;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
                    found.Add((entry.FileName.ToString(), size, time, entry.Attributes));
                    return true;
                }, s_asItIs);
                foreach (bool _ in entries) { }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // May not be read, or has a name that .NET cannot ask with: an entry with nothing known in it.
            }
            foreach ((string name, long size, long listed, FileAttributes attributes) in found)
            {
                string path = Path.Join(folder, name);
                bool isFolder = (attributes & FileAttributes.Directory) != 0, link = (attributes & FileAttributes.ReparsePoint) != 0;
                long time = listed;
                if (isFolder && !link)
                {
                    // A folder that is entered has the time it gives itself when asked.
                    try { time = Directory.GetLastWriteTimeUtc(prefix + path).Ticks; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    open.Push(path);
                }
                ushort flags = (ushort)((isFolder ? F.Folder : 0) | ((attributes & FileAttributes.Hidden) != 0 ? F.Hidden : 0) |
                                        ((attributes & FileAttributes.System) != 0 ? F.System : 0) | (link ? F.Link : 0));
                lines.Add(Line(path[tree.Path.Length..], name, size, time, flags));
            }
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    /// <summary>
    /// On Linux a name can be bytes that are no text. The index keeps each such byte, as half a sign, and .NET makes
    /// replacement signs of them. This is what .NET makes of a name of the index.
    /// </summary>
    private static string AsDotNetHasIt(string name) => OperatingSystem.IsLinux() ? System.Text.Encoding.UTF8.GetString(BytesOf(name)) : name;

    /// <summary>A path of the index as the bytes that Linux knows it by.</summary>
    private static byte[] BytesOf(string path)
    {
        var bytes = new List<byte>();
        for (int i = 0; i < path.Length; i++)
        {
            bool pair = i + 1 < path.Length && char.IsSurrogatePair(path[i], path[i + 1]);
            if (!pair && path[i] is >= '\uDC80' and <= '\uDCFF') bytes.Add((byte)(path[i] - 0xDC00));
            else bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(path.Substring(i, pair ? 2 : 1)));
            if (pair) i++;
        }
        return [.. bytes];
    }

    /// <summary>
    /// The time of an entry for holding it against .NET. A file whose name is no text .NET cannot ask for its time
    /// (it gives the year 1601). Rust asks with the bytes as they are and gets the real time, so the two differ
    /// there and Rust is right: Names_that_are_no_text_are_kept_found_and_followed looks at that.
    /// </summary>
    internal static string TimeOf(string name, long ticks) => name.Contains('\uFFFD') ? "not compared" : ticks.ToString();

    /// <summary>A name with a byte that can never be in UTF-8, as the path that Linux itself is asked with.</summary>
    private static byte[] NoTextFile(TempFolder tree) => [.. BytesOf(tree.Sub("no text \uDCFF\uDCFE.txt")), 0];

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
        if (!NameRules.DefaultCaseSensitive) tree.File("case/UPPER lower.txt");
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
    public void Awkward_files_are_read_as_dot_net_itself_sees_them()
    {
        using var tree = new TempFolder("read");
        using var outside = new TempFolder("outside");
        Action undo = MakeAwkward(tree, outside);
        try
        {
            // With no rules about what is left out, every entry is as the ordinary listing of .NET gives it.
            List<string> disk = Disk(tree);
            foreach (int threads in new[] { 1, 8 })
            {
                using CoreIndex plain = CoreIndex.New(NameRules.DefaultCaseSensitive);
                List<string> read = Scan(plain, tree, threads, [], [], plain: true);
                int differs = Enumerable.Range(0, Math.Min(read.Count, disk.Count)).FirstOrDefault(i => read[i] != disk[i], -1);
                Assert.True(differs < 0 && read.Count == disk.Count,
                    $"With {threads} threads {read.Count} entries, .NET sees {disk.Count}. First difference at {differs}:\n{(differs < 0 ? "" : read[differs] + "\n" + disk[differs])}");
            }
            // A Mac cannot have a few of the names.
            Assert.True(disk.Count > 740, $"Only {disk.Count} lines.");

            // With the rules, and however many threads read: the same index.
            string[] roots = [tree.Sub("other root")];
            using CoreIndex one = CoreIndex.New(NameRules.DefaultCaseSensitive);
            using CoreIndex many = CoreIndex.New(NameRules.DefaultCaseSensitive);
            List<string> lines = Scan(one, tree, 1, Excluded(tree), roots);
            Assert.Equal(lines, Scan(many, tree, 8, Excluded(tree), roots));

            string all = string.Join('\n', lines);
            char s = Path.DirectorySeparatorChar;
            Assert.Contains($"{s}many{s}file 699.dat | ", all);
            Assert.Contains($"{s}project{s}src{s}main.cs | ", all);
            Assert.DoesNotContain("index.js", all);          // closed by name
            // Closed by a pattern in other capitals: only where the system does not mind capitals.
            if (NameRules.DefaultCaseSensitive) Assert.Contains("cached.bin", all);
            else Assert.DoesNotContain("cached.bin", all);
            Assert.DoesNotContain("secret", all);            // closed by path, and outside the tree
            Assert.DoesNotContain("of its own.txt", all);    // a root of its own
            Assert.Contains($"{s}private | ", all);
            // A folder that is closed is an entry that nobody entered.
            Assert.Contains(lines, line => line.StartsWith($"{s}project{s}node_modules | ") && line.EndsWith($" | {F.Folder | F.NoEnter}"));
            Assert.Contains($"{s}ends{s}dot.{s}inside dot.txt | ", all);
            Assert.Contains($"{s}ends{s}blank {s}inside blank.txt | ", all);
            Assert.Contains($"{s}ends{s}dot{s}the plain one.txt | ", all);
            Assert.Contains($"{s}times{s}exact.txt | ", all);
            Assert.Contains($" | {new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567).Ticks} | ", all);
            Assert.Contains($" | {new DateTime(1985, 1, 2, 3, 4, 5, DateTimeKind.Utc).Ticks} | ", all);
            Assert.Contains($" | {new DateTime(1999, 12, 31, 23, 59, 59, DateTimeKind.Utc).Ticks} | ", all);
            if (OperatingSystem.IsWindows()) Assert.Contains("d83d", all); // the half sign is still half a sign
            if (OperatingSystem.IsLinux()) Assert.Contains("dcff dcfe", all); // and a byte that is no text is still that byte
            // Nobody went through a link: what is behind it is not in the index a second time, nor what is outside.
            Assert.DoesNotContain($"{s}a{s}b{s}up{s}", all);
            Assert.DoesNotContain($"{s}a{s}loop{s}", all);
            Assert.DoesNotContain($"{s}out{s}", all);
        }
        finally
        {
            undo();
        }
    }

    /// <summary>Makes a file (or a folder) whose path is given as the index writes it. Only on Linux can its name be no text.</summary>
    private static void Make(string path, bool folder = false)
    {
        byte[] bytes = [.. BytesOf(path), 0];
        if (folder)
        {
            Assert.Equal(0, mkdir(bytes, 0x1ED /* rwxr-xr-x */));
            return;
        }
        int handle = open(bytes, 0x41 /* make it, for writing */, 0x1A4 /* rw-r--r-- */);
        Assert.True(handle >= 0);
        close(handle);
    }

    [Fact]
    public async Task Names_that_are_no_text_are_kept_found_and_followed()
    {
        if (!OperatingSystem.IsLinux()) return; // only there a program can make such a name
        using var tree = new TempFolder("notext");
        using var data = new TempFolder("data");
        // Two files that .NET takes for one, a file in a folder that .NET cannot open, and one that is ordinary.
        string one = tree.Sub("letter \uDCFF.txt"), other = tree.Sub("letter \uDCFE.txt");
        string folder = tree.Sub("f\uDCFCr \U0001F44D"), inside = Path.Join(folder, "inside.txt"), late = tree.Sub("late \uDCFF.txt"), deep = Path.Join(folder, "late too.txt");
        string plain = tree.File("letter.txt");
        Make(folder, folder: true);
        foreach (string file in new[] { one, other, inside }) Make(file);
        try
        {
            using (CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive))
            {
                // However often it is read: the same entries, each with its real time and none twice.
                foreach (ScanMode mode in new[] { ScanMode.Full, ScanMode.Full, ScanMode.CatchUp })
                {
                    index.ScanRoot(tree.Path, mode);
                    long now = DateTime.UtcNow.Ticks, hour = TimeSpan.TicksPerHour;
                    foreach (string path in new[] { one, other, folder, inside, plain })
                    {
                        CoreIndex.Found1 found = index.Find(path, CoreIndex.WithRow)!;
                        Assert.Equal(path, found.Row!.Path);
                        Assert.InRange(found.Row.ModifiedUtc.Ticks, now - hour, now + hour);
                    }
                    Assert.Equal(6, index.Live()); // and the root
                }
            }

            using SearchEngine engine = await EngineTests.Started(data, new EngineOptions { BackgroundRefresh = false, BatchMilliseconds = 50 }, tree.Path);
            List<string> Letters(string text) => [.. engine.Search(text).Rows.Select(row => row.Path).Order(StringComparer.Ordinal)];
            Assert.Equal(new[] { one, other, plain }.Order(StringComparer.Ordinal), Letters("letter"));
            Assert.Equal([inside], Letters("inside"));
            // Somebody looks at the rows, so the disk is asked about each: they are there and stay.
            Assert.All(engine.Search("letter").RefreshRows(0, 10), row => Assert.False(row.IsGone));
            Assert.False(engine.Search("inside").RefreshRows(0, 1)[0].IsGone);
            Assert.True(engine.RefreshEntry(folder)!.IsFolder);
            Assert.False(DiskNow.ReallyGone(one, tree.Path));

            // What happens to them while the engine watches.
            Assert.True(engine.Status.Roots.Single().Watching);
            Make(late);
            await Wait.Until(() => engine.Search("late").Total == 1, "the new file is found");
            Assert.Equal([late], Letters("late"));
            Assert.Equal(0, unlink([.. BytesOf(one), 0]));
            await Wait.Until(() => engine.Search("letter").Total == 2, "the deleted one is gone, and only that one");
            Assert.Equal(new[] { other, plain }.Order(StringComparer.Ordinal), Letters("letter"));

            // In a folder with such a name .NET cannot watch. A look at the rows and the next scan still see it.
            Assert.Equal(0, unlink([.. BytesOf(inside), 0]));
            Assert.True(DiskNow.ReallyGone(inside, tree.Path));
            Assert.Null(engine.RefreshEntry(inside));
            Make(deep);
            engine.Rescan();
            await Wait.Until(() => engine.Search("late too").Total == 1, "the scan found the new file in the folder");
        }
        finally
        {
            foreach (string file in new[] { one, other, inside, late, deep }) unlink([.. BytesOf(file), 0]);
            rmdir([.. BytesOf(folder), 0]);
        }
    }

    [Fact]
    public void Later_scans_find_what_changed()
    {
        using var tree = new TempFolder("change");
        using var outside = new TempFolder("outside");
        Action undo = MakeAwkward(tree, outside);
        try
        {
            string[] excluded = Excluded(tree);
            using CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive);
            Scan(index, tree, 4, excluded, []);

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

            // Only one folder first, as after a change that the system told of, then the folder at the top the
            // same way: what is new in them is found, new folders are looked into, and nothing else is read.
            Scan(index, tree, 2, more, [], ScanMode.Shallow, tree.Sub("a"));
            List<string> shallow = Scan(index, tree, 2, more, [], ScanMode.Shallow);
            char s = Path.DirectorySeparatorChar;
            Assert.Contains(shallow, line => line.StartsWith($"{s}a{s}new.txt | "));
            Assert.DoesNotContain(shallow, line => line.StartsWith($"{s}a{s}one.txt | "));
            Assert.Contains(shallow, line => line.StartsWith($"{s}new folder{s}deep{s}er{s}file.txt | "));
            Assert.Contains(shallow, line => line.StartsWith($"{s}project{s}src{s}main.cs | ")); // renamed, but nobody looked there
            Assert.DoesNotContain(shallow, line => line.StartsWith($"{s}many{s}"));             // the folder is gone from the top
            Assert.Contains(shallow, line => line.StartsWith($"{s}times{s}exact.txt | 65 78 61 63 74 2e 74 78 74 | 1 | ")); // grew, but nobody looked

            foreach (ScanMode mode in new[] { ScanMode.CatchUp, ScanMode.Full, ScanMode.CatchUp, ScanMode.Full })
            {
                List<string> lines = Scan(index, tree, 4, more, [], mode);
                string all = string.Join('\n', lines);
                Assert.Contains($"{s}a{s}new.txt | ", all);
                Assert.Contains($"{s}nothing in it.txt{s}but now there is.txt | ", all);
                Assert.DoesNotContain($"{s}a{s}one.txt | ", all);
                Assert.DoesNotContain("file 001.dat", all);
                // Catching up only looks at folders whose own time changed: the file that only grew waits for the full scan.
                if (mode == ScanMode.Full)
                {
                    Assert.DoesNotContain("Main2.cs", all); // src is closed now, and what was in it left the index
                    Assert.Contains($"{s}times{s}exact.txt | 65 78 61 63 74 2e 74 78 74 | 18 | ", all);
                    // An index that went through all of this is the index of somebody who reads the tree for the first time.
                    using CoreIndex fresh = CoreIndex.New(NameRules.DefaultCaseSensitive);
                    Assert.Equal(Scan(fresh, tree, 4, more, []), lines);
                }
                // One more change between the rounds, so that each has something to find.
                tree.File($"a/round {mode} {lines.Count}.txt");
                Directory.CreateDirectory(tree.Sub("round", mode.ToString(), lines.Count.ToString()));
            }
        }
        finally
        {
            undo();
        }
    }

    [Fact]
    public async Task Questions_about_awkward_files_get_answers()
    {
        using var tree = new TempFolder("ask");
        using var outside = new TempFolder("outside");
        Action undo = MakeAwkward(tree, outside);
        try
        {
            using var data = new TempFolder("data");
            using SearchEngine engine = await EngineTests.Started(data, new EngineOptions { Watch = false, BackgroundRefresh = false }, tree.Path);
            List<string> Ask(string question, SortBy sort = SortBy.Relevance)
            {
                SearchResults results = engine.Search(question, new SearchOptions { Count = 2000, Sort = sort });
                Assert.Equal(results.Total, results.Rows.Count);
                return results.Rows.Select(row => $"{row.Path[tree.Path.Length..]} | {row.Size} | {row.Flags} | {row.Kind}").ToList();
            }
            // Other alphabets, capitals, typing mistakes and links are found.
            Assert.Single(Ask("файл"));
            Assert.Single(Ask("ФАЙЛ"));
            Assert.Single(Ask("фаил"));
            Assert.Single(Ask("κείμενο"));
            Assert.Single(Ask("ΚΕΊΜΕΝΟ"));
            Assert.Single(Ask("がっこう"));
            Assert.Single(Ask("مرحبا"));
            Assert.Single(Ask("👍🏽"));
            Assert.Equal(2, Ask("café").Count);
            Assert.Equal(2, Ask("CAFE").Count);
            Assert.NotEmpty(Ask("raedme"));
            Assert.Single(Ask("file 699", SortBy.Path));
            Assert.Equal(700, Ask("file .dat", SortBy.Size).Count);
            Assert.Empty(Ask("nothing here to find"));
            Assert.Contains(Ask("deep", SortBy.Size), line => line.Contains("deep.txt | 3 | "));
            Assert.Single(Ask("yyyyyyyy"));
            Assert.Empty(Ask("yyyy zzzz")); // two folders, and every word has to be in one name
            Assert.Equal(3, Ask("inside").Count(line => line.Contains($"{Path.DirectorySeparatorChar}ends{Path.DirectorySeparatorChar}")));
            // Where the system let the test make a link or a junction.
            if (Directory.Exists(tree.Sub("a", "loop")) || Directory.Exists(tree.Sub("out")))
                Assert.Contains(Ask("loop").Concat(Ask("out")), line => line.Contains("Link"));
        }
        finally
        {
            undo();
        }
    }

    [Fact]
    public void Folders_that_are_gone_leave_the_index()
    {
        using var tree = new TempFolder("gone");
        for (int i = 0; i < 40; i++) tree.File($"d{i}/f.txt");
        using CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive);
        Assert.Equal(82, Scan(index, tree, 4, [], []).Count);
        // Folders that are gone leave the index with what was in them.
        for (int i = 0; i < 40; i += 2) Directory.Delete(tree.Sub($"d{i}"), true);
        Assert.Equal(42, Scan(index, tree, 4, [], []).Count);
        // And come back with it.
        for (int i = 0; i < 40; i += 2) tree.File($"d{i}/f.txt");
        Assert.Equal(82, Scan(index, tree, 4, [], [], ScanMode.CatchUp).Count);
    }

    [Fact]
    public void A_change_in_the_same_step_of_the_clock_is_caught_up_with()
    {
        using var tree = new TempFolder("same");
        tree.File("d/f.txt");
        using CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive);
        Assert.Equal(4, Scan(index, tree, 1, [], []).Count);
        // The clock that stamps folders goes in steps, up to a sixtieth of a second long: what changes right after a
        // folder was read can leave the time on it that it had.
        DateTime before = Directory.GetLastWriteTimeUtc(tree.Sub("d"));
        tree.File("d/g.txt");
        Directory.SetLastWriteTimeUtc(tree.Sub("d"), before);
        Assert.Equal(5, Scan(index, tree, 1, [], [], ScanMode.CatchUp).Count);

        // A folder that was at rest when it was read is not read again: its time tells.
        DateTime old = DateTime.UtcNow.AddHours(-1);
        foreach (string folder in new[] { tree.Sub("d"), tree.Path }) Directory.SetLastWriteTimeUtc(folder, old);
        Scan(index, tree, 1, [], []);
        Assert.Equal(0, index.Scan([tree.Path], ScanMode.CatchUp, 1, [false]));
    }

    [Fact]
    public void A_folder_that_moves_during_a_scan_stays()
    {
        using var tree = new TempFolder("moves");
        tree.File("d/in/f.txt");
        using CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive);
        Scan(index, tree, 1, [], []);
        string from = tree.Sub("d"), to = tree.Sub("e");
        int inside = index.FindPath(tree.Sub("d", "in"));
        Directory.Move(from, to);
        var step = new CoreIndex.Step { Path = to, OldPath = from, Now = DiskNow.Probe(to), OldGone = true };
        Assert.Equal([to], index.Apply([step], [], []).Moved);
        // The scan came to know the folder in it by its old path, where nothing is any more.
        index.Scan([(inside, Path.Join(from, "in"), true)], ScanMode.Full, 1, [], [], null, default);
        Assert.Equal(inside, index.FindPath(tree.Sub("e", "in")));
        Assert.True(index.FindPath(tree.Sub("e", "in", "f.txt")) >= 0);

        // One that is gone where the index has it does leave.
        Directory.Delete(to, true);
        index.Scan([(inside, tree.Sub("e", "in"), true)], ScanMode.Full, 1, [], [], null, default);
        Assert.True(index.FindPath(tree.Sub("e", "in")) < 0);
    }
}
