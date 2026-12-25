using System.Text.RegularExpressions;

namespace Odd.Commands;

/// <summary>One option, written the way the help shows it.</summary>
/// <param name="Text">
/// <c>--json</c> stands alone, <c>--split SIZE</c> takes a value, <c>--sort name|size</c> one of these,
/// <c>--only PATH...</c> can be given more than once, and <c>-o, --output PATH</c> also has a short form.
/// </param>
/// <param name="About">What it does, in a few words, starting small and without a period.</param>
public sealed partial record Option(string Text, string About)
{
    // The names that are the same in every app, see design/command-line.md.
    public static readonly Option Output = new("-o, --output PATH", "where the result goes. - writes to a pipe");
    public static readonly Option Json = new("--json", "write the result as JSON, one object on each line");
    public static readonly Option Quiet = new("--quiet", "no progress and no notes, only results and errors");
    public static readonly Option Yes = new("--yes", "don't ask, the answer is yes");
    public static readonly Option DryRun = new("--dry-run", "show what would happen, and change nothing");
    public static readonly Option FilesFrom = new("--files-from FILE", "take the names from this file, one on each line, or with a zero byte between them. - reads a pipe");
    internal static readonly Option Help = new("-h, --help", "show how it works");
    internal static readonly Option Version = new("--version", "show the version");

    private readonly Match _parts = Read(Text);

    private static Match Read(string text)
    {
        var match = Parts().Match(text);
        // A match fills its groups when they are asked for the first time, and two command lines at once would see them half filled.
        _ = match.Groups["name"].Value;
        return match.Success ? match : throw new ArgumentException($"\"{text}\" is no option.");
    }

    /// <summary>The long name, such as <c>--output</c>.</summary>
    public string Name => _parts.Groups["name"].Value;
    public string? Short => _parts.Groups["short"] is { Success: true } s ? s.Value : null;
    public bool HasValue => _parts.Groups["value"].Success;
    public bool Many => _parts.Groups["many"].Success;
    /// <summary>What it can be, when that is a short list.</summary>
    public string[] Choices => _parts.Groups["value"].Value is var value && value.Contains('|') ? value.Split('|') : [];

    [GeneratedRegex(@"^((?<short>-\w), )?(?<name>--[a-z][a-z0-9-]+)( (?<value>[^ .]+)(?<many>\.\.\.)?)?$")]
    private static partial Regex Parts();
}

/// <summary>One thing the program does. The help, the completions, and COMMANDS.md are made from it.</summary>
/// <param name="text">Its name and what follows: <c>pack FILE...</c>, <c>rename ARCHIVE PATH NAME</c>, <c>history [ID]</c>.</param>
/// <param name="about">One sentence, starting with a verb: "Packs files and folders."</param>
/// <param name="work">Does it. Use <see cref="Run.Fail"/> for what doesn't work and goes on with the rest.</param>
public sealed class Command(string text, string about, Func<Run, Task> work)
{
    private readonly string[] _words = text.Split(' ');

    public string Name => _words[0];
    public string Words => string.Join(' ', _words[1..]);
    public string About => about;
    public IReadOnlyList<Option> Options { get; init; } = [];
    /// <summary>Without the name of the program: "pack holiday -o holiday.zip". Only behind a pipe it is written out: "dir | oddzip list -".</summary>
    public required IReadOnlyList<string> Examples { get; init; }
    /// <summary>Other names that work too, such as old ones. The help doesn't show them.</summary>
    public IReadOnlyList<string> Also { get; init; } = [];
    /// <summary>For a search: a word such as -draft that is no option is a part of what is searched.</summary>
    public bool TakesDashes { get; init; }

    internal Task Work(Run run) => work(run);
    internal bool Is(string name) => Name == name || Also.Contains(name);
    internal IEnumerable<Option> All => Options.Append(Option.Help);

    /// <summary>What the help calls the word at this place: "FILE".</summary>
    internal string WordAt(int index) => _words.Length == 1 ? "A word" : _words[Math.Min(index + 1, _words.Length - 1)].Trim('[', ']', '.');

    /// <summary>Says what is missing or too much. The names in capitals are its words.</summary>
    internal void Check(IReadOnlyList<string> given, bool hasFilesFrom)
    {
        var wanted = _words[1..];
        var needed = wanted.Where(word => word[0] != '[').ToArray();
        if (given.Count < needed.Length && !(hasFilesFrom && given.Count == needed.Length - 1))
            throw new Mistake($"{needed[given.Count].TrimEnd('.')} is missing.");
        if (given.Count > wanted.Length && !wanted.Any(word => word.TrimEnd(']').EndsWith("...", StringComparison.Ordinal)))
            throw new Mistake($"\"{given[wanted.Length]}\" is too much.");
    }
}

/// <summary>The command makes no sense. The message tells the person what to change. It ends with 2.</summary>
public sealed class Mistake(string message) : Exception(message);

/// <summary>Nobody said yes. It ends with 3.</summary>
public sealed class Refused(string message) : Exception(message);
