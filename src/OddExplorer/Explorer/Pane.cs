using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OddExplorer.Engine;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace OddExplorer.Explorer;

/// <summary>
/// One place on the screen that shows a folder, the first page, the trash or what a search found, and remembers where it has
/// been. What is done with files is in <see cref="Commands"/>.
/// </summary>
internal sealed class Pane : Grid, IDisposable
{
    private const int MostFound = 10_000;
    private readonly ItemsView _items = new();
    private readonly StackPanel _message = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Visibility = Visibility.Collapsed };
    private readonly FolderModel _model;
    private readonly List<Visit> _visits = [];
    private readonly DispatcherTimer _slow = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private ColumnsView? _columns;
    private int _at = -1;
    private Visit? _returning;
    private IReadOnlyCollection<string>? _selectWhenThere;
    private long _selectUntil;
    private HashSet<Item> _chosenBefore = [];
    private string? _selectIn;
    /// <summary>What of the waited for ones was there and is chosen already.</summary>
    private HashSet<string>? _chosenHere;
    private SearchResults? _found;
    private int _searches;
    private bool _renameWhenThere, _openFirst;
    private readonly NarrowBar _narrow = new();
    private readonly ZipBar _zipBar = new();
    private readonly TrashBar _trashBar = new();
    private ZipFolder? _zip;
    private DateTime _zipChanged;
    private string? _zipProblem;
    private bool _readsZip;
    private bool _readsPhone;
    private Shell.PhoneTrouble? _phoneProblem;
    private CancellationTokenSource? _phoneReading;
    private readonly DispatcherTimer _phoneAgain = new() { Interval = TimeSpan.FromSeconds(3) };
    private int _phoneTries;

    /// <summary>A place with what was seen there, so that going back shows exactly that.</summary>
    private sealed class Visit(Location place)
    {
        public Location Place { get; set; } = place;
        public double Offset { get; set; }
        public IReadOnlyCollection<string> Selected { get; set; } = [];
    }

    public Pane(Workspace space, Location start)
    {
        Space = space;
        _model = new FolderModel(space.Explorer);
        Background = System.Windows.Media.Brushes.Transparent;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        SetRow(_items, 1);
        SetRow(_message, 1);
        Children.Add(_narrow);
        Children.Add(_zipBar);
        Children.Add(_trashBar);
        _trashBar.PutBackRequested += () => PutBackRequested?.Invoke();
        _trashBar.EmptyRequested += () => EmptyRequested?.Invoke();
        SelectionChanged += ShowTrashBar;
        _zipBar.Requested += () => ExtractRequested?.Invoke();
        Children.Add(_items);
        Children.Add(_message);
        _narrow.Changed += _model.Narrow;
        _narrow.Left += close =>
        {
            if (close)
                _narrow.Close();
            else if (_items.Chosen.Count == 0 && _items.Count > 0)
                _items.Select([_items.Items[0]]);
            FocusItems();
        };
        Prepare(_items, () => Folder);
        _items.SelectionChanged += () => SelectionChanged?.Invoke();
        _model.Changed += FolderChanged;
        _model.StateChanged += () => { ShowMessage(); ShowReading(); StateChanged?.Invoke(); };
        _model.Gone += () => { };
        _slow.Tick += (_, _) =>
        {
            _slow.Stop();
            // The files of the folder before must not stand under the name of this one.
            if (IsLate && Place.Kind is PageKind.Folder or PageKind.Zip or PageKind.Phone && _columns is null)
            {
                _items.Show(Arranged.Nothing, _items.View, fromTop: true);
                Arrived();
            }

            ShowMessage();
        };
        space.SettingsChanged += FollowSettings;
        space.Finder.Changed += FilesChanged;
        space.Finder.WordsRead += WordsRead;
        space.Jobs.Changed += JobsChanged;
        Places.Changed += PlacesChanged;
        Shell.Phones.Current.Changed += PhonesChanged;
        // Somebody unlocks it while this is on the screen, and a phone does not say that.
        _phoneAgain.Tick += (_, _) =>
        {
            _phoneAgain.Stop();
            if (Place.Kind == PageKind.Phone && _phoneProblem is not null)
                ShowPhone(isNew: false);
        };
        Go(start);
    }

    public Workspace Space { get; }
    public Location Place => _at < 0 ? Location.Home : _visits[_at].Place;

    /// <summary>The list that has the keyboard. In columns that is one of several.</summary>
    public ItemsView Items => _columns?.Active ?? _items;
    internal ColumnsView? Columns => _columns;
    public IEnumerable<ItemsView> Lists => _columns is null ? [_items] : [_items, .. _columns.All.Select(column => column.Items)];

    public EarlyName EarlyName { get; } = new();

    /// <summary>Where new files go: what the address says. In columns that is the last one, not the one with the keyboard. null on pages that are no folder.</summary>
    public string? Folder => Place.Kind == PageKind.Folder ? Place.Path : null;

    /// <summary>Whether what is in this folder is seen here. In columns that is so for each of them.</summary>
    public bool Shows(string folder) => Folder is { } own && (Finder.Same(own, folder) || _columns?.ListOf(folder) is not null);
    public IReadOnlyList<Item> Chosen => IsLate ? [] : Items.ChosenInOrder;

    /// <summary>What stands there still belongs to the place before, because this one is only being read. Nothing may be done with it.</summary>
    public bool IsLate { get; private set; }

    /// <summary>Enter was pressed in the search box before the results were there.</summary>
    public void OpenFirstWhenThere() => _openFirst = true;

    private void Arrived()
    {
        if (!IsLate)
            return;
        IsLate = false;
        SelectionChanged?.Invoke();
    }

    private void OpenFirst()
    {
        if (!_openFirst || _items.Count == 0)
            return;
        _openFirst = false;
        _items.Select([_items.Items[0]]);
        _items.OpenChosen(elsewhere: false);
    }
    public bool CanGoBack => _at > 0;
    public bool CanGoForward => _at < _visits.Count - 1;
    public ViewSettings View => _columns is not null ? _items.View with { View = ViewKind.Columns } : _items.View;
    public FolderModel Model => _columns?.Last ?? _model;
    public SearchResults? Found => _found;

    /// <summary>For looking for a name in this folder alone. In columns each has its own place in the alphabet, and typing goes there.</summary>
    public bool CanNarrow => Place.Kind == PageKind.Folder && _columns is null;
    public void Narrow()
    {
        if (CanNarrow)
            _narrow.Open();
    }

    internal NarrowBar NarrowBar => _narrow;

    /// <summary>Where someone was before, the last place first, and where Forward would go.</summary>
    public IReadOnlyList<(int Steps, Location Place)> Past(bool forward) => forward
        ? [.. Enumerable.Range(_at + 1, _visits.Count - _at - 1).Select(at => (at - _at, _visits[at].Place))]
        : [.. Enumerable.Range(0, Math.Max(0, _at)).Reverse().Select(at => (at - _at, _visits[at].Place))];

    public event Action? PlaceChanged;
    public event Action? SelectionChanged;
    public event Action? StateChanged;

    /// <summary>A folder that is to be opened somewhere else: in a new tab.</summary>
    public event Action<Location>? ElsewhereRequested;
    public event Action<Item>? ShowRequested;
    public event Action? InsideFilesRequested;
    public event Action<UIElement?>? MenuRequested;
    public event Action? PreviewRequested;
    public event Action? RenameRequested;
    public event Action? ExtractRequested;
    public event Action? PutBackRequested, EmptyRequested;
    internal TrashBar TrashButtons => _trashBar;

    private void ShowTrashBar()
    {
        // An empty one says so by itself.
        _trashBar.Visibility = Place.Kind == PageKind.Trash && _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _trashBar.PutBack.IsEnabled = Chosen.Any(item => item.Trashed?.From is not null);
    }


    /// <summary>Files were let go over a ZIP file.</summary>
    public event Action<string, IReadOnlyList<string>>? AddToZipRequested;

    /// <summary>Files were let go over a program.</summary>
    public event Action<string, IReadOnlyList<string>>? OpenWithRequested;
    public event Action<string, IReadOnlyList<string>, DropWish>? Dropped;
    public event Action<ItemsView, Item, string>? Renamed;
    public event Action<string>? Failed;

    /// <param name="folder">Where files go that are let go beside the others. Each column has its own.</param>
    private void Prepare(ItemsView items, Func<string?> folder)
    {
        items.OpenRequested += Open;
        items.MenuRequested += beside => MenuRequested?.Invoke(beside);
        items.PreviewRequested += () => PreviewRequested?.Invoke();
        items.RenameRequested += () => RenameRequested?.Invoke();
        items.EmptyDoubleClicked += () => { if (Space.Explorer.UpWithDoubleClick) Up(); };
        Follow(items);
        items.ViewChanged += Use;
        items.Renamed += (item, name) => Renamed?.Invoke(items, item, name);
        items.Seen = AskForSize;
        items.EarlyName = EarlyName;
        items.WhatWouldHappen = (target, files, wish) => target is { IsProgram: true } ? files is Loose ? null : DropWish.Copy : target is { TakesFiles: true } ? files is Loose or Packed ? null : DropWish.Copy : target?.OnPhone is null && (target?.Path ?? folder()) is { } to && Place.Kind is not (PageKind.Trash or PageKind.Zip) ? Commands.WishFor(to, files, wish, ItemsView.IsLent) : null;
        items.Dropped += (target, files, wish) =>
        {
            if (target is { IsProgram: true })
                OpenWithRequested?.Invoke(target.Path, files);
            else if (target is { TakesFiles: true })
                AddToZipRequested?.Invoke(target.Path, files);
            else if (target?.OnPhone is null && (target?.Path ?? folder()) is { } to && Place.Kind is not (PageKind.Trash or PageKind.Zip))
                Dropped?.Invoke(to, files, wish);
        };
        items.SpringOpened += target => Go(PlaceOf(target));
        items.DragBegins += () => _draggedFrom = Place;
        items.DragGivenUp += GoBackAfterDrag;
    }

    private Location? _draggedFrom;

    /// <summary>Folders open while something is held over them. When it is not let go there, nobody wanted to go there either.</summary>
    internal void GoBackAfterDrag()
    {
        var from = _draggedFrom;
        _draggedFrom = null;
        if (from is null)
            return;
        if (from != Place)
        {
            if (Past(forward: false).Where(visit => visit.Place == from).Select(visit => visit.Steps).FirstOrDefault() is < 0 and var steps)
                Step(steps);
            else
                Go(from);
        }

        DragGivenUp?.Invoke();
    }

    internal void DragBeganHere() => _draggedFrom = Place;

    public event Action? DragGivenUp;

    private void Follow(ItemsView items)
    {
        var chosen = Space.Explorer;
        (items.ShowsBoxes, items.HasSmallRows, items.OpensWithOneClick) = (chosen.ShowCheckBoxes, chosen.SmallRows, chosen.OpenWithOneClick);
    }

    // Going somewhere

    public void Go(Location place, IReadOnlyCollection<string>? select = null)
    {
        if (_at >= 0 && place == Place)
        {
            if (select is not null)
                SelectWhenThere(select);
            else
                Refresh();
            return;
        }

        Remember();
        // Typing in the search box is one step, not one for each letter.
        if (_at >= 0 && Place.Kind == PageKind.Search && place.Kind == PageKind.Search)
        {
            _visits[_at].Place = place;
        }
        else
        {
            if (_at >= 0)
                _visits.RemoveRange(_at + 1, _visits.Count - _at - 1);
            _visits.Add(new Visit(place));
            if (_visits.Count > 100)
                _visits.RemoveAt(0);
            _at = _visits.Count - 1;
        }

        _returning = null;
        Show(select);
    }

    public void Back() => Step(-1);
    public void Forward() => Step(1);

    public void Step(int by)
    {
        if (_at + by < 0 || _at + by >= _visits.Count)
            return;
        Remember();
        _at += by;
        _returning = _visits[_at];
        Show(null);
    }

    /// <summary>Up, with the folder selected that someone came from.</summary>
    public void Up()
    {
        if (Place.Parent is { } parent)
            Go(parent, Place.Kind is PageKind.Zip or PageKind.Phone ? [Place.Title] : Place.Kind == PageKind.Folder ? [Path.GetFileName(Path.TrimEndingDirectorySeparator(Place.Path)) is { Length: > 0 } name ? name : Place.Path] : null);
    }

    internal void Remember()
    {
        if (_at < 0 || IsLate || _returning is not null)
            return;
        _visits[_at].Offset = _items.Place;
        _visits[_at].Selected = [.. _items.Chosen.Take(1000).Select(item => Place.Kind == PageKind.Search ? item.Path : item.Name)];
    }

    private void Show(IReadOnlyCollection<string>? select)
    {
        _found = null;
        _searches++;
        _openFirst = false;
        IsLate = true;
        _narrow.Leave();
        _zipBar.Visibility = Place.Kind == PageKind.Zip ? Visibility.Visible : Visibility.Collapsed;
        ShowTrashBar();
        if (Place.Kind != PageKind.Zip)
            _zip = null;
        _phoneReading?.Cancel();
        _phoneAgain.Stop();
        _items.OnlyLends = Place.Kind == PageKind.Home;
        _items.ShowsExtensions = Space.Explorer.ShowExtensions;
        _items.ShowsFolders = Place.Kind is PageKind.Search or PageKind.Trash;
        _selectWhenThere = null;
        _renameWhenThere = false;
        if (select is not null)
            SelectWhenThere(select);
        var view = Place.Kind == PageKind.Folder ? Space.Memory.For(Place.Path) : null;
        bool hadKeys = IsKeyboardFocusWithin;
        UseColumns(view?.View == ViewKind.Columns);
        switch (Place.Kind)
        {
            case PageKind.Folder:
                if (_columns is not null)
                {
                    _columns.Open(Place.Path);
                    KeepKeys(hadKeys);
                    (IsLate, _returning) = (false, null);
                    break;
                }

                _model.Open(Place.Path, view!);
                _slow.Start();
                break;
            case PageKind.Home:
                ShowHome(isNew: true);
                break;
            case PageKind.Trash:
                ShowTrash(isNew: true);
                break;
            case PageKind.Zip:
                ShowZip(isNew: true);
                _slow.Start();
                break;
            case PageKind.Phone:
                (_phoneProblem, _phoneTries) = (null, 0);
                ShowPhone(isNew: true);
                _slow.Start();
                break;
            case PageKind.Search:
                _ = SearchAsync(isNew: true);
                break;
        }

        KeepKeys(hadKeys);
        ShowMessage();
        PlaceChanged?.Invoke();
        // While somebody types, the preview stays until the next results are there, a moment later.
        if (Place.Kind != PageKind.Search)
            SelectionChanged?.Invoke();
    }

    /// <summary>The list that had the keyboard is not the one that is seen now, or is gone.</summary>
    private void KeepKeys(bool hadKeys)
    {
        if (hadKeys && !Items.IsKeyboardFocusWithin)
            FocusItems();
    }

    private void UseColumns(bool columns)
    {
        if (!columns)
        {
            if (_columns is null)
                return;
            _columns.Close();
            Children.Remove(_columns);
            _columns = null;
            _items.Visibility = Visibility.Visible;
            return;
        }

        if (_columns is not null)
            return;
        _columns = new ColumnsView(Space, Prepare);
        _columns.SelectionChanged += () => SelectionChanged?.Invoke();
        _columns.Read += items =>
        {
            SelectWaiting(items);
            StateChanged?.Invoke(); // the number of files below
        };
        _columns.FolderChanged += folder =>
        {
            _visits[_at].Place = Location.Folder(folder);
            PlaceChanged?.Invoke();
        };
        SetRow(_columns, 1);
        Children.Insert(0, _columns);
        _narrow.Leave();
        _items.Visibility = Visibility.Collapsed;
    }

    private void FolderChanged(bool isNew)
    {
        if (Place.Kind != PageKind.Folder || _columns is not null)
            return;
        _slow.Stop();
        _items.Show(_model.Shown, _model.View, isNew || IsLate);
        Arrived();
        if (_model.State != FolderState.Loading)
            ComeBack();
        SelectWaiting(_items);
        ShowMessage();
        StateChanged?.Invoke();
    }

    /// <summary>The places that somebody was at in another window, which this folder comes from.</summary>
    public void TakePast(Pane other)
    {
        if (other._at < 0 || other.Place != Place)
            return;
        _visits.Clear();
        _visits.AddRange(other._visits);
        _at = other._at;
        _returning = _visits[_at];
        if (!IsLate)
            ComeBack();
    }

    /// <summary>After Back and Forward: what was chosen there, and how far it was scrolled.</summary>
    private void ComeBack()
    {
        if (_returning is not { } visit)
            return;
        _returning = null;
        _items.SelectNames(visit.Selected, scroll: false, arePaths: Place.Kind == PageKind.Search);
        _items.ScrollToOffset(visit.Offset);
    }

    /// <summary>Files that someone just made or copied here are selected as soon as they show up.</summary>
    /// <param name="folder">Where they are, when that can be another column than the one with the keyboard.</param>
    public void SelectWhenThere(IReadOnlyCollection<string> names, bool rename = false, string? folder = null)
    {
        // Who is typing what the files are called, or a name, goes on with that.
        if (!rename && (_narrow.Box.IsKeyboardFocusWithin || Items.IsRenaming))
            return;
        (_selectWhenThere, _selectUntil, _renameWhenThere, _selectIn) = (names, 0, rename, folder);
        _chosenBefore = [.. Chosen];
        _chosenHere = null;
        // What was just made has to be seen, also when it does not fit to what was typed.
        if (_narrow.IsOpen && names.Any(name => !Arranger.Fits(name, _narrow.Text)))
            _narrow.Close();
        SelectWaiting(folder is not null && _columns?.ListOf(folder) is { } list ? list : Items);
    }

    private void SelectWaiting(ItemsView items)
    {
        // The folder before can have a file of the same name.
        if (IsLate || _selectWhenThere is not { Count: > 0 } names || _selectIn is { } folder && _columns is { } columns && columns.ListOf(folder) is { } list && list != items)
            return;
        // The time counts from when the folder is there: a server can need longer than that for it.
        if (_selectUntil == 0 && (_columns is not null || _model.State != FolderState.Loading))
            _selectUntil = Environment.TickCount64 + 5000;
        if (_selectUntil > 0 && Environment.TickCount64 > _selectUntil)
        {
            _selectWhenThere = null;
            return;
        }

        // Somebody chose something else meanwhile. The next key must not hit other files.
        if (items.Chosen.Any(item => !_chosenBefore.Contains(item) && !names.Contains(item.Name)))
        {
            _selectWhenThere = null;
            return;
        }

        // The same when some of those that were chosen here are not chosen any more.
        if (_chosenHere is { } here && !here.IsSubsetOf(items.Chosen.Select(item => item.Name)))
        {
            _selectWhenThere = null;
            return;
        }

        bool hadKeys = Lists.Any(one => one.IsKeyboardFocusWithin);
        if (!items.SelectNames(names, scroll: _chosenHere is null))
            return;
        if (hadKeys && !items.IsKeyboardFocusWithin)
            items.Focus();
        if (items.Chosen.Count < names.Count)
        {
            _chosenHere = [.. items.Chosen.Select(item => item.Name)];
            return; // the others are still on their way
        }

        _selectWhenThere = null;
        if (_renameWhenThere && items.Current is { } item)
        {
            string typed = EarlyName.Take();
            if (typed.Length > 0)
                items.StartRename(item, item.IsFolder ? typed : typed + System.IO.Path.GetExtension(item.Name), goesOnAt: typed.Length);
            else
                items.StartRename(item);
            if (EarlyName.IsDone)
                items.EndRename(true);
        }

        _renameWhenThere = false;
    }

    // Pages that are no folder

    private void ShowHome(bool isNew)
    {
        int turn = _searches;
        // What stood there the last time comes at once. Asking about drives can take a moment when one of them sleeps.
        var last = Space.LastHome;
        // Nobody wants to see again what the app was just told to forget.
        if (last is not null && last.Groups.Any(group => group.Title == Words.T("Recent files")) && Space.Finder.Engine.RecentlyOpened(1).Count == 0)
            last = null;
        if (isNew && last is not null)
            ShowIt(last);
        Task.Run(() => KnownPlaces.Current.All(places => Use(Task.Run(() => HomePage.Build(places, Space.Finder)))));

        void Use(Task<Arranged> making) => making.ContinueWith(made => Dispatcher.BeginInvoke(() =>
        {
            if (turn != _searches)
                return;
            if (made.IsFaulted)
            {
                ShowNothing(made.Exception.GetBaseException());
                return;
            }

            var page = last is null ? made.Result : HomePage.Renew(last, made.Result);
            Space.LastHome = last = page;
            if (IsLate || !HomePage.IsSame(page, _items.Whole))
                ShowIt(page);
        }), TaskScheduler.Default);

        void ShowIt(Arranged page)
        {
            _items.Show(page, HomePage.View, isNew && IsLate);
            Arrived();
            ComeBack();
            SelectWaiting(_items);
            StateChanged?.Invoke();
        }
    }

    /// <summary>A page that could not be made. What stood there before belongs to another one.</summary>
    private void ShowNothing(Exception why)
    {
        AppDiagnostics.LogError("explorer.page", why);
        if (!IsLate)
            return;
        _items.Show(Arranged.Nothing, _items.View, fromTop: true);
        Arrived();
        ShowMessage();
        StateChanged?.Invoke();
    }

    private void ShowTrash(bool isNew)
    {
        int turn = _searches;
        var view = Space.Memory.For(Place.Saved) with { Group = GroupKey.None };
        Task.Run(() => TrashPage.Build(Space.Jobs, view, DateTime.UtcNow)).ContinueWith(made => Dispatcher.BeginInvoke(() =>
        {
            if (turn != _searches)
                return;
            if (made.IsFaulted)
            {
                ShowNothing(made.Exception.GetBaseException());
                return;
            }

            _items.Show(made.Result, view.View == ViewKind.Columns ? view with { View = ViewKind.Details } : view, isNew);
            Arrived();
            ComeBack();
            ShowTrashBar();
            ShowMessage();
            StateChanged?.Invoke();
        }), TaskScheduler.Default);
    }

    /// <summary>What is in a ZIP file. It is read again when the file is another one than before.</summary>
    private void ShowZip(bool isNew)
    {
        int turn = ++_searches;
        var place = Place;
        _readsZip = true;
        var (known, changed) = (_zip, _zipChanged);
        var view = Space.Memory.For("zip:");
        if (view.View == ViewKind.Columns)
            view = view with { View = ViewKind.Details };
        Task.Run(() =>
        {
            var now = System.IO.File.GetLastWriteTimeUtc(place.Path);
            var zip = known?.Path == place.Path && changed == now ? known : ZipFolder.Read(place.Path);
            return (Zip: zip, Changed: now, Page: ZipPage.Build(zip, place.Query, view, Space.Explorer, DateTime.UtcNow));
        }).ContinueWith(made => Dispatcher.BeginInvoke(() =>
        {
            if (turn != _searches)
                return;
            _slow.Stop();
            _readsZip = false;
            _zipProblem = made.IsFaulted ? JobsPanel.Why(ZipFolder.WhyNot(made.Exception.GetBaseException(), place.Path)) : made.Result.Page is null ? Words.T("This folder is not there anymore") : null;
            if (!made.IsFaulted)
                (_zip, _zipChanged) = (made.Result.Zip, made.Result.Changed);
            _zipBar.Extract.IsEnabled = _zipProblem is null && _zip is { Files: > 0 };
            _items.Show(_zipProblem is null ? made.Result.Page! : Arranged.Nothing, view, isNew);
            Arrived();
            ComeBack();
            SelectWaiting(_items);
            ShowMessage();
            StateChanged?.Invoke();
        }), TaskScheduler.Default);
    }

    /// <summary>What is in a folder of a phone. It can take as long as it wants, or never answer: the window does not wait for it.</summary>
    private void ShowPhone(bool isNew)
    {
        int turn = ++_searches;
        var place = Place;
        _phoneReading?.Cancel();
        _phoneAgain.Stop();
        var reading = _phoneReading = new CancellationTokenSource();
        _readsPhone = true;
        var view = Space.Memory.For("phone:");
        if (view.View == ViewKind.Columns)
            view = view with { View = ViewKind.Details };
        Task.Factory.StartNew(() => PhonePage.Build(place.Path, place.Query, Shell.Phones.Current.Read(place.Path, place.Query, reading.Token), view, Space.Explorer, DateTime.UtcNow),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ContinueWith(made => Dispatcher.BeginInvoke(() =>
        {
            var problem = made.Exception?.GetBaseException(); // looked at, also when nobody waits for it any more
            if (turn != _searches)
                return;
            _slow.Stop();
            _readsPhone = false;
            _phoneProblem = problem is null ? null : (problem as Shell.PhoneException)?.Why ?? Shell.PhoneTrouble.BrokeOff;
            _items.Show(problem is null ? made.Result : Arranged.Nothing, view, isNew);
            Arrived();
            ComeBack();
            SelectWaiting(_items);
            ShowMessage();
            StateChanged?.Invoke();
            if (_phoneProblem == Shell.PhoneTrouble.Locked && _phoneTries++ < 100) // five minutes, and not all day
                _phoneAgain.Start();
        }), TaskScheduler.Default);
    }

    private void PhonesChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (Place.Kind is PageKind.Home or PageKind.Phone)
            Refresh();
    });

    /// <summary>Where a folder of a list leads. One in a ZIP file or on a phone is no folder of the disk.</summary>
    private static Location PlaceOf(Item item) => item.OnPhone is { } phone ? Location.Phone(phone.Phone, phone.Inside) : item.InZip is { } inside ? Location.Zip(inside.Zip, inside.Inside) : item.IsZip ? Location.Zip(item.Path) : Location.Folder(item.Path);

    private ViewSettings _searchView = new() { Sort = SortKey.Folder, Columns = [SortKey.Modified, SortKey.Size] };
    private bool _searchSorted;

    private CancellationTokenSource? _searching;

    private async Task SearchAsync(bool isNew)
    {
        int turn = ++_searches;
        var place = Place;
        var filters = place.Filters ?? new Filters();
        var options = filters.ToOptions(place.Query, MostFound, !isNew);
        if (_searchSorted)
            options = new SearchOptions
            {
                Sort = _searchView.Sort switch { SortKey.Modified or SortKey.Created => SortBy.Modified, SortKey.Size => SortBy.Size, SortKey.Folder => SortBy.Path, _ => SortBy.Name },
                Descending = _searchView.Descending,
                Count = MostFound,
                IsRepeat = !isNew
            };
        (_walked, _isWalked) = (null, false);
        if (filters.Folder is { } within && !Space.Finder.Knows(within))
        {
            await WalkAsync(within, filters, place.Query, turn, isNew);
            return;
        }

        try
        {
            // Each side of each tab stops its own last search, and nobody else's.
            _searching?.Cancel();
            var stop = _searching = new CancellationTokenSource();
            var found = await Task.Run(() =>
            {
                try
                {
                    return Space.Finder.Engine.Search(filters.ToQuery(place.Query), options, stop.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                {
                    return null;
                }
            });
            if (found is null || turn != _searches)
                return;
            var known = isNew ? [] : _items.Items.ToDictionary(item => item.Path, StringComparer.Ordinal);
            var shown = new Arranged([.. found.Rows.Where(row => !row.IsGone).Select(Made)], []);
            // The search does not know what is inside of songs and pictures. What was found before stays until all of it is read.
            if (_searchSorted && ItemFacts.Has(_searchView.Sort))
            {
                var sorted = await SortFound(shown.Items, stop.Token);
                if (sorted is null || turn != _searches)
                    return;
                shown = sorted;
            }

            _found = found;
            _items.Show(shown, _searchSorted ? _searchView : _searchView with { Sort = (SortKey)(-1) }, isNew);
            Arrived();
            ComeBack();
            ShowMessage();
            StateChanged?.Invoke();
            OpenFirst();

            Item Made(SearchRow row)
            {
                if (!known.TryGetValue(row.Path, out var item))
                    return Item.Of(row);
                item.Update(Item.EntryOf(row));
                return item;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (turn != _searches)
                return;
            ShowNothing(ex);
            Failed?.Invoke(Words.T("The search did not work: {0}", ex.Message));
        }
    }

    private int? _foundRead;

    /// <summary>While something is read out of the files to sort by it: how much is done, in percent.</summary>
    public int? FactsRead => Place.Kind == PageKind.Search ? _foundRead : Place.Kind == PageKind.Folder && _columns is null ? _model.FactsRead : null;

    private void ShowReading() => _items.Header.Reading = FactsRead;

    private async Task<Arranged?> SortFound(Item[] items, CancellationToken ct)
    {
        int read = 0;
        var sorting = Arranger.ByFacts(items, _searchView, ct, done => Volatile.Write(ref read, done));
        try
        {
            while (await Task.WhenAny(sorting, Task.Delay(150)) != sorting && !ct.IsCancellationRequested)
            {
                _foundRead = (int)(100L * Volatile.Read(ref read) / Math.Max(1, items.Length));
                ShowReading();
                StateChanged?.Invoke();
            }

            return ct.IsCancellationRequested ? null : await sorting;
        }
        finally
        {
            _foundRead = null;
            ShowReading();
        }
    }

    /// <summary>For the line at the bottom.</summary>
    public string FoundText => _found is not { } found ? _walked is { } walked ? Words.T(walked == 1 ? "{0} result" : "{0} results", Words.Number(walked)) : ""
        : found.Total == 0 ? "" : found.ExactCount == 0 && found.UsedTypos ? Words.T("Nothing is called exactly that. These are close.")
        : found.Total > MostFound ? Words.T("The first {0} of {1} results", Words.Number(MostFound), Words.Number(found.Total))
        : Words.T(found.Total == 1 ? "{0} result" : "{0} results", Words.Number(found.Total));

    private int? _walked;

    /// <summary>A stick or a network folder that the list of files does not know is looked through on the spot.</summary>
    private async Task WalkAsync(string folder, Filters filters, string text, int turn, bool isNew)
    {
        // Only names are looked at here. Results that ignore what was asked for would be wrong ones.
        if (!FolderSearch.Can(text, filters))
        {
            (_walked, _isWalked) = (0, true);
            _items.Show(Arranged.Nothing, _searchView with { Sort = (SortKey)(-1) }, isNew);
            Arrived();
            ShowMessage();
            StateChanged?.Invoke();
            return;
        }

        var items = new List<Item>();
        var names = new NaturalOrder(LocalizationService.CurrentCulture);
        using var stop = new CancellationTokenSource();
        var walking = Task.Run(() => FolderSearch.Find(folder, text, filters, MostFound, item => { lock (items) items.Add(item); }, stop.Token));
        int shown = -1;
        while (true)
        {
            bool isDone = await Task.WhenAny(walking, Task.Delay(shown < 0 ? 100 : 400)) == walking;
            if (turn != _searches)
            {
                stop.Cancel();
                return;
            }

            Item[] now;
            lock (items)
                now = [.. items.OrderBy(item => item.Name, names)];
            if (now.Length != shown || isDone)
            {
                _walked = shown = now.Length;
                _items.Show(new Arranged(now, []), _searchView with { Sort = (SortKey)(-1) }, isNew);
                isNew = false;
                Arrived();
                StateChanged?.Invoke();
                OpenFirst();
            }

            if (!isDone)
                continue;
            _isWalked = true;
            ComeBack();
            ShowMessage();
            return;
        }
    }

    private bool _isWalked;

    /// <summary>What is searched for is written inside of files.</summary>
    public bool IsForWords => Place is { Kind: PageKind.Search } && InsideFiles.IsAsked(Place.Query, Place.Filters is { InsideFiles: true });

    private void WordsRead()
    {
        if (IsForWords)
            FilesChanged();
        StateChanged?.Invoke();
    }

    private void FilesChanged()
    {
        if (Place.Kind == PageKind.Search && _walked is null && IsVisible && !_items.IsRenaming)
            _ = SearchAsync(isNew: false);
        // The sizes of the folders in sight. Not at every change: some programs write all the time.
        else if (Place.Kind == PageKind.Folder && IsVisible && !_measuresSoon)
        {
            long since = Environment.TickCount64 - _measured;
            if (since > 2000)
            {
                MeasureInSight();
                return;
            }

            // The last change counts too, or the size from the middle of a copy stays there.
            _measuresSoon = true;
            Task.Delay((int)(2100 - since)).ContinueWith(_ => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _measuresSoon = false;
                if (Place.Kind == PageKind.Folder && IsVisible)
                    MeasureInSight();
            }), TaskScheduler.Default);
        }
    }

    private void MeasureInSight()
    {
        _measured = Environment.TickCount64;
        foreach (var item in _items.InSight)
            if (item is { IsFolder: true, FolderSize: not null })
                MeasureAgain(item); // also one that the list did not know yet when it was asked for
            else
                AskForSize(item);
    }

    private long _measured;
    private bool _measuresSoon;
    private int _finishedJobs;

    /// <summary>The trash says nothing by itself. What this app does with it is known.</summary>
    private void JobsChanged()
    {
        int finished = Space.Jobs.All.Count(job => job.IsFinished);
        if (Interlocked.Exchange(ref _finishedJobs, finished) != finished)
            Dispatcher.BeginInvoke(() =>
            {
                if (Place.Kind == PageKind.Trash)
                    ShowTrash(isNew: false);
                else if (Place.Kind == PageKind.Folder && _message.Visibility == Visibility.Visible)
                    ShowMessage();
            });
    }

    private void PlacesChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (Place.Kind == PageKind.Home)
            ShowHome(isNew: false);
    });

    // What is shown

    public void Use(ViewSettings view)
    {
        switch (Place.Kind)
        {
            case PageKind.Folder:
                Space.Memory.Keep(Place.Path, view);
                bool columns = view.View == ViewKind.Columns;
                if (columns != (_columns is not null))
                {
                    var chosen = Items.Chosen.Select(item => item.Name).ToList();
                    bool hadKeys = IsKeyboardFocusWithin;
                    UseColumns(columns);
                    if (columns)
                    {
                        _columns!.Open(Place.Path);
                        SelectWhenThere(chosen);
                    }
                    else
                    {
                        _model.Open(Place.Path, view);
                        SelectWhenThere(chosen);
                    }

                    KeepKeys(hadKeys);

                    PlaceChanged?.Invoke();
                }
                else if (_columns is not null)
                {
                    _columns.Use(view);
                }
                else
                {
                    _model.Use(view);
                }

                break;
            case PageKind.Search:
                bool otherOrder = (view.Sort, view.Descending) != (_items.View.Sort, _items.View.Descending);
                _searchSorted |= otherOrder;
                _searchView = view.View == ViewKind.Columns ? view with { View = ViewKind.Details } : view with { Group = GroupKey.None };
                _ = SearchAsync(isNew: otherOrder);
                break;
            case PageKind.Trash:
                Space.Memory.Keep(Place.Saved, view);
                ShowTrash(isNew: false);
                break;
            case PageKind.Zip:
                Space.Memory.Keep("zip:", view);
                ShowZip(isNew: false);
                break;
            case PageKind.Phone:
                Space.Memory.Keep("phone:", view);
                ShowPhone(isNew: false);
                break;
        }

        StateChanged?.Invoke();
    }

    public void Refresh()
    {
        switch (Place.Kind)
        {
            case PageKind.Folder when _columns is not null:
                _columns.Refresh();
                break;
            case PageKind.Folder:
                _model.Refresh();
                break;
            case PageKind.Home:
                ShowHome(isNew: false);
                break;
            case PageKind.Trash:
                ShowTrash(isNew: false);
                break;
            case PageKind.Zip:
                ShowZip(isNew: false);
                break;
            case PageKind.Phone:
                ShowPhone(isNew: false);
                ShowMessage();
                break;
            case PageKind.Search:
                _ = SearchAsync(isNew: false);
                break;
        }
    }

    private void FollowSettings()
    {
        if (!Space.Explorer.ShowFolderSizes)
            foreach (var folder in _items.Items.Where(item => item.IsFolder && item.InZip is null))
                folder.FolderSize = null;
        foreach (var items in Lists)
        {
            items.ShowsExtensions = Space.Explorer.ShowExtensions;
            Follow(items);
            items.LayOutAgain();
        }

        Refresh();
    }

    /// <summary>The search knows how much is in a folder. Explorers that do not have a list like that have to count it again each time.</summary>
    private void AskForSize(Item item)
    {
        if (!item.IsFolder || item.FolderSize is not null || !Space.Explorer.ShowFolderSizes || _items.View.View != ViewKind.Details || Place.Kind is PageKind.Trash or PageKind.Phone)
            return;
        // While the files are read for the first time, most of what is in it is missing yet.
        if (Space.Finder.Engine.Status.State is EngineState.Loading or EngineState.Scanning)
            return;
        item.FolderSize = -1; // asked for
        MeasureAgain(item);
    }

    private void MeasureAgain(Item item) =>
        Task.Run(() => Space.Finder.Engine.FolderSize(item.Path)).ContinueWith(size =>
        {
            if (size is { IsCompletedSuccessfully: true, Result: { } bytes } && item.FolderSize != bytes)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (item.FolderSize is null)
                        return; // the setting was turned off meanwhile
                    item.FolderSize = bytes;
                    _items.ShowAgain(item);
                });
        }, TaskScheduler.Default);

    private void Open(IReadOnlyList<Item> items, bool elsewhere)
    {
        if (Place.Kind == PageKind.Trash || IsLate)
            return;
        // A ZIP file is looked into like a folder, unless it is one of many files that are opened.
        var folders = items.Where(item => item.Opens || item.IsZip && !item.IsElsewhere && items.Count == 1).ToList();
        if (folders.Count == 1 && items.Count == 1 && !elsewhere)
        {
            // In columns it is open already, beside this one. Then it goes on in there, as with the right arrow.
            if (_columns is not null && !folders[0].IsZip && Folder is { } open && Finder.Same(open, folders[0].Path))
            {
                _columns.Step(1);
                return;
            }

            Go(PlaceOf(folders[0]));
            return;
        }

        // "Somewhere else" for a file that was found is the folder it is in.
        if (elsewhere && Place.Kind == PageKind.Search && items is [{ IsElsewhere: false } found] && !folders.Contains(found))
        {
            ShowRequested?.Invoke(found);
            return;
        }

        const int most = 15; // nobody wants to open 500 by accident
        foreach (var folder in folders.Take(most))
            ElsewhereRequested?.Invoke(PlaceOf(folder));
        foreach (var file in items.Where(item => !folders.Contains(item)).Take(most))
            OpenFile(file);
        if (folders.Count > most || items.Count - folders.Count > most)
            Failed?.Invoke(Words.T("Only the first {0} were opened", Words.Number(most)));
    }

    private void OpenFile(Item file) => Task.Run(() =>
    {
        try
        {
            if (file.OnPhone is { } phone)
            {
                if (file.Size > Unpacked.MostInPassing)
                    Dispatcher.BeginInvoke(() => Failed?.Invoke(phone.Doing));
                string real = OnPhone.One(phone);
                if (file.IsZip)
                    Dispatcher.BeginInvoke(() => Go(Location.Zip(real)));
                else
                    FileActions.Open(real);
                return;
            }

            if (file.InZip is { } packed)
            {
                string unpacked = Unpacked.One(packed.Zip, packed.Inside);
                if (file.IsZip)
                    Dispatcher.BeginInvoke(() => Go(Location.Zip(unpacked)));
                else
                    FileActions.Open(unpacked);
                return;
            }

            // A shortcut to a folder: Windows would show that in its own explorer.
            if (OperatingSystem.IsWindows() && file.Extension.Equals("lnk", StringComparison.OrdinalIgnoreCase) && Shortcuts.TargetOf(file.Path) is { } target && System.IO.Directory.Exists(target))
            {
                Dispatcher.BeginInvoke(() => Go(Location.Folder(target)));
                return;
            }

            FileActions.Open(file.Path);
            Space.Finder.Engine.RecordOpened(file.Path, Place.Kind == PageKind.Search ? Place.Query : null);
        }
        catch (Exception ex)
        {
            Dispatcher.BeginInvoke(() => Failed?.Invoke(ex is Shell.PhoneException { Why: var why } ? PhonePage.Why(why) : file.InZip is { } packed ? JobsPanel.Why(ZipFolder.WhyNot(ex, packed.Zip)) : ex.Message));
        }
    });

    // What stands where the files would be

    private void ShowMessage()
    {
        _message.Children.Clear();
        _message.Visibility = Visibility.Collapsed;
        if (_columns is not null)
            return;
        switch (Place.Kind)
        {
            case PageKind.Folder when _model.State == FolderState.Problem:
                Say(WhyNot(_model.Problem ?? FolderProblem.Other), Words.T(_model.Problem switch
                {
                    FolderProblem.Offline => "The other computer does not answer. It may be off, or there is no connection.",
                    FolderProblem.NotReady => "Put a disk in, or connect the drive again.",
                    FolderProblem.NoAccess when OperatingSystem.IsMacOS() => "You can allow it in System Settings, under Privacy & Security, Files and Folders.",
                    _ => ""
                }), ("Try again", Refresh));
                break;
            case PageKind.Folder when _model.State == FolderState.Loading:
                if (!_slow.IsEnabled && _items.Count == 0)
                    Say(Words.T("Opening the folder"), "");
                break;
            case PageKind.Folder when !_model.IsSettled:
                break;
            case PageKind.Folder when _model.Shown.Items.Length == 0 && _model.Filter.Length > 0:
                Say(Words.T("Nothing here is called that"), "");
                break;
            case PageKind.Folder when _model.Shown.Items.Length == 0 && Shell.Phones.AtFolder(Place.Path) is not null:
                Say(PhonePage.Why(Shell.PhoneTrouble.Locked), PhonePage.WhatHelps(Shell.PhoneTrouble.Locked), ("Try again", Refresh));
                break;
            case PageKind.Folder when _model.Shown.Items.Length == 0 && _items.Count == 0 && !_items.HasGroups && Space.Jobs.All.Any(job => !job.IsFinished && job.ToFolder is { Length: > 0 } to && Finder.Same(to, Place.Path)):
                Say(Words.T("Files are on their way"), Words.T("Each one shows up here when it is complete."));
                break;
            case PageKind.Folder when _model.Shown.Items.Length == 0 && _items.Count == 0 && !_items.HasGroups:
                Say(Words.T("This folder is empty"), _model.Hidden > 0 ? Words.Count(_model.Hidden, "There is one hidden file.", "There are {0} hidden files.") : Words.T("Drop files here, or paste them."));
                break;
            case PageKind.Phone when _phoneProblem is { } trouble:
                Say(PhonePage.Why(trouble), PhonePage.WhatHelps(trouble), ("Try again", Refresh));
                break;
            case PageKind.Phone when _readsPhone:
                if (!_slow.IsEnabled && _items.Count == 0)
                    Say(Words.T("Asking {0}", Location.NameOfPhone(Place.Path)), Words.T("A phone can take a moment for a large folder."));
                break;
            case PageKind.Phone when _items.Count == 0:
                Say(Words.T("There is nothing in it"), Words.T("If something is missing, unlock the phone and allow access."));
                break;
            case PageKind.Zip when _readsZip:
                if (!_slow.IsEnabled && _items.Count == 0)
                    Say(Words.T("Opening the ZIP file"), "");
                break;
            case PageKind.Zip when _zipProblem is { } problem:
                Say(problem, "", ("Try again", Refresh));
                break;
            case PageKind.Zip when _items.Count == 0:
                Say(Words.T("There is nothing in it"), "");
                break;
            case PageKind.Trash when _items.Count == 0:
                Say(Words.T(Words.OnWindows ? "The Recycle Bin is empty" : "The Trash is empty"), "");
                break;
            case PageKind.Search when _isWalked && _walked == 0 && !FolderSearch.Can(Place.Query, Place.Filters ?? new Filters()):
                Say(Words.T("Words inside files are not searched here"), Words.T("This folder is not in the list of your files. You can add it in Settings, under Search."));
                break;
            case PageKind.Search when _isWalked && _walked == 0:
                Say(Words.T("Nothing found"), Words.T("Try fewer letters or another word."), LookInside);
                break;
            case PageKind.Search when _found is { Total: 0 } && IsForWords && Place.Filters?.Folder is { } unread && !InsideFiles.Covers(Space.Settings.Settings, unread):
                Say(Words.T("Words inside files are not searched here"), Words.T("OddExplorer has to read the files of this folder once."), LookInside);
                break;
            case PageKind.Search when _found is { Total: 0 } && IsForWords && InsideFiles.Reading(Space.Finder) is not null:
                Say(Words.T("Not found yet"), Words.T("The files are still being read for the words in them. New results appear here by themselves."));
                break;
            case PageKind.Search when _found is { Total: 0 }:
                Say(Words.T("Nothing found"), Space.Finder.Engine.Status.State is EngineState.Scanning or EngineState.Loading ? Words.T("The list of your files is still being made. Try again in a moment.") : Words.T("Try fewer letters or another word."), LookInside);
                break;
        }
    }

    /// <summary>Nobody guesses that words inside files are found too, but only in folders that were chosen for it.</summary>
    private (string, Action)? LookInside
    {
        get
        {
            var filters = Place.Filters ?? new Filters();
            bool isRead = filters.Folder is { } within ? InsideFiles.Covers(Space.Settings.Settings, within) : Space.Settings.Settings.ContentFolders.Count > 0;
            return Place is not { Kind: PageKind.Search, Query.Length: > 0 } || _isWalked || filters.InsideFiles && isRead ? null : ("Look inside files", () =>
            {
                if (!isRead && filters.Folder is { } folder && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) is not null)
                {
                    if (!Asks(Words.T("Look inside the files of “{0}”?", Location.Folder(folder).Title),
                            Words.T("OddExplorer reads them once, which can take a while, and keeps the words on {0} only. You can stop it in Settings.", Words.T(Words.Here)), Words.T("Look inside")))
                        return;
                    InsideFiles.Add(Space.Finder, Space.Settings, folder);
                }
                else if (!isRead)
                {
                    InsideFilesRequested?.Invoke();
                    return;
                }

                Go(Place with { Filters = filters with { InsideFiles = true } });
            });
        }
    }

    /// <summary>The window asks the person.</summary>
    public Func<string, string, string, bool> Asks { get; set; } = (_, _, _) => false;

    /// <summary>For tests: what stands there instead of files.</summary>
    internal Button? MessageButton => _message.Visibility == Visibility.Visible ? _message.Children.OfType<Button>().FirstOrDefault() : null;
    internal string Message => _message.Visibility == Visibility.Visible ? AutomationProperties.GetName(_message) : "";

    public static string WhyNot(FolderProblem problem) => Words.T(problem switch
    {
        FolderProblem.Gone => "This folder is not there anymore",
        FolderProblem.NoAccess => "You may not open this folder",
        FolderProblem.NotReady => "This drive is empty",
        FolderProblem.Offline => "This place can't be reached",
        FolderProblem.TooLong => "The way to this folder is too long for this system",
        _ => "This folder can't be opened"
    });

    private void Say(string title, string text, (string Name, Action Do)? action = null)
    {
        Button? button = null;
        if (action is { } offered)
        {
            button = new Button { Content = Words.T(offered.Name) };
            button.Click += (_, _) => offered.Do();
        }

        EmptyPage.Fill(_message, title, text, button);
        // An empty folder still takes files and has a menu.
        _message.IsHitTestVisible = action is not null;
        _message.Visibility = Visibility.Visible;
        AutomationProperties.SetName(_message, title);
    }

    /// <summary>Between columns, where the list itself has no left and right.</summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Keyboard.Modifiers != ModifierKeys.None || Items.IsRenaming)
            return;
        if (e.Key == Key.Escape && _narrow.IsOpen && Items.IsKeyboardFocusWithin)
        {
            _narrow.Close();
            e.Handled = true;
        }

        if (_columns is null || e.Key is not (Key.Left or Key.Right))
            return;
        // Also at the first and the last column: otherwise the keys would go on to the buttons above.
        _columns.Step(e.Key == Key.Right ? 1 : -1);
        e.Handled = true;
    }

    public void FocusItems() => Items.Focus();

    public void Dispose()
    {
        Space.SettingsChanged -= FollowSettings;
        Space.Finder.Changed -= FilesChanged;
        Space.Finder.WordsRead -= WordsRead;
        Space.Jobs.Changed -= JobsChanged;
        Places.Changed -= PlacesChanged;
        Shell.Phones.Current.Changed -= PhonesChanged;
        _phoneReading?.Cancel();
        _phoneAgain.Stop();
        _slow.Stop();
        _columns?.Close();
        _model.Dispose();
    }
}
