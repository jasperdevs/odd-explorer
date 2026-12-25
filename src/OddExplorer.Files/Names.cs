using System.Text;

namespace OddExplorer.Files;

public enum NameProblem
{
    Empty,
    /// <summary>A letter that names cannot have there: Names.ForbiddenLetters lists them.</summary>
    Letters,
    /// <summary>CON, NUL, COM1 and the like on Windows, "." and ".." everywhere.</summary>
    Reserved,
    EndsWithDotOrSpace, TooLong, Exists,
}

/// <summary>What file names may be, by the rules of the drive that a folder is on.</summary>
public static class Names
{
    /// <summary>null: a file may have this name there. <paramref name="itself"/>: the path or name of the file that is being renamed.</summary>
    public static NameProblem? Check(string folder, string name, bool ignoreExisting = false, string? itself = null)
    {
        folder = Paths.Full(folder);
        if (Rules.For(folder).Check(folder, name) is { } problem) return problem;
        if (ignoreExisting) return null;
        string path = Paths.Join(folder, name);
        var disk = Disk.Real;
        Info? there;
        try { there = disk.Look(path); } catch (DiskException) { return NameProblem.Exists; }   // something is there that says nothing
        if (there == null) return null;
        if (itself != null)
        {
            string own = Paths.RootLength(itself) > 0 ? Paths.Full(itself) : Paths.Join(folder, itself);
            // The same file under both names is itself only when the names differ in nothing but capitals; else it is a second name (hard link).
            if (Paths.Fold(own) == Paths.Fold(path) && disk.Look(own) is { } me && (own == path || me.IsSameFile(there.Value))) return null;
        }
        return NameProblem.Exists;
    }

    /// <summary>The letters that names cannot have in this folder, for the message.</summary>
    public static string ForbiddenLetters(string folder) => Rules.For(Paths.Full(folder)).Letters;

    /// <summary>The name itself when it is free, else "Name (2).txt", "archive (2).tar.gz". A folder has no extension: "v1.2 (2)".</summary>
    public static string Free(string folder, string name, bool isFolder) => Free(Disk.Real, Paths.Full(folder), name, isFolder, null);

    /// <param name="disk">null: only what "taken" says counts.</param>
    internal static string Free(Disk? disk, string folder, string name, bool isFolder, Func<string, bool>? taken)
    {
        bool Taken(string candidate) => taken?.Invoke(candidate) == true || disk != null && Exists(disk, Paths.Join(folder, candidate));
        if (!Taken(name)) return name;
        string extension = isFolder ? "" : Extension(name), start = name[..^extension.Length];
        int number = 2;
        // "Name (2)" goes on with "Name (3)". Only small numbers: "Report (2019)" is a year.
        if (start.EndsWith(')') && start.LastIndexOf(" (", StringComparison.Ordinal) is > 0 and var open
            && int.TryParse(start.AsSpan(open + 2, start.Length - open - 3), System.Globalization.NumberStyles.None, null, out int old) && old is >= 2 and < 1000)
        {
            start = start[..open];
            number = old + 1;
        }
        HashSet<string>? all = null;
        for (; ; number++)
        {
            string candidate = Fit(start, $" ({number})", extension);
            if (all?.Contains(Paths.Fold(candidate)) == true) continue;
            if (!Taken(candidate)) return candidate;
            // After some tries one look at the whole folder is cheaper than a question for each number.
            if (disk != null && all == null && number > 40)
            {
                all = [];
                try { disk.List(folder, e => all.Add(Paths.Fold(e.Name))); } catch (DiskException) { }
            }
        }
    }

    private static bool Exists(Disk disk, string path)
    {
        try { return disk.Get(path) != null; } catch (DiskException) { return true; }
    }

    /// <summary>Shortens the start so that all of it is still a name (255 letters, on Linux 255 bytes).</summary>
    private static string Fit(string start, string middle, string extension)
    {
        while (start.Length > 1 && Length(start) + Length(middle) + Length(extension) > 255)
            start = start[..^(char.IsLowSurrogate(start[^1]) && start.Length > 2 ? 2 : 1)];
        return start + middle + extension;
    }

