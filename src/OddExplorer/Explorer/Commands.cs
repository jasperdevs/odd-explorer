using System.IO;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddSnap.UI;

namespace OddExplorer.Explorer;

/// <summary>What the commands need from the window they are used in.</summary>
internal interface ICommandsHost
{
    Pane Active { get; }
    Pane? Other { get; }
    void Say(string sentence, bool canUndo = false, string? command = null);
    bool Ask(string title, string message, string answer, bool danger);
    void Follow(Job job);

    /// <param name="done">What is said when it is done, instead of the usual sentence.</param>
    void Follow(Job job, Func<string>? done);
    void ShowRenameMany(IReadOnlyList<Item> items);

    /// <summary>Out of the trash and gone, after a question.</summary>
    void DeleteTrashed(Pane pane, IReadOnlyList<Item> items);

    /// <summary>Files that are cut look pale everywhere, on both sides and in all tabs.</summary>
    void ShowCut(IReadOnlyCollection<string> paths);
}

/// <summary>
/// Everything that can be done with files, the same for the keyboard, the menus and dragging. Each goes through the one
/// queue, so each can be undone.
/// </summary>
internal sealed class Commands(ICommandsHost host, Workspace space)
{
    private FileJobs Jobs => space.Jobs;
    private Pane Pane => host.Active;
    private string? Folder => Pane.Folder;
    private bool IsTrash => Pane.Place.Kind == PageKind.Trash;

    private bool IsZip => Pane.Place.Kind == PageKind.Zip;

    /// <summary>What was chosen inside a ZIP file. That is not on the disk yet.</summary>
    private Packed? InZip => IsZip && Pane.Chosen is { Count: > 0 } chosen ? Packed.Of(chosen) : null;

    private bool IsPhone => Pane.Place.Kind == PageKind.Phone;

    /// <summary>The same on a phone.</summary>
    private OnPhone? ChosenOnPhone => IsPhone && Pane.Chosen is { Count: > 0 } chosen ? OnPhone.Of(chosen) : null;

    private string[] Chosen => IsTrash || IsZip || IsPhone ? [] : [.. Pane.Chosen.Where(item => item.OnPhone is null).Select(item => item.Path)];

    /// <summary>The drives of the first page can be opened and copied from, not renamed or deleted.</summary>
    public bool CanChange => Pane.Place.Kind is PageKind.Folder or PageKind.Search && Pane.Chosen.Count > 0;
    public bool CanPutHere => Folder is not null;

    private void Try(Action what)
    {
        try
        {
            what();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            AppDiagnostics.LogWarning("explorer.command", ex.GetType().Name);
            host.Say(ex.Message);
        }
    }

    /// <summary>true: this is a ZIP file or a phone, and somebody was told what to do instead.</summary>
    private bool IsReadOnly()
    {
        if (IsZip)
            host.Say(Words.T("Nothing can be changed inside a ZIP file. Extract it first."));
        if (IsPhone)
            host.Say(Words.T("Nothing can be changed on a phone from here, because it could not be undone. Copy files out of it instead."));
        return IsZip || IsPhone;
    }

    public void Copy(bool cut) => Try(() =>
    {
        if (InZip is { } packed)
        {
            Told(packed.Copy(ex => host.Say(JobsPanel.Why(ZipFolder.WhyNot(ex, packed.Zip)))), [],
                packed.Count == 1 ? Words.T("{0} is copied when you paste it", Path.GetFileName(packed[0])) : Words.T("{0} are copied when you paste them", Words.Number(packed.Count)));
            return;
        }

        if (ChosenOnPhone is { } phone)
        {
            Told(phone.Copy(), [],
                phone.Count == 1 ? Words.T("{0} is copied when you paste it", Path.GetFileName(phone[0])) : Words.T("{0} are copied when you paste them", Words.Number(phone.Count)));
            return;
        }

        if (Chosen is not { Length: > 0 } paths || cut && !CanChange)
            return;
        Told(FileClipboard.Current.Put(paths, cut), cut ? paths : [],
            paths.Length == 1 ? Words.T(cut ? "{0} is moved when you paste it" : "{0} is copied when you paste it", Path.GetFileName(paths[0])) : Words.T(cut ? "{0} are moved when you paste them" : "{0} are copied when you paste them", Words.Number(paths.Length)));
    });

