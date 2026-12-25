using System.Text.RegularExpressions;

namespace Odd.Commands;

/// <summary>For "Copy as command" in the window.</summary>
public static partial class Quoting
{
    /// <summary>A line that can be pasted: for PowerShell on Windows, for bash, zsh, and fish elsewhere.</summary>
    public static string Line(string program, IEnumerable<string> words, bool? powershell = null) =>
        string.Join(' ', words.Select(word => One(word, powershell ?? OperatingSystem.IsWindows())).Prepend(program));

    private static string One(string word, bool powershell) =>
        Plain().IsMatch(word) ? word : powershell ? $"'{Quotes().Replace(word, "$0$0")}'" : $"'{word.Replace("'", "'\\''")}'";

    [GeneratedRegex(@"^[\w./:=+-]+$")]
    private static partial Regex Plain();

    // PowerShell takes the curly ones for quotes as well.
    [GeneratedRegex("['‘’‚‛]")]
    private static partial Regex Quotes();
}