    private static int Length(string text) => OperatingSystem.IsWindows() ? text.Length : Encoding.UTF8.GetByteCount(text);

    private static readonly string[] Doubled = [".gz", ".bz2", ".xz", ".zst", ".lz", ".lzma", ".z", ".br", ".lz4"];

    /// <summary>".txt", ".tar.gz", or nothing: for ".gitignore" and "Report v1. Final".</summary>
    public static string Extension(string name)
    {
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1 || name.AsSpan(0, dot).Trim('.').Length == 0) return "";
        string last = name[dot..];
        if (last.Contains(' ') || last.Length > 20) return "";
        if (Doubled.Contains(last.ToLowerInvariant()) && dot > 4 && name.AsSpan(0, dot).EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) return name[(dot - 4)..];
        return last;
    }

    /// <summary>Whether two paths are the same place, by the rules of the drive: capitals count on some.</summary>
    public static bool AreSame(string a, string b)
    {
        a = Paths.Full(a); b = Paths.Full(b);
        if (a == b) return true;
        if (Paths.Fold(a) != Paths.Fold(b)) return false;
        try
        {
            var one = Disk.Real.Look(a); var other = Disk.Real.Look(b);
            if (one != null && other != null) return one.Value.IsSameFile(other.Value);
            if (one != null || other != null) return false;
            string? folder = Paths.Parent(a);
            return folder != null && !Disk.Real.Facts(folder).CapitalsCount;
        }
        catch (DiskException) { return !OperatingSystem.IsLinux(); }
    }

    internal sealed class Rules
    {
        public bool LikeWindows { get; private init; }
        public bool CapitalsCount { get; private init; }
        public string Letters => LikeWindows ? "\\ / : * ? \" < > |" : OperatingSystem.IsMacOS() ? "/ :" : "/";

        public static Rules For(string folder)
        {
            DriveFacts? facts = null;
            try { facts = Disk.Real.Facts(folder); } catch (DiskException) { }
            bool windows = OperatingSystem.IsWindows() || facts?.Format is "vfat" or "exfat" or "msdos" or "ntfs" or "ntfs3" or "fuseblk" or "cifs" or "smb3" or "smbfs";
            return new Rules { LikeWindows = windows, CapitalsCount = facts?.CapitalsCount ?? OperatingSystem.IsLinux() };
        }

        public NameProblem? Check(string folder, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return NameProblem.Empty;
            if (name is "." or "..") return NameProblem.Reserved;
            foreach (char c in name)
                if (c is '/' or '\0' || c == ':' && OperatingSystem.IsMacOS() || LikeWindows && (c < 32 || "\\:*?\"<>|".Contains(c))) return NameProblem.Letters;
            if (LikeWindows)
            {
                if (name[^1] is '.' or ' ') return NameProblem.EndsWithDotOrSpace;
                if (OperatingSystem.IsWindows() && IsDevice(name)) return NameProblem.Reserved;
            }
            if (OperatingSystem.IsMacOS() ? name.Length > 255 : OperatingSystem.IsWindows() ? name.Length > 255 : Encoding.UTF8.GetByteCount(name) > 255) return NameProblem.TooLong;
            string path = Paths.Join(folder, name);
            if (OperatingSystem.IsWindows() ? path.Length > 32000 : Encoding.UTF8.GetByteCount(path) > (OperatingSystem.IsMacOS() ? 1023 : 4095)) return NameProblem.TooLong;
            return null;
        }

        /// <summary>Names that older programs take for a device, also with an extension: "con.txt".</summary>
        private static bool IsDevice(string name)
        {
            int dot = name.IndexOf('.');
            string start = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
            return start is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || start.Length == 4 && (start.StartsWith("COM") || start.StartsWith("LPT")) && (start[3] is >= '1' and <= '9' or '¹' or '²' or '³');
        }
    }
}
