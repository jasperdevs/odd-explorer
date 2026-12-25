using System.Text;
using OddExplorer.Engine;
using Xunit;

namespace OddExplorer.Engine.Tests;

/// <summary>
/// The index in Rust (core/engine/src/index.rs) beside the index in C# (NameIndex): the same changes and the same
/// folders on disk must leave the same entries in both, entry for entry.
/// </summary>
[Collection(ReadingFoldersTests.OneWay)]
public class IndexTests
{
    // ---- made-up names of every awkward kind ----

    private static readonly string[] s_names =
    [
        "notes.txt", "Notes.TXT", "README", "readme", "Résumé FINAL.PDF", "resume final.pdf", "ÄÖÜ straße.Doc", "файл.txt", "ФАЙЛ.TXT",
        "ΟΔΟΣ.txt", "οδός.txt", "日本語のファイル.txt", "한글.hwp", "👍 ok.png", "\U00010400\U00010428.deseret", "\uD83Dhalf.bin", "half\uDC00",
        "\u212A elvin.\u212A", "e\u0301 in two parts.txt", "é in one part.txt", "a.", "trail ", " lead", ".gitignore", "archive.tar.gz", "a.b c",
        "long.extensionthatistoolong", "nul\0inside.txt", "line\nbreak.e\nx", "tab\there.txt", "İstanbul.txt", "ıstanbul.txt", "ǅ.txt", "ß.txt", "SS.txt",
        "node_modules", "Documents", "Downloads", ".git", "Temp", "program files (x86)", "Library", "x", "",
    ];

    private static string Name(Random random)
    {
        string name = s_names[random.Next(s_names.Length)];
        return random.Next(5) switch
        {
            0 => name,
            1 => name + " " + random.Next(1000),
            2 => random.Next(1000) + "-" + name,
            3 => new string((char)random.Next(0x20, 0x3000), 1) + name + (char)random.Next(0x20, 0xFFFF),
            _ => name + new string('ö', random.Next(300)) + ".Ext" + random.Next(40),
        };
    }

    /// <summary>The same name as the system might give it another time: other capitals where those do not count.</summary>
    private static string Otherwise(string name, Random random, bool caseSensitive) =>
        caseSensitive ? name : random.Next(3) switch { 0 => name.ToUpperInvariant(), 1 => name.ToLowerInvariant(), _ => name };

    private static int Any(NameIndex index, Random random, bool folder)
    {
        for (int tries = 0; tries < 200; tries++)
        {
            int id = random.Next(index.Count);
            if (index.IsValid(id) && (!folder || index.IsFolder(id))) return id;
        }
        return -1;
    }

    private static bool IsBelow(NameIndex index, int id, int above)
    {
        for (int at = id; at >= 0; at = index.Parent[at])
            if (at == above) return true;
        return false;
    }

