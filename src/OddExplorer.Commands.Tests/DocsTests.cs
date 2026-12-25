using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Odd.Commands;
using OddExplorer.Services;

namespace OddExplorer.Commands.Tests;

/// <summary>
/// The papers say what is true. With ODDEXPLORER_WRITE_DOCS=1 the test writes docs/COMMANDS.md instead of comparing it.
/// </summary>
public sealed partial class DocsTests
{
    private static string Repository([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
    private static string Doc(string name) => Path.Combine(Repository(), "docs", name);
    private static string Read(string path) => File.ReadAllText(path).ReplaceLineEndings("\n");
    private static readonly CommandLine Program = ExplorerCommands.For(Home.In(Path.Combine(Path.GetTempPath(), "oddexplorer-commands-tests", "nothing")));

    /// <summary>For the README and the website. ReadmeTests runs each of them.</summary>
    internal static readonly (string About, string Line)[] Readme =
    [
        ("Find files by name, kind, and age", "oddexplorer search budget --kind document --changed year"),
        ("Copy without replacing anything", "oddexplorer copy *.jpg -o Backup --if-exists skip"),
        ("Rename many at once, and look first", "oddexplorer rename-many *.jpg --front Beach --number --digits 3 --drop-name --dry-run"),
        ("See what takes the most room", "oddexplorer sizes Downloads --limit 10"),
        ("Move the extra copies to the trash", "oddexplorer duplicates Pictures --delete --keep oldest"),
        ("Give what was found to another command", "oddexplorer search ext:pdf --changed week --print0 | oddexplorer copy --files-from - -o Papers"),
        ("Open a folder in the window", "oddexplorer open Pictures"),
    ];

    private static string Commands()
    {
        // The system says Recycle Bin or Trash, and the paper is the same everywhere.
        var text = new StringBuilder(Regex.Replace(Help.Markdown(Program, "Commands").ReplaceLineEndings("\n"), "Recycle Bin|Trash", "trash"));
        text.Append("\n## What --json writes\n\nOne object on each line. A field is missing when there is nothing to say. More may be added, but none goes away.\n\n| Command | Fields |\n|---|---|\n");
        foreach (var (commands, row) in JsonFields.Rows)
            text.Append($"| {commands} | {string.Join(", ", Fields(row).Select(field => $"`{field}`"))} |\n");
        text.Append("\nSizes are bytes, dates are ISO 8601 with their zone, and paths are full.\n\n| Field | |\n|---|---|\n");
        foreach (string field in JsonFields.Rows.SelectMany(row => Fields(row.Row)).Distinct())
            text.Append($"| `{field}` | {JsonFields.About[field]} |\n");
        text.Append($"\n`error` is one of {string.Join(", ", JsonFields.Problems.Select(problem => $"`{problem}`"))}.\n");
        text.Append("\n## Where things are\n\n`ODDEXPLORER_DATA` can name another folder for the settings, the list of the files, and the steps for undo. Then nothing of the usual ones is read or changed.\n");
        text.Append("\n## Examples for the README\n");
        foreach (var (about, line) in Readme)
            text.Append($"\n{about}:\n\n```\n{line}\n```\n");
        return text.ToString();
    }

    private static IEnumerable<string> Fields(Type row) => row.GetConstructors()[0].GetParameters().Select(field => JsonNamingPolicy.CamelCase.ConvertName(field.Name!));

    [Fact]
    public void Commands_md_is_current()
    {
        if (Environment.GetEnvironmentVariable("ODDEXPLORER_WRITE_DOCS") == "1")
            File.WriteAllText(Doc("COMMANDS.md"), Commands());
        Assert.Equal(Commands(), Read(Doc("COMMANDS.md")));
    }

    [Fact]
    public void Each_row_and_each_problem_is_explained()
    {
        var known = JsonFields.Rows.Select(row => row.Row).ToHashSet();
        Assert.Empty(typeof(FileRow).Assembly.GetTypes().Where(type => type.Name.EndsWith("Row", StringComparison.Ordinal) && !known.Contains(type)));
        var used = new HashSet<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Repository(), "src", "OddExplorer.Commands"), "*.cs"))
            foreach (Match match in Problem().Matches(File.ReadAllText(file)))
                used.Add(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
        Assert.NotEmpty(used);
        Assert.Empty(used.Except(JsonFields.Problems));
    }

