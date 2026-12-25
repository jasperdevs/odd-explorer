namespace Odd.Commands;

/// <summary>What Tab offers in each shell: commands, options, and the choices of an option. Else files.</summary>
internal static class Completions
{
    public static string? For(CommandLine program, string shell)
    {
        var name = program.Name;
        var commands = program.Commands.Concat(program.Usual is { } usual && !program.Commands.Contains(usual) ? [usual] : []).ToList();
        var names = string.Join(' ', commands.Select(c => c.Name).Append("help"));
        static string Of(Command command) => string.Join(' ', command.All.Select(o => o.Name));
        var choices = commands.SelectMany(c => c.Options.Where(o => o.Choices.Length > 0).SelectMany(o =>
            new[] { o.Name, o.Short }.OfType<string>().Select(n => (Key: $"{c.Name} {n}", Given: string.Join(' ', o.Choices))))).ToList();
        // Without a command, the options of the usual one.
        var none = program.Usual is null ? "" : Of(program.Usual);
        string Lines<T>(IEnumerable<T> all, Func<T, string> line) => string.Join('\n', all.Select(line));
        return shell.ToLowerInvariant() switch
        {
            "powershell" or "pwsh" => $$"""
                Register-ArgumentCompleter -Native -CommandName {{name}} -ScriptBlock {
                    param($word, $line, $cursor)
                    $options = @{
                {{Lines(commands, c => $"        '{c.Name}' = '{Of(c)}'")}}
                    }
                    $choices = @{
                {{Lines(choices, c => $"        '{c.Key}' = '{c.Given}'")}}
                    }
                    $words = @($line.CommandElements | Where-Object { $_.Extent.EndOffset -lt $cursor } | ForEach-Object { "$_" })
                    $command = if ($words.Count -gt 1) { $words[1] } else { '' }
                    $given = $choices["$command $($words[-1])"]
                    if (-not $given) {
                        if ($words.Count -eq 1 -or $command -eq 'help') { $given = '{{names}}' }
                        if ("$word".StartsWith('-')) { $given = if ($options[$command]) { $options[$command] } else { '{{none}} --help' } }
                    }
                    "$given".Split(' ') | Where-Object { $_ -and $_.StartsWith("$word") } | ForEach-Object {
                        [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
                    }
                }
                """,
            "bash" => $$"""
                _{{name}}() {
                    local word=${COMP_WORDS[COMP_CWORD]} last=${COMP_WORDS[COMP_CWORD-1]} command= given=
                    [ "$COMP_CWORD" -gt 1 ] && command=${COMP_WORDS[1]}
                    case "$command $last" in
                {{Lines(choices, c => $"        '{c.Key}') given='{c.Given}' ;;")}}
                        *)
                            case $word in
                                -*)
                                    case $command in
                {{Lines(commands, c => $"                        {c.Name}) given='{Of(c)}' ;;")}}
                                        *) given='{{none}} --help' ;;
                                    esac ;;
                                *) case $command in ''|help) given='{{names}}' ;; esac ;;
                            esac ;;
                    esac
                    COMPREPLY=($(compgen -W "$given" -- "$word"))
                }
                complete -o default -F _{{name}} {{name}}
                """,
            "zsh" => $$"""
                #compdef {{name}}
                _{{name}}() {
                    local word=${words[CURRENT]} last=${words[CURRENT-1]} command= given=
                    (( CURRENT > 2 )) && command=${words[2]}
                    case "$command $last" in
                {{Lines(choices, c => $"        '{c.Key}') given='{c.Given}' ;;")}}
                        *)
                            case $word in
                                -*)
                                    case $command in
                {{Lines(commands, c => $"                        {c.Name}) given='{Of(c)}' ;;")}}
                                        *) given='{{none}} --help' ;;
                                    esac ;;
                                *) case $command in ''|help) given='{{names}}' ;; esac ;;
                            esac ;;
                    esac
                    [[ -n $given ]] && compadd -- ${=given}
                    [[ -z $given || -z $command ]] && _files
                }
                if [ "$funcstack[1]" = "_{{name}}" ]; then _{{name}} "$@"; else compdef _{{name}} {{name}}; fi
                """,
            "fish" => $"""
                function __{name}_first; test (count (commandline -opc)) -eq 1; end
                {Lines(commands, c => $"complete -c {name} -n __{name}_first{(program.Usual is null ? " -f" : "")} -a {c.Name} -d {Fish(c.About)}")}
                {Lines(commands.SelectMany(c => c.All.Select(o => (Command: c, Option: o))), x =>
                    $"complete -c {name} -n '__fish_seen_subcommand_from {x.Command.Name}' -l {x.Option.Name[2..]}"
                    + (x.Option.Short is { } s ? $" -s {s[1..]}" : "") + (x.Option.Choices.Length > 0 ? $" -x -a '{string.Join(' ', x.Option.Choices)}'" : x.Option.HasValue ? " -r" : "")
                    + $" -d {Fish(x.Option.About)}")}
                """,
            _ => null,
        };
    }

    private static string Fish(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
}
