<p align="center">
  <img src="assets/logo/oddexplorer-square.png" alt="" width="96" />
</p>

<h1 align="center">OddExplorer</h1>

<p align="center">
  Finds any file on your computer while you type. For Windows, Mac, and Linux.
  <br />
  Free and open source. No account, no ads. The list of your files stays on your computer.
</p>

**OddExplorer is being built.** There is nothing to download yet. It comes from the maker of [OddSnap](https://getoddsnap.com/).

## What it will do

- **One shortcut, one box.** Type any part of a name and press Enter.
- **The right file first.** Good matches, files you open often, and new files come first. Small typing mistakes are fine.
- **Always current.** New and renamed files show up by themselves.
- **Filters**, as buttons or typed: `size:>100mb`, `date:today kind:picture`, `*.pdf`.
- **Inside files**, if you want: documents, PDF files, code and words in pictures, only in folders you choose.
- **Preview, open, rename, drag and delete** right there. Deleted files go to the Recycle Bin or Trash.
- **Space:** your largest files and folders, and files that are there more than once.
- **On the command line** too, with `oddex`.

## Private

The list of your files is on your computer, and only your account can read it. OddExplorer uses the network for one thing: it asks GitHub whether there is a newer version. You can turn that off.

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
