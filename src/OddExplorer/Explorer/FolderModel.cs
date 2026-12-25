using System.Windows.Threading;
using OddExplorer.Files;
using OddSnap.Services;

namespace OddExplorer.Explorer;

internal enum FolderState { Loading, Ready, Problem }

/// <summary>
/// One open folder: read beside everything else, kept in order, and current while it is open. Everything here is used from
/// the thread of the window; the disk and the sorting never are on it.
/// </summary>
internal sealed class FolderModel : IDisposable
{
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<string, Item> _all = new(StringComparer.Ordinal);
    private readonly ExplorerSettings _settings;
    private CancellationTokenSource _reading = new();
    private FolderWatcher? _watcher;
    private int _arranging;
    private bool _again, _isNew;

    /// <summary>What happened while the folder was read. The list that is on its way may be older than that.</summary>
    private readonly List<FolderChanges> _meanwhile = [];

    /// <summary>What is in it, or its order. "true" when it is another folder, so the view starts at the top.</summary>
    public event Action<bool>? Changed;
    public event Action? StateChanged;

    /// <summary>The folder is not there anymore: deleted, or its drive was taken out.</summary>
    public event Action? Gone;

    public FolderModel(ExplorerSettings settings) => _settings = settings;

    public string Path { get; private set; } = "";
    public FolderState State { get; private set; } = FolderState.Loading;
    public FolderProblem? Problem { get; private set; }
    public ViewSettings View { get; private set; } = new();
    public Arranged Shown { get; private set; } = Arranged.Nothing;
    public int Hidden { get; private set; }
    public Item? Find(string name) => _all.GetValueOrDefault(name);

    public void Open(string path, ViewSettings view)
    {
        Path = path;
        View = view;
        Read(isOther: true);
    }

    /// <summary>Everything again from the disk. What is selected stays selected, because the items stay the same.</summary>
    public void Refresh() => Read(isOther: false);

    public void Use(ViewSettings view)
    {
        View = view;
        Arrange();
    }

    private void Read(bool isOther)
    {
        _reading.Cancel();
        var reading = _reading = new CancellationTokenSource();
        var ct = reading.Token;
        string path = Path;
        _watcher?.Dispose();
        _watcher = null;
        _meanwhile.Clear();
        if (isOther)
        {
            _all.Clear();
            Shown = Arranged.Nothing;
            _isNew = true;
        }

        SetState(FolderState.Loading, null);
        Task.Run(() =>
        {
            FolderWatcher? watcher = null;
            var gathered = new List<Entry>();
            long lastShown = Environment.TickCount64;
            bool isFirst = true;
            try
            {
                if (Folder.Check(path) is { } problem)
                {
                    Post(ct, () => Fail(problem));
                    return;
                }

                // Watching starts before reading, so nothing can happen in between that nobody sees.
                watcher = new FolderWatcher(path, changes => Post(ct, () => Follow(changes)));
                Folder.Read(path, portion =>
                {
                    lock (gathered)
                    {
                        gathered.AddRange(portion);
                        // A large folder shows its first files at once, and then more each half second.
                        if (!isOther || Environment.TickCount64 - lastShown < (isFirst ? 60 : 500))
                            return;
                        (lastShown, isFirst) = (Environment.TickCount64, false);
                        Entry[] now = [.. gathered];
                        gathered.Clear();
                        Post(ct, () => Add(now));
                    }
                }, ct);
                Entry[] rest = [.. gathered];
                var kept = watcher;
                Post(ct, () => Finish(rest, kept, isOther), otherwise: kept.Dispose);
                watcher = null;
            }
            catch (OperationCanceledException)
            {
                watcher?.Dispose();
            }
            catch (Exception ex)
            {
                watcher?.Dispose();
                AppDiagnostics.LogWarning("folder.read", ex.GetType().Name);
                Post(ct, () => Fail(ex is FolderException known ? known.Reason : FolderProblem.Other));
            }
        }, CancellationToken.None);
    }

    private void Post(CancellationToken ct, Action what, Action? otherwise = null) => _window.BeginInvoke(DispatcherPriority.Normal, () =>
    {
        if (ct.IsCancellationRequested)
            otherwise?.Invoke();
        else
            what();
    });

    private void Fail(FolderProblem problem)
    {
        _all.Clear();
        Shown = Arranged.Nothing;
        SetState(FolderState.Problem, problem);
        Changed?.Invoke(true);
    }

    private void Add(Entry[] entries)
    {
        foreach (var entry in entries)
            Put(entry);
        Arrange();
    }

    private void Finish(Entry[] rest, FolderWatcher watcher, bool isOther)
    {
        _watcher = watcher;
        if (!isOther)
        {
            // Read again: what is not there anymore goes.
            var there = rest.Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string name in _all.Keys.Where(name => !there.Contains(name)).ToList())
                _all.Remove(name);
        }

        foreach (var entry in rest)
            Put(entry);
        SetState(FolderState.Ready, null);
        FolderChanges[] meanwhile = [.. _meanwhile];
        _meanwhile.Clear();
        foreach (var changes in meanwhile)
            if (!changes.ReadAgain)
                Use(changes);
        Arrange();
        if (meanwhile.Any(changes => changes.ReadAgain))
            Refresh();
    }

    private void Put(Entry entry)
    {
        if (_all.TryGetValue(entry.Name, out var item))
            item.Update(entry);
        else
            _all[entry.Name] = new Item(Path, entry);
    }

    private void Follow(FolderChanges changes)
    {
        if (changes.FolderIsGone)
        {
            Fail(FolderProblem.Gone);
            Gone?.Invoke();
            return;
        }

        if (State == FolderState.Loading)
        {
            _meanwhile.Add(changes);
            return;
        }

        if (changes.ReadAgain)
        {
            Refresh();
            return;
        }

        Use(changes);
        Arrange();
    }

    private void Use(FolderChanges changes)
    {
        foreach (string name in changes.Removed)
            _all.Remove(name);
        foreach (var (old, entry) in changes.Renamed)
        {
            // The same file with another name: it stays selected.
            if (_all.Remove(old, out var item))
            {
                item.Update(entry);
                _all[entry.Name] = item;
            }
            else
            {
                Put(entry);
            }
        }

        foreach (var entry in changes.AddedOrChanged)
            Put(entry);
    }

    /// <summary>One at a time. When something changes meanwhile, it is done once more after that, not once for each change.</summary>
    private async void Arrange()
    {
        if (_arranging > 0)
        {
            _again = true;
            return;
        }

        _arranging++;
        try
        {
            do
            {
                _again = false;
                // Copied first: files go on changing while they are put in order.
                Arranger.Copy[] all = [.. _all.Values.Select(item => new Arranger.Copy(item, item.Entry, item.Size))];
                var (view, hidden, first, path) = (View, _settings.ShowHidden, _settings.FoldersFirst, Path);
                // Small folders are done sooner than another thread is asked.
                var shown = all.Length < 500 ? Arranger.Arrange(all, view, hidden, first, DateTime.UtcNow) : await Task.Run(() => Arranger.Arrange(all, view, hidden, first, DateTime.UtcNow));
                if (path != Path)
                {
                    _again = true;
                    continue;
                }

                Shown = shown;
                Hidden = all.Length - shown.Items.Length;
                bool isNew = _isNew;
                _isNew = false;
                Changed?.Invoke(isNew);
            }
            while (_again);
        }
        finally
        {
            _arranging--;
        }
    }

    private void SetState(FolderState state, FolderProblem? problem)
    {
        (State, Problem) = (state, problem);
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _reading.Cancel();
        _watcher?.Dispose();
        _watcher = null;
    }
}
