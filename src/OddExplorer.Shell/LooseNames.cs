using System.Text;

namespace OddExplorer.Shell;

/// <summary>
/// Names that another program made up for its files. They can be anything: a path that leads out of the folder, the name of a
/// device, a text of a thousand letters. What comes out of here is always a name inside the folder that somebody chose.
/// </summary>
public static class LooseNames
{
    private const int Longest = 200; // room for " (2)" and for the hidden name while it is copied

    /// <summary>"..\Mails\Re: Hello?.msg" becomes "Mails", "Re_ Hello_.msg". Never empty, never up, never absolute.</summary>
    public static string[] Parts(string raw)
    {
        string[] parts = [.. raw.Split('/', '\\').Where(part => part.Trim(' ', '.').Length > 0 && !IsDrive(part)).Select(Clean)];
        return parts.Length > 0 ? parts : ["File"];
    }

    private static bool IsDrive(string part) => part.Length == 2 && part[1] == ':' && char.IsAsciiLetter(part[0]);

    /// <summary>One name, without anything that could be a path or that the system does not take.</summary>
    public static string Clean(string part)
    {
        string forbidden = OperatingSystem.IsWindows() ? "<>:\"/\\|?*" : OperatingSystem.IsMacOS() ? "/:" : "/";
        var name = new StringBuilder(part.Length);
        foreach (char letter in part)
        {
            // Marks that turn the direction of the text around: "gpj.exe" would read like a picture.
            if (letter is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F')
                continue;
            name.Append(char.IsControl(letter) || forbidden.Contains(letter) ? '_' : letter);
        }

        string clean = name.ToString().TrimStart(' ');
        clean = OperatingSystem.IsWindows() ? clean.TrimEnd(' ', '.') : clean.TrimEnd(' ');
        if (clean.Trim('.').Length == 0)
            clean = "File";
        if (OperatingSystem.IsWindows() && IsDevice(clean))
            clean = "_" + clean;
        return Shorten(clean);
    }

    private static bool IsDevice(string name)
    {
        string stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || stem.Length == 4 && stem[..3] is "COM" or "LPT" && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³');
    }

    private static string Shorten(string name)
    {
        if (Length(name) <= Longest)
            return name;
        string end = Path.GetExtension(name);
        if (end.Length > 20)
            end = "";
        string stem = name[..^end.Length];
        while (stem.Length > 1 && Length(stem) + Length(end) > Longest)
            stem = stem[..^(char.IsLowSurrogate(stem[^1]) ? 2 : 1)];
        return stem.TrimEnd(' ', '.') + end;
    }

    /// <summary>Linux counts bytes, the others count letters.</summary>
    private static int Length(string name) => OperatingSystem.IsLinux() ? Encoding.UTF8.GetByteCount(name) : name.Length;

    /// <summary>"Photo.png" and 2 make "Photo (2).png".</summary>
    internal static string Numbered(string name, int number)
    {
        string end = Path.GetExtension(name);
        if (end.Length == name.Length)
            end = "";
        return $"{name[..^end.Length]} ({number}){end}";
    }

    /// <summary>Whether it is this name, or came out of it with a number.</summary>
    internal static bool IsNumbered(string name, string plain)
    {
        if (name == plain)
            return true;
        int open = name.LastIndexOf(" (", StringComparison.Ordinal);
        int close = open < 0 ? -1 : name.IndexOf(')', open);
        return close > open && int.TryParse(name.AsSpan(open + 2, close - open - 2), out int number) && Numbered(plain, number) == name;
    }
}
