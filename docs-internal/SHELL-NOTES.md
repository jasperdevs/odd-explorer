# src/OddExplorer.Shell: decisions, and what has not run

## Decisions

- **COM without .NET's wrappers.** `Com` calls the functions by their place in the interface and releases them at once. The wrappers wait
  for the garbage collector and keep files open until then.
- **Threads.** Icons, thumbnails, facts and "Open with" each have a few STA threads (`ShellThreads`). One that hangs is given up and
  replaced. Menus have threads with a message loop (`MenuThread`) that stay, because dialogs of extensions live on them.
- **Icons by kind** use a made-up path and tell the shell its attributes, so the disk is not touched. A folder needs one look at its
  attributes on local drives, to see whether it has an icon of its own; in the network it does not.
- **Thumbnails of files that are only online** are taken from the cache only, whatever the caller asks for.
- **Context menu.** The shell fills it (limit 4 s). If that hangs, all extensions are asked at the same time, each on its own thread
  (limit 3 s); those that are late are left out until the app ends. In that second way, commands with conditions (`AppliesTo`) are missing.
  A crash in an extension still ends our process: only a helper process of its own would prevent that.
- **Files of different folders** (search results) get their menu from the desktop folder, with the registry keys of their kind.
- **"Paste Succeeded" only**, never "Performed DropEffect = move": both together ask the source to delete its files. So call
  `TellSourceItWasMoved` only after everything was moved.
- **Default for folders** writes `Directory`, `Folder` and `Drive` as the specification says. `Folder` also covers virtual folders (Control
  Panel, Recycle Bin): the app then gets `::{...}` and must pass that to explorer.exe. Leaving `Folder` out is one word in
  `DefaultForFolders.Windows.cs`. The class takes the registry key to write below; tests give it a registry that is a file in the temp folder.
- **Linux** writes `mimeapps.list` itself, as `xdg-mime` does, because `xdg-mime` cannot take an entry out again.
- **macOS** is not possible as default for folders: Finder ignores it for most ways to open one.
- **Facts** are read from the file's header first (the same on all systems), then from the system.
- `net9.0` on Windows has everything but PDF pages, which need WinRT.

## What the test runners need

- `ODDEXPLORER_TEST_DESKTOP=1` turns on the tests that open windows, use the clipboard or change settings. Never on a PC somebody uses.
- Linux: `libgdk-pixbuf2.0-0 librsvg2-common shared-mime-info adwaita-icon-theme-full libpoppler-glib8 xdg-utils`.
- `dotnet test src/OddExplorer.Shell.Tests` (Windows runs both targets, the others `net9.0`).

## Not run yet

- Everything in `*.Linux.cs` and `*.Mac.cs` that calls the system. Only the parts that are files and texts ran (on Windows): commands,
  icon themes, notes in PNG files, scripts, `mimeapps.list`.
- On Windows: invoking an entry of the real menu, the properties window, "Open with" (starting an app and the dialog), the terminal,
  "Run as administrator", the network drive dialog, the real registry, the real clipboard. The first two, the registry and the clipboard
  have tests that run with `ODDEXPLORER_TEST_DESKTOP=1`; the others have none.
- Entries of Store apps in the menu of empty space (like "Open in Terminal") are listed; whether they find the folder is not known.
- ARM64.