    /// <summary>Nothing is said to be copied before it is. When another program holds the clipboard, the window does not wait for that.</summary>
    private void Told(Task put, IReadOnlyCollection<string> cut, string sentence)
    {
        if (!put.IsCompleted)
            Task.WaitAny([put], 50);
        if (put.IsCompleted)
            Tell();
        else
            put.ContinueWith(_ => Pane.Dispatcher.BeginInvoke(() => Try(Tell)), TaskScheduler.Default);

        void Tell()
        {
            put.GetAwaiter().GetResult();
            host.ShowCut(cut);
            host.Say(sentence);
        }
    }

    /// <param name="move">On a Mac files are not cut: they are copied, and moved when Option is held while pasting.</param>
    /// <param name="into">The chosen folder, instead of the one that is open.</param>
    public void Paste(bool move = false, string? into = null) => Try(() =>
    {
        if ((into ?? Folder) is not { } folder)
        {
            IsReadOnly();
            return;
        }

        if (FileClipboard.Current.Get() is not { } files)
        {
            if (FileClipboard.Current.IsBusy)
                throw new System.IO.IOException(Words.T("The clipboard is busy. Try again in a moment."));
            if (FileClipboard.Current.GetLoose() is not { } loose || !Bring(Pane, folder, loose, isPasted: true))
                host.Say(Words.T("There are no copied files"));
            return;
        }

        if (OnPhone.Copied(files.Paths) is { } phone)
        {
            Bring(Pane, folder, phone);
            return;
        }

        if (Packed.Copied(files.Paths) is { } packed)
        {
            Watch(Jobs.Extract(packed.Zip, packed.Inside, folder, Options), Pane, folder);
            return;
        }

        bool cut = files.Cut || move;
        // Pasted where they are already: moving does nothing, and copying makes another one beside each.
        bool isSame = files.Paths.All(path => Finder.Same(Path.GetDirectoryName(path) ?? "", folder));
        if (cut && isSame)
        {
            host.ShowCut([]);
            return;
        }

        var job = cut ? Jobs.Move(files.Paths, folder, Options) : isSame ? Jobs.Duplicate(files.Paths) : Jobs.Copy(files.Paths, folder, Options);
        Watch(job, Pane, folder);
        var window = Pane.Dispatcher;
        if (cut)
        {
            // Only when all of them went: what was skipped or did not work can be pasted again.
            job.Completion.ContinueWith(_ =>
            {
                if (files.Paths.Any(path => File.Exists(path) || Directory.Exists(path)))
                    return;
                window.BeginInvoke(() => Try(() =>
                {
                    if (FileClipboard.Current.Get() is not { } now || !now.Paths.SequenceEqual(files.Paths))
                        return; // something else was copied meanwhile
                    FileClipboard.Current.Moved();
                    host.ShowCut([]);
                }));
            }, TaskScheduler.Default);
        }
    });

    /// <summary>The one folder that is chosen, when something can be put into it.</summary>
    public string? ChosenFolder => !IsTrash && Pane.Chosen is [{ Opens: true } one] ? one.Path : null;

    private JobOptions Options => new(Verify: space.Explorer.CheckCopies);

    public void PasteLinks() => Try(() =>
    {
        if (Folder is { } folder && FileClipboard.Current.Get() is { } files)
            Watch(Jobs.Link(files.Paths, folder), Pane, folder);
    });

    public void Duplicate()
    {
        if (!IsReadOnly() && CanChange)
            Watch(Jobs.Duplicate(Chosen), Pane, Folder);
    }

