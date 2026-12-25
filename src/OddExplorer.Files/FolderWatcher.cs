namespace OddExplorer.Files;

/// <param name="ReadAgain">Too much happened, or something got lost: read the whole folder again. The lists are empty then.</param>
public sealed record FolderChanges(bool ReadAgain, IReadOnlyList<string> Removed, IReadOnlyList<Entry> AddedOrChanged, IReadOnlyList<(string Old, Entry New)> Renamed, bool FolderIsGone);

/// <summary>
/// Tells what happens in one folder (not below it), gathered for 100 ms. Start it before the folder is read: then nothing can
/// be missed, and what is reported twice does no harm. Where the system reports nothing it looks again now and then.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    private const int Gather = 100, TooMany = 20_000, Burst = 100, Quiet = 500, Again = 1000, MostGrowing = 200, MostRecent = 50;
    private static readonly HashSet<FolderWatcher> Running = [];

    private readonly string _path;
    private readonly Action<FolderChanges> _changed;
    private readonly object _gate = new(), _telling = new();
    private readonly HashSet<string> _touched = [];
    private readonly List<(string Old, string New)> _renamed = [];
    private readonly Timer _gather, _look, _settle, _grow;
    /// <summary>Files that changed just now, how they were told, and how often they have been the same since. Only with _telling.</summary>
    private readonly Dictionary<string, (Entry Told, int Same)> _growing = [];
    /// <summary>The files with the latest dates, as they were told. null: not looked for yet. Only with _telling.</summary>
    private Dictionary<string, Entry>? _recent;
    private readonly bool _network, _capitalsCount = true;
    private FileSystemWatcher? _system;
    private Dictionary<string, Entry>? _known;   // only when looking again is all there is
    private Info? _self;
    private int _sinceQuiet;
    private bool _waiting, _readAgain, _gone, _disposed;

    /// <param name="changed">Called on any thread, never two at a time. One last call can still come right after Dispose.</param>
    public FolderWatcher(string path, Action<FolderChanges> changed)
    {
        _path = Paths.Full(path);
        _changed = changed;
        _gather = new Timer(_ => Tell());
        _look = new Timer(_ => Look());
        _settle = new Timer(_ => Settled());
        _grow = new Timer(_ => LookAtGrowing());
        _network = Disk.Real.IsNetwork(_path);
        if (!OperatingSystem.IsWindows()) try { _capitalsCount = Disk.Real.Facts(_path).CapitalsCount; } catch (DiskException) { }
        _self = Self();
        StartSystem();
        // Servers often report only what this computer did, or nothing.
        if (_system == null || _network) _known = Snapshot();
        lock (Running) Running.Add(this);
        if (!LooksAtRecent) _next = Environment.TickCount64 + Pause;
        _look.Change(ShortPause, Timeout.Infinite);
    }

    /// <summary>When it is time for more than a look at the folder itself.</summary>
    private long _next;
    /// <summary>
    /// Is the folder still there? That costs next to nothing, so on a drive of this computer it is asked each second: an empty folder that goes away is
    /// reported by no system for certain. (Of one with files these are reported, and then it is asked at once.)
    /// </summary>
    private int ShortPause => _network ? Pause : Again;

    /// <summary>Only Linux reports every write.</summary>
    private bool LooksAtRecent => !OperatingSystem.IsLinux() && !_network && _known == null;

    private int Pause => _system == null ? 3000 : _network ? 15_000 : 5000;

    private Info? Self() { try { return Disk.Real.LookThrough(_path); } catch (DiskException) { return null; } }

    private void StartSystem()
    {
        FileSystemWatcher? system = null;
        try
        {
            system = new FileSystemWatcher(Paths.Raw(_path))
            {
                InternalBufferSize = 65536,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
            };
            system.Created += (_, e) => Touch(e.Name);
            system.Changed += (_, e) => Touch(e.Name);
            system.Deleted += (_, e) => Touch(e.Name);
            system.Renamed += (_, e) => Rename(e.OldName, e.Name);
            system.Error += (_, _) => { lock (_gate) _readAgain = true; Start(); };
            system.EnableRaisingEvents = true;
            _system = system;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            system?.Dispose();   // no more inotify watches, a drive that cannot
        }
    }

    private void Touch(string? name)
    {
        // A name that is no valid text comes with a "?" from .NET: only a look at the folder tells which one it was.
        lock (_gate) if (name == null || name.Contains('\uFFFD')) _readAgain = true; else _touched.Add(name);
        Start();
    }

    private void Rename(string? old, string? name)
    {
        if (old == null || name == null) { Touch(old); Touch(name); return; }
        lock (_gate)
        {
            _touched.Add(old); _touched.Add(name);
            int before = _renamed.FindIndex(r => r.New == old);   // a → b → c is a → c
            if (before >= 0) _renamed[before] = (_renamed[before].Old, name);
            else if (_renamed.Count < 1000) _renamed.Add((old, name));
        }
        Start();
    }

    private void Start()
    {
        lock (_gate)
        {
            if (_waiting || _disposed) return;
            _waiting = true;
            _gather.Change(Gather, Timeout.Infinite);
        }
    }

    private void Tell()
    {
        lock (_telling)
        {
            List<string> touched; (string Old, string New)[] renamed; bool again;
            lock (_gate)
            {
                _waiting = false;
                if (_disposed || _gone) return;
                touched = [.. _touched]; renamed = [.. _renamed]; again = _readAgain || _touched.Count > TooMany;
                _touched.Clear(); _renamed.Clear(); _readAgain = false;
                if (OperatingSystem.IsMacOS()) { _sinceQuiet += touched.Count; _settle.Change(Quiet, Timeout.Infinite); }
            }
            if (again) { if (CheckSelf()) Send(new(true, [], [], [], false)); return; }

            var removed = new List<string>(); var changed = new List<Entry>(); var moved = new List<(string, Entry)>();
            var now = new Dictionary<string, Entry?>();
            // Opening thousands takes long, and those that come in thousands are closed already. The ones that go on growing are found below.
            bool many = touched.Count > MostGrowing;
            Entry? Now(string name)
            {
                if (now.TryGetValue(name, out var entry)) return entry;
                entry = See(name, !many);
                // With capitals ignored, "a.txt" would be found under its new name "A.txt".
                if (entry is { } found)
                {
                    // Windows says the real name at once, the others have to be asked.
                    string real = found.Name;
                    if (real == name && !_capitalsCount && Disk.Real.Spelling(Paths.Join(_path, name)) is { } spelling && IsSameName(spelling, name)) real = spelling;
                    if (real != name) { entry = null; if (!touched.Contains(real)) touched.Add(real); }
                }
                return now[name] = entry;
            }
            // Where the system does not tell how a name is really written (Linux), the renaming itself does.
            if (!_capitalsCount) foreach (var (old, name) in renamed) if (old != name && IsSameName(old, name)) now[old] = null;
            var told = new HashSet<string>();
            foreach (var (old, name) in renamed)
                if (old != name && !Parts.IsLive(old) && !Parts.IsLive(name) && Now(old) == null && Now(name) is { } entry && told.Add(name)) { told.Add(old); moved.Add((old, entry)); }
            for (int i = 0; i < touched.Count; i++)   // it can grow
            {
                string name = touched[i];
                if (told.Contains(name) || Parts.IsLive(name)) continue;
                if (Now(name) is { } entry) changed.Add(entry); else removed.Add(name);
            }
            if (removed.Count > 0 && now.Values.All(e => e == null) && !CheckSelf()) return;   // all gone: perhaps the folder itself
            if (_known is { } known)
            {
                foreach (string name in removed) known.Remove(name);
                foreach (var (old, entry) in moved) { known.Remove(old); known[entry.Name] = entry; }
                foreach (var entry in changed) known[entry.Name] = entry;
            }
            foreach (var entry in changed) Follow(entry);
            foreach (var (_, entry) in moved) Follow(entry);
            if (removed.Count + changed.Count + moved.Count > 0) Send(new(false, removed, changed, moved, false));
        }
    }

    /// <param name="opens">Asks the file itself too.</param>
    private Entry? See(string name, bool opens = true)
    {
        string path = Paths.Join(_path, name);
        try
        {
            if (Disk.Real.Get(path) is not { } entry) return null;
            // While a program has a file open, the folder of NTFS still says the old size. Only the file itself knows.
            if (opens && OperatingSystem.IsWindows() && !entry.IsFolder && (entry.Flags & (EntryFlags.Link | EntryFlags.OnlineOnly)) == 0 && Disk.Real.Look(path) is { } info)
                entry = entry with { Size = info.Entry.Size, ModifiedTicksUtc = info.Entry.ModifiedTicksUtc };
            return entry;
        }
        catch (DiskException) { return null; }
    }

    /// <summary>
    /// Who writes into a file that stays open is not reported: Windows may say nothing until it is closed. So a file that has just
    /// changed is looked at each second, until it has been the same for a while, and after that with the recent ones.
    /// </summary>
    private void Follow(Entry entry)
    {
        Remember(entry);
        if (entry.IsFolder || !_growing.ContainsKey(entry.Name) && _growing.Count >= MostGrowing) return;
        _growing[entry.Name] = (entry, 0);
        lock (_gate) if (!_disposed && !_gone) _grow.Change(Again, Timeout.Infinite);
    }

    private void Remember(Entry entry)
    {
        if (_recent == null || entry.IsFolder) return;
        _recent[entry.Name] = entry;
        if (_recent.Count > MostRecent) _recent.Remove(_recent.Values.MinBy(e => e.ModifiedTicksUtc).Name);
    }

    /// <summary>
    /// A log that some program has had open for days: nothing is ever reported about it, and also the list of the folder has its old size.
    /// To ask every file would be too much, but such a file is one of the latest.
    /// </summary>
    private void LookAtRecent()
    {
        if (_recent == null)
        {
            var all = new List<Entry>();
            try { Disk.Real.List(_path, e => { if (!e.IsFolder && !e.IsLink && !Parts.IsLive(e.Name)) all.Add(e); }); } catch (DiskException) { return; }
            _recent = all.OrderByDescending(e => e.ModifiedTicksUtc).Take(MostRecent).ToDictionary(e => e.Name);
            // Somebody may be writing to these just now, and a Mac says nothing about that either.
            long now = DateTime.UtcNow.Ticks;
            foreach (var entry in _recent.Values.Where(e => now - e.ModifiedTicksUtc < 10 * TimeSpan.TicksPerSecond).ToList()) Follow(entry);
        }
        var changed = new List<Entry>();
        foreach (var (name, told) in _recent.ToList())
        {
            if (_growing.ContainsKey(name)) continue;
            if (See(name) is not { } now || now.Name != name) _recent.Remove(name);
            else if (now.Size != told.Size || now.ModifiedTicksUtc != told.ModifiedTicksUtc) { changed.Add(now); Follow(now); }
        }
        if (changed.Count > 0) Send(new(false, [], changed, [], false));
    }

    private void LookAtGrowing()
    {
        lock (_telling)
        {
            if (_disposed || _gone) return;
            var changed = new List<Entry>();
            foreach (var (name, (told, same)) in _growing.ToList())
            {
                // One that is gone or has another name by now is reported by the system.
                if (See(name) is not { } now || now.Name != name || same == 3) _growing.Remove(name);
                else if (now == told) _growing[name] = (told, same + 1);
                else { _growing[name] = (now, 0); Remember(now); changed.Add(now); if (_known != null) _known[name] = now; }
            }
            if (_growing.Count > 0) lock (_gate) if (!_disposed) _grow.Change(Again, Timeout.Infinite);
            if (changed.Count > 0) Send(new(false, [], changed, [], false));
        }
    }

    /// <summary>A Mac leaves some out when many files change at once, and does not say so: 347 of 4,000 in a test. So read the folder once it is quiet.</summary>
    private void Settled()
    {
        lock (_gate)
        {
            bool burst = _sinceQuiet > Burst;
            _sinceQuiet = 0;
            if (!burst || _disposed || _gone) return;
            _readAgain = true;
        }
        Start();
    }

    /// <summary>The same but for capitals and the way accents are written. A second name of the same file (a hard link) is not.</summary>
    private static bool IsSameName(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        try { return a.Normalize().Equals(b.Normalize(), StringComparison.OrdinalIgnoreCase); } catch (ArgumentException) { return false; }   // no valid text
    }

    private void Send(FolderChanges changes) { if (!_disposed) _changed(changes); }

    /// <summary>false: the folder is gone, and that has been told.</summary>
    private bool CheckSelf()
    {
        var self = Self();
        if (self != null)
        {
            if (_self == null || self.Value.IsSameFile(_self.Value) || self.Value.Id == 0) { _self = self; return true; }
            // Another folder has the name now (removed and made again): watch that one.
            _self = self;
            _system?.Dispose(); _system = null;
            StartSystem();
            lock (_gate) _readAgain = true;
            Start();
            return true;
        }
        _gone = true;
        Send(new(false, [], [], [], true));
        Stop();
        return false;
    }

    /// <summary>Now and then: is the folder still there, and for silent drives, what is new in it.</summary>
    private void Look()
    {
        lock (_telling)
        {
            if (_disposed || _gone || !CheckSelf()) return;
            long began = Environment.TickCount64;
            if (!_network && began < _next) { lock (_gate) if (!_disposed && !_gone) _look.Change(ShortPause, Timeout.Infinite); return; }
            if (_known is { } before && Snapshot() is { } after)
            {
                _known = after;
                var removed = before.Keys.Where(name => !after.ContainsKey(name)).ToList();
                var changed = after.Values.Where(e => !before.TryGetValue(e.Name, out var old) || old != e).ToList();
                if (removed.Count + changed.Count > TooMany) Send(new(true, [], [], [], false));
                else if (removed.Count + changed.Count > 0) Send(new(false, removed, changed, [], false));
            }
            if (LooksAtRecent) LookAtRecent();
            // A slow folder is looked at less often: at most a twentieth of the time.
            long pause = Math.Max(Pause, (Environment.TickCount64 - began) * 20);
            _next = Environment.TickCount64 + pause;
            lock (_gate) if (!_disposed && !_gone) _look.Change(_network ? pause : Math.Min(pause, ShortPause), Timeout.Infinite);
        }
    }

    private Dictionary<string, Entry>? Snapshot()
    {
        var all = new Dictionary<string, Entry>();
        try { Disk.Real.List(_path, e => { if (!Parts.IsLive(e.Name)) all[e.Name] = e; }); return all; }
        catch (DiskException) { return null; }
    }

    private void Stop()
    {
        lock (Running) Running.Remove(this);
        lock (_gate) { _gather.Dispose(); _look.Dispose(); _settle.Dispose(); _grow.Dispose(); }
        _system?.Dispose();
        _system = null;
    }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; }
        Stop();
    }

    /// <summary>Lets go of all folders on a drive while it is being taken out: an open folder would keep it busy. When the drive stays, they go on.</summary>
    internal static bool LetGoFor(string root, Func<bool> eject)
    {
        FolderWatcher[] all;
        lock (Running) all = [.. Running.Where(w => Paths.IsInside(w._path, root))];
        foreach (var watcher in all) { watcher._system?.Dispose(); watcher._system = null; }
        bool isOut = false;
        try { return isOut = eject(); }
        finally { if (!isOut) foreach (var watcher in all) watcher.GoOn(); }
    }

    private void GoOn()
    {
        lock (_telling)
        {
            if (_disposed || _gone) return;
            if (_system == null) StartSystem();
            if (_system == null) _known ??= Snapshot();
            if (_disposed) { _system?.Dispose(); _system = null; return; }   // just now
            lock (_gate) _readAgain = true;   // nobody saw what happened in between
        }
        Start();
    }
}
