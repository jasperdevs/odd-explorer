using System.Text;
using OddExplorer.Engine;
using Xunit;

namespace OddExplorer.Engine.Tests;

/// <summary>
/// The index, which is Rust's (core/engine/src/index.rs and store.rs), asked the way the engine asks it: through
/// CoreIndex. What every single change does to it is tested beside its code; here is what has to hold from C#.
/// How it is filled from the disk is in ReadingFoldersTests.
/// </summary>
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

    /// <summary>Every entry of both, the removed ones too, and which one differs first.</summary>
    private static void AssertSame(CoreIndex.Row[] wanted, CoreIndex index, string when)
    {
        CoreIndex.Row[] rows = index.Rows(0, int.MaxValue);
        Assert.Equal(wanted.Length, rows.Length);
        static string Line(CoreIndex.Row row) =>
            $"{row.Parent} | {Convert.ToHexString(row.Raw)} | {Convert.ToHexString(row.Fold)} | {row.Size} | {row.Mtime} | {row.Flags} | {row.Ext} | {row.Loc} | {row.Depth}";
        for (int id = 0; id < rows.Length; id++)
            Assert.True(Line(wanted[id]) == Line(rows[id]), $"{when}: entry {id} differs.\nBefore: {Line(wanted[id])}\nNow:    {Line(rows[id])}");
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
        // The entry whose coming made the table of names grow was in it twice once, and was still found after it
        // was removed.
        using CoreIndex index = CoreIndex.New(false);
        var changes = new CoreIndex.Changes().AddRoot(Path.GetTempPath());
        for (int i = 0; i < 6000; i++) changes.Add(0, $"file {i}.txt", i, i, 0);
        var wanted = new List<long>();
        for (int i = 0; i < 6000; i++)
        {
            changes.Find(0, $"FILE {i}.TXT").Remove(i + 1).Find(0, $"FILE {i}.TXT");
            wanted.AddRange([i + 1, 0, -1]);
        }
        Assert.Equal(wanted, index.Do(changes).Skip(6001));
        Assert.Equal(1, index.Now().Live);
    }

    [Fact]
    public void Capitals_count_or_not_as_the_file_system_has_it()
    {
        // The app compares paths the way .NET does (roots, watched folders). The index has to see the same names
        // as one name, or an entry is there and nobody finds it.
        string[] names =
        [
            "notes.txt", "README", "Résumé FINAL.PDF", "ÄÖÜ straße.Doc", "файл.txt", "ΟΔΟΣ.txt", "日本語のファイル.txt", "👍 ok.png", "a.", "trail ",
            " lead", ".gitignore", "e\u0301 in two parts.txt", "é in one part.txt",
        ];
        foreach (bool caseSensitive in new[] { false, true })
        {
            using CoreIndex index = CoreIndex.New(caseSensitive);
            var changes = new CoreIndex.Changes().AddRoot(Path.GetTempPath());
            foreach (string name in names) changes.Add(0, name, 1, 1, 0);
            long[] ids = index.Do(changes);
            var asks = new CoreIndex.Changes();
            var wanted = new List<long>();
            for (int i = 0; i < names.Length; i++)
            {
                string upper = names[i].ToUpperInvariant(), lower = names[i].ToLowerInvariant();
                Assert.True(string.Equals(upper, lower, StringComparison.OrdinalIgnoreCase));
                asks.Find(0, names[i]).Find(0, upper).Find(0, lower).Find(0, names[i] + "x");
                long id = ids[i + 1];
                wanted.AddRange([id, caseSensitive && upper != names[i] ? -1 : id, caseSensitive && lower != names[i] ? -1 : id, -1]);
            }
            Assert.Equal(wanted, index.Do(asks));
            // With and without its accent a name is two names everywhere.
            Assert.Equal([-1, -1], index.Do(new CoreIndex.Changes().Find(0, "Resume FINAL.PDF").Find(0, "e in two parts.txt")));
        }
    }

    // ---- the file ----

    [Fact]
    public void A_saved_index_comes_back_entry_for_entry()
    {
        using var folder = new TempFolder("indexfile");
        var random = new Random(7);
        using CoreIndex index = CoreIndex.New(NameRules.DefaultCaseSensitive);
        var changes = new CoreIndex.Changes().AddRoot(folder.Path);
        var folders = new List<int> { 0 };
        var made = new List<(int Parent, string Name)> { (-1, "") };
        for (int i = 0; i < 5000; i++)
        {
            int parent = folders[random.Next(folders.Count)];
            string name = i + " " + Name(random);
            ushort flags = (ushort)(i % 9 == 0 ? F.Folder : 0);
            changes.Add(parent, name, i, 1000 + i, flags);
            // Every name begins with its own number, so each add is a new entry, with the next number.
            made.Add((parent, name));
            if (flags != 0) folders.Add(made.Count - 1);
        }
        for (int i = 0; i < 300; i++) changes.Remove(1 + random.Next(made.Count - 1));
        index.Do(changes);
        CoreIndex.Row[] before = index.Rows(0, int.MaxValue);
        Assert.Equal(made.Count, before.Length);

        string file = folder.Sub("index.odx");
        byte[] meta = Encoding.UTF8.GetBytes("roots\tsomething\nwhat the app wants back\n");
        long written = index.Save(file, meta);
        Assert.Equal(new FileInfo(file).Length, written);
        Assert.False(File.Exists(file + ".tmp"));
        using CoreIndex? back = CoreIndex.Load(file, out byte[] given, out string why);
        Assert.True(back is not null, why);
        Assert.Equal(meta, given);
        AssertSame(before, back, "loaded");
        // It is a whole index again: names are found, and it takes changes.
        var questions = new CoreIndex.Changes();
        var wanted = new List<long>();
        for (int id = 1; id < made.Count; id += 7)
        {
            questions.Find(made[id].Parent, made[id].Name);
            wanted.Add((before[id].Flags & F.Deleted) == 0 ? id : -1);
        }
        questions.Add(0, "new after loading.txt", 5, 5, 0);
        wanted.Add(made.Count);
        Assert.Equal(wanted, back.Do(questions));
        // The engine reads a file into the index it already has (CoreIndex.Read): the same entries.
        using CoreIndex into = CoreIndex.New(NameRules.DefaultCaseSensitive);
        into.Do(new CoreIndex.Changes().AddRoot(folder.Sub("something else")));
        Assert.True(into.Read(file, out why), why);
        AssertSame(before, into, "read into an index that was there");
        Assert.False(into.Read(folder.Sub("not there.odx"), out why));
        Assert.NotEqual("", why);
        AssertSame(before, into, "after a file that could not be read");
        // Saved a second time over the first: the file is replaced as a whole.
        Assert.True(back.Save(file, []) > 0);
        using CoreIndex? again = CoreIndex.Load(file, out given, out why);
        Assert.True(again is not null, why);
        Assert.Empty(given);
        Assert.Equal(made.Count + 1, again.Now().Count);
        // An index for a file system with other rules for capitals does not take it.
        using CoreIndex other = CoreIndex.New(!NameRules.DefaultCaseSensitive);
        Assert.False(other.Read(file, out why));
        Assert.Equal(0, other.Now().Count);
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

        // The file of the engine from before it moved to Rust is another version: not read as if it were this one.
        byte[] old = [.. bytes];
        old[8] = 1;
        Assert.Contains("version", Why("version 1.odx", old));
    }
}