    public void Delete(bool forever = false) => Try(() =>
    {
        if (IsTrash)
        {
            host.DeleteTrashed(Pane, Pane.Chosen);
            return;
        }

        if (IsReadOnly() || !CanChange)
            return;
        var paths = Chosen;
        string what = paths.Length == 1 ? Path.GetFileName(paths[0]) : Words.T("{0} files and folders", Words.Number(paths.Length));
        // Deleting forever always asks, in the queue itself.
        if (!forever && space.Explorer.AskBeforeDelete && !host.Ask(paths.Length == 1 ? "Delete this?" : "Delete these?", what + "\n\n" + Words.T(Words.OnWindows ? "You can get it back from the Recycle Bin." : "You can get it back from the Trash."), "Delete", danger: true))
        {
            return;
        }

        // What comes after the deleted files is chosen, so that one after the other can go.
        var items = Pane.Items;
        int last = Pane.Chosen.Max(items.RowOf);
        var next = Enumerable.Range(last + 1, Math.Max(0, Math.Min(1, items.Count - last - 1))).Concat(Enumerable.Range(0, last + 1).Reverse()).Select(row => items.Items[row]).FirstOrDefault(item => !items.Chosen.Contains(item));
        var pane = Pane;
        var job = Jobs.Delete(paths, forever);
        host.Follow(job);
        When(job, () =>
        {
            // The deleted ones may still be in the list for a moment. What is still there after a No stays chosen: the next Delete must not hit another file.
            if (job.State == JobState.Done && pane.Chosen.All(item => paths.Contains(item.Path)) && next is not null && items.RowOf(next) >= 0)
                items.Select([next], scroll: false);
        });
    });

    /// <summary>One in its place, several in a window that shows the new names first.</summary>
    public void Rename()
    {
        if (IsReadOnly() || !CanChange)
            return;
        if (Pane.Chosen.Count > 1)
            host.ShowRenameMany(Pane.Chosen);
        else
            Pane.Items.StartRename(Pane.Chosen[0]);
    }

    /// <param name="pane">Where it was typed. A click into the other side ends the typing and makes that side the active one.</param>
    public void RenameTo(Pane pane, ItemsView items, Item item, string name) => Try(() =>
    {
        string folder = item.Folder;
        // Looked at beside the window: the folder can be on the network.
        Task.Run(() => Names.Check(folder, name, ignoreExisting: false, itself: item.Name)).ContinueWith(found => pane.Dispatcher.BeginInvoke(() => Try(() =>
        {
            if (found is { IsCompletedSuccessfully: true, Result: { } problem })
            {
                items.ShowAgain(item);
                // What was typed stays there, to be made right.
                // Not when the next name is being typed already.
                if (!items.IsRenaming)
                    items.StartRename(item, name);
                host.Say(WhyNot(problem, name));
                return;
            }

            var job = Jobs.Rename(item.Path, name);
            host.Follow(job);
            When(job, () =>
            {
                if (!job.HasChanged)
                    items.ShowAgain(item);
                if (job.Problems.Count == 0 && pane.Folder is not null && pane.Chosen.All(one => one == item || one.Name == name))
                    pane.SelectWhenThere([name], folder: item.Folder);
            });
        })), TaskScheduler.Default);
    });

    public static string WhyNot(NameProblem problem, string name) => problem switch
    {
        NameProblem.Empty => Words.T("Type a name."),
        NameProblem.Letters => Words.T(OperatingSystem.IsWindows() ? "A name can't have any of these: \\ / : * ? \" < > |" : "A name can't have a / in it."),
        NameProblem.Reserved => Words.T("Windows keeps this name for itself."),
        NameProblem.EndsWithDotOrSpace => Words.T("A name can't end with a dot or a space."),
        NameProblem.TooLong => Words.T("This name is too long."),
        NameProblem.Exists => Words.T("There is already something called {0} in this folder.", name),
        _ => Words.T("This name is not possible here.")
    };

    public void NewFolder(bool withChosen = false) => Try(() =>
    {
        if (IsReadOnly() || Folder is not { } folder)
            return;
        // When the name is taken, the queue finds the next one, and Results has it.
        var pane = Pane;
        string[] inside = withChosen ? Chosen : [];
        // Beside them. In columns a chosen folder is open, and it can't go into itself.
        if (inside.Length > 0)
            folder = pane.Chosen[0].Folder;
        pane.EarlyName.Await();
        var job = Jobs.NewFolder(folder, Words.T("New folder"));
        host.Follow(job);
        When(job, () =>
        {
            if (job.Problems.Count > 0 || job.Results.Count == 0)
            {
                pane.EarlyName.Forget();
                return;
            }

            string name = Path.GetFileName(job.Results[0]);
            if (inside.Length > 0)
            {
                pane.Space.MadeForFiles.Add(job.Results[0]);
                host.Follow(Jobs.Move(inside, job.Results[0], Options));
            }

            pane.SelectWhenThere([name], rename: true, folder);
        });
    });

    public void NewFile() => NewFile(Words.T("New text file") + ".txt", default);

