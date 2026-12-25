# How OddExplorer is put together

```
src/OddExplorer.Files          reads folders, copies, moves, deletes, renames and undoes. Drives and places
src/OddExplorer.Engine         finds files: the list of names, the order, staying current, inside files, sizes, duplicates
src/OddExplorer.Shell          what the system adds: its menu, icons, thumbnails, "Open with", facts, default for folders
src/OddExplorer.Commands       everything the window does, as commands. docs/COMMANDS.md is made from them
src/OddExplorer.Cli            the program `oddexplorer` for terminals and scripts: one line that calls them
cli/Odd.Commands               how a command line behaves, the same in all apps of the family. A copy, not changed here
src/OddExplorer                the app: Windows (WPF), and the source of the others
src/OddExplorer/Explorer       the explorer window
src/OddExplorer.Desktop        the Linux and macOS version: compiles src/OddExplorer again, plus what each system needs
src/OddExplorer.Toolkit        OddSnap's parts of WPF for Linux and macOS (project file, and our font of icons)
src/OddExplorer.Generator      connects the XAML files to their code there (project file only)
src/OddExplorer.*.Tests        the libraries on made-up files; the app with pictures of every window
src/OddExplorer.Bench          how quick the search is, on a made-up tree of a million files
external/odd-snap              OddSnap, for its look. Read docs-internal/SHARED-CODE.md before touching anything about it
scripts, tools                 packages, releases, trying them on a clean machine, building quietly
site                           the website
```

## Rules

- The three libraries know nothing about windows and nothing about each other. What they offer is in
  [FILES-API.md](docs-internal/FILES-API.md), [ENGINE-API.md](docs-internal/ENGINE-API.md) and
  [SHELL-API.md](docs-internal/SHELL-API.md), how they work inside in the `-NOTES.md` next to them.
- **Whatever changes a file goes through `FileJobs`**: one queue, a journal on the disk before each step, and undo. The window
  never copies, moves or deletes anything by itself. Only permissions on Linux are changed at once, by `Permissions` of
  OddExplorer.Shell, and cannot be undone.
- **Nothing that touches a disk runs on the thread of the window.** A drive that sleeps or a network that is gone may not
  hold it up.
- Windows, texts and settings are written once, in `src/OddExplorer`. What calls Windows itself is in `Name.Windows.cs`, and
  its counterpart in `src/OddExplorer.Desktop`.
- Every text goes through `Words.T`, or is set on a control of a window that `LocalizationService.ApplyTo` knows.
- Sizes, colors and movement come from OddSnap's `Sizes`, `Look`, `Theme` and `Motion`. No number of our own for something
  they have a name for.
- Nothing that belongs to a person is lost: files go to the Recycle Bin or Trash, renaming never replaces another file,
  settings and the list are written beside the old ones and then moved over them.
- What the list says about someone stays on the computer, in a folder only that person can read, and is never in a log.
- Only `UpdateService` and `Updater` use the network.

## What happens

1. `App.Startup.cs` lets only one OddExplorer run per person. A second one hands over what it was asked for and closes, so a
   folder from another program comes as a tab.
2. `Finder` opens the engine, which loads the list of last time in a moment, answers from it at once, and catches up with
   the disk behind it.
3. `ExplorerWindow` has tabs (`Tab`), each with one or two `Pane`s. A pane shows a `Location`: a folder, a search, the first page
   or the trash. `FolderModel` reads a folder in portions and watches it, `Arranger` sorts and groups on another thread.
4. `ItemsView` draws all four views and only makes the cells that can be seen, however many files there are. `ItemPictures`
   brings icons and thumbnails later, and only for what is still in sight.
5. `Commands` is everything that can be done with files, the same for keys, menus and dragging. `JobsPanel` shows what takes
   longer than a moment.
6. The shortcut opens `SearchWindow`, from anywhere. Every letter asks the engine; an answer that comes too late is dropped.
   The box in the explorer asks the same engine, and walks through folders that are not in the list, like a stick.

## Decisions

- **No administrator rights.** Only with them can the table of an NTFS disk be read directly, which was tried. So folders are
  read the usual way, on several threads, and the first list takes a little longer. Afterwards only what changed is read.
- **An own list and not SQLite for names.** A million names have to be compared between two key presses. They lie in one
  piece of memory and are gone through on all processors. SQLite holds the texts from inside files, where it is good.
- **`oddexplorer` is its own program,** because on Windows a program is either for the terminal or for windows. It lies in
  `command` beside the app, and only that folder goes on the path. It asks the app that runs, and reads the saved list when
  none does. Settings go through the app too, so that both never write the same file.
- **A list of our own** instead of WPF's: the same code has to run on the toolkit for Linux and macOS, and a grid that only makes
  what can be seen is not part of WPF.
- **Folders and files are not tied to the search.** The explorer works before the list of names is ready, and without it.
- **The default for folders** is three keys in the part of the registry that belongs to the person. What was there is kept and put
  back. Never tried on the computer of the owner, only on a registry in a file and in Actions.
- **WebP on Windows** is only shown and not read for words: OddSnap's reader would add 10 MB.

## Building

`git submodule update --init --depth 1`, then `dotnet build src/OddExplorer` on Windows or `dotnet build src/OddExplorer.Desktop`
anywhere. The tests make pictures of every window when `ODDEXPLORER_TEST_PICTURES` is a folder. A release is a tag, `v` and the
version from `Directory.Build.props`; `CHANGELOG.md` is its text.