    [GeneratedRegex(@"NotDone\(run, [^;]*?, ""([a-z]+(?:-[a-z]+)*)"", |=> \(""([a-z-]+)"", ")]
    private static partial Regex Problem();

    [Fact]
    public async Task Help_fits_and_reads_like_the_window()
    {
        using var room = new Room();
        foreach (var command in Program.Commands)
        {
            Assert.EndsWith(".", command.About);
            Assert.NotEmpty(command.Examples);
            Assert.All(command.Options, option => Assert.False(option.About.EndsWith('.'), $"{command.Name} {option.Name}"));
            // The paths in the examples of completions are as long as they are.
            Assert.All((await room.Do(command.Name, "--help")).Lines.Where(line => !line.Contains("completions/", StringComparison.Ordinal)), line => Assert.True(line.TrimEnd().Length <= 80, line));
            Assert.DoesNotMatch(@"(?i)\b(failed|invalid|sorry|please|directory)\b|[—–;]", command.About + string.Join(' ', command.Options.Select(option => option.About)));
        }
    }

    // What is in the window

    /// <summary>Not things to do: what a menu says while it waits, and questions with their yes.</summary>
    private static readonly HashSet<string> OnlyWords = ["Looking for apps", "No app was found", "Asking the other apps", "Other apps added nothing here", "Open them all?", "Open all", "No folders in it", "OddExplorer", "Free and open source file explorer"];

    [GeneratedRegex(@"\b(?:Entry|Item|Choice|IconButton|Answer|Card|Link|Check|Named)\((?:Icons?\.\w+, |""\\u\w{4}"", |_\w+, |page, |Sign\([^""]*?\), |""\\u\w{4}"", |[^""();{}]{0,60}\? )*""([A-Z][^""\\]{1,60})""(?: : ""([A-Z][^""\\]{1,60})"")?")]
    private static partial Regex Part();

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Code();

    private static IReadOnlyList<(string Window, string Command)> Rows() => [.. Read(Doc("FEATURES.md")).Split('\n').Where(line => line.StartsWith("| ", StringComparison.Ordinal) && !line.StartsWith("| In the window", StringComparison.Ordinal))
        .Select(line => line.Trim('|').Split(" | ")).Select(cells => { Assert.True(cells.Length == 2, string.Join('|', cells)); return (cells[0].Trim(), cells[1].Trim()); })];

    [Fact]
    public void Everything_in_the_window_has_a_line()
    {
        var said = Rows().SelectMany(row => Code().Matches(row.Window)).Select(match => match.Groups[1].Value).ToHashSet();
        var missing = new SortedSet<string>();
        int found = 0;
        foreach (string file in ((string[])["Explorer", "UI"]).SelectMany(folder => Directory.EnumerateFiles(Path.Combine(Repository(), "src", "OddExplorer", folder), "*.cs")))
            foreach (Match match in Part().Matches(File.ReadAllText(file)))
                foreach (string name in match.Groups.Values.Skip(1).Where(group => group.Success).Select(group => group.Value))
                {
                    found++;
                    if (!said.Contains(name.Trim()) && !OnlyWords.Contains(name.Trim()))
                        missing.Add($"{name} ({Path.GetFileName(file)})");
                }

        Assert.True(found > 120, $"Only {found} buttons and entries were found: the test looks for them in the wrong way.");
        Assert.True(missing.Count == 0, "docs/FEATURES.md has no line for: " + string.Join(", ", missing));
    }