    /// <summary>One that an app of this computer has a beginning for.</summary>
    public void NewFile(NewFileKind kind)
    {
        var window = Pane.Dispatcher;
        Task.Run(kind.Content).ContinueWith(read => window.BeginInvoke(() =>
        {
            if (read is { IsCompletedSuccessfully: true, Result: { } content })
                NewFile(kind.FileName ?? LooseNames.Clean(Words.T("New {0}", kind.Name)) + kind.Extension, content);
            else
                host.Say(Words.T("The app has nothing to begin with for this kind of file"));
        }), TaskScheduler.Default);
    }

    private void NewFile(string name, ReadOnlyMemory<byte> content) => Try(() =>
    {
        if (Folder is not { } folder)
            return;
        var pane = Pane;
        pane.EarlyName.Await();
        var job = Jobs.NewFile(folder, name, content);
        host.Follow(job);
        When(job, () =>
        {
            if (job.Problems.Count == 0 && job.Results.Count > 0)
                pane.SelectWhenThere([Path.GetFileName(job.Results[0])], rename: true, folder);
            else
                pane.EarlyName.Forget();
        });
    });

    public void CopyPath() => Try(() =>
    {
        string[] paths = Chosen is { Length: > 0 } chosen ? chosen : InZip is { } packed ? [.. packed] : ChosenOnPhone is { } phone ? [.. phone.ShownPaths] : IsPhone ? [PhonePlace.ShownPath(Pane.Place.Path, Pane.Place.Query)] : Folder is { } folder ? [folder] : IsZip ? [Pane.Place.Path] : [];
        if (paths.Length == 0)
            return;
        FileClipboard.Current.PutText(string.Join(Environment.NewLine, paths));
        host.Say(Words.T("Copied the path"));
    });

    /// <summary>Into the folder on the other side.</summary>
    public void ToOtherSide(bool move) => Try(() =>
    {
        if (host.Other is { Folder: { } there } beside && InZip is { } packed)
        {
            if (!move || !IsReadOnly())
                Watch(Jobs.Extract(packed.Zip, packed.Inside, there, Options), beside, there);
            return;
        }

        if (host.Other is { Folder: { } here } side && ChosenOnPhone is { } phone)
        {
            if (!move || !IsReadOnly())
                Bring(side, here, phone);
            return;
        }

        if (host.Other is not { Folder: { } folder } other || Chosen is not { Length: > 0 } paths || move && !CanChange)
            return;
        Watch(move ? Jobs.Move(paths, folder, Options) : Jobs.Copy(paths, folder, Options), other, folder);
    });

    /// <param name="isSure">It was the last thing done here, and somebody pressed Undo beside it.</param>
    public void Undo(bool isSure) => Try(() =>
    {
        if (!isSure && !IsMeant(Jobs.NextUndo, "Undo {0}?", "Undo"))
            return;
        var step = Jobs.NextUndo;
        var job = Jobs.Undo();
        if (job is not null)
            Watch(job, Pane, null);
        else
            host.Say(Words.T("There is nothing to undo"));
        if (job is not null && step is { Kind: JobKind.Move, Folder: { } made } && Pane.Space.MadeForFiles.Contains(made))
            When(job, () =>
            {
                if (IsWhole(job) && IsMade(Jobs.NextUndo, made) && Jobs.Undo() is { } rest)
                    Watch(rest, Pane, null);
            });
    });

    private static bool IsWhole(Job job) => job.TakenBack is not null && !job.Problems.Any(problem => !problem.IsNote);
    private static bool IsMade(UndoStep? step, string folder) => step is { Kind: JobKind.New, Folder: { } above } && Finder.Same(Path.Combine(above, step.FirstName), folder);

    public void Undo() => Undo(false);
    public void Redo() => Redo(false);

    /// <summary>Undo is one list for the whole app. What happened in another folder is not taken back behind somebody's back.</summary>
    private bool IsMeant(UndoStep? step, string question, string answer)
    {
        if (step is not { Folder: { } folder } || IsShown(folder) || step.From is { } from && IsShown(from) || IsTrash && step.Kind is JobKind.Delete or JobKind.Restore)
            return true;
        string when = Words.Date(step.StartedUtc);
        return host.Ask(Words.T(question, JobsPanel.About(step)), Words.T("That was in {0}, {1}.", folder, when), answer, danger: false);

        // The folder itself, or one of the folders in it: files are dragged onto those.
        bool IsShown(string path) => new[] { Pane, host.Other }.Any(pane => pane?.Folder is { } shown && (Finder.Same(path, shown) || Path.GetDirectoryName(path) is { } above && Finder.Same(above, shown)));
    }

