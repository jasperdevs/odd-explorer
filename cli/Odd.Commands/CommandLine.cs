using System.Reflection;

namespace Odd.Commands;

/// <summary>A program for the terminal: its commands, and everything that is the same in every Odd app.</summary>
/// <param name="name">What people type: <c>oddzip</c>.</param>
/// <param name="about">Behind the name it makes a sentence: "opens and makes archives."</param>
/// <param name="commands">In the order of the help. The most important one is first.</param>
public sealed class CommandLine(string name, string about, params Command[] commands)
{
    public string Name => name;
    public string About => about;
    public IReadOnlyList<Command> Commands { get; } = [.. commands, CompletionsCommand(name)];

    /// <summary>What runs when the first word is no command, so that <c>oddconverter photo.heic --to jpg</c> works.</summary>
    public Command? Usual { get; init; }

    /// <summary>From the assembly of the program, without what is behind a plus.</summary>
    public string Version { get; init; } = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    /// <summary>Words for exceptions of the app's own engine. Null for those that are a bug.</summary>
    public Func<Exception, string?> Explain { get; init; } = _ => null;

    /// <summary>
    /// Runs what was typed, and gives the exit code: 0 done, 1 not or not all of it, 2 the command is wrong,
    /// 3 nobody said yes, 130 stopped.
    /// </summary>
    public async Task<int> RunAsync(string[] typed, Terminal? terminal = null, CancellationToken stop = default)
    {
        using var own = terminal is null ? new Terminal() : null;
        terminal ??= own!;
        using var ctrlC = CancellationTokenSource.CreateLinkedTokenSource(stop, terminal.Stop);
        var command = Usual;
        try
        {
            if (typed.Length == 0 && !(Usual is not null && terminal.InIsPipe))
            {
                terminal.Out.WriteLine(Help.All(this, terminal.Width));
                return 2;
            }
            var words = typed.AsSpan();
            if (words.Length > 0 && words[0] is "--version" or "version")
            {
                terminal.Out.WriteLine($"{name} {Version}");
                return 0;
            }
            if (words.Length > 0 && words[0] is "help" or "--help" or "-h" or "/?")
            {
                var about = words.Length > 1 ? Find(words[1]) : null;
                terminal.Out.WriteLine(about is null ? Help.All(this, terminal.Width) : Help.One(this, about, terminal.Width));
                return 0;
            }
            if (words.Length > 0 && Commands.FirstOrDefault(c => c.Is(typed[0])) is { } found)
            {
                command = found;
                words = words[1..];
            }
            else if (Usual is null)
            {
                command = Find(words[0]);
            }

            var run = new Run(this, command!, terminal, ctrlC.Token);
            if (!run.Read(words))
            {
                terminal.Out.WriteLine(Help.One(this, command!, terminal.Width));
                return 0;
            }
            try
            {
                await command!.Work(run).ConfigureAwait(false);
            }
            finally
            {
                run.EndProgress();
            }
            ctrlC.Token.ThrowIfCancellationRequested();
            return run.Failed ? 1 : 0;
        }
        catch (Mistake e)
        {
            terminal.Error.WriteLine($"{name}: {e.Message}");
            terminal.Error.WriteLine($"See: {name}{(command is null || command == Usual ? "" : " " + command.Name)} --help");
            return 2;
        }
        catch (Refused e)
        {
            terminal.Error.WriteLine($"{name}: {e.Message}");
            return 3;
        }
        catch (OperationCanceledException) when (ctrlC.IsCancellationRequested)
        {
            terminal.Error.WriteLine($"{name}: Stopped.");
            return 130;
        }
        catch (Exception e)
        {
            // What isn't about files and has no words is a bug. Then all of it helps whoever fixes it.
            terminal.Error.WriteLine($"{name}: {Explain(e) ?? (e is IOException or UnauthorizedAccessException ? e.Message : e.ToString())}");
            return 1;
        }
        finally
        {
            terminal.Out.Flush();
        }
    }

    internal Command Find(string typed) => Commands.FirstOrDefault(c => c.Is(typed))
        ?? throw new Mistake($"There is no command \"{typed}\".{Guess(typed, Commands.Select(c => c.Name))}");

    /// <summary>What was probably meant: one or two letters away.</summary>
    internal static string Guess(string typed, IEnumerable<string> known)
    {
        var best = known.Select(k => (Name: k, Far: Distance(typed, k))).OrderBy(k => k.Far).FirstOrDefault((Name: "", Far: 99));
        return best.Far <= 2 && best.Far < typed.TrimStart('-').Length ? $" Did you mean {best.Name}?" : "";
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    private static Command CompletionsCommand(string name) => new("completions SHELL", "Writes completions for powershell, bash, zsh, or fish.", run =>
    {
        var shell = run.Words[0];
        run.Out.WriteLine(Completions.For(run.Program, shell) ?? throw new Mistake($"There are completions for powershell, bash, zsh, and fish, not for \"{shell}\"."));
        return Task.CompletedTask;
    })
    {
        Examples =
        [
            "completions powershell >> $PROFILE",
            $"completions bash > ~/.local/share/bash-completion/completions/{name}",
            $"completions zsh > ~/.zfunc/_{name}",
            $"completions fish > ~/.config/fish/completions/{name}.fish",
        ],
    };
}
