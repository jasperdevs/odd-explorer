using System.Diagnostics;
using System.IO;

namespace OddExplorer.Services;

/// <summary>
/// What can be done with a found file. Nothing here writes over another file, and deleting always means the Recycle Bin
/// or the Trash. What goes wrong comes back as a sentence for the person, in an <see cref="IOException"/>.
/// </summary>
internal static partial class FileActions
{
    /// <summary>Folders open in a window of ours. Without one, as in a test of a single window, the system's explorer shows them.</summary>
    public static Action<string>? OpensFolder { get; set; }
    public static Action<string>? ShowsFile { get; set; }

    public static void Open(string path)
    {
        MustExist(path);
        if (OpensFolder is { } open && Directory.Exists(path) && !IsOneFile(path))
        {
            open(path);
            return;
        }

        if (Shell.OpenWith.Hindrance(path) is { } app)
            throw new IOException(app.Length > 0 ? Words.T("{0} opens in {1}, which needs a terminal. There is none here.", Path.GetFileName(path), app) : Words.T("No app here opens {0}", Path.GetFileName(path)));
        using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" });
    }

    /// <summary>Programs and some documents of a Mac are folders on the disk, and one file for everybody.</summary>
    private static bool IsOneFile(string path) => OperatingSystem.IsMacOS() && Files.Folder.Get(path) is { } entry && (entry.Flags & Files.EntryFlags.Package) != 0;

    public static void ShowInFolder(string path)
    {
        MustExist(path);
        if (ShowsFile is { } show)
            show(path);
        else
            Reveal(path);
    }

    /// <summary>The app sets this to its queue, so that what is deleted in the search can be undone too. Gives back what went wrong.</summary>
    public static Func<IReadOnlyList<string>, Task<string?>>? Deletes { get; set; }

    public static async Task DeleteAsync(IReadOnlyList<string> paths)
    {
        if (Deletes is { } deletes)
        {
            if (await deletes(paths) is { } problem)
                throw new IOException(problem);
            return;
        }

        foreach (string path in paths)
            Delete(path);
    }

    /// <summary>To the Recycle Bin or the Trash.</summary>
    public static void Delete(string path)
    {
        MustExist(path);
        Discard(path);
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException(Words.T("{0} was not deleted.", Path.GetFileName(path)));
    }

    /// <summary>The same for another name. Gives back what went wrong.</summary>
    public static Func<string, string, Task<string?>>? Renames { get; set; }

    /// <returns>The new path.</returns>
    public static async Task<string> RenameAsync(string path, string name)
    {
        if (Renames is not { } renames)
            return Rename(path, name);
        MustExist(path);
        name = name.Trim();
        string target = Path.Combine(Path.GetDirectoryName(path)!, name);
        if (target == path)
            return path;
        if (WhyNotAName(name) is { } wrong)
            throw new IOException(wrong);
        bool sameFile = !OperatingSystem.IsLinux() && string.Equals(target, path, StringComparison.OrdinalIgnoreCase);
        if (!sameFile && (File.Exists(target) || Directory.Exists(target)))
            throw new IOException(Words.T("There is already something called {0} in this folder.", name));
        return await renames(path, name) is { } problem ? throw new IOException(problem) : target;
    }

    /// <summary>Gives a file or folder another name in the same folder.</summary>
    /// <returns>The new path.</returns>
    public static string Rename(string path, string name)
    {
        MustExist(path);
        name = name.Trim();
        if (WhyNotAName(name) is { } problem)
            throw new IOException(problem);
        string target = Path.Combine(Path.GetDirectoryName(path)!, name);
        if (target == path)
            return path;

        // Only other capitals: on Windows and macOS that is the same file, which is there and may be renamed.
        bool sameFile = !OperatingSystem.IsLinux() && string.Equals(target, path, StringComparison.OrdinalIgnoreCase);
        if (!sameFile && (File.Exists(target) || Directory.Exists(target)))
            throw new IOException(Words.T("There is already something called {0} in this folder.", name));

        if (!Directory.Exists(path))
        {
            File.Move(path, target, overwrite: false);
        }
        else if (sameFile)
        {
            // .NET does not rename a folder to other capitals in one step.
            string between = path + "." + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(path, between);
            try
            {
                Directory.Move(between, target);
            }
            catch
            {
                Directory.Move(between, path);
                throw;
            }
        }
        else
        {
            Directory.Move(path, target);
        }

        return target;
    }

    /// <summary>A sentence that says what is wrong with a name, or null when a file can have it.</summary>
    internal static string? WhyNotAName(string name)
    {
        if (name.Length == 0 || name is "." or "..")
            return Words.T("Type a name.");
        if (name.IndexOfAny(['/', '\0']) >= 0 || OperatingSystem.IsWindows() && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return Words.T(OperatingSystem.IsWindows() ? "A name can't have any of these: \\ / : * ? \" < > |" : "A name can't have a / in it.");
        if (System.Text.Encoding.UTF8.GetByteCount(name) > 255)
            return Words.T("This name is too long.");
        if (!OperatingSystem.IsWindows())
            return null;
        // Windows takes a dot or space at the end away without saying so, and keeps some names for devices.
        string bare = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool device = bare is "CON" or "PRN" or "AUX" or "NUL" || bare.Length == 4 && bare[..3] is "COM" or "LPT" && char.IsAsciiDigit(bare[3]) && bare[3] != '0';
        return device ? Words.T("Windows keeps this name for itself.") : name.EndsWith('.') ? Words.T("A name can't end with a dot.") : null;
    }

    private static void MustExist(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            throw new IOException(Words.T("{0} is not there anymore.", Path.GetFileName(path)));
    }
}