    public void Redo(bool isSure) => Try(() =>
    {
        if (!isSure && !IsMeant(Jobs.NextRedo, "Redo {0}?", "Redo"))
            return;
        var step = Jobs.NextRedo;
        var job = Jobs.Redo();
        if (job is not null)
            Watch(job, Pane, null);
        else
            host.Say(Words.T("There is nothing to do again"));
        if (job is not null && Pane.Space.MadeForFiles.FirstOrDefault(folder => IsMade(step, folder)) is { } made)
            When(job, () =>
            {
                if (IsWhole(job) && Jobs.NextRedo is { Kind: JobKind.Move, Folder: { } to } && Finder.Same(to, made) && Jobs.Redo() is { } rest)
                    Watch(rest, Pane, null);
            });
    });

    public void Properties(nint window)
    {
        string[] paths = Chosen is { Length: > 0 } chosen ? chosen : Folder is { } folder ? [folder] : IsZip ? [Pane.Place.Path] : [];
        if (PropertiesWindow.IsUsed)
            PropertiesWindow.Open(System.Windows.Window.GetWindow(Pane), paths);
        else if (paths.Length > 0)
            Do(() => SystemWindows.ShowProperties(window, paths));

        // The Mac answers only to the thread of the window.
        static void Do(Action show)
        {
            if (OperatingSystem.IsMacOS())
                show();
            else
                Task.Run(show);
        }
    }

    public void Terminal()
    {
        if ((Chosen is [var one] && Pane.Chosen[0].IsFolder ? one : Folder) is { } folder)
            Terminal(folder);
    }

    public void Terminal(string folder) => Task.Run(() =>
    {
        if (!SystemWindows.OpenTerminal(folder))
            Pane.Dispatcher.BeginInvoke(() => host.Say(Words.T(OperatingSystem.IsLinux() ? "No terminal was found. Install one with the software manager of your system." : "The terminal can't be opened in this folder")));
    });

    // ZIP files

    public bool CanExtract => IsZip || Pane.Place.Kind is PageKind.Folder or PageKind.Search or PageKind.Home && Pane.Chosen is { Count: > 0 } chosen && chosen.All(item => item.IsZip);

    /// <summary>Each into a folder of its own beside it. Out of a ZIP file that is open, this goes to what came out of it.</summary>
    public void ExtractAll() => Try(() =>
    {
        if (!CanExtract)
            return;
        var pane = Pane;
        string[] zips = IsZip ? [pane.Place.Path] : Chosen;
        string folder = Unpacked.FolderFor(zips[0]);
        var job = Jobs.Extract(zips, IsZip ? folder : null, Options);
        Watch(job, pane, folder);
        if (!IsZip)
            return;
        var place = pane.Place;
        When(job, () =>
        {
            if (job.Results.Count > 0 && pane.Place.Kind == PageKind.Zip && pane.Place.Path == place.Path)
                pane.Go(Location.Folder(folder), [Path.GetFileName(job.Results[0])]);
        });
    });

    public void AddToZip(Pane pane, string zip, IReadOnlyList<string> files) => Try(() => Watch(Jobs.AddToZip(files, zip, Options), pane, null));

    /// <summary>What is chosen, in one new ZIP file beside it.</summary>
    public void Compress() => Try(() =>
    {
        if (IsReadOnly() || !CanChange)
            return;
        string folder = Pane.Chosen[0].Folder; // beside them, also when a chosen folder is open in the next column
        string name = Pane.Chosen is [var one] ? one.IsFolder ? one.Name : Path.GetFileNameWithoutExtension(one.Name) : Location.Folder(folder).Title;
        Watch(Jobs.Compress(Chosen, folder, LooseNames.Clean(name) + ".zip"), Pane, folder);
    });

    // What the system does with files

    /// <summary>Only files whose content is here. Empty as soon as something else is chosen too, or more than anybody means.</summary>
    private string[] ChosenFiles => !IsTrash && !IsZip && !IsPhone && Pane.Chosen is { Count: > 0 and <= 500 } chosen && chosen.All(item => !item.IsFolder && !item.IsOnlineOnly) ? [.. chosen.Select(item => item.Path)] : [];

