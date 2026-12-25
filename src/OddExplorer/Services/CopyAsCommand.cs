using System.Globalization;
using System.IO;
using Odd.Commands;
using OddExplorer.Engine;
using OddExplorer.Files;

namespace OddExplorer.Services;

/// <summary>
/// "Copy as command": one line that does the same again when it is pasted into a terminal. For PowerShell on Windows, and
/// for bash, zsh, and fish elsewhere. A test reads each line back with the commands themselves.
/// </summary>
internal static class CopyAsCommand
{
    public static string Copy(IEnumerable<string> files, string toFolder) => Line(["copy", .. Files(files), "-o", toFolder]);
    public static string Move(IEnumerable<string> files, string toFolder) => Line(["move", .. Files(files), "-o", toFolder]);
    public static string Delete(IEnumerable<string> files, bool forever) => Line(["delete", .. Files(files), .. forever ? new[] { "--forever" } : []]);
    public static string Rename(string file, string name) => Line(name.StartsWith('-') || file.StartsWith('-') ? ["rename", "--", file, name] : ["rename", file, name]);

    /// <summary>A finished or running job. Null for one that has no command, such as undo.</summary>
    public static string? Of(JobKind kind, IReadOnlyList<string> files, string? toFolder) => files.Count == 0 ? null : kind switch
    {
        JobKind.Copy when toFolder is not null => Copy(files, toFolder),
        JobKind.Move when toFolder is not null => Move(files, toFolder),
        JobKind.Link when toFolder is not null => Line(["link", .. Files(files), "-o", toFolder]),
        JobKind.Delete => Delete(files, forever: false),
        JobKind.DeleteForever => Delete(files, forever: true),
        _ => null,
    };

    public static string RenameMany(IEnumerable<string> files, RenameRules rules)
    {
        var words = new List<string> { "rename-many" };
        words.AddRange(Files(files));
        Text("--find", rules.Find);
        if (rules.Find.Length > 0)
            Text("--replace", rules.Replace);
        When("--regex", rules.UseRegex);
        When("--match-case", rules.MatchCapitals);
        Text("--front", rules.Before);
        Text("--end", rules.After);
        Text("--capitals", rules.Capitals switch { Capitals.Lower => "lower", Capitals.Upper => "upper", Capitals.Title => "words", Capitals.Sentence => "sentence", _ => "" });
        if (rules.Number)
        {
            words.Add("--number");
            Count("--start", rules.NumberStart, 1);
            Count("--step", rules.NumberStep, 1);
            Count("--digits", rules.NumberDigits, 1);
            When("--number-front", rules.NumberPlace == NamePart.Before);
        }

        When("--drop-name", rules.DropOldName);
        if (rules.DateFormat == "yyyy-MM-dd")
            words.Add("--date");
        else
            Text("--date-format", rules.DateFormat);
        When("--date-end", rules.DateFormat.Length > 0 && rules.DatePlace == NamePart.After);
        if (rules.RemoveCount > 0)
        {
            Count("--cut", rules.RemoveCount, 0);
            Count("--cut-from", rules.RemoveFrom + 1, 1);
            When("--cut-end", rules.RemoveFromEnd);
        }

        Text("--extension", rules.Extension switch { ExtensionRule.Lower => "lower", ExtensionRule.Upper => "upper", ExtensionRule.Change => rules.NewExtension, _ => "" });
        return Line(words);

        // With "=", because a text can begin with a dash and would be taken for an option.
        void Text(string option, string text)
        {
            if (text.Length > 0)
                words.Add($"{option}={text}");
        }

        void Count(string option, int number, int usual)
        {
            if (number != usual)
                words.Add($"{option}={number.ToString(CultureInfo.InvariantCulture)}");
        }

        void When(string option, bool on)
        {
            if (on)
                words.Add(option);
        }
    }

    /// <summary>A search with what was typed and what was chosen below it.</summary>
    public static string Search(SearchQuery query, SortBy? sort = null)
    {
        var words = new List<string>();
        var options = new List<string>();
        string typed = query.Content is { Length: > 0 } inside ? inside : query.Text;
        // Each word by itself reads better, but only quotes keep two of them together.
        if (typed.Contains('"') || typed.Contains('\'') || query.Content is { Length: > 0 })
            words.Add(typed);
        else
            words.AddRange(typed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (query.Content is { Length: > 0 })
            options.Add("--inside");
        if (query.Kind is { } kind)
            options.AddRange(["--kind", kind.ToString().ToLowerInvariant()]);
        foreach (string extension in query.Extensions ?? [])
            options.AddRange(["--extension", extension]);
        if (query.InFolder is { Length: > 0 } folder)
            options.AddRange(["--in", folder]);
        if (query.ModifiedFrom is { } from)
            options.AddRange(["--changed-after", Day(from)]);
        if (query.ModifiedBefore is { } before)
            options.AddRange(["--changed-before", Day(before)]);
        if (query.MinSize is > 0 and var min)
            options.AddRange(["--larger", min.ToString(CultureInfo.InvariantCulture)]);
        if (query.MaxSize is > 0 and var max)
            options.AddRange(["--smaller", max.ToString(CultureInfo.InvariantCulture)]);
        if (sort is { } by && by != SortBy.Relevance)
            options.AddRange(["--sort", by switch { SortBy.Name => "name", SortBy.Path => "folder", SortBy.Size => "size", _ => "date" }]);
        // A word that begins with a dash could be an option, so the words come last then.
        return Line(words.Exists(word => word.StartsWith('-')) ? ["search", .. options, "--", .. words] : ["search", .. words, .. options]);
    }

    private static string Day(DateTime time) => time.ToLocalTime() is var local && local.TimeOfDay == TimeSpan.Zero ? local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : local.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>In full, because nobody knows in which folder the terminal is. None of them starts with a dash then.</summary>
    private static IEnumerable<string> Files(IEnumerable<string> files) => files.Select(Path.TrimEndingDirectorySeparator);

    /// <summary>Windows starts nothing with a longer line than this.</summary>
    public static bool Fits(string line) => line.Length < 30_000;

    private static string Line(IEnumerable<string> words) => Quoting.Line(TerminalPath.Name, words);
}