    /// <summary>Compares every entry, the removed ones too, and says which one differs first.</summary>
    private static void AssertSame(NameIndex csharp, CoreIndex rust, string when)
    {
        CoreIndex.Facts facts = rust.Now();
        Assert.True((csharp.Count, csharp.Live, csharp.FolderCount) == (facts.Count, facts.Live, facts.Folders),
            $"{when}: C# has {csharp.Count} entries, {csharp.Live} living, {csharp.FolderCount} folders; Rust {facts.Count}, {facts.Live}, {facts.Folders}.");
        CoreIndex.Row[] rows = rust.Rows(0, csharp.Count);
        Assert.Equal(csharp.Count, rows.Length);
        for (int id = 0; id < rows.Length; id++)
        {
            CoreIndex.Row row = rows[id];
            string old = $"{csharp.Parent[id]} | {Convert.ToHexString(csharp.RawSpan(id))} | {Convert.ToHexString(csharp.FoldSpan(id))} | {csharp.Size[id]} | " +
                         $"{csharp.Mtime[id]} | {csharp.Flags[id]} | {csharp.Ext.Name(csharp.ExtId[id])} | {csharp.Loc[id]} | {csharp.Depth[id]}";
            string now = $"{row.Parent} | {Convert.ToHexString(row.Raw)} | {Convert.ToHexString(row.Fold)} | {row.Size} | " +
                         $"{row.Mtime} | {row.Flags} | {row.Ext} | {row.Loc} | {row.Depth}";
            Assert.True(old == now, $"{when}: entry {id} ({csharp.GetPath(id)}) differs.\nC#:   {old}\nRust: {now}");
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    public void The_same_changes_leave_the_same_index(bool caseSensitive, int seed)
    {
        var random = new Random(seed);
        var csharp = new NameIndex(caseSensitive);
        using CoreIndex rust = CoreIndex.New(caseSensitive);
        string drive = OperatingSystem.IsWindows() ? @"C:\" : "/";
        char s = Path.DirectorySeparatorChar;
        string[] roots = [$"{drive}Users{s}me", $"{drive}Users{s}me{s}Documents{s}deep{s}down{s}Projects", $"{drive}data{s}", drive + "Ünï"];

        for (int round = 0; round < 24; round++)
        {
            var changes = new CoreIndex.Changes();
            var expected = new List<long>();
            var told = new List<string>();
            void Did(string what, long result)
            {
                expected.Add(result);
                told.Add(what);
            }
            if (round == 0)
                foreach (string root in roots)
                {
                    changes.AddRoot(root);
                    Did("root " + root, csharp.AddRoot(root));
                }
            if (round == 12)
            {
                // A root given twice is one root, and so is one in other capitals where those do not count.
                changes.AddRoot(roots[0]).AddRoot(roots[0].ToUpperInvariant());
                Did("root again", csharp.AddRoot(roots[0]));
                Did("root in capitals", csharp.AddRoot(roots[0].ToUpperInvariant()));
            }
            for (int step = 0; step < 900; step++)
            {
                int what = random.Next(100);
                if (what < 50 || csharp.Live < 40)
                {
                    int parent = Any(csharp, random, folder: true);
                    string name = Name(random);
                    // What a real folder cannot hold: the same name twice. With capitals that count, "A" and "a" are two.
                    if (parent < 0 || csharp.Find(parent, name) >= 0) continue;
                    ushort flags = (ushort)((random.Next(5) == 0 ? F.Folder : 0) | (random.Next(9) == 0 ? F.Hidden : 0) | (random.Next(17) == 0 ? F.System : 0) |
                                            (random.Next(23) == 0 ? F.Link : 0) | (random.Next(29) == 0 ? F.Cloud : 0));
                    if ((flags & (F.Folder | F.Link)) == (F.Folder | F.Link)) flags |= F.NoEnter;
                    long size = random.NextInt64(1L << random.Next(45)), mtime = random.NextInt64(1L << 60);
                    changes.Add(parent, name, size, mtime, flags);
                    Did($"add {name} to {parent}", csharp.Add(parent, name, size, mtime, flags));
                }
                else if (what < 65)
                {
                    int id = Any(csharp, random, folder: false);
                    if (id < 0 || csharp.Parent[id] < 0) continue;
                    string name = random.Next(4) == 0 ? Name(random) : Otherwise(csharp.GetName(id), random, caseSensitive);
                    int parent = random.Next(10) == 0 ? Any(csharp, random, folder: true) : csharp.Parent[id];
                    if (parent < 0) continue;
                    changes.Find(parent, name);
                    Did($"find {name} in {parent}", csharp.Find(parent, name));
                }
                else if (what < 73)
                {
                    int id = Any(csharp, random, folder: false);
                    if (id < 0) continue;
                    long size = random.Next(3) == 0 ? csharp.Size[id] : random.Next(100000), mtime = random.Next(3) == 0 ? csharp.Mtime[id] : random.Next(100000);
                    ushort flags = (ushort)random.Next(1024);
                    changes.SetInfo(id, size, mtime, flags);
                    Did($"info of {id}", csharp.SetInfo(id, size, mtime, flags) ? 1 : 0);
                }
                else if (what < 77)
                {
                    int id = Any(csharp, random, folder: true);
                    if (id < 0) continue;
                    ushort flag = random.Next(3) switch { 0 => F.Listed, 1 => F.NoEnter, _ => F.Offline };
                    bool on = random.Next(2) == 0;
                    changes.SetFlag(id, flag, on);
                    csharp.SetFlag(id, flag, on);
                    Did($"flag {flag} of {id}", 0);
                }
                else if (what < 80)
                {
                    // Seldom a folder: with it goes everything below it, and something has to be left to compare.
                    int id = Any(csharp, random, folder: random.Next(12) == 0);
                    if (id < 0 || csharp.Parent[id] < 0) continue;
                    changes.Remove(id);
                    csharp.Remove(id);
                    Did($"remove {id}", 0);
                }
                else if (what < 81)
                {
                    int id = Any(csharp, random, folder: true);
                    if (id < 0 || csharp.Parent[id] < 0 || csharp.Depth[id] < 6) continue;
                    changes.RemoveChildren(id);
                    csharp.RemoveChildren(id);
                    Did($"empty {id}", 0);
                }
                else if (what < 88)
                {
                    int id = Any(csharp, random, folder: random.Next(3) == 0);
                    if (id < 0) continue;
                    string name = random.Next(3) == 0 ? Otherwise(csharp.GetName(id), random, caseSensitive) : Name(random);
                    int there = csharp.Parent[id] < 0 ? -1 : csharp.Find(csharp.Parent[id], name);
                    if (there >= 0 && there != id) continue;
                    changes.Rename(id, name);
                    Did($"rename {id} to {name}", csharp.Rename(id, name));
                }
                else if (what < 94)
                {
                    int id = Any(csharp, random, folder: random.Next(2) == 0), to = Any(csharp, random, folder: true);
                    if (id < 0 || to < 0 || csharp.Parent[id] < 0 || IsBelow(csharp, to, id) || csharp.Find(to, csharp.GetName(id)) >= 0) continue;
                    changes.Move(id, to);
                    csharp.Move(id, to);
                    Did($"move {id} to {to}", 0);
                }
                else if (what < 98)
                {
                    int id = Any(csharp, random, folder: false);
                    if (id < 0) continue;
                    string path = Otherwise(csharp.GetPath(id), random, caseSensitive);
                    if (random.Next(5) == 0) path += s + "not there";
                    changes.FindPath(path);
                    Did($"find path {path}", csharp.FindPath(path));
                }
                else
                {
                    changes.Compact();
                    Did("compact", csharp.Compact() ? 1 : 0);
                }
            }
            if (round == 23)
            {
                changes.TrimExcess();
                csharp.TrimExcess();
                Did("trim", 0);
            }

            long[] got = rust.Do(changes);
            Assert.Equal(expected.Count, got.Length);
            for (int i = 0; i < got.Length; i++)
                Assert.True(expected[i] == got[i], $"Round {round}, change {i} ({told[i]}): C# says {expected[i]}, Rust says {got[i]}.");
            AssertSame(csharp, rust, $"after round {round}");
        }
        Assert.True(csharp.Live > 2000, $"Only {csharp.Live} entries were left to compare.");

        // Every living entry is found by its name and by its path, in both, also after pressing out the removed ones.
        var last = new CoreIndex.Changes().Compact();
        var wanted = new List<long> { csharp.Compact() ? 1 : 0 };
        int found = 0;
        for (int id = 0; id < csharp.Count; id++)
        {
            if (csharp.Parent[id] < 0) continue;
            // In other capitals too. A few letters have a capital that the system does not take for the same
            // (the i without a dot): what C# says counts, not what one would think.
            string otherwise = Otherwise(csharp.GetName(id), random, caseSensitive);
            last.Find(csharp.Parent[id], csharp.GetName(id)).Find(csharp.Parent[id], otherwise).FindPath(csharp.GetPath(id));
            wanted.Add(id);
            wanted.Add(csharp.Find(csharp.Parent[id], otherwise));
            wanted.Add(csharp.FindPath(csharp.GetPath(id))); // not always the entry: a name can be empty or hold a slash
            found += wanted[^2] == id && wanted[^1] == id ? 1 : 0;
        }
        Assert.Equal(wanted, rust.Do(last));
        Assert.True(found > csharp.Live * 9 / 10, $"Only {found} of {csharp.Live} were found in other capitals.");
        AssertSame(csharp, rust, "pressed out");
    }

    [Fact]
    public void A_wrong_number_is_an_error_and_no_crash()
    {
        using CoreIndex rust = CoreIndex.New(false);
        long root = rust.Do(new CoreIndex.Changes().AddRoot(Path.GetTempPath()))[0];
        long file = rust.Do(new CoreIndex.Changes().Add((int)root, "a.txt", 1, 1, 0))[0];
        Assert.Throws<Odd.Core.EngineException>(() => rust.Do(new CoreIndex.Changes().Add(12345, "x", 1, 1, 0)));
        Assert.Throws<Odd.Core.EngineException>(() => rust.Do(new CoreIndex.Changes().Add(-1, "x", 1, 1, 0)));
        Assert.Throws<Odd.Core.EngineException>(() => rust.Do(new CoreIndex.Changes().Add((int)file, "in a file", 1, 1, 0)));
        Assert.Throws<Odd.Core.EngineException>(() => rust.Do(new CoreIndex.Changes().Remove(int.MaxValue)));
        Assert.Throws<Odd.Core.EngineException>(() => rust.Do(new CoreIndex.Changes().Move((int)file, (int)file)));
        // The changes before the wrong one are done, and the index goes on working.
        Assert.Equal([file, 0, -1], rust.Do(new CoreIndex.Changes().Find((int)root, "A.TXT").Remove((int)file).Find((int)root, "a.txt")));
        Assert.Empty(rust.Rows(500, 10));
        Assert.Equal(2, rust.Now().Count);
    }

    [Fact]
    public void A_removed_entry_is_not_found_any_more_however_many_there_are()
    {
        // The entry whose coming made the table of names grow was in it twice, in C# as in the first Rust, and was
        // still found after it was removed.
        var csharp = new NameIndex(false);
        using CoreIndex rust = CoreIndex.New(false);
        int root = csharp.AddRoot(Path.GetTempPath());
        var changes = new CoreIndex.Changes().AddRoot(Path.GetTempPath());
        for (int i = 0; i < 6000; i++)
        {
            csharp.Add(root, $"file {i}.txt", i, i, 0);
            changes.Add(root, $"file {i}.txt", i, i, 0);
        }
        var wanted = new List<long>();
        for (int i = 0; i < 6000; i++)
        {
            csharp.Remove(i + 1);
            changes.Remove(i + 1).Find(root, $"FILE {i}.TXT");
            Assert.Equal(-1, csharp.Find(root, $"FILE {i}.TXT"));
            wanted.AddRange([0, -1]);
        }
        Assert.Equal(wanted, rust.Do(changes).Skip(6001));
        Assert.Equal((1, 1), (csharp.Live, rust.Now().Live));
    }

    // ---- the file ----

    [Fact]
    public void A_saved_index_comes_back_entry_for_entry()
    {
        using var folder = new TempFolder("indexfile");
        var random = new Random(7);
        var csharp = new NameIndex(NameIndex.DefaultCaseSensitive);
        using CoreIndex rust = CoreIndex.New(NameIndex.DefaultCaseSensitive);
        var changes = new CoreIndex.Changes().AddRoot(folder.Path);
        int root = csharp.AddRoot(folder.Path);
        var folders = new List<int> { root };
        for (int i = 0; i < 5000; i++)
        {
            int parent = folders[random.Next(folders.Count)];
            string name = i + " " + Name(random);
            ushort flags = (ushort)(i % 9 == 0 ? F.Folder : 0);
            changes.Add(parent, name, i, 1000 + i, flags);
            int id = csharp.Add(parent, name, i, 1000 + i, flags);
            if (flags != 0) folders.Add(id);
        }
        for (int i = 0; i < 300; i++)
        {
            int id = 1 + random.Next(csharp.Count - 1);
            changes.Remove(id);
            csharp.Remove(id);
        }
        rust.Do(changes);
        AssertSame(csharp, rust, "before saving");

        string file = folder.Sub("index.odx");
        byte[] meta = Encoding.UTF8.GetBytes("roots\tsomething\nwhat the app wants back\n");
        long written = rust.Save(file, meta);
        Assert.Equal(new FileInfo(file).Length, written);
        Assert.False(File.Exists(file + ".tmp"));
        using CoreIndex? back = CoreIndex.Load(file, out byte[] given, out string why);
        Assert.True(back is not null, why);
        Assert.Equal(meta, given);
        AssertSame(csharp, back, "loaded");
        // It is a whole index again: names are found, and it takes changes.
        var questions = new CoreIndex.Changes();
        var wanted = new List<long>();
        for (int id = 1; id < csharp.Count; id += 7)
        {
            questions.Find(csharp.Parent[id], csharp.GetName(id));
            wanted.Add(csharp.IsValid(id) ? id : -1);
        }
        questions.Add(root, "new after loading.txt", 5, 5, 0);
        wanted.Add(csharp.Add(root, "new after loading.txt", 5, 5, 0));
        Assert.Equal(wanted, back.Do(questions));
        AssertSame(csharp, back, "loaded and changed");
        // Saved a second time over the first: the file is replaced as a whole.
        Assert.True(back.Save(file, []) > 0);
        using CoreIndex? again = CoreIndex.Load(file, out given, out why);
        Assert.True(again is not null, why);
        Assert.Empty(given);
        AssertSame(csharp, again, "loaded twice");
    }

    [Fact]
    public void A_file_that_is_no_good_is_not_loaded()
    {
        using var folder = new TempFolder("badindex");
        using CoreIndex rust = CoreIndex.New(false);
        var changes = new CoreIndex.Changes().AddRoot(folder.Path);
        for (int i = 0; i < 200; i++) changes.Add(0, $"file {i}.txt", i, i, 0);
        rust.Do(changes);
        string good = folder.Sub("good.odx");
        rust.Save(good, [1, 2, 3]);
        byte[] bytes = File.ReadAllBytes(good);

        string Why(string name, byte[] content)
        {
            string path = folder.Sub(name);
            File.WriteAllBytes(path, content);
            using CoreIndex? loaded = CoreIndex.Load(path, out _, out string why);
            Assert.True(loaded is null, name + " was loaded.");
            Assert.NotEqual("", why);
            return why;
        }
        Why("empty.odx", []);
        Why("short.odx", bytes[..(bytes.Length / 2)]);
        Why("one byte less.odx", bytes[..^1]);
        Why("no index.odx", Encoding.UTF8.GetBytes(new string('x', 5000)));
        foreach (int at in new[] { 3, 9, 17, 30, 44, 50, 60, 70, 100, bytes.Length / 2, bytes.Length - 20, bytes.Length - 3 })
        {
            byte[] spoiled = [.. bytes];
            spoiled[at] ^= 0x40;
            Why($"byte {at}.odx", spoiled);
        }
        using (CoreIndex? missing = CoreIndex.Load(folder.Sub("not there.odx"), out _, out string why)) Assert.True(missing is null && why.Length > 0);

        // The file of the engine in C# is another version: not read as if it were this one.
        var csharp = new NameIndex(false);
        csharp.Add(csharp.AddRoot(folder.Path), "a.txt", 1, 1, 0);
        string old = folder.Sub("old.odx");
        IndexFile.Save(csharp, old, new Dictionary<string, string>());
        using (CoreIndex? loaded = CoreIndex.Load(old, out _, out string why)) Assert.True(loaded is null && why.Contains("version"), why);
        // And the other way round.
        Assert.False(IndexFile.TryLoad(new NameIndex(false), good, out _));
    }

    // ---- filled from the disk ----

    /// <summary>Everything in the Rust index below the tree, in the lines that ReadingFoldersTests.Scan gives for the C# index.</summary>
    private static List<string> Lines(CoreIndex index, TempFolder tree, CoreIndex.Scanned scanned)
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
            if ((rows[id].Flags & F.Deleted) != 0) continue;
            string path = PathOf(id);
            if (!path.StartsWith(tree.Path, StringComparison.Ordinal)) continue;
            string shown = rows[id].Parent < 0 ? NameIndex.RootLeaf(path) : Wtf8.DecodeToString(rows[id].Raw);
            string name = string.Join(' ', shown.Select(letter => ((int)letter).ToString("x")));
            lines.Add($"{path[tree.Path.Length..]} | {name} | {rows[id].Size} | {ReadingFoldersTests.TimeOf(shown, rows[id].Mtime)} | {rows[id].Flags}");
        }
        lines.Sort(StringComparer.Ordinal);
        lines.Add($"unreadable folders: {scanned.Unreadable}, folders in a cloud: {scanned.CloudFolders}");
        return lines;
    }