    public bool CanShare => SystemActions.CanShare(ChosenFiles);
    public bool CanPrint => SystemActions.CanPrint(ChosenFiles);
    public bool CanBeBackground => ChosenFiles is [var one] && SystemActions.CanBeBackground(one);
    public bool CanRotate => CanChange && ChosenFiles.Length > 0 && Pane.Chosen.All(item => !item.IsLink && PictureTurner.CanTurn(item.Name));

    public async void Share(nint window)
    {
        if (ChosenFiles is { Length: > 0 } files && !await SystemActions.ShareAsync(window, files))
            host.Say(Words.T("Sharing did not open"));
    }

    public void Print(nint window)
    {
        var pane = Pane;
        if (ChosenFiles is not { Length: > 0 } files)
            return;
        if (!OperatingSystem.IsLinux())
        {
            Act(() => SystemActions.Print(window, files), "Printing did not begin");
            return;
        }

        // There it begins at once, so it is asked here.
        Task.Run(SystemActions.Printer).ContinueWith(found => pane.Dispatcher.BeginInvoke(() =>
        {
            if (found.Result is not { } printer)
                host.Say(Words.T("There is no printer"));
            else if (host.Ask(files.Length == 1 ? "Print this file?" : "Print these files?", (files.Length == 1 ? Path.GetFileName(files[0]) : Words.T("{0} files", Words.Number(files.Length))) + "\n" + Words.T("The printer is {0}.", printer), "Print", danger: false))
                Act(() => SystemActions.Print(window, files), "Printing did not begin");
        }), TaskScheduler.Default);
    }

    public void SetBackground()
    {
        if (ChosenFiles is [var file])
            Act(() => SystemActions.SetBackground(file), "The background could not be changed", "This is the background now");
    }

    /// <summary>The Mac answers only to the thread of the window. On the others it can take a moment.</summary>
    private void Act(Func<bool> act, string otherwise, string? done = null)
    {
        var window = Pane.Dispatcher;
        if (OperatingSystem.IsMacOS())
            Say(act());
        else
            Task.Run(act).ContinueWith(acted => window.BeginInvoke(() => Say(acted is { IsCompletedSuccessfully: true, Result: true })), TaskScheduler.Default);

        void Say(bool isDone)
        {
            if (!isDone)
                host.Say(Words.T(otherwise));
            else if (done is not null)
                host.Say(Words.T(done));
        }
    }

    /// <summary>What can be wanted from the cloud for the chosen ones, from what is known already: a menu does not wait.</summary>
    public (bool CanKeep, bool IsKept, bool CanDownload, bool CanFree) Cloud
    {
        get
        {
            if (!CanChange || Pane.Chosen.Count > 500)
                return default;
            var known = Pane.Chosen.Select(ItemClouds.Look).OfType<CloudFacts>().Where(facts => facts.State != CloudState.None).ToList();
            return (known.Any(facts => facts.CanKeep), known.Count > 0 && known.All(facts => facts.State == CloudState.Kept), known.Any(facts => facts.CanDownload), known.Any(facts => facts.CanFree));
        }
    }

    public void KeepHere(bool on) => ToCloud(facts => facts.CanKeep || facts.CanDownload, path => CloudFiles.Keep(path, on));
    public void FreeUp() => ToCloud(facts => facts.CanFree, CloudFiles.FreeUp);

    private void ToCloud(Func<CloudFacts, bool> fits, Func<string, bool> act)
    {
        var window = Pane.Dispatcher;
        var chosen = Pane.Chosen.Where(item => ItemClouds.Look(item) is { } facts && fits(facts)).Select(item => item.Path).ToArray();
        Task.Run(() => chosen.Count(path => !act(path))).ContinueWith(done => window.BeginInvoke(() =>
        {
            ItemClouds.Shared.Expect();
            if (!done.IsCompletedSuccessfully || done.Result > 0)
                host.Say(Words.T("The cloud did not take that"));
        }), TaskScheduler.Default);
    }

    // One after the other: who clicks twice wants the picture on its head, and the second turn has to begin with the first one.
    private static readonly Queue<Action> Turns = new();
    private static bool s_isTurning;

