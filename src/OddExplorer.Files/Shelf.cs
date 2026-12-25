using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OddExplorer.Files;

/// <summary>
/// The journal folder, which all running apps and commands share. The files in it are the truth about what can be undone:
/// <list type="bullet">
/// <item>"number-token.step" can be undone or done again, "number-token.cut" was cut off. The number is the order.</item>
/// <item>"number-token.step@session" is claimed: that app works on it. A rename does it, so only one can have it.</item>
/// <item>"number-token-session.job" is the diary of a running job.</item>
/// <item>"session.open" is held open by its app for as long as that lives, however it ends. So a claim of a dead app is seen, and free again.</item>
/// <item>"lock" is held open for the moment in which something of all this is changed.</item>
/// </list>
/// </summary>
internal sealed class Shelf(string folder, Action? before) : IDisposable
{
    /// <param name="Name">"number-token.step", also when it is claimed.</param>
    /// <param name="Owner">The app that has claimed it or, for a job, runs it. null: it is free.</param>
    public sealed record Paper(string File, string Name, string Token, string Kind, string? Owner, long Modified, long Length);

    private FileStream? _open;
    /// <summary>This app.</summary>
    public string Session { get; } = Parts.NewToken();
    public string Folder => folder;

    public static Paper? Read(string file, long modified, long length)
    {
        string name = Path.GetFileName(file);
        string? owner = null;
        if (name.IndexOf('@') is > 0 and var at) { owner = name[(at + 1)..]; name = name[..at]; if (owner == "" || owner.Contains('.')) return null; }
        string kind = Path.GetExtension(name);
        if (kind is not (".step" or ".cut" or ".job")) return null;
        string[] parts = name[..^kind.Length].Split('-');
        if (parts.Length < 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;
        if (kind == ".job") owner = parts.Length > 2 ? parts[2] : "";
        return new Paper(file, name, parts[1], kind, owner, modified, length);
    }

    /// <summary>All papers, oldest first. null: the folder cannot be read.</summary>
    public List<Paper>? List()
    {
        try
        {
            var all = new List<Paper>();
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                try { if (Read(file.FullName, file.LastWriteTimeUtc.Ticks, file.Length) is { } paper) all.Add(paper); }
                catch (IOException) { }   // it went away just now
            all.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return all;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Diaries of copies that had ended, from Journal.Outlive.</summary>
    public string[] Late()
    {
        // Oldest first: a copy of a copy is mended from one that is whole again.
        try { return [.. Directory.GetFiles(folder, "*.late").Order(StringComparer.Ordinal)]; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Reports about copies that may not be whole: see FileJobs.Report.</summary>
    public string[] Reports()
    {
        try { return [.. Directory.GetFiles(folder, "*.report").Order(StringComparer.Ordinal)]; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>What other apps are copying, or have copied and not yet waited for.</summary>
    public string[] OthersDiaries()
    {
        try { return [.. Directory.GetFiles(folder).Where(f => Path.GetExtension(f) is ".job" or ".late" && !f.Contains("-" + Session + "."))]; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Changes whenever a file comes, goes or gets another name. 0: look for yourself, because two changes in one moment could look like one.</summary>
    public long Stamp()
    {
        try
        {
            long changed = Directory.GetLastWriteTimeUtc(folder).Ticks;
            long unsure = changed % TimeSpan.TicksPerSecond == 0 ? 2 * TimeSpan.TicksPerSecond : TimeSpan.TicksPerSecond / 10;   // some drives know only seconds
            return Math.Abs(DateTime.UtcNow.Ticks - changed) < unsure || changed > DateTime.UtcNow.Ticks ? 0 : changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>For a moment nobody else changes the list. null: it cannot be had. Then renames still decide who gets a step.</summary>
    public IDisposable? Lock()
    {
        var clock = Stopwatch.StartNew();
        while (true)
            try { return new FileStream(Path.Combine(folder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1); }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (clock.ElapsedMilliseconds > (e is IOException ? 2000 : 50)) return null;
                Thread.Sleep(1);
            }
    }

    /// <summary>Takes a step for this app alone. null: somebody else was first.</summary>
    public string? Claim(string file)
    {
        try
        {
            before?.Invoke();
            _open ??= new FileStream(Path.Combine(folder, Session + ".open"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }   // nobody could see that we live
        string mine = file + "@" + Session;
        return Move(file, mine) ? mine : null;
    }

    public string Claimed(string name) => Path.Combine(folder, name + "@" + Session);

    /// <summary>Gives a claimed step back. Returns where it is now.</summary>
    public string Release(string file)
    {
        string free = file[..file.LastIndexOf('@')];
        if (Move(file, free)) return free;
        _owed[file] = free;
        return file;
    }

    /// <summary>Is the app still running that has this session? Only with the lock, or for a session whose claim was seen.</summary>
    public bool IsAlive(string session)
    {
        if (session == Session) return true;
        if (session == "") return false;
        string path = Path.Combine(folder, session + ".open");
        if (!File.Exists(path)) return false;
        using var held = Hold(path);
        return held == null;
    }

    /// <summary>Has the file for this app alone, for as long as it is open. null: somebody has it, or it is gone. It can be deleted meanwhile.</summary>
    public static FileStream? Hold(string path)
    {
        try
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, OperatingSystem.IsWindows() ? FileShare.Read | FileShare.Delete : FileShare.None, 1);
            if (File.Exists(path)) return file;   // elsewhere it could have been removed between opening and having it
            file.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>What dead apps have left lying around. Only with the lock.</summary>
    public void Tidy(List<Paper> all)
    {
        try
        {
            foreach (string file in Directory.GetFiles(folder))
            {
                string name = Path.GetFileName(file);
                // Whoever writes one has the lock.
                if (name.EndsWith(".tmp", StringComparison.Ordinal)) Delete(file);
                else if (name.EndsWith(".open", StringComparison.Ordinal) && name[..^5] is var session && !all.Any(p => p.Owner == session) && !IsAlive(session)) Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- Files ----

    /// <summary>A virus scanner or another reader can be in the way for a moment.</summary>
    private static bool Patiently(Action work)
    {
        for (int i = 0; ; i++)
            try { work(); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == 20) return false; Thread.Sleep(5); }
    }

    private bool Move(string from, string to)
    {
        try { before?.Invoke(); } catch (IOException) { return false; }
        return Patiently(() => File.Move(from, to));
    }

    public bool Delete(string? file)
    {
        if (file == null) return true;
        bool may = true;
        try { before?.Invoke(); } catch (IOException) { may = false; }
        if (may && (Patiently(() => File.Delete(file)) || !File.Exists(file))) return true;
        _owed[file] = null;
        return false;
    }

    /// <summary>
    /// What could not be deleted, or not be given back (then with its free name), because somebody had it open for too long. As long as we live
    /// a claim of ours counts, and other apps would wait for it for ever: so it is tried again until it works.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _owed = new();
    private int _tries;
    public bool Owes => !_owed.IsEmpty;
    /// <summary>Milliseconds until the next try. Longer each time, because it may never work.</summary>
    public int Patience => Math.Min(100 << Math.Min(_tries, 6), 5000);
    /// <summary>It is only there because it could not be deleted yet.</summary>
    public bool IsGoing(string file) => !_owed.IsEmpty && _owed.TryGetValue(file, out string? free) && free == null;

    /// <summary>One try for each, without waiting: others may want the list meanwhile.</summary>
    public void PayDebts()
    {
        foreach (var (file, free) in _owed)
            try
            {
                before?.Invoke();
                if (free == null) File.Delete(file); else if (File.Exists(file)) File.Move(file, free);
                _owed.TryRemove(file, out _);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _tries = _owed.IsEmpty ? 0 : _tries + 1;
    }

    /// <summary>Whole or not at all.</summary>
    public void Write(string path, string text)
    {
        before?.Invoke();
        using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(Encoding.UTF8.GetBytes(text));
            file.Flush(true);
        }
        if (!Patiently(() => File.Move(path + ".tmp", path, true))) throw new IOException($"Cannot write {path}.");
    }

    public static string Text(string path, int most = int.MaxValue)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] data = new byte[Math.Min(file.Length, most)];
        return Encoding.UTF8.GetString(data, 0, file.ReadAtLeast(data, data.Length, false));
    }

    public void Dispose()
    {
        PayDebts();
        if (_open == null) return;
        string path = _open.Name;
        // What is still claimed is free from now on.
        _open.Dispose();
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
