using System.Globalization;
using System.Text;

namespace OddExplorer.Files;

/// <summary>
/// The trash of the freedesktop.org specification: "files" holds the things, "info" says for each where it was and since when.
/// Things of the home drive go to the trash of the home folder, those of other drives to ".Trash/uid" or ".Trash-uid" on that drive,
/// so that nothing is ever copied. The tests use this one on all systems, with a folder of their own.
/// </summary>
internal sealed class FreedesktopTrash : ITrash
{
    private readonly Disk _disk;
    private readonly string _home;
    private readonly bool _onlyHome;
    private readonly IReadOnlyList<string>? _tops;
    private readonly uint? _user;
    private uint User => _user ?? Libc.getuid();

    public FreedesktopTrash() : this(Disk.Real, HomeFolder(), false) { }
    /// <param name="onlyHome">For tests: no trash on other drives.</param>
    /// <param name="tops">For tests: the other drives, in place of the mounted ones.</param>
    /// <param name="user">For tests: who we are.</param>
    public FreedesktopTrash(Disk disk, string home, bool onlyHome, IReadOnlyList<string>? tops = null, uint? user = null) { _disk = disk; _home = home; _onlyHome = onlyHome; _tops = tops; _user = user; }

    public static string HomeFolder() =>
        (Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data && data[0] == '/' ? data : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/.local/share") + "/Trash";

    /// <summary>The trash for this path, and the folder that its paths are relative to. null: there is none.</summary>
    private (string Trash, string? Top)? For(string path, bool make)
    {
        if (Paths.IsRoot(path) || Paths.IsInside(path, _home) || Paths.IsInside(_home, path)) return null;   // the trash cannot go into the trash
        if (_disk.Look(path) is not { } info) throw new DiskException(ProblemKind.Gone, 0, path);
        string? near = _home;
        while (near != null && _disk.LookThrough(near) == null) near = Paths.Parent(near);
        // A folder on which another drive is mounted belongs to that drive, but cannot be moved. The rename finds that out.
        if (near != null && _disk.LookThrough(near)!.Value.Volume == info.Volume) return (_home, null);
        if (_onlyHome) return null;
        string top = _disk.Facts(Paths.Parent(path)!).Root;
        if (path == top) return null;
        if (SharedIn(top) is { } shared)
        {
            string mine = Paths.Join(shared, User.ToString(CultureInfo.InvariantCulture));
            if (IsOurs(mine) || make && _disk.Look(mine) == null && TryMake(mine)) return (mine, top);
        }
        string own = Paths.Join(top, $".Trash-{User}");
        if (_disk.Look(own) != null) return IsOurs(own) ? (own, top) : null;
        if (make) return TryMake(own) ? (own, top) : null;
        return CanMakeIn(top) ? (own, top) : null;
    }

    /// <summary>The shared one only when the administrator made it as the specification wants: a real folder with the sticky bit.</summary>
    private string? SharedIn(string top) => Paths.Join(top, ".Trash") is var shared && _disk.Look(shared) is { Entry.IsRealFolder: true } info && (info.Mode & 0x200) != 0 ? shared : null;

    /// <summary>
    /// A real folder of this person, and so are the two in it. Anybody can prepare a stick: a link there could lead to the documents, and
    /// emptying the trash would empty those.
    /// </summary>
    private bool IsOurs(string trash) => _disk.Look(trash) is { Entry.IsRealFolder: true } it && it.Owner == User
        && _disk.Look(Paths.Join(trash, "files")) is null or { Entry.IsRealFolder: true } && _disk.Look(Paths.Join(trash, "info")) is null or { Entry.IsRealFolder: true };

    /// <summary>false: this drive does not let us have a trash. A trouble of the moment is thrown: it must not look as if there were none.</summary>
    private bool TryMake(string folder) { try { return MakePrivate(folder); } catch (DiskException e) when (e.Kind is ProblemKind.NoAccess or ProblemKind.NameNotAllowed or ProblemKind.Other) { return false; } }

    private bool MakePrivate(string folder)
    {
        if (_disk.LookThrough(folder) is { Entry.IsFolder: true }) return true;
        if (Paths.Parent(folder) is { } parent && _disk.LookThrough(parent) == null) MakePrivate(parent);
        _disk.MakeFolder(folder);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return true;
    }

    private static unsafe bool CanMakeIn(string folder)
    {
        if (OperatingSystem.IsWindows()) return true;
        fixed (byte* path = Libc.Bytes(folder)) return Libc.access(path, 2 | 1) == 0;   // write and enter
    }

    public bool Works(string path) => For(path, false) != null;

    public TrashedItem? Put(string path)
    {
        if (For(path, true) is not { } place) return null;
        var entry = _disk.Need(path).Entry;
        string files = Paths.Join(place.Trash, "files"), info = Paths.Join(place.Trash, "info");
        if (!TryMake(place.Trash) || !TryMake(files) || !TryMake(info)) return null;
        string name = Paths.Name(path);
        while (name.Length > 1 && Encoding.UTF8.GetByteCount(name) > 230) name = name[..^(char.IsLowSurrogate(name[^1]) && name.Length > 2 ? 2 : 1)];
        var now = DateTime.Now;
        string said = path;
        if (place.Top is { } top)
        {
            // Through a link on another drive the path does not begin with this one.
            string real = IsBelow(path, top) ? path : Paths.Join(Real(Paths.Parent(path)!) ?? "/", Paths.Name(path));
            if (!IsBelow(real, top)) return null;
            said = real[(top.TrimEnd(Paths.Separator).Length + 1)..];
        }
        byte[] text = Encoding.ASCII.GetBytes($"[Trash Info]\nPath={Encode(said)}\nDeletionDate={now:yyyy-MM-ddTHH:mm:ss}\n");
        for (int number = 1; ; number++)
        {
            string free = number == 1 ? name : $"{name}.{number}", note = Paths.Join(info, free + ".trashinfo"), to = Paths.Join(files, free);
            // The note first, as the specification says: making it reserves the name.
            if (_disk.Look(note) != null || _disk.Look(to) != null) continue;
            try
            {
                using var part = _disk.Create(note, null, plain: true);
                part.Write(0, text);
                part.Flush(true);
                part.Keep();
            }
            catch (DiskException e) when (e.Kind == ProblemKind.Exists) { continue; }
            Renaming result;
            try { result = _disk.Rename(path, to); }
            catch { Forget(note); throw; }
            if (result == Renaming.Done) return new TrashedItem(to, path, now.ToUniversalTime(), entry);
            Forget(note);
            if (result == Renaming.OtherDrive) return null;
        }
    }

    /// <summary>Not faster here. But so the way of many is the same on all systems, and is tried at every step in the tests.</summary>
    public void PutAll(IReadOnlyList<string> paths, Func<int, bool> ready, Action<int, TrashedItem> went)
    {
        for (int n = 0; n < paths.Count; n++)
        {
            TrashedItem? item = null;
            try { if (Works(paths[n]) && ready(n)) item = Put(paths[n]); } catch (DiskException) { }
            if (item != null) went(n, item);
        }
    }

    private void Forget(string note) { try { _disk.DeleteFile(note, null); } catch (DiskException) { } }

    private static string Note(string item)
    {
        string files = Paths.Parent(item)!, trash = Paths.Parent(files)!;
        return Paths.Join(Paths.Join(trash, "info"), Paths.Name(item) + ".trashinfo");
    }

    public void Restore(TrashedItem item, string to)
    {
        var result = _disk.Rename(item.Path, to);
        if (result != Renaming.Done) throw new DiskException(result == Renaming.Exists ? ProblemKind.Exists : ProblemKind.Other, 0, to);
        Forget(Note(item.Path));
    }

    private IEnumerable<(string Trash, string? Top)> All()
    {
        yield return (_home, null);
        if (_onlyHome || !OperatingSystem.IsLinux() && _tops == null) yield break;
        foreach (string top in _tops ?? [.. LinuxMounts.All().Where(m => !LinuxMounts.IsNetwork(m.Type) && Places.IsShown(m.Path, m.Type)).Select(m => m.Path)])
        {
            var found = new List<string>();
            try
            {
                if (SharedIn(top) is { } shared) found.Add(Paths.Join(shared, User.ToString(CultureInfo.InvariantCulture)));
                found.Add(Paths.Join(top, $".Trash-{User}"));
                found.RemoveAll(trash => !IsOurs(trash));
            }
            catch (DiskException) { continue; }   // it does not answer
            foreach (string trash in found) yield return (trash, top);
        }
    }

    private static bool IsBelow(string path, string top) => path.StartsWith(top.TrimEnd(Paths.Separator) + Paths.Separator, StringComparison.Ordinal);

    /// <summary>Where this really is, with all links followed. What is not there yet stays as it is. null: links without end.</summary>
    private string? Real(string path)
    {
        path = Paths.Full(path);
        for (int links = 0; links < 40; links++)
        {
            string? link = null;
            for (string? at = path; at != null; at = Paths.Parent(at)) if (_disk.Look(at) is { Entry.IsLink: true }) link = at;   // the first one on the way
            if (link == null) return path;
            if (_disk.LinkText(link) is not { } text) return null;
            string rest = path[link.Length..].TrimStart(Paths.Separator);
            text = Paths.RootLength(text) > 0 ? text : Paths.Join(Paths.Parent(link)!, text);
            path = Paths.Full(rest == "" ? text : Paths.Join(text, rest));
        }
        return null;
    }

    /// <summary>
    /// The old place that a note on another drive tells. null: it leads out of that drive, which no honest note does. Anybody can prepare
    /// a stick, and "Put back" would bring a file of theirs to where this computer starts it.
    /// </summary>
    private string? PlaceOn(string top, string said)
    {
        if (said == "" || said[0] == '/' || said.Contains('\0') || Paths.RootLength(said) > 0) return null;
        try
        {
            string from = Paths.Full(Paths.Join(top, said.Replace('/', Paths.Separator)));
            return IsBelow(from, top) && Real(Paths.Parent(from)!) is { } folder && Real(top) is { } drive && (folder == drive || IsBelow(folder, drive)) ? from : null;
        }
        catch (Exception e) when (e is DiskException or ArgumentException) { return null; }
    }

    public IReadOnlyList<TrashedItem> List()
    {
        var list = new List<TrashedItem>();
        foreach (var (trash, top) in All())
        {
            string files = Paths.Join(trash, "files");
            try
            {
                if (_disk.LookThrough(files) == null) continue;
                _disk.List(files, entry =>
                {
                    string item = Paths.Join(files, entry.Name);
                    var (from, deleted) = ReadNote(Note(item), top);
                    list.Add(new TrashedItem(item, from, deleted, from == null ? entry : entry with { Name = Paths.Name(from) }));
                });
            }
            catch (DiskException) { }
        }
        return list;
    }

    private (string? From, DateTime Deleted) ReadNote(string note, string? top)
    {
        string? from = null;
        var deleted = DateTime.MinValue;
        try
        {
            // Through our own calls: .NET cannot open a file whose name is no text.
            using var file = _disk.Open(note);
            byte[] data = new byte[(int)Math.Min(file.Info.Size, 1 << 16)];
            int length = 0;
            for (int read; length < data.Length && (read = file.Read(length, data.AsSpan(length))) > 0;) length += read;
            foreach (string line in Encoding.UTF8.GetString(data, 0, length).Split('\n'))
            {
                if (from == null && line.StartsWith("Path=")) from = Decode(line[5..].Trim());
                else if (line.StartsWith("DeletionDate=") && DateTime.TryParse(line[13..].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var when)) deleted = when;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // The specification forbids "..": such a note, on somebody's stick, would lead out of the drive that it is on.
        if (from != null && from.Split('/').Contains("..")) from = null;
        if (from != null && top != null) from = PlaceOn(top, from);
        return (from, deleted);
    }

    internal static string Encode(string path)
    {
        var text = new StringBuilder();
        foreach (byte b in Libc.Bytes(path).AsSpan()[..^1])
            if (char.IsAsciiLetterOrDigit((char)b) || "/-_.~".Contains((char)b)) text.Append((char)b); else text.Append('%').Append(b.ToString("X2"));
        return text.ToString();
    }

    internal static string Decode(string text)
    {
        var bytes = new List<byte>();
        byte[] all = Encoding.UTF8.GetBytes(text);
        for (int i = 0; i < all.Length; i++)
            if (all[i] == '%' && i + 2 < all.Length && byte.TryParse(text.AsSpan().Length == all.Length ? text.AsSpan(i + 1, 2) : Encoding.ASCII.GetString(all, i + 1, 2), NumberStyles.HexNumber, null, out byte b)) { bytes.Add(b); i += 2; }
            else bytes.Add(all[i]);
        return Libc.Text(bytes.ToArray());
    }

    public void Remove(TrashedItem item)
    {
        Wipe(_disk, item.Path);
        Forget(Note(item.Path));
    }

    public void Empty()
    {
        IOException? first = null;
        foreach (var item in List()) try { Remove(item); } catch (IOException e) { first ??= e; }
        if (first != null) throw first;
    }

    /// <summary>For good, links as links.</summary>
    internal static void Wipe(Disk disk, string path)
    {
        var entry = disk.Need(path).Entry;
        if (!entry.IsRealFolder)
        {
            if (entry.IsFolder && OperatingSystem.IsWindows()) disk.DeleteEmptyFolder(path); else disk.DeleteFile(path, null);
            return;
        }
        var children = new List<string>();
        disk.List(path, e => children.Add(Paths.Join(path, e.Name)));
        foreach (string child in children) Wipe(disk, child);
        if (!disk.DeleteEmptyFolder(path)) throw new DiskException(ProblemKind.Changed, 0, path);
    }
}
