using System.Globalization;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Odd.Commands;

/// <summary>What a command has while it works: what was typed, and the ways to answer.</summary>
public sealed class Run
{
    private readonly Terminal _terminal;
    private readonly Command _command;
    private readonly Dictionary<string, List<string>> _given = [];
    private readonly List<string> _words = [];
    private List<string>? _listed;
    private readonly Lock _gate = new();
    private long _shown;
    private int _progress;

    internal Run(CommandLine program, Command command, Terminal terminal, CancellationToken stop) =>
        (Program, _command, _terminal, Stop) = (program, command, terminal, stop);

    public CommandLine Program { get; }

    /// <summary>What was typed behind the command and is no option.</summary>
    public IReadOnlyList<string> Words => _words;

    /// <summary>Set by Ctrl+C. Give it to everything that takes long, and clean up when it stops.</summary>
    public CancellationToken Stop { get; }

    /// <summary>For results, and for nothing else. Other programs read it.</summary>
    public TextWriter Out => _terminal.Out;

    /// <summary>Whether colors are welcome: only in a terminal, and only without NO_COLOR.</summary>
    public bool Color => !_terminal.OutIsPipe && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));

    internal bool Failed { get; private set; }

    /// <summary>Sorts what was typed. False when it asks for help.</summary>
    internal bool Read(ReadOnlySpan<string> typed)
    {
        for (var i = 0; i < typed.Length; i++)
        {
            var word = typed[i];
            if (word == "--")
            {
                _words.AddRange(typed[(i + 1)..]);
                break;
            }
            if (word.Length < 2 || word[0] != '-')
            {
                _words.Add(word);
                continue;
            }
            var cut = word.StartsWith("--", StringComparison.Ordinal) ? word.IndexOf('=') : -1;
            var name = cut < 0 ? word : word[..cut];
            var option = _command.All.FirstOrDefault(o => o.Name == name || o.Short == name);
            if (option == Option.Help)
                return false;
            if (option is null && _command.TakesDashes && word[1] != '-')
            {
                _words.Add(word);
                continue;
            }
            if (option is null)
                throw new Mistake($"There is no option {name}.{CommandLine.Guess(name, _command.All.Select(o => o.Name))}");
            if (_given.ContainsKey(option.Name) && !option.Many && option.HasValue)
                throw new Mistake($"{option.Name} is there twice.");
            if (!_given.TryGetValue(option.Name, out var values))
                _given[option.Name] = values = [];
            if (!option.HasValue)
            {
                if (cut >= 0)
                    throw new Mistake($"{option.Name} takes no value.");
                continue;
            }
            if (cut < 0 && i + 1 >= typed.Length)
                throw new Mistake($"{option.Name} needs something after it: {option.Text}.");
            var value = cut < 0 ? typed[++i] : word[(cut + 1)..];
            if (value.Length == 0 || (cut < 0 && _command.All.Any(o => o.Name == value)))
                throw new Mistake($"{option.Name} needs something after it: {option.Text}.");
            if (option.Choices is { Length: > 0 } choices)
                value = choices.FirstOrDefault(c => c.Equals(value, StringComparison.OrdinalIgnoreCase))
                    ?? throw new Mistake($"{option.Name} can be {string.Join(", ", choices[..^1])} or {choices[^1]}, not \"{value}\".");
            values.Add(value);
        }
        // A variable in a script with nothing in it. As a path that would be the folder where one is.
        if (_words.FindIndex(word => word.Length == 0) is >= 0 and var empty)
            throw new Mistake($"{_command.WordAt(empty)} is empty.");
        _command.Check(_words, Has(Option.FilesFrom));
        return true;
    }

    private List<string>? Given(string name) => _command.All.Any(o => o.Name == name)
        ? _given.GetValueOrDefault(name)
        : throw new ArgumentException($"The command {_command.Name} doesn't list {name} in its options.");

    public bool Has(Option option) => _given.ContainsKey(option.Name);
    public bool Has(string name) => Given(name) is not null;
    public string? Value(string name) => Given(name)?[0];
    public IReadOnlyList<string> Values(string name) => Given(name) ?? [];

    public int? Number(string name, int from, int to) => Value(name) is not { } text ? null
        : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number >= from && number <= to ? number
        : throw new Mistake($"{name} needs a number from {from} to {to}, not \"{text}\".");

    /// <summary>Bytes, from <c>10MB</c>, <c>1.5 GB</c>, <c>500K</c>, or a plain number. 1 KB is 1000 here, and 1 KiB 1024.</summary>
    public long? Size(string name)
    {
        if (Value(name) is not { } text)
            return null;
        var match = Regex.Match(text, @"^([0-9]+(?:\.[0-9]+)?) ?([KMGT]?)(I?)B?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var power = "KMGT".IndexOf(match.Groups[2].Value.ToUpperInvariant(), StringComparison.Ordinal) + (match.Groups[2].Length > 0 ? 1 : 0);
        var bytes = match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * Math.Pow(match.Groups[3].Length > 0 ? 1024 : 1000, power) : 0;
        if (bytes is < 1 or > 1e18)
            throw new Mistake($"{name} needs a size such as 10MB, not \"{text}\".");
        return (long)bytes;
    }

    /// <summary>
    /// The files and folders among the words, from <paramref name="skip"/> on, and those of --files-from. Finds what
    /// * and ? stand for in the words, because the terminals of Windows leave that to the program. "-" stays "-".
    /// </summary>
    public IReadOnlyList<string> Files(int skip = 0)
    {
        var listed = Listed; // First, because a mistake in it is said before anything else.
        var all = new List<string>();
        foreach (var name in Words.Skip(skip))
        {
            var found = name == "-" || name.AsSpan().IndexOfAny('*', '?') < 0 || Path.Exists(name) ? [name] : Matches(name);
            if (found.Count == 0)
                Fail(name, "Nothing fits.");
            all.AddRange(found);
        }
        all.AddRange(listed);
        return all;
    }

    /// <summary>
    /// The names of --files-from, exactly as they are there. They are no patterns: a program that can't write a letter puts
    /// a question mark in its place, and that must not fit another file.
    /// </summary>
    public IReadOnlyList<string> Listed => _listed ??= _given.GetValueOrDefault(Option.FilesFrom.Name) is [var from] ? Split(TextOf(from)) : [];

    private string TextOf(string from)
    {
        if (from == "-" && !_terminal.InIsPipe)
            return _terminal.In.ReadToEnd();
        // It sees by itself when the text is UTF-16, as > writes it in the PowerShell of Windows.
        using var reader = new StreamReader(OpenRead(from));
        return reader.ReadToEnd().TrimStart('\uFEFF');
    }

    /// <summary>One on each line. When there is a zero byte, that is between them, and a name can have line ends in it.</summary>
    private static List<string> Split(string text)
    {
        var zero = text.Contains('\0');
        var names = text.Split(zero ? '\0' : '\n').ToList();
        if (names[^1].Length == 0 || zero && names[^1] is "\n" or "\r\n") // PowerShell ends everything with a line end.
            names.RemoveAt(names.Count - 1);
        for (var i = 0; i < names.Count; i++)
        {
            // Outside of Windows the return can be a part of the name.
            if (!zero && names[i].EndsWith('\r') && !Path.Exists(names[i]))
                names[i] = names[i][..^1];
            if (names[i].Length == 0)
                throw new Mistake($"{Option.FilesFrom.Name} has nothing in line {i + 1}, where a name should be.");
        }
        return names;
    }

    private static List<string> Matches(string pattern)
    {
        // The parts of a path one after the other, so that */*.txt works too.
        var root = Path.GetPathRoot(pattern) ?? "";
        IEnumerable<string> at = [root];
        foreach (var part in pattern[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            var many = part.AsSpan().IndexOfAny('*', '?') >= 0;
            at = at.SelectMany(folder => !many
                ? [Path.Combine(folder, part)]
                : new DirectoryInfo(folder.Length == 0 ? "." : folder) is not { Exists: true } info ? []
                : info.EnumerateFileSystemInfos().Select(i => i.Name)
                    .Where(n => FileSystemName.MatchesSimpleExpression(part, n, ignoreCase: !OperatingSystem.IsLinux()) && (part[0] == '.' || n[0] != '.'))
                    .Order(StringComparer.OrdinalIgnoreCase).Select(n => Path.Combine(folder, n))).ToList();
        }
        return at.Where(Path.Exists).ToList();
    }

    /// <summary>Opens a file to read it, or the pipe for "-".</summary>
    public Stream OpenRead(string path) => path == "-" ? _terminal.OpenIn() : File.OpenRead(path);

    /// <summary>
    /// Writes a file, or to the pipe for "-". It gets its name only when it is whole, so nothing half-made stays behind.
    /// Asks before it replaces one.
    /// </summary>
    public async Task SaveAsync(string path, Func<Stream, Task> write)
    {
        if (path == "-")
        {
            if (!_terminal.OutIsPipe)
                throw new Mistake("- writes to a pipe or a file, not into the terminal.");
            await using var pipe = _terminal.OpenOut();
            await write(pipe).ConfigureAwait(false);
            return;
        }
        path = Path.GetFullPath(path);
        if (Path.Exists(path))
            Confirm($"Replace {path}?");
        var part = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.part");
        try
        {
            await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.ReadWrite))
                await write(file).ConfigureAwait(false);
            Stop.ThrowIfCancellationRequested();
            File.Move(part, path, overwrite: true);
        }
        finally
        {
            File.Delete(part);
        }
    }

    /// <summary>One result: a line of JSON with --json, else a line for people.</summary>
    public void Result<T>(T result, JsonTypeInfo<T> json, Func<T, string> text)
    {
        var line = Has(Option.Json) ? JsonSerializer.Serialize(result, json) : text(result);
        lock (_gate)
        {
            ClearProgress();
            Out.WriteLine(line);
        }
    }

    /// <summary>Something worth knowing that is no result. Not with --quiet.</summary>
    public void Note(string text)
    {
        if (!Has(Option.Quiet))
            Say(text);
    }

    /// <summary>This one didn't work. The others go on, and the program ends with 1.</summary>
    public void Fail(string what, string why)
    {
        Failed = true;
        Say($"{Program.Name}: {what}: {why}");
    }

    private void Say(string text)
    {
        lock (_gate)
        {
            ClearProgress();
            _terminal.Error.WriteLine(text);
        }
    }

    /// <summary>
    /// Asks, and goes on only after yes. Without a terminal nobody could answer, so there it needs --yes. A command
    /// that can ask has <see cref="Option.Yes"/> in its options.
    /// </summary>
    public void Confirm(string question)
    {
        if (Given(Option.Yes.Name) is not null)
            return;
        if (_terminal.InIsPipe || _terminal.ErrorIsPipe)
            throw new Refused($"{question} Add --yes if you want that. Nothing was changed.");
        lock (_gate)
        {
            ClearProgress();
            _terminal.Error.Write($"{question} [y/N] ");
        }
        var answer = _terminal.In.ReadLine()?.Trim();
        Stop.ThrowIfCancellationRequested();
        if (answer is null || !(answer.Equals("y", StringComparison.OrdinalIgnoreCase) || answer.Equals("yes", StringComparison.OrdinalIgnoreCase)))
            throw new Refused("Nothing was changed.");
    }

    /// <summary>How far it is, in one line that goes away again. Only in a terminal, at most 10 times a second.</summary>
    public void Progress(long done, long total, string what = "")
    {
        if (_terminal.ErrorIsPipe || Has(Option.Quiet))
            return;
        lock (_gate)
        {
            if (Environment.TickCount64 - _shown < 100)
                return;
            _shown = Environment.TickCount64;
            var line = total > 0 ? $"{Math.Clamp(done * 100 / total, 0, 100),3} %  {what}" : what;
            line = line.Length < _terminal.Width ? line : line[..(_terminal.Width - 1)];
            _terminal.Error.Write("\r" + line.PadRight(_progress));
            _progress = line.Length;
        }
    }

    internal void EndProgress()
    {
        lock (_gate)
            ClearProgress();
    }

    private void ClearProgress()
    {
        if (_progress == 0)
            return;
        _terminal.Error.Write("\r" + new string(' ', _progress) + "\r");
        _progress = 0;
    }
}
