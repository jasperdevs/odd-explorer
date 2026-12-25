using System.Diagnostics;
using System.IO;

namespace OddExplorer.Services;

/// <summary>Files that are let go over a program are opened with it, as in every explorer.</summary>
internal static class Receivers
{
    /// <summary>Only looks at the name: it is asked while something is held over it.</summary>
    public static bool Is(string name, bool isFolder)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        return OperatingSystem.IsMacOS() ? isFolder && extension == ".app"
            : !isFolder && (OperatingSystem.IsWindows() ? extension is ".exe" or ".com" or ".bat" or ".cmd" or ".lnk" : extension is ".appimage" or ".desktop");
    }

    /// <summary>Tests put their own here: they start no program.</summary>
    public static Action<ProcessStartInfo> Starts { get; set; } = info => { using var _ = Process.Start(info); };

    /// <summary>Not on the thread of the window: starting can take seconds. Fails like starting any program does.</summary>
    public static void Open(string program, IReadOnlyList<string> files)
    {
        ProcessStartInfo info;
        if (OperatingSystem.IsWindows())
        {
            // Only the shell follows a shortcut and asks for rights. It takes the words as one text. A name can hold no quotation mark here.
            info = new ProcessStartInfo(program) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(program) ?? "", Arguments = string.Join(' ', files.Select(Quoted)) };
        }
        else
        {
            string[] first = OperatingSystem.IsMacOS() ? ["/usr/bin/open", "-a", program] : program.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase) ? ["gio", "launch", program] : [program];
            info = new ProcessStartInfo(first[0], first.Skip(1).Concat(files)) { UseShellExecute = false };
        }

        Starts(info);
    }

    /// <summary>"C:\" would take the quotation mark after it along.</summary>
    internal static string Quoted(string path) => path.EndsWith('\\') ? $"\"{path}\\\"" : $"\"{path}\"";
}