    public void Rotate(bool right)
    {
        if (!CanRotate)
            return;
        var pane = Pane;
        foreach (var group in pane.Chosen.GroupBy(item => item.Folder).Select(group => (Folder: group.Key, Files: group.Select(item => item.Path).ToArray())).ToList())
            Turns.Enqueue(() => Turn(pane, group.Folder, group.Files, right));
        NextTurn();
    }

    private static void NextTurn()
    {
        if (s_isTurning || !Turns.TryDequeue(out var turn))
            return;
        s_isTurning = true;
        turn();
    }

    private void Turn(Pane pane, string folder, string[] files, bool right)
    {
        Arrival? arrival = null;
        Try(() => arrival = space.Arrivals.Start(new TurnedPictures(files, right), folder, Options with { IfExists = OddExplorer.Files.Choice.Replace },
            job => Watch(job, pane, folder, () => Words.Count(job.Results.Count, "Turned one picture", "Turned {0} pictures")), Words.T("Turning pictures")));
        Ended().ContinueWith(_ => pane.Dispatcher.BeginInvoke(() => { s_isTurning = false; NextTurn(); }), TaskScheduler.Default);

        async Task Ended()
        {
            if (arrival is null)
                return;
            await arrival.Completion.ConfigureAwait(false);
            if (arrival.Job is { } job)
                await job.Completion.ConfigureAwait(false);
        }
    }

    // What comes without being a file on a disk

    /// <summary>Something that can be pasted although no files were copied.</summary>
    public static bool HasLoose
    {
        get
        {
            using var loose = FileClipboard.Current.GetLoose();
            return loose?.Kinds.Count > 0;
        }
    }

    /// <summary>A copy like any other, only that the phone is slower: how far it is stands among the jobs, and it can be stopped and undone.</summary>
    private void Bring(Pane pane, string folder, OnPhone files) => space.Arrivals.Start(files.Open(), folder, Options, job => Watch(job, pane, folder, () => JobsPanel.Done(job)), files.Doing);

    /// <summary>The first of what the other program offers that works. It is closed here.</summary>
    private bool Bring(Pane pane, string folder, LooseSource source, bool isPasted)
    {
        if (source.Kinds.Contains(LooseKind.Files))
        {
            space.Arrivals.Start(source, folder, Options, job => Watch(job, pane, folder, () => JobsPanel.Done(job)));
            return true;
        }

        using (source)
        {
            string? text = isPasted ? source.Text() : null;
            // Tables and documents bring a picture of themselves, and mean the text. A browser may give the address of a picture as its text.
            if ((string.IsNullOrWhiteSpace(text) || WebLinks.IsAddress(text)) && source.Picture() is { } picture)
            {
                MakePicture(pane, folder, picture);
                return true;
            }

            if (source.Address() is { } page && WebLinks.Make(page.Address, page.Title) is { } link)
            {
                Make(pane, folder, link.Name, link.Content);
                return true;
            }

            if (string.IsNullOrWhiteSpace(text))
                return false;
            if (LooseText.IsPaths(text))
                host.Say(Words.T("Only the paths of files were copied, not the files"));
            else
                Make(pane, folder, Words.T("Text") + ".txt", System.Text.Encoding.UTF8.GetBytes(text));
            return true;
        }
    }

    /// <summary>When the name is taken, the queue finds the next one. Nothing is replaced.</summary>
    private void Make(Pane pane, string folder, string name, byte[] content)
    {
        var job = Jobs.NewFile(folder, name, content);
        Watch(job, pane, folder, () => Words.T("Made {0}", Path.GetFileName(job.Results[0])));
    }

    private void MakePicture(Pane pane, string folder, (byte[] Data, string Extension) picture) =>
        Task.Run(() => LooseData.ToSave(picture.Data, picture.Extension)).ContinueWith(made => pane.Dispatcher.BeginInvoke(() => Try(() =>
        {
            var (data, extension) = made.GetAwaiter().GetResult();
            Make(pane, folder, Words.T("Picture") + extension, data);
        })), TaskScheduler.Default);

    // Dropping