    private static List<string> ScanInRust(CoreIndex index, TempFolder tree, int threads, string[] excluded, string[] otherRoots, ScanMode mode = ScanMode.Full,
        string? only = null)
    {
        var roots = new CoreIndex.Changes().AddRoot(tree.Path);
        foreach (string other in otherRoots) roots.AddRoot(other);
        if (only is not null) roots.FindPath(only);
        long[] ids = index.Do(roots);
        (int, string, bool)[] seeds = only is null ? [((int)ids[0], tree.Path, mode != ScanMode.CatchUp)] : [((int)ids[^1], only, true)];
        return Lines(index, tree, index.Scan(seeds, mode, threads, excluded, Volumes.MountPoints()));
    }

    [Fact]
    public void A_scan_fills_the_same_index_in_rust_and_in_csharp()
    {
        using var tree = new TempFolder("fill");
        using var outside = new TempFolder("outside");
        Action undo = ReadingFoldersTests.MakeAwkward(tree, outside);
        try
        {
            string[] excluded = ReadingFoldersTests.Excluded(tree);
            string[] roots = [tree.Sub("other root")];
            var csharp = new NameIndex(NameIndex.DefaultCaseSensitive);
            // The index in C#, filled the way the engine fills it today (Rust reads the folders, C# keeps the entries).
            // Reading the folders in C# gives the same too, but for one time on Linux: see ReadingFoldersTests.TimeOf.
            List<string> old = ReadingFoldersTests.Scan(tree, rust: true, 1, excluded, roots, csharp);
            Assert.Equal(ReadingFoldersTests.Scan(tree, rust: false, 1, excluded, roots), old);
            // A Mac has a few lines less than Windows and Linux: some of the awkward names can't be made there.
            Assert.True(old.Count > 700, $"Only {old.Count} lines.");
            foreach (int threads in new[] { 1, 8 })
            {
                using CoreIndex rust = CoreIndex.New(NameIndex.DefaultCaseSensitive);
                Assert.Equal(old, ScanInRust(rust, tree, threads, excluded, roots));
                // With one thread both read the folders in the same order, so every entry has the same number too.
                if (threads == 1) AssertSame(csharp, rust, "read with one thread");
            }
        }
        finally
        {
            undo();
        }
    }

