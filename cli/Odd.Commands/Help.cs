using System.Text;

namespace Odd.Commands;

/// <summary>The help in the terminal, and the same as a page for the repository.</summary>
public static class Help
{
    private const string Codes = "Ends with 0 when it is done, 1 when something did not work, 2 when the command is wrong, 3 when nobody said yes, and 130 when it was stopped.";

    internal static string All(CommandLine program, int width)
    {
        var to = new StringBuilder();
        to.AppendLine(Wrap($"{program.Name} {program.About}", 0, width)).AppendLine();
        if (program.Usual is { } usual)
            to.AppendLine($"  {program.Name} {usual.Words} [options]").AppendLine();
        Table(to, program.Commands.Select(c => ($"{c.Name} {c.Words}".TrimEnd(), c.About)), width);
        to.AppendLine().AppendLine("Examples:");
        foreach (var command in program.Commands.Where(c => c.Name != "completions").Take(4))
            to.AppendLine("  " + Example(program, command.Examples[0]));
        to.AppendLine().AppendLine(Wrap(Codes, 0, width)).AppendLine();
        return to.Append($"{program.Name} help COMMAND shows the options of a command.").ToString();
    }

    internal static string One(CommandLine program, Command command, int width)
    {
        var to = new StringBuilder();
        to.AppendLine($"{program.Name} {command.Name} {command.Words}".TrimEnd()).AppendLine();
        to.AppendLine(Wrap(command.About, 0, width)).AppendLine();
        Table(to, command.All.Select(o => (o.Text, o.About)), width);
        to.AppendLine().Append("Examples:");
        foreach (var example in command.Examples)
            to.AppendLine().Append("  " + Example(program, example));
        return to.ToString();
    }

    /// <summary>With the name in front, unless the example begins with another program.</summary>
    private static string Example(CommandLine program, string example) =>
        example.Contains($"| {program.Name} ", StringComparison.Ordinal) ? example : $"{program.Name} {example}";

    private static void Table(StringBuilder to, IEnumerable<(string Left, string Right)> rows, int width)
    {
        var all = rows.ToList();
        var left = Math.Min(all.Max(r => r.Left.Length), 30) + 4;
        foreach (var (name, about) in all)
            to.AppendLine(("  " + name).PadRight(left) + (name.Length + 2 > left - 2 ? Environment.NewLine + new string(' ', left) : "") + Wrap(about, left, width));
    }

    private static string Wrap(string text, int indent, int width)
    {
        var (to, column) = (new StringBuilder(), indent);
        foreach (var word in text.Split(' '))
        {
            if (column > indent && column + 1 + word.Length >= width)
            {
                to.AppendLine().Append(' ', indent);
                column = indent;
            }
            else if (column > indent)
            {
                to.Append(' ');
                column++;
            }
            to.Append(word);
            column += word.Length;
        }
        return to.ToString();
    }

    /// <summary>
    /// All commands as docs/COMMANDS.md. A test in the app compares the file with this, so that it is never old.
    /// </summary>
    public static string Markdown(CommandLine program, string title)
    {
        var to = new StringBuilder($"# {title}\n\nMade from the commands themselves. Don't edit it by hand.\n\n`{program.Name}` {program.About}\n\n| Command | |\n|---|---|\n");
        foreach (var command in program.Commands)
            to.Append($"| [`{command.Name}`](#{command.Name}) | {Cell(command.About)} |\n");
        to.Append($"\n{Codes}\n");
        foreach (var command in program.Commands)
        {
            to.Append($"\n## {command.Name}\n\n{command.About}\n\n```\n{$"{program.Name} {command.Name} {command.Words}".TrimEnd()}\n```\n\n| Option | |\n|---|---|\n");
            foreach (var option in command.All)
                to.Append($"| `{Cell(option.Text)}` | {Cell(option.About)} |\n");
            to.Append("\n```\n").AppendJoin('\n', command.Examples.Select(e => Example(program, e))).Append("\n```\n");
        }
        return to.ToString();
    }

    private static string Cell(string text) => text.Replace("|", "\\|");
}
