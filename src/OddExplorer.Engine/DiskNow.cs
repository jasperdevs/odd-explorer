using System.IO.Enumeration;

namespace OddExplorer.Engine;

internal enum ScanMode
{
    /// <summary>List every folder and compare with the index.</summary>
    Full,
    /// <summary>Only list folders whose modified time changed (or that were never listed); stat the others.</summary>
    CatchUp,
    /// <summary>List the given folders; go into new subfolders only.</summary>
    Shallow,
}

/// <summary>The bits kept per entry, the same as in core/engine/src/index.rs. The public EntryFlags are made from these when a row is shown.</summary>
internal static class F
{
    public const ushort Folder = 1, Hidden = 2, System = 4, Link = 8, Cloud = 16;
    /// <summary>Removed: the entry keeps its number until the index is pressed together, so numbers of running searches stay true.</summary>
    public const ushort Deleted = 32;
    public const ushort Root = 64, Offline = 128;
    /// <summary>A folder that is listed as an entry but never opened: link, excluded, other file system, online-only.</summary>
    public const ushort NoEnter = 256;
    /// <summary>The folder's content has been read at least once. A scan that was cut short leaves folders without it.</summary>
    public const ushort Listed = 512;
    /// <summary>The folder had changed only a moment before it was read, so its time does not say whether it changed since.</summary>
    public const ushort JustChanged = 1024;
}

/// <summary>How this system takes two names for one.</summary>
internal static class NameRules
{
    public static bool DefaultCaseSensitive => !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());

    /// <summary>
    /// macOS treats "é" as one character and as "e" plus an accent as the same name, and different programs hand
    /// out one or the other for the same file. Windows and Linux keep them apart, so only there this is off.
    /// </summary>
    internal static readonly bool NormalizationBlind = OperatingSystem.IsMacOS();

    internal static bool SameInAnyForm(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (System.Text.Ascii.IsValid(a) && System.Text.Ascii.IsValid(b)) return false; // plain letters have one form only
        try
        {
            return string.Equals(a.ToString().Normalize(System.Text.NormalizationForm.FormC), b.ToString().Normalize(System.Text.NormalizationForm.FormC),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false; // half a surrogate pair in a name: no form to compare
        }
    }
}

/// <summary>
/// One look at the disk, for one path: what it is right now, whether it is really gone, how its name is written.
/// Reading whole folders into the index is Rust's work (core/engine/src/fill.rs); this is for the single paths
/// that the system reports as changed and that the app asks about.
/// On Windows nothing may be opened for that if there is another way: while anything below a folder is open, nobody
/// can rename the folder, and an installer does that right after filling it (core/border/src/quiet.rs).
/// </summary>
internal static class DiskNow
{
    private static readonly EnumerationOptions s_options = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// On Linux a name can be bytes that are no text. In the index each such byte is half a sign (U+DC80 to U+DCFF,
    /// see core/engine/src/list.rs; the app's own file work does the same). .NET would ask the system for a "?"
    /// instead and hear "not there", for a file that is there. So Rust asks about those.
    /// </summary>
    private static bool CanAsk(string path) => OperatingSystem.IsWindows() || IsText(path);

    /// <summary>Whether no sign in it is only half there.</summary>
    internal static bool IsText(string path)
    {
        int at = path.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF');
        for (; at >= 0 && at < path.Length; at++)
        {
            if (!char.IsSurrogate(path[at])) continue;
            if (at + 1 == path.Length || !char.IsSurrogatePair(path[at], path[at + 1])) return false;
            at++;
        }
        return true;
    }