    [Fact]
    public void Later_scans_find_the_same_changes_in_rust_and_in_csharp()
    {
        using var tree = new TempFolder("fillchange");
        using var outside = new TempFolder("outside");
        Action undo = ReadingFoldersTests.MakeAwkward(tree, outside);
        try
        {
            string[] excluded = ReadingFoldersTests.Excluded(tree);
            var csharp = new NameIndex(NameIndex.DefaultCaseSensitive);
            using CoreIndex rust = CoreIndex.New(NameIndex.DefaultCaseSensitive);
            Assert.Equal(ReadingFoldersTests.Scan(tree, false, 4, excluded, [], csharp), ScanInRust(rust, tree, 4, excluded, []));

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
            string one = tree.Sub("a");
            new Scanner(csharp, new ExcludeList(more, csharp.CaseSensitive)).Scan([(csharp.FindPath(one), one, true)], ScanMode.Shallow, 2, ThreadPriority.Normal, default);
            ScanInRust(rust, tree, 2, more, [], ScanMode.Shallow, one);
            List<string> shallow = ReadingFoldersTests.Scan(tree, false, 2, more, [], csharp, ScanMode.Shallow);
            Assert.Equal(shallow, ScanInRust(rust, tree, 2, more, [], ScanMode.Shallow));
            char s = Path.DirectorySeparatorChar;
            Assert.Contains(shallow, line => line.StartsWith($"{s}a{s}new.txt | "));
            Assert.DoesNotContain(shallow, line => line.StartsWith($"{s}a{s}one.txt | "));
            Assert.Contains(shallow, line => line.StartsWith($"{s}new folder{s}deep{s}er{s}file.txt | "));
            Assert.Contains(shallow, line => line.StartsWith($"{s}project{s}src{s}main.cs | ")); // renamed, but nobody looked there

            foreach (ScanMode mode in new[] { ScanMode.CatchUp, ScanMode.Full, ScanMode.CatchUp })
            {
                List<string> old = ReadingFoldersTests.Scan(tree, false, 4, more, [], csharp, mode);
                Assert.Equal(old, ScanInRust(rust, tree, 4, more, [], mode));
                string all = string.Join('\n', old);
                Assert.Contains("but now there is.txt | ", all);
                Assert.DoesNotContain("file 001.dat", all);
                // One more change between the rounds, so that each has something to find.
                tree.File($"a/round {mode} {old.Count}.txt");
                Directory.CreateDirectory(tree.Sub("round", mode.ToString(), old.Count.ToString()));
            }
        }
        finally
        {
            undo();
        }
    }
}
