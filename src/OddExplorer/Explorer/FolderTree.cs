using System.IO;
using System.Windows.Threading;
using OddExplorer.Files;
using OddExplorer.Services;
using OddSnap.Services;

namespace OddExplorer.Explorer;

/// <summary>A folder in the sidebar with the folders in it, which are read when it is opened.</summary>
internal sealed class TreeNode(string name, TreeNode? parent, string? path = null)
{
    public string Name { get; set; } = name;
    public TreeNode? Parent { get; } = parent;
    public int Depth { get; } = parent is null ? 0 : parent.Depth + 1;
    public string Path => path ?? System.IO.Path.Combine(Parent!.Path, Name);
    public bool IsHidden { get; set; }
    public bool IsOpen { get; set; }

    /// <summary>In their order, the hidden ones too. null: nobody looked yet.</summary>
    public List<TreeNode>? Children { get; set; }

    /// <summary>Stands in place of the folders: that they are on their way, or why there are none.</summary>
    public string? Note { get; set; }
    public TreeNode Root => Parent?.Root ?? this;

    internal Task? Reading;
    internal bool IsReading, ReadAgain;
    internal FolderWatcher? Watcher;
    internal bool IsWatched;
}

internal readonly record struct TreeRow(TreeNode Node, string? Note);

/// <summary>
/// The open folders of the sidebar: read beside everything else, and current while they are open. Used from the thread of the
/// window, and knows nothing about how it looks.
/// </summary>
internal sealed class FolderTree : IDisposable
{
    private static readonly StringComparison Same = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
    private readonly ExplorerSettings _settings;
    private readonly HashSet<TreeNode> _roots = [];
    private readonly Dictionary<string, FileSystemWatcher?> _drives = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _touched = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Old, string New)> _renamed = [];
    private readonly DispatcherTimer _gather, _look;
    private volatile HashSet<string> _openPaths = [];
    private int _reveals;
    private bool _isDisposed;

    public FolderTree(ExplorerSettings settings)
    {
        _settings = settings;
        _gather = new DispatcherTimer(DispatcherPriority.Background, _window) { Interval = TimeSpan.FromMilliseconds(150) };
        _gather.Tick += (_, _) => { _gather.Stop(); UseTouched(); };
        // Where nothing tells what changed: on servers, and on sticks, which nobody could take out while they are held.
        _look = new DispatcherTimer(DispatcherPriority.Background, _window) { Interval = TimeSpan.FromSeconds(12) };
        _look.Tick += (_, _) =>
        {
            if (IsSeen?.Invoke() != false)
                foreach (var node in AllOpen().Where(node => !node.IsWatched).ToList())
                    Read(node);
        };
    }

    /// <summary>Under this root other rows are shown now.</summary>
    public event Action<TreeNode>? Changed;

    /// <summary>Nobody has to be asked again for what nobody looks at.</summary>
    public Func<bool>? IsSeen { get; set; }

    public void Open(TreeNode node)
    {
        if (node.IsOpen)
            return;
        node.IsOpen = true;
        _roots.Add(node.Root);
        Tell(node);
        // What was open in it when it was closed is open again, and nobody has followed it since then.
        foreach (var open in AllOpen(node).ToList())
            Read(open);
    }

    public void Close(TreeNode node)
    {
        if (!node.IsOpen)
            return;
        node.IsOpen = false;
        LetGo(node);
        Tell(node);
    }

    /// <summary>The place is not in the sidebar any more.</summary>
    public void Forget(TreeNode root)
    {
        _roots.Remove(root);
        root.IsOpen = false;
        LetGo(root);
        UpdateWatching();
    }

    private void Tell(TreeNode node)
    {
        if (_isDisposed)
            return;
        UpdateWatching();
        Changed?.Invoke(node.Root);
    }

    public void ShowAgain()
    {
        foreach (var root in _roots.ToList())
            Changed?.Invoke(root);
    }

    // Reading

    /// <summary>One at a time for each folder. One that hangs is not asked a second time, it is waited for again.</summary>
    private Task Read(TreeNode node)
    {
        if (node.IsReading)
        {
            node.ReadAgain = true;
            return node.Reading ?? Task.CompletedTask;
        }

        node.IsReading = true;
        return node.Reading = ReadNow(node); // can be done already when it comes back
    }

    private async Task ReadNow(TreeNode node)
    {
        bool again;
        do
        {
            node.ReadAgain = false;
            var places = KnownPlaces.Current;
            string path = node.Path;
            var reading = Task.Factory.StartNew(() => Sorted(places.Folders(path)), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            // Usually it is there before anybody could read that it is on its way.
            if (node.Children is null && await Task.WhenAny(reading, Task.Delay(400)) != reading)
            {
                node.Note = Words.T("Opening the folder");
                Tell(node);
            }

            string? note = null;
            List<Entry>? found = [];
            try
            {
                found = await reading;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var reason = (ex as FolderException)?.Reason ?? FolderProblem.Other;
                note = Pane.WhyNot(reason);
                // A server that does not answer for a moment comes back, and then everything is still open as it was.
                if (node.Children is { Count: > 0 } && reason is not (FolderProblem.Gone or FolderProblem.NoAccess or FolderProblem.NotAFolder))
                    found = null;
            }

            if (_isDisposed)
                return;
            TreeNode? renamed = null;
            bool isOther = found is not null && Put(node, found, out renamed) || node.Note != note;
            node.Note = note;
            again = node.IsReading = node.ReadAgain;
            if (isOther)
                Tell(node);
            foreach (var open in renamed is null ? [] : AllOpen(renamed).ToList())
                _ = Read(open);
        }
        while (again);
        Watch(node);
    }

    private static List<Entry> Sorted(List<Entry> folders)
    {
        var names = new NaturalOrder(LocalizationService.CurrentCulture);
        return Arranger.Sorted(folders, (a, b) => names.Compare(a.Name, b.Name) is not 0 and var order ? order : string.CompareOrdinal(a.Name, b.Name));
    }

    /// <summary>Folders that are there still are the same ones, with everything that is open in them. False when nothing changed.</summary>
    /// <param name="renamed">A Mac does not always say that a folder has another name now. When one is gone and one is new, it is taken for that one,
    /// and what is open in it stays open. It has to be read again, because it could be another one after all.</param>
    private static bool Put(TreeNode node, List<Entry> found, out TreeNode? renamed)
    {
        renamed = null;
        var before = node.Children;
        var known = before?.ToDictionary(child => child.Name, StringComparer.Ordinal) ?? [];
        bool isOther = before is null || before.Count != found.Count;
        if (known.Count > 0 && known.Values.Where(child => !found.Exists(entry => entry.Name == child.Name)).Take(2).ToList() is [{ IsOpen: true } one]
            && found.Where(entry => !known.ContainsKey(entry.Name)).Take(2).ToList() is [var other])
        {
            LetGo(one); // the old place is not watched any more
            known.Remove(one.Name);
            one.Name = other.Name;
            known[one.Name] = renamed = one;
            isOther = true;
        }

        var now = new List<TreeNode>(found.Count);
        foreach (var entry in found)
        {
            bool hidden = (entry.Flags & (EntryFlags.Hidden | EntryFlags.System)) != 0;
            if (!known.Remove(entry.Name, out var child))
                child = new TreeNode(entry.Name, node);
            isOther = isOther || before![now.Count] != child || child.IsHidden != hidden;
            child.IsHidden = hidden;
            now.Add(child);
        }

        foreach (var gone in known.Values)
            LetGo(gone);
        node.Children = now;
        return isOther;
    }

    // What is shown

    /// <summary>Everything under a place, from the top to the bottom, without the place itself.</summary>
    public List<TreeRow> Rows(TreeNode root)
    {
        var rows = new List<TreeRow>();
        Add(root);
        return rows;

        void Add(TreeNode node)
        {
            if (!node.IsOpen)
                return;
            int before = rows.Count;
            if (node.Note is { } problem && node.Children is { Count: > 0 })
                rows.Add(new TreeRow(node, problem));
            foreach (var child in node.Children ?? [])
            {
                if (child.IsHidden && !_settings.ShowHidden)
                    continue;
                rows.Add(new TreeRow(child, null));
                Add(child);
            }

            if (rows.Count == before && (node.Note ?? (node.Children is null ? null : Words.T("No folders in it"))) is { } note)
                rows.Add(new TreeRow(node, note));
        }
    }

    /// <summary>The row of a folder, when it is there to be seen. The place itself counts as well.</summary>
    public TreeNode? Find(TreeNode root, string path)
    {
        var node = root;
        if (Way(root.Path, path) is not { } way)
            return null;
        foreach (string name in way)
        {
            if (!node.IsOpen || node.Children?.Find(child => child.Name.Equals(name, Same)) is not { } next || next.IsHidden && !_settings.ShowHidden)
                return null;
            node = next;
        }

        return node;
    }

    /// <summary>The folders between two, or null when the second one is not in the first.</summary>
    internal static string[]? Way(string from, string to)
    {
        string start = Path.TrimEndingDirectorySeparator(from), end = Path.TrimEndingDirectorySeparator(to);
        if (end.Equals(start, Same))
            return [];
        if (!Path.EndsInDirectorySeparator(start))
            start += Path.DirectorySeparatorChar;
        return end.StartsWith(start, Same) ? end[start.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries) : null;
    }

    /// <summary>Opens everything on the way to a folder. null when it is not to be found, or when somebody asked for another one meanwhile.</summary>
    public async Task<TreeNode?> Reveal(TreeNode root, string path)
    {
        int turn = ++_reveals;
        var node = root;
        if (Way(root.Path, path) is not { } way)
            return null;
        foreach (string name in way)
        {
            bool wasOpen = node.IsOpen;
            Open(node);
            if (Child() is null && node is { IsReading: true, Reading: { } reading })
                await reading;
            else if (Child() is null && wasOpen)
                await Read(node); // it is so new that nobody told about it yet
            if (turn != _reveals || _isDisposed || !node.IsOpen || Child() is not { } next || next.IsHidden && !_settings.ShowHidden)
                return null;
            node = next;

            TreeNode? Child() => node.Children?.Find(child => child.Name.Equals(name, Same));
        }

        return node;
    }

    // Following changes

    private IEnumerable<TreeNode> AllOpen() => _roots.SelectMany(AllOpen);
    private static IEnumerable<TreeNode> AllOpen(TreeNode node) => !node.IsOpen ? [] : (node.Children ?? []).Where(child => child.IsOpen).SelectMany(AllOpen).Prepend(node);

    private void UpdateWatching()
    {
        foreach (var root in _roots.Where(root => !root.IsOpen).ToList())
        {
            _roots.Remove(root);
            LetGo(root);
        }

        var open = AllOpen().ToList();
        _openPaths = open.Select(node => Path.TrimEndingDirectorySeparator(node.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _look.IsEnabled = open.Count > 0;
        if (open.Count > 0)
            return;
        foreach (var watcher in _drives.Values)
            Dispose(watcher);
        _drives.Clear();
    }

    /// <summary>
    /// Windows does not let anybody rename a folder while something in it is watched. So one look at the whole drive serves all open
    /// folders on it, and drives that can be taken out are not held at all. The other systems have no such trouble.
    /// </summary>
    private void Watch(TreeNode node)
    {
        if (_isDisposed || !node.IsOpen || node.Watcher is not null)
            return;
        string path = node.Path;
        if (!OperatingSystem.IsWindows())
        {
            Task.Run(() => new FolderWatcher(path, changes => _window.BeginInvoke(() => Follow(node, changes)))).ContinueWith(made => _window.BeginInvoke(() =>
            {
                if (!made.IsCompletedSuccessfully)
                    return;
                if (_isDisposed || !node.IsOpen || node.Watcher is not null || node.Path != path)
                    made.Result.Dispose();
                else
                    (node.Watcher, node.IsWatched) = (made.Result, true);
            }), TaskScheduler.Default);
            return;
        }

        if (Path.GetPathRoot(path) is not [_, ':', ..] drive || Location.Drives.Any(one => one.CanEject && path.StartsWith(one.Path, Same)))
            return;
        if (_drives.TryGetValue(drive, out var known))
        {
            node.IsWatched = known is not null;
            return;
        }

        _drives[drive] = null; // on its way
        Task.Run(() => WatchDrive(drive)).ContinueWith(made => _window.BeginInvoke(() =>
        {
            if (made is not { IsCompletedSuccessfully: true, Result: { } watcher })
                return;
            if (_isDisposed || !_drives.ContainsKey(drive) || _drives[drive] is not null)
            {
                Dispose(watcher);
                return;
            }

            _drives[drive] = watcher;
            foreach (var open in AllOpen().Where(one => one.Path.StartsWith(drive, Same)).ToList())
            {
                open.IsWatched = true;
                Read(open); // for what happened before it began
            }
        }), TaskScheduler.Default);
    }

    private FileSystemWatcher? WatchDrive(string drive)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            if (new DriveInfo(drive).DriveType != System.IO.DriveType.Fixed)
                return null;
            watcher = new FileSystemWatcher(drive) { IncludeSubdirectories = true, InternalBufferSize = 65536, NotifyFilter = NotifyFilters.DirectoryName };
            watcher.Created += (_, e) => Touched(e.FullPath);
            watcher.Deleted += (_, e) => Touched(e.FullPath);
            watcher.Renamed += (_, e) => { if (IsOpen(e.FullPath)) _window.BeginInvoke(() => _renamed.Add((e.OldFullPath, e.FullPath))); Touched(e.OldFullPath); Touched(e.FullPath); };
            watcher.Error += (_, _) => _window.BeginInvoke(() => { foreach (var node in AllOpen().ToList()) Read(node); });
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            AppDiagnostics.LogWarning("tree.watch", ex.GetType().Name);
            Dispose(watcher);
            return null;
        }
    }

    private bool IsOpen(string path) => _openPaths.Contains(Path.GetDirectoryName(path) is { } folder ? Path.TrimEndingDirectorySeparator(folder) : "");

    /// <summary>Called for every folder of the drive, so most of them end here.</summary>
    private void Touched(string path)
    {
        if (!IsOpen(path))
            return;
        string folder = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(path)!);
        _window.BeginInvoke(DispatcherPriority.Background, () => { _touched.Add(folder); _gather.Start(); });
    }

    private void UseTouched()
    {
        var open = AllOpen().ToList();
        foreach (var (old, now) in _renamed)
            foreach (var node in open.Where(node => node.Path.Equals(Path.GetDirectoryName(old), Same)))
                Rename(node, Path.GetFileName(old), Path.GetFileName(now), Path.GetDirectoryName(now)!);
        foreach (var node in open.Where(node => _touched.Contains(Path.TrimEndingDirectorySeparator(node.Path))))
            Read(node);
        _renamed.Clear();
        _touched.Clear();
    }

    /// <summary>It keeps what is open in it. Its new place in the order comes when the folder is read, right after this.</summary>
    private void Rename(TreeNode node, string old, string now, string into)
    {
        if (!node.Path.Equals(into, Same) || node.Children?.Find(child => child.Name == old) is not { } child || node.Children.Any(other => other.Name == now))
            return;
        LetGo(child); // the old place is not watched any more
        child.Name = now;
        Tell(node);
        // Whoever watched the old place can have said already that it is gone.
        foreach (var open in AllOpen(child).ToList())
            Read(open);
    }

    private void Follow(TreeNode node, FolderChanges changes)
    {
        if (_isDisposed || !node.IsOpen)
            return;
        foreach (var (old, entry) in changes.Renamed)
            Rename(node, old, entry.Name, node.Path);
        // Files come and go all the time in some folders, and are nothing for the tree.
        if (changes.ReadAgain || changes.FolderIsGone || changes.Renamed.Count > 0 || changes.Removed.Any(name => node.Children?.Exists(child => child.Name == name) == true)
            || changes.AddedOrChanged.Any(entry => entry.IsFolder && node.Children?.Exists(child => child.Name == entry.Name) != true))
            Read(node);
    }

    /// <summary>Nothing in it is watched any more. What is known of it stays, for the next time.</summary>
    private static void LetGo(TreeNode node)
    {
        if (node.Watcher is { } watcher)
            Task.Run(watcher.Dispose);
        (node.Watcher, node.IsWatched) = (null, false);
        foreach (var child in node.Children ?? [])
            if (child.IsOpen || child.Watcher is not null || child.Children is not null)
                LetGo(child);
    }

    private static void Dispose(FileSystemWatcher? watcher)
    {
        if (watcher is not null)
            Task.Run(watcher.Dispose); // it waits for what it is just telling
    }

    public void Dispose()
    {
        _isDisposed = true;
        _gather.Stop();
        _look.Stop();
        foreach (var root in _roots)
            LetGo(root);
        foreach (var watcher in _drives.Values)
            Dispose(watcher);
        _drives.Clear();
    }
}
