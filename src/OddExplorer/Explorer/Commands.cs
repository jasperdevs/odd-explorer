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
    void ShowRenameMany(IReadOnlyList<Item> items);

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

    private string[] Chosen => IsTrash ? [] : [.. Pane.Chosen.Select(item => item.Path)];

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

    public void Copy(bool cut) => Try(() =>
    {
        if (Chosen is not { Length: > 0 } paths || cut && !CanChange)
            return;
        FileClipboard.Current.Put(paths, cut);
        host.ShowCut(cut ? paths : []);
        host.Say(paths.Length == 1 ? Words.T(cut ? "{0} is moved when you paste it" : "Copied {0}", Path.GetFileName(paths[0])) : Words.T(cut ? "{0} are moved when you paste them" : "Copied {0} files", Words.Number(paths.Length)));
    });

    /// <param name="move">On a Mac files are not cut: they are copied, and moved when Option is held while pasting.</param>
    public void Paste(bool move = false) => Try(() =>
    {
        if (Folder is not { } folder)
            return;
        if (FileClipboard.Current.Get() is not { } files)
        {
            host.Say(Words.T("There are no copied files"));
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

    private JobOptions Options => new(Verify: space.Explorer.CheckCopies);

    public void PasteLinks() => Try(() =>
    {
        if (Folder is { } folder && FileClipboard.Current.Get() is { } files)
            Watch(Jobs.Link(files.Paths, folder), Pane, folder);
    });

    public void Duplicate()
    {
        if (CanChange)
            Watch(Jobs.Duplicate(Chosen), Pane, Folder);
    }

    public void Delete(bool forever = false) => Try(() =>
    {
        if (!CanChange)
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
            // The deleted ones may still be in the list for a moment.
            if (pane.Chosen.All(item => paths.Contains(item.Path)) && next is not null && items.RowOf(next) >= 0)
                items.Select([next], scroll: false);
        });
    });

    /// <summary>One in its place, several in a window that shows the new names first.</summary>
    public void Rename()
    {
        if (!CanChange)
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
                // What was typed stays there, to be made right.
                items.StartRename(item, name);
                host.Say(WhyNot(problem, name));
                return;
            }

            var job = Jobs.Rename(item.Path, name);
            host.Follow(job);
            When(job, () =>
            {
                if (job.Problems.Count == 0 && pane.Folder is not null)
                    pane.SelectWhenThere([name]);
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
        if (Folder is not { } folder)
            return;
        // When the name is taken, the queue finds the next one, and Results has it.
        var pane = Pane;
        string[] inside = withChosen ? Chosen : [];
        var job = Jobs.NewFolder(folder, Words.T("New folder"));
        host.Follow(job);
        When(job, () =>
        {
            if (job.Problems.Count > 0 || job.Results.Count == 0)
                return;
            string name = Path.GetFileName(job.Results[0]);
            if (inside.Length > 0)
                host.Follow(Jobs.Move(inside, Path.Combine(folder, name), Options));
            pane.SelectWhenThere([name], rename: true);
        });
    });

    public void NewFile() => Try(() =>
    {
        if (Folder is not { } folder)
            return;
        var pane = Pane;
        var job = Jobs.NewFile(folder, Words.T("New text file") + ".txt");
        host.Follow(job);
        When(job, () => { if (job.Problems.Count == 0 && job.Results.Count > 0) pane.SelectWhenThere([Path.GetFileName(job.Results[0])], rename: true); });
    });

    public void CopyPath() => Try(() =>
    {
        string[] paths = Chosen is { Length: > 0 } chosen ? chosen : Folder is { } folder ? [folder] : [];
        if (paths.Length == 0)
            return;
        FileClipboard.Current.PutText(string.Join(Environment.NewLine, paths));
        host.Say(Words.T("Copied the path"));
    });

    /// <summary>Into the folder on the other side.</summary>
    public void ToOtherSide(bool move) => Try(() =>
    {
        if (host.Other is not { Folder: { } folder } other || Chosen is not { Length: > 0 } paths || move && !CanChange)
            return;
        Watch(move ? Jobs.Move(paths, folder, Options) : Jobs.Copy(paths, folder, Options), other, folder);
    });

    public void Undo() => Try(() =>
    {
        if (Jobs.Undo() is { } job)
            Watch(job, Pane, null);
        else
            host.Say(Words.T("There is nothing to undo"));
    });

    public void Redo() => Try(() =>
    {
        if (Jobs.Redo() is { } job)
            Watch(job, Pane, null);
        else
            host.Say(Words.T("There is nothing to do again"));
    });

    public void Properties(nint window)
    {
        string[] paths = Chosen is { Length: > 0 } chosen ? chosen : Folder is { } folder ? [folder] : [];
        if (paths.Length > 0)
            Task.Run(() => SystemWindows.ShowProperties(window, paths));
    }

    public void Terminal()
    {
        if ((Chosen is [var one] && Pane.Chosen[0].IsFolder ? one : Folder) is { } folder)
            Task.Run(() => SystemWindows.OpenTerminal(folder));
    }

    // Dropping

    /// <summary>What would happen with these files over that folder, or null when nothing would.</summary>
    public static DropWish? WishFor(string folder, IReadOnlyList<string> files, DropWish? wanted, bool isLent = false)
    {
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

    public void Drop(Pane pane, string folder, IReadOnlyList<string> files, DropWish wish) => Try(() =>
    {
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

    private void Watch(Job job, Pane pane, string? folder)
    {
        host.Follow(job);
        var before = pane.Chosen.ToList();
        string? place = pane.Folder;
        When(job, () =>
        {
            string? there = folder ?? pane.Folder;
            // Who chose something else meanwhile, or waited long, goes on with that: the next key must not hit other files.
            if (pane.Folder == place && pane.Chosen.Count > 0 && !pane.Chosen.SequenceEqual(before))
                return;
            if (there is null || pane.Folder is not { } now || !Finder.Same(now, there))
                return;
            var names = job.Results.Where(path => Finder.Same(Path.GetDirectoryName(path) ?? "", there)).Select(path => Path.GetFileName(path)!).ToList();
            if (names.Count is > 0 and < 5000)
                pane.SelectWhenThere(names);
        });
    }

    private void When(Job job, Action done)
    {
        var window = Pane.Dispatcher;
        job.Completion.ContinueWith(_ => window.BeginInvoke(done), TaskScheduler.Default);
    }
}