    /// <summary>
    /// True only when the disk says clearly that nothing with this name is there any more (or, for what was a
    /// folder, that it is a file now), and the root it lies in is there and answers. A stick that is pulled out, a
    /// computer on the network that is off or a root that was moved away give an error for everything in them. That
    /// is no reason to forget their files: entries of a root that is away stay in the index (ENGINE-SPEC), and a
    /// later catching up would not bring them back, because the times of their folders did not change.
    /// </summary>
    internal static bool ReallyGone(string path, string? rootPath, bool wasFolder = false)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(rootPath)) return false;
        if (!CanAsk(path))
        {
            bool gone = CoreIndex.LookAt(path, out bool notThere) is { } there ? wasFolder && (there.Flags & F.Folder) == 0 : notThere;
            return gone && Answers(rootPath);
        }
        if (Quietly(path, out bool nothing) is { } seen) return wasFolder && (seen.Flags & (F.Folder | F.Link)) == 0 && Answers(rootPath);
        if (nothing) return Answers(rootPath);
        try
        {
            FileAttributes now = File.GetAttributes(path);
            if (!wasFolder || (now & FileAttributes.Directory) != 0) return false; // it is there
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false; // no answer is not "no"
        }
        return Answers(rootPath);
    }

    /// <summary>Whether a root is there right now. A stick that is pulled out and a computer that is off are not.</summary>
    internal static bool Answers(string rootPath)
    {
        if (!CanAsk(rootPath)) return CoreIndex.LookAt(rootPath, out _) is { } root && (root.Flags & F.Folder) != 0;
        if (Quietly(rootPath, out _) is { } there && (there.Flags & F.Link) == 0) return (there.Flags & F.Folder) != 0;
        try { return Directory.Exists(rootPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    /// <summary>
    /// How the disk spells the last name of a path that was found without minding capitals (on macOS also without
    /// minding the form of accented letters). Asking for the file by path gives back the spelling that was asked
    /// with, so this reads the names of the folder it is in. Null when it cannot be told.
    /// </summary>
    public static string? TrueName(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        string name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(parent) || name.Length == 0) return null;
        if (OperatingSystem.IsWindows())
        {
            string[] alike = CoreIndex.Names(parent, name) ?? [];
            return alike.Contains(name, StringComparer.Ordinal) ? name : alike.FirstOrDefault();
        }
        try
        {
            string? other = null;
            var names = new FileSystemEnumerable<string>(parent, (ref FileSystemEntry entry) => entry.FileName.ToString(), s_options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    entry.FileName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    (NameRules.NormalizationBlind && NameRules.SameInAnyForm(entry.FileName, name)),
            };
            foreach (string found in names)
            {
                if (string.Equals(found, name, StringComparison.Ordinal)) return found; // spelled as asked: that is the one
                other ??= found;
            }
            return other;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Every name in a folder, as the disk spells it.</summary>
    public static IEnumerable<string> Names(string folder) =>
        OperatingSystem.IsWindows() ? CoreIndex.Names(folder, null) ?? [] :
        new FileSystemEnumerable<string>(folder, (ref FileSystemEntry entry) => entry.FileName.ToString(), s_options);

    /// <summary>Windows: a look at a path without opening it. Null when nothing has this name (`notThere`), and when only opening it can tell.</summary>
    private static CoreIndex.Seen? Quietly(string path, out bool notThere)
    {
        notThere = false;
        return OperatingSystem.IsWindows() ? CoreIndex.LookAt(path, out notThere) : null;
    }

    public static CoreIndex.Seen? Probe(string path) => Probe(path, out _);

    /// <summary>
    /// What a path is on disk right now, in the index's terms. Null when it is not there. `notThere` then says
    /// whether the system said so (nothing has this name) or gave an error instead. Even then the root has to
    /// answer before an entry may leave the index, see ReallyGone: a drive that is not ready also says "nothing".
    /// </summary>
    public static CoreIndex.Seen? Probe(string path, out bool notThere)
    {
        if (!CanAsk(path)) return CoreIndex.LookAt(path, out notThere);
        if (Quietly(path, out notThere) is { } seen) return seen;
        if (notThere) return null;
        try
        {
            var info = new FileInfo(path);
            int attributes = (int)info.Attributes;
            if (attributes == -1)
            {
                notThere = true;
                return null;
            }
            bool folder = (attributes & (int)FileAttributes.Directory) != 0;
            ushort flags = folder ? F.Folder : (ushort)0;
            if ((attributes & (int)FileAttributes.Hidden) != 0) flags |= F.Hidden;
            if ((attributes & (int)FileAttributes.System) != 0) flags |= F.System;
            bool enter = folder;
            if (OperatingSystem.IsWindows())
            {
                bool cloudBits = (attributes & (CloudFiles.WinAnyRecall | CloudFiles.WinPinned | CloudFiles.WinUnpinned)) != 0;
                if ((attributes & (int)FileAttributes.ReparsePoint) != 0 && !cloudBits) { flags |= F.Link; enter = false; }
                if (folder)
                {
                    if ((attributes & (CloudFiles.WinRecallOnOpen | CloudFiles.WinOffline)) != 0) { flags |= F.Cloud; enter = false; }
                }
                else if ((attributes & CloudFiles.WinAnyRecall) != 0) flags |= F.Cloud;
            }
            else
            {
                if ((attributes & (int)FileAttributes.ReparsePoint) != 0) { flags |= F.Link; enter = false; }
                else if (OperatingSystem.IsMacOS() && Posix.TryLStat(path, out Posix.Stat stat) && (stat.UserFlags & CloudFiles.MacDataless) != 0)
                {
                    flags |= F.Cloud;
                    enter = false;
                }
            }
            long size = folder ? 0 : info.Length;
            return new CoreIndex.Seen(size, info.LastWriteTimeUtc.Ticks, flags, enter);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