    [Fact]
    public void Every_command_there_exists_and_every_command_is_there()
    {
        var used = new HashSet<string>();
        foreach (var (window, command) in Rows())
        {
            string? last = null;
            bool any = false;
            foreach (string code in Code().Matches(command).Select(match => match.Groups[1].Value))
            {
                string[] words = code.Split(' ');
                if (Program.Commands.FirstOrDefault(one => one.Name == words[0]) is { } known)
                    (last, any) = (known.Name, used.Add(known.Name) || true);
                foreach (string option in words.Where(word => word.StartsWith("--", StringComparison.Ordinal)))
                    Assert.True(Program.Commands.First(one => one.Name == last).Options.Any(one => one.Name == option), $"{last} has no {option}: {window}");
                if (words is ["settings", var name, ..] && !name.StartsWith('-'))
                    Assert.True(name is "terminal" or "open-folders-here" || SettingList.Find(name) is not null, $"There is no setting {name}.");
                if (words is ["settings", var which, var value] && SettingList.Find(which) is { } setting && value != "CODE")
                    Assert.True(setting.Set(new OddSnap.Models.AppSettings(), value), code);
            }

            Assert.True(any || Regex.IsMatch(command, "^(not needed: |not here: |on by itself|every command |the same command again|Ctrl\\+C|`\\*` takes all|what `delete` does)"), $"Neither a command nor a reason: {window}");
        }

        foreach (var setting in SettingList.All)
            Assert.True(Read(Doc("FEATURES.md")).Contains($"settings {setting.Name} ", StringComparison.Ordinal), $"docs/FEATURES.md has no line with settings {setting.Name}.");
        Assert.Empty(Program.Commands.Select(command => command.Name).Except(used).Except(["completions"]));
    }

    // The lines of the README

    [Fact]
    public async Task Each_line_for_the_readme_does_what_it_says()
    {
        using var room = new Room();
        var before = Environment.CurrentDirectory;
        room.File("Letters/budget 2026.txt");
        room.File("Downloads/ticket.pdf");
        room.File("one.jpg", "1");
        room.File("two.jpg", "2");
        room.File("Backup/one.jpg", "older");
        room.File("Downloads/large.zip", new string('z', 5000));
        room.File("Pictures/a.png", new string('p', 3000));
        File.SetLastWriteTimeUtc(room.File("Pictures/b.png", new string('p', 3000)), DateTime.UtcNow.AddDays(-3));
        room.Folder("Papers");
        await room.Do("index", "build");
        var opened = new List<AppMessage>();
        using var stop = new CancellationTokenSource();
        AppTalk.Listen(room.Home.Data, message => { opened.Add(message); return Task.FromResult(new AppReply(null)); }, _ => { }, stop.Token);
        Assert.True(SpinWait.SpinUntil(() => AppTalk.IsThere(room.Home.Data), 5000));

        var said = new Dictionary<string, Said>();
        foreach (var (about, line) in Readme)
        {
            string? pipe = null;
            foreach (string one in line.Split(" | "))
            {
                // The files are named from the made-up folder. The folder of this process belongs to all tests.
                var words = Regex.Matches(one, "\"([^\"]*)\"|(\\S+)").Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Value).Skip(1).ToArray();
                for (int i = 1; i < words.Length; i++)
                    if (words[i] is "Backup" or "Downloads" or "Pictures" or "Papers" or "*.jpg")
                        words[i] = room[words[i]];
                var last = await room.Run(words, answers: pipe is null ? "y\n" : null, input: pipe);
                Assert.True(last.Code == 0, $"{line}: {last}");
                (pipe, said[about]) = (last.Out, last);
            }
        }

        Assert.Equal(before, Environment.CurrentDirectory);
        Assert.Equal([room["Letters/budget 2026.txt"]], said["Find files by name, kind, and age"].Lines);
        Assert.Equal("older", room.Text("Backup/one.jpg"));
        Assert.Equal("2", room.Text("Backup/two.jpg"));
        Assert.Contains("Beach 001.jpg", said["Rename many at once, and look first"].Out);
        Assert.Contains("large.zip", said["See what takes the most room"].Out);
        Assert.Equal(["b.png"], room.Names("Pictures"));
        Assert.Equal(["ticket.pdf"], room.Names("Papers"));
        Assert.Equal(room["Pictures"], Assert.Single(Assert.Single(opened).Words));
        stop.Cancel();
    }
}
