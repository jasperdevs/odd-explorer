using System.Text;
using OddExplorer.Engine;
using OddExplorer.Files;
using OddExplorer.Services;

namespace OddExplorer.Commands.Tests;

/// <summary>A copied line does the same as the window did.</summary>
public sealed class CopyAsCommandTests : IDisposable
{
    private readonly Room _room = new();
    public void Dispose() => _room.Dispose();

    /// <summary>Takes the quotes off as PowerShell or a shell would.</summary>
    private static string[] Words(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'' && quoted && OperatingSystem.IsWindows() && i + 1 < line.Length && line[i + 1] == '\'')
                word.Append(line[++i]);
            else if (c == '\'')
                (quoted, any) = (!quoted, true);
            else if (c == '\\' && !quoted && !OperatingSystem.IsWindows())
                word.Append(line[++i]);
            else if (c != ' ' || quoted)
                (_, any) = (word.Append(c), true);
            else if (any)
            {
                words.Add(word.ToString());
                word.Clear();
                any = false;
            }
        }

        words.Add(word.ToString());
        Assert.Equal("oddexplorer", words[0]);
        return [.. words[1..]];
    }

    [Fact]
    public async Task Copy_move_delete_and_rename()
    {
        string a = _room.File("it's $a b.txt"), to = _room.Folder("To folder");
        await _room.Do(Words(CopyAsCommand.Copy([a], to)));
        Assert.True(_room.Has("To folder/it's $a b.txt"));
        await _room.Do(Words(CopyAsCommand.Delete([_room["To folder/it's $a b.txt"]], forever: false)));
        await _room.Do(Words(CopyAsCommand.Of(JobKind.Move, [a], to)!));
        Assert.False(File.Exists(a));
        await _room.Do(Words(CopyAsCommand.Rename(_room["To folder/it's $a b.txt"], "-new.txt")));
        Assert.Equal(["-new.txt"], _room.Names("To folder"));
        Assert.Null(CopyAsCommand.Of(JobKind.Undo, [a], to));
    }

    [Fact]
    public async Task Rename_many_gives_the_names_of_the_preview()
    {
        string[] files = [_room.File("IMG 1.JPG"), _room.File("IMG 2.JPG"), _room.File("IMG 3.JPG")];
        foreach (var rules in (RenameRules[])
        [
            new() { Find = "IMG", Replace = "-x", MatchCapitals = true },
            new() { Before = "--Trip ", After = "'s", DropOldName = true, Number = true, NumberStart = 5, NumberStep = 2, NumberDigits = 3, Extension = ExtensionRule.Lower },
            new() { UseRegex = true, Find = @"(\d)$", Replace = "<$1".Replace("<", "("), Capitals = Capitals.Title },
            new() { DateFormat = "yyyy-MM-dd", RemoveCount = 2, RemoveFrom = 1, Extension = ExtensionRule.Change, NewExtension = "jpeg" },
            new() { DateFormat = "yyyyMMdd", DatePlace = NamePart.After, RemoveCount = 1, RemoveFromEnd = true, Number = true, NumberPlace = NamePart.Before },
        ])
        {
            var wanted = rules.Preview([.. files.Select(file => (file, Folder.Get(file)!.Value))]).Select(one => Path.Combine(_room.Files, one.NewName));
            var said = await _room.Do([.. Words(CopyAsCommand.RenameMany(files, rules)), "--dry-run", "--json"]);
            Assert.Equal(wanted, said.Rows.Select(row => row.GetProperty("output").GetString()));
        }
    }

    [Fact]
    public async Task Search_finds_the_same()
    {
        _room.File("Work/budget 2026.txt", new string('x', 3000));
        _room.File("Work/draft budget 2026.txt", "small");
        await _room.Do("index", "build");
        foreach (var query in (SearchQuery[])
        [
            new() { Text = "budget -draft" }, new() { Text = "-draft budget" }, new() { Text = "\"budget 2026\"", MinSize = 1000 },
            new() { Text = "budget", Kind = FileKind.Document, InFolder = _room["Work"], ModifiedFrom = DateTime.Today.AddDays(-6), MinSize = 1000 },
            new() { Text = "budget", ModifiedBefore = DateTime.Today.AddDays(1), MinSize = 1000 },
        ])
            Assert.Equal([_room["Work/budget 2026.txt"]], (await _room.Do(Words(CopyAsCommand.Search(query, SortBy.Size)))).Lines);
    }
}