    /// <summary>What would happen with these files over that folder, or null when nothing would.</summary>
    public static DropWish? WishFor(string folder, IReadOnlyList<string> files, DropWish? wanted, bool isLent = false)
    {
        if (files is Loose or Packed or OnPhone)
            return DropWish.Copy; // it is nowhere yet
        // Not into itself, nor into something inside itself.
        if (files.Any(file => Finder.Same(file, folder) || IsInside(folder, file)))
            return null;
        if (wanted is { } sure && sure != DropWish.Move)
            return sure;
        // Documents, a whole drive: with the mouse alone it is a link, as in Windows itself.
        if (isLent)
            return wanted is null && !files.All(file => Finder.Same(Path.GetDirectoryName(file) ?? "", folder)) ? DropWish.Link : null;
        if (files.All(file => Finder.Same(Path.GetDirectoryName(file) ?? "", folder)))
            return null; // it is there already
        return wanted ?? (files.All(file => IsSameDrive(file, folder)) ? DropWish.Move : DropWish.Copy);
    }

    private static bool IsInside(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    internal static bool IsSameDrive(string one, string other)
    {
        if (OperatingSystem.IsWindows())
            return string.Equals(Path.GetPathRoot(one), Path.GetPathRoot(other), StringComparison.OrdinalIgnoreCase);
        // The longest mount point both are under. Asked often while dragging, so it is the list that the sidebar has.
        return Mount(one) == Mount(other);

        static string Mount(string path) => Location.Drives.Select(drive => drive.Path).Where(drive => Finder.Same(path, drive) || drive == "/" || IsInside(path, drive)).MaxBy(drive => drive.Length) ?? "/";
    }

    /// <summary>Files were let go over a program, or over a shortcut: that can lead to a folder too, and then they go there.</summary>
    public void OpenWith(Pane pane, string program, IReadOnlyList<string> files)
    {
        var window = pane.Dispatcher;
        Task.Run(() =>
        {
            if (Path.GetExtension(program).Equals(".lnk", StringComparison.OrdinalIgnoreCase) && Shortcuts.TargetOf(program) is { } target && Directory.Exists(target))
            {
                window.BeginInvoke(() =>
                {
                    if (WishFor(target, files, null) is { } wish)
                        Drop(pane, target, files, wish);
                });
                return;
            }

            try
            {
                Receivers.Open(program, files is Packed packed ? Unpacked.All(packed) : files is OnPhone phone ? phone.All() : files);
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidOperationException)
            {
                // 1223: somebody said no when Windows asked for the rights.
                if (ex is not System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
                    window.BeginInvoke(() => host.Say(ex.Message));
            }
        });
    }

    public void Drop(Pane pane, string folder, IReadOnlyList<string> files, DropWish wish) => Try(() =>
    {
        if (files is Loose loose)
        {
            if (loose.Open() is not { } source || !Bring(pane, folder, source, isPasted: false))
                host.Say(Words.T("The other app gave nothing that can be a file"));
            return;
        }

        if (files is OnPhone phone)
        {
            Bring(pane, folder, phone);
            return;
        }

        if (files is Packed packed)
        {
            Watch(Jobs.Extract(packed.Zip, packed.Inside, folder, Options), pane, folder);
            return;
        }

        var job = wish switch
        {
            DropWish.Move => Jobs.Move(files, folder, Options),
            DropWish.Link => Jobs.Link(files, folder),
            _ when files.All(file => Finder.Same(Path.GetDirectoryName(file) ?? "", folder)) => Jobs.Duplicate(files),
            _ => Jobs.Copy(files, folder, Options)
        };
        Watch(job, pane, folder);
    });

    // Following what runs

    private void Watch(Job job, Pane pane, string? folder, Func<string>? done = null)
    {
        host.Follow(job, done);
        var before = pane.Chosen.ToList();
        string? place = pane.Folder;
        When(job, () =>
        {
            string? there = folder ?? pane.Folder;
            // Who chose something else meanwhile, or waited long, goes on with that: the next key must not hit other files.
            if (pane.Folder == place && pane.Chosen.Count > 0 && !pane.Chosen.SequenceEqual(before))
                return;
            if (there is null || !pane.Shows(there))
                return;
            var names = job.Results.Where(path => Finder.Same(Path.GetDirectoryName(path) ?? "", there)).Select(path => Path.GetFileName(path)!).ToList();
            if (names.Count is > 0 and < 5000)
                pane.SelectWhenThere(names, folder: there);
        });
    }

    private void When(Job job, Action done)
    {
        var window = Pane.Dispatcher;
        job.Completion.ContinueWith(_ => window.BeginInvoke(done), TaskScheduler.Default);
    }
}
