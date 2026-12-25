<p align="center">
  <img src="assets/readme/banner.webp" alt="OddExplorer, a free file explorer for Windows, Mac, and Linux" width="100%" />
</p>

<p align="center">
  OddExplorer is free, open source, and modern.
  <br />
  Tabs, two folders side by side, and a search that finds the file while you type.
  <br />
  No account, no ads. The list of your files stays on your computer.
</p>

<p align="center">
  <a href="https://jasperdevs.github.io/odd-explorer/"><img src="assets/readme/website.svg" alt="Website" height="48" /></a>
  &nbsp;
  <a href="https://discord.gg/SbqR2C2wBC"><img src="assets/readme/discord.svg" alt="Join the Discord" height="48" /></a>
</p>

<p align="center">
  <img src="assets/readme/all-three.webp" alt="OddExplorer on Windows, Mac, and Linux" width="100%" />
</p>

**OddExplorer is being built.** There is nothing to download yet. It comes from the maker of [OddSnap](https://getoddsnap.com/).

## What it will do

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="assets/readme/two-sides.webp" alt="" width="100%" />
      <strong>Two folders side by side</strong><br />Each has its own view, and tabs keep the rest open.
    </td>
    <td width="50%" valign="top">
      <img src="assets/readme/search.webp" alt="" width="100%" />
      <strong>Find it while you type</strong><br />Words in any order, and small typing mistakes are fine.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="assets/readme/copying.webp" alt="" width="100%" />
      <strong>Copies you can trust</strong><br />One queue with pause. It checks copies to another drive and says what did not work.
    </td>
    <td width="50%" valign="top">
      <img src="assets/readme/preview.webp" alt="" width="100%" />
      <strong>Quick preview</strong><br />Press the space bar on a picture, video, song, PDF, text, archive, or folder.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="assets/readme/rename.webp" alt="" width="100%" />
      <strong>Rename many at once</strong><br />See the new names first.
    </td>
    <td width="50%" valign="top">
      <img src="assets/readme/duplicates.webp" alt="" width="100%" />
      <strong>Get space back</strong><br />Your largest files and folders, and files that are there more than once.
    </td>
  </tr>
</table>

- **Undo** for copying, moving, renaming, and deleting, also for files that were replaced, and also after a restart. Only what you delete for good is gone.
- **ZIP files open like folders.** Take one file out, extract all, or drop files on one to add them.
- **Drop in what is not a file yet**: an attachment from your mail, a picture from the browser.
- **List, details, grid, and columns.** Each folder remembers its view.
- **The menu and the keys of your system.** On Windows also the entries that other apps added.
- **Words inside files**, only in the folders you choose: documents, PDF files, code, and pictures.
- **On a Mac the sidebar is glass**, on Windows and Linux everything looks as it does there. Light or dark.

It does not replace the explorer of your system unless you turn that on, and you can turn it off again.

## In the terminal too

Everything OddExplorer does, a script can do as well. The command is `oddexplorer`.

Find a file by a part of its name:

```bash
oddexplorer search invoice
```

See this week's pictures, newest first:

```bash
oddexplorer search --kind picture --changed week --sort date
```

Copy a folder to a backup drive and check every file:

```bash
oddexplorer copy Photos -o E:\Backup
```

See the 10 largest files in a folder:

```bash
oddexplorer largest Downloads --limit 10
```

List duplicates as JSON, for a script:

```bash
oddexplorer duplicates Photos --json
```

[All commands](docs/COMMANDS.md)

## Private

The list of your files is on your computer, and only your account can read it. OddExplorer uses the network for one thing: it asks GitHub whether there is a newer version. You can turn that off.

On Windows, uninstalling it removes that list, the settings and the logs too. On a Mac they are in `~/Library/Application Support/OddExplorer` and on Linux in `~/.config/OddExplorer` and `~/.local/share/OddExplorer`, and you can delete them.

## Help

Ask in the [Discord](https://discord.gg/SbqR2C2wBC). It is one server for all apps. Something is broken? Write it in the [issues](https://github.com/jasperdevs/odd-explorer/issues).

## Build it

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download) and [Rust](https://rustup.rs).

```bash
git clone --recurse-submodules --shallow-submodules https://github.com/jasperdevs/odd-explorer.git
cd odd-explorer
dotnet run --project src/OddExplorer            # Windows
dotnet run --project src/OddExplorer.Desktop    # Linux and Mac
```

[ARCHITECTURE.md](ARCHITECTURE.md) says how it is put together.

## License

[GPL-3.0](LICENSE). What it is made with is in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
