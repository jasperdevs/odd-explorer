# How OddExplorer is put together

```
src/OddExplorer.Engine         finds files: the list of names, the order, staying current, inside files, sizes, duplicates
src/OddExplorer.Cli            oddex, the same on the command line
src/OddExplorer                the app: Windows (WPF), and the source of the others
src/OddExplorer.Desktop        the Linux and macOS version: compiles src/OddExplorer again, plus what each system needs
src/OddExplorer.Toolkit        OddSnap's parts of WPF for Linux and macOS (project file only)
src/OddExplorer.Generator      connects the XAML files to their code there (project file only)
src/OddExplorer.Engine.Tests   the engine on made-up trees
src/OddExplorer.Tests          the Windows app, with pictures of every window
src/OddExplorer.Desktop.Tests  the same tests on the Linux and macOS version, in memory
src/OddExplorer.Bench          how quick it is, on a made-up tree of a million files
external/odd-snap            OddSnap, for its look. Read docs-internal/SHARED-CODE.md before touching anything about it
scripts, tools               packages, releases, trying them on a clean machine, building quietly
site                         the website
```

## Rules

- The engine knows nothing about windows, and the windows nothing about files on the disk except through `Finder`,
  `FileActions` and `PreviewPane`. [ENGINE-API.md](docs-internal/ENGINE-API.md) is what the engine offers,
  [ENGINE-NOTES.md](docs-internal/ENGINE-NOTES.md) how it works inside.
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

1. `App.Startup.cs` lets only one OddExplorer run per person. A second one hands over what it was asked for and closes.
2. `Finder` opens the engine, which loads the list of last time in a moment, answers from it at once, and catches up with
   the disk behind it.
3. The shortcut opens `SearchWindow`. Every letter asks the engine; an answer that comes too late is dropped.
4. `ResultList` only makes the rows that can be seen, however many there are.

## Decisions

- **No administrator rights.** Reading the table of an NTFS disk directly needs them. Folders are read the usual way, on
  several threads. When OddExplorer has the rights anyway it uses the table.
- **An own list and not SQLite for names.** A million names have to be compared between two key presses. They lie in one
  piece of memory and are gone through on all processors. SQLite holds the texts from inside files, where it is good.
- **`oddex` is its own program,** because on Windows a program is either for the terminal or for windows. It asks the app
  that runs, and reads the saved list when none does.
- **WebP on Windows** is only shown and not read for words: OddSnap's reader would add 10 MB.

## Building

`git submodule update --init --depth 1`, then `dotnet build src/OddExplorer` on Windows or `dotnet build src/OddExplorer.Desktop`
anywhere. The tests make pictures of every window when `ODDEXPLORER_TEST_PICTURES` is a folder. A release is a tag, `v` and the
version from `Directory.Build.props`; `CHANGELOG.md` is its text.
