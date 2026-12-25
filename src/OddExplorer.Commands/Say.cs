using System.Globalization;
using Odd.Commands;
using OddExplorer.Files;

namespace OddExplorer.Commands;

/// <summary>The words of the window, in English and the same on every computer, because scripts read them too.</summary>
internal static class Say
{
    public static string Trash => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";
    private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

    /// <summary>As the system's own file manager counts: 1024 on Windows, 1000 on a Mac and on Linux.</summary>
    public static string Size(long bytes)
    {
        double step = OperatingSystem.IsWindows() ? 1024 : 1000;
        if (bytes < step)
            return bytes.ToString(Plain) + " B";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double size = bytes / step;
        int unit = 0;
        while (size >= step && unit < units.Length - 1)
            (size, unit) = (size / step, unit + 1);
        return size.ToString(size < 10 && unit > 0 ? "0.0" : "0", Plain) + " " + units[unit];
    }

    public static string Number(long number) => number.ToString("N0", Plain);
    public static string Count(long number, string one, string many) => number == 1 ? "1 " + one : Number(number) + " " + many;
    public static string Date(DateTime? utc) => utc is { } date ? date.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Plain) : "";

    /// <summary>With the zone of this computer, to the second. Null for a date that nobody knows.</summary>
    public static DateTimeOffset? Moment(DateTime utc) => utc.Year < 1971 ? null
        : new DateTimeOffset(DateTime.SpecifyKind(new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc)).ToLocalTime();

    public const string KindDiffers = "A file, a folder, and a link to a folder don't replace each other.";

    /// <summary>Why a picture was not turned, or something did not come from a phone.</summary>
    public static (string Error, string Message) Why(Shell.LooseTrouble trouble) => trouble switch
    {
        Shell.LooseTrouble.Loses => ("lost-parts", "It can't be turned without losing something of it. It is as it was."),
        Shell.LooseTrouble.Locked => ("no-access", "The phone is locked. Unlock it and allow access."),
        Shell.LooseTrouble.Away => ("drive-gone", "The phone is not connected anymore."),
        Shell.LooseTrouble.NoAnswer => ("not-ready", "The phone does not answer. Unlock it, or pull the cable out and put it in again."),
        Shell.LooseTrouble.NoRoom => ("no-space", "There is no room for it."),
        Shell.LooseTrouble.NotWritten => ("not-written", "It could not be written."),
        _ => ("not-read", "It could not be read."),
    };

    public static (string Error, string Message) Why(Problem problem) => problem.Kind switch
    {
        ProblemKind.Locked => ("in-use", problem.LockedBy is { Length: > 0 } app ? $"{app} has it open." : "Another app has it open."),
        ProblemKind.NoAccess => ("no-access", "You may not change it."),
        ProblemKind.NoSpace => ("no-space", "There is no room left."),
        ProblemKind.TooLong => ("name-too-long", "The name and its folders are too long there."),
        ProblemKind.Gone => ("not-found", "It is not there anymore."),
        ProblemKind.Exists => ("name-taken", "The name is taken there."),
        ProblemKind.ReadError => ("not-read", "It could not be read. The drive may be damaged."),
        ProblemKind.WriteError => ("not-written", "It could not be written. The drive may be damaged or write-protected."),
        ProblemKind.CheckFailed => ("check-failed", "The copy was not the same as the original, so it was removed. The original is still there."),
        ProblemKind.MayBeTorn => ("may-be-torn", "This copy may not be complete, or may have errors. It was left as it is, so please look at it."),
        ProblemKind.CopyNotSafe => ("copy-not-safe", "Not deleted: its copy isn't safely on the disk yet. Try again in a moment."),
        ProblemKind.DriveGone => ("drive-gone", "The drive or the network went away. The originals are still there."),
        ProblemKind.NameNotAllowed => ("name-not-allowed", "That drive does not take this name."),
        ProblemKind.TooLargeForDrive => ("too-large", "That drive takes no files over 4 GB."),
        ProblemKind.Changed => ("changed", "It was changed meanwhile."),
        ProblemKind.IntoItself => ("into-itself", "A folder can't go into itself."),
        ProblemKind.KindDiffers => ("kind-differs", "There is a folder where a file should go, or the other way round."),
        ProblemKind.CannotTrash => ("no-trash", $"This drive has no {Trash}. Add --forever to delete it for good."),
        ProblemKind.NeedsRights => ("needs-rights", "The system wants more rights for this."),
        ProblemKind.LostParts => ("lost-parts", "It was copied, but that drive can't keep everything that belongs to it."),
        ProblemKind.Special => ("not-a-file", "It is not a normal file."),
        ProblemKind.NotInTrash => ("not-in-trash", $"It is not in the {Trash} anymore."),
        ProblemKind.PlaceUnknown => ("place-unknown", "Nobody knows where it was."),
        ProblemKind.Damaged => ("damaged", "The ZIP file is damaged, or it is none."),
        ProblemKind.NeedsPassword => ("needs-password", "It needs a password, and OddExplorer can't open those."),
        ProblemKind.OnlineOnly => ("online-only", "It is only online. Add --yes to download it."),
        _ => ("other", problem.Detail is { Length: > 0 } detail ? detail : "It did not work."),
    };

    public static (string Error, string Message) Why(NameProblem problem, string folder) => problem switch
    {
        NameProblem.Empty => ("name-empty", "It would have no name."),
        NameProblem.Letters => ("name-not-allowed", $"A name can't have any of these there: {Names.ForbiddenLetters(folder)}"),
        NameProblem.Reserved => ("name-not-allowed", "The system keeps this name for itself."),
        NameProblem.EndsWithDotOrSpace => ("name-not-allowed", "A name can't end with a dot or a space."),
        NameProblem.TooLong => ("name-too-long", "This name is too long."),
        _ => ("name-taken", "There is already something with this name."),
    };

    public static (string Error, string Message) Why(FolderException problem) => problem.Reason switch
    {
        FolderProblem.Gone => ("not-found", "There is no such folder."),
        FolderProblem.NoAccess => ("no-access", "You may not look into it."),
        FolderProblem.NotReady => ("not-ready", "There is no disc in this drive."),
        FolderProblem.Offline => ("offline", "This place in the network does not answer."),
        FolderProblem.TooLong => ("name-too-long", "The name and its folders are too long."),
        FolderProblem.NotAFolder => ("not-a-folder", "It is not a folder."),
        _ => ("not-read", problem.InnerException?.Message ?? "It could not be read."),
    };

    /// <summary>"Copying", "Moving": what a step was, for undo and for what was cut off.</summary>
    public static string What(JobKind kind) => kind switch
    {
        JobKind.Copy => "copy", JobKind.Move => "move", JobKind.Delete => "delete", JobKind.DeleteForever => "delete-forever", JobKind.Rename => "rename",
        JobKind.New => "new", JobKind.Link => "link", JobKind.Restore => "put-back", JobKind.Undo => "undo", _ => "redo",
    };

    /// <summary>
    /// The whole path. One that is whole already stays as it is: .NET would take a dot or a space off the end of a name, and that is another file.
    /// </summary>
    public static string Full(string path)
    {
        if (path.Length == 0)
            throw new Mistake("The name is empty.");
        if (OperatingSystem.IsWindows())
        {
            path = path.Replace('/', '\\');
            if (path.Length == 2 && path[1] == ':')
                path += '\\'; // Whoever types a drive means the drive, and not the folder where this program happens to be on it.
        }

        if (path.Split(Path.DirectorySeparatorChar).Any(part => part is "." or "..") || Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.TrimEndingDirectorySeparator(Path.IsPathFullyQualified(path) ? path : Path.Combine(Directory.GetCurrentDirectory(), path));
    }

    public static bool Same(string one, string other) => Names.AreSame(one, other);
}
