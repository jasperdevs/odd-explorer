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
    private CancellationTokenSource? _facts;
    private (SortKey Sort, bool Descending) _order;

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

    /// <summary>Only names with these letters are shown, while someone looks for one in this folder. "*" and "?" work too.</summary>
    public string Filter { get; private set; } = "";

    /// <summary>While it is read what the files are sorted by: how much of it is done, in percent. The order stays until then.</summary>
    public int? FactsRead { get; private set; }

    /// <summary>What was read is in its order as well. Before that nobody can say that a folder is empty.</summary>
    public bool IsSettled { get; private set; }

    /// <summary>How many there are without it.</summary>
    public int Unfiltered { get; private set; }

    public void Narrow(string filter)
    {
        if (Filter == filter)
            return;
        Filter = filter;
        Arrange();
    }
    public Item? Find(string name) => _all.GetValueOrDefault(name);

    public void Open(string path, ViewSettings view)
    {
        _turn++;
        Path = path;
        View = view;
        Read(isOther: true);
    }

    /// <summary>Everything again from the disk. What is selected stays selected, because the items stay the same.</summary>
    public void Refresh() => Read(isOther: false);

    public void Use(ViewSettings view)
    {
        if (view.Sort != View.Sort)
            StopFacts();
        View = view;
        Arrange();
    }

    private void Read(bool isOther)
    {
        _reading.Cancel();
        var reading = _reading = new CancellationTokenSource();
        var ct = reading.Token;
        string path = Path;
        var sort = View.Sort;
        if (_watcher is { } old)
            Task.Run(old.Dispose); // a server that hangs would keep the window waiting
        _watcher = null;
        _meanwhile.Clear();
        if (isOther)
        {
            StopFacts();
            _order = default;
            _all.Clear();
            Shown = Arranged.Nothing;
            Filter = "";
            _isNew = true;
            IsSettled = false;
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
                // Read before the folder shows, when that is quick, so that nothing changes its place a moment later.
                if (isOther && ItemFacts.Has(sort))
                {
                    using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    soon.CancelAfter(150);
                    ItemFacts.ReadAll([.. rest.Select(entry => new Item(path, entry))], soon.Token).Wait(200, CancellationToken.None);
                }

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

    /// <summary>All of them beside the window. Files that change meanwhile are read after that, because it asks again what is missing.</summary>
    private async void ReadFacts(Item[] missing)
    {
        var stop = _facts = new CancellationTokenSource();
        var before = missing.Select(item => item.Entry).ToArray();
        int read = 0;
        var tell = new DispatcherTimer(DispatcherPriority.Normal, _window) { Interval = TimeSpan.FromMilliseconds(150) };
        tell.Tick += (_, _) => { FactsRead = (int)(100L * Volatile.Read(ref read) / missing.Length); StateChanged?.Invoke(); };
        tell.Start();
        var found = await Task.Run(() => ItemFacts.ReadAll(missing, stop.Token, done => Volatile.Write(ref read, done)));
        tell.Stop();
        if (found is null || _facts != stop)
            return;
        for (int i = 0; i < missing.Length; i++)
            if (missing[i].Entry == before[i])
                missing[i].Facts = found[i];
        StopFacts();
        Arrange();
    }

    private void StopFacts()
    {
        _facts?.Cancel();
        _facts = null;
        if (FactsRead is null)
            return;
        FactsRead = null;
        StateChanged?.Invoke();
    }

    private void Post(CancellationToken ct, Action what, Action? otherwise = null) => _window.BeginInvoke(DispatcherPriority.Normal, () =>
    {
        if (ct.IsCancellationRequested)
            otherwise?.Invoke();
        else
            what();
    });

    /// <summary>A folder that was deleted can be made again by another program, and a disk can be put in.</summary>
    private async void LookAgain(int turn)
    {
        string path = Path;
        do
            await Task.Delay(2000);
        while (turn == _turn && State == FolderState.Problem && await Task.Run(() => Folder.Check(path)) is not null);
        if (turn == _turn && State == FolderState.Problem)
            Refresh();
    }

    private void Fail(FolderProblem problem)
    {
        _turn++;
        if (problem is FolderProblem.Gone or FolderProblem.NotReady)
            LookAgain(_turn);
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

    /// <summary>Another folder, or this one is gone: what is being put in order belongs to before.</summary>
    private int _turn;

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
                bool byFacts = ItemFacts.Has(View.Sort), isAll = State != FolderState.Loading;
                Arranger.Copy[] all = [.. _all.Values.Select(item => new Arranger.Copy(item, item.Entry, item.Size, byFacts ? ItemFacts.Look(item) : null))];
                var (view, hidden, first, turn, filter) = (View, _settings.ShowHidden, _settings.FoldersFirst, _turn, Filter);
                if (byFacts && all.Any(one => one.Facts is null))
                {
                    if (_facts is null && State != FolderState.Loading)
                        ReadFacts([.. all.Where(one => one.Facts is null).Select(one => one.Item)]);
                    view = view with { Sort = _order.Sort, Descending = _order.Descending };
                }

                int outOfSight = hidden ? 0 : all.Count(one => one.IsHidden);
                // Small folders are done sooner than another thread is asked.
                var shown = all.Length < 500 ? Arranger.Arrange(all, view, hidden, first, DateTime.UtcNow, filter) : await Task.Run(() => Arranger.Arrange(all, view, hidden, first, DateTime.UtcNow, filter));
                if (turn != _turn)
                {
                    _again = true;
                    continue;
                }

                _order = (view.Sort, view.Descending);
                Shown = shown;
                (Hidden, Unfiltered) = (outOfSight, all.Length - outOfSight);
                bool isNew = _isNew;
                _isNew = false;
                IsSettled |= isAll;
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
        _facts?.Cancel();
        if (_watcher is { } old)
            Task.Run(old.Dispose); // a server that hangs would keep the window waiting
        _watcher = null;
    }
}
