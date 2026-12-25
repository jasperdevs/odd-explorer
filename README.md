<p align="center">
  <img src="assets/logo/oddexplorer-square.png" alt="" width="96" />
</p>

<h1 align="center">OddExplorer</h1>

<p align="center">
  A file explorer with instant search. For Windows, Mac, and Linux.
  <br />
  Free and open source. No account, no ads. The list of your files stays on your computer.
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/readme/explorer-dark.webp" />
    <img src="assets/readme/explorer-light.webp" alt="OddExplorer with a folder of documents on the left and pictures of a trip on the right" width="870" />
  </picture>
</p>

**OddExplorer is being built.** There is nothing to download yet. It comes from the maker of [OddSnap](https://getoddsnap.com/), and its [website](https://jasperdevs.github.io/odd-explorer/) says more.

## What it will do

- **Find the file while you type.** Words in any order, small typing mistakes are fine, and files you open often come first.
- **Tabs, two folders side by side**, and list, details, grid and column views. Each folder remembers its own.
- **Copies you can trust.** One queue with pause. It goes on after a problem, says what did not work, and checks that each copy is right.
- **Undo for everything**, also for files that were replaced.
- **Quick preview.** Press the space bar on a picture, video, song, PDF, text, archive or folder. The arrows go on to the next one, and F fills the screen.
- **Rename many at once** and see the new names first.
- **The menu and the keys of your system.** On Windows also the entries that other apps added.
- **Space:** your largest files and folders, and files that are there more than once.
- **On the command line** too, with `oddex`.

It does not replace the explorer of your system unless you turn that on, and you can turn it off again.

## Private

The list of your files is on your computer, and only your account can read it. OddExplorer uses the network for one thing: it asks GitHub whether there is a newer version. You can turn that off.

On Windows, uninstalling it removes that list, the settings and the logs too. On a Mac they are in `~/Library/Application Support/OddExplorer` and on Linux in `~/.config/OddExplorer` and `~/.local/share/OddExplorer`, and you can delete them.

## Build it

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download).

```bash
git clone --recurse-submodules --shallow-submodules https://github.com/jasperdevs/odd-explorer.git
cd odd-explorer
dotnet run --project src/OddExplorer            # Windows
dotnet run --project src/OddExplorer.Desktop    # Linux and Mac
```

[ARCHITECTURE.md](ARCHITECTURE.md) says how it is put together.

## License

[GPL-3.0](LICENSE). What it is made with is in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
