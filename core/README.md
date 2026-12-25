# The Rust side of the search

OddExplorer's search engine is in Rust: the index of all names, reading folders into it, keeping it on disk, and
searching it. It moved here from C# (`src/OddExplorer.Engine`) one part after the other. A part only moved when Rust
read or answered the same as C# on the same made-up files, and was faster or smaller. Then the C# of that part was
deleted. The numbers, also where Rust lost, are in `docs-internal/SPEED.md` and `docs-internal/ENGINE-NOTES.md`.

| | |
|---|---|
| `border/` | The Rust side of the border to C#. From odd-suite's `core/`, plus `src/folder.rs` and `src/crew.rs` |
| `csharp/Odd.Core/` | The C# side of the border. From odd-suite, unchanged |
| `csharp/Native.targets` | Builds the library with the app and puts it beside it. From odd-suite, unchanged |
| `walk/` | odd-suite's shared walk. Only here to measure ours beside it (`engine/examples/walks.rs`) |
| `engine/` | Ours |

## What is where

| Part | Rust | Called from |
|---|---|---|
| The index in memory | `engine/src/index.rs` (the entries) | `src/OddExplorer.Engine/CoreIndex.cs`, which has the caller of every function and is the only one who calls |
| Reading folders into it | `engine/src/fill.rs` (a scan puts what it reads straight into the index), `list.rs` (one folder), `scan.rs` (the pile of folders that several threads work through), `rules.rs` (which folders stay closed) | `CoreIndex.Scan` |
| The index on disk | `engine/src/store.rs` | `CoreIndex.Save`, `Read` |
| Searching and ranking | `engine/src/search.rs` (which entries fit and how well, the best of them in order) | `CoreIndex.Search`, `Show` (rows by number), `Usage` (what was opened before) |
| How C# holds an index and asks it | `engine/src/kept.rs` (make, change, scan, save, search), `asked.rs` (everything else the engine wants to know: an entry by its path, what the system reported as changed, the biggest files and folders, files of the same size, files that can be read for the search inside them) | `CoreIndex.cs` |
| Folding names (capitals, accents, the letters that search treats alike) | `engine/src/fold.rs`, tables in `fold_table.rs` (made by `OddExplorer.Bench fold-table`, never by hand; the same table is in `src/OddExplorer.Engine/FoldTable.cs` for C#, and the app never asks the system it runs on) | inside Rust; `CoreIndex.Fold` only for the test that holds it against C# |

What stays in C#: taking the typed text apart (`QueryParser.cs`), marking the letters that fit in a row, what is
scanned when, watching for changes and asking the disk about them (`Watcher.cs`, `DiskNow.cs`), what was opened
before (`UsageStore.cs`), the text inside files (`ContentIndex.cs`), and the public API (`Api.cs`, `SearchEngine.cs`),
which did not change. C# folds names too, for the typed text and for marking letters, so both sides have the table.

Two libraries are used. `memchr` looks for the longest word of a question in the block of all names (the same job
that .NET's `IndexOf` does for the search in C#, with the processor's wide instructions). `unicode-normalization` is
only in the build for macOS, because a Mac takes a letter with its accent in one part and in two parts for the same
name. Everything else is the standard library.

## The two things that differ from odd-suite

`border/src/folder.rs` (Windows only) lists a folder through one handle and asks that same handle for the folder's own
time. Rust's standard library has no way to do that, so it needs `GetFileInformationByHandleEx`, and that needs `unsafe`,
which is only allowed in the border. Why one handle: opening a folder is the expensive part of a scan (every open passes
the virus scanner), and on NTFS the time a parent's listing gives for a subfolder can be out of date, so the folder
itself has to be asked.

`border/src/crew.rs` keeps threads waiting for work. A search wants several threads for a few thousandths of a second
after every key, and starting them each time took about as long as the search itself. The work is lent to the waiting
threads and `run` only comes back when all of them have let go of it. Rust's standard library can promise that only
for threads that start and end inside one call, so this needs one `unsafe` (a lifetime that is made longer), which is
only allowed in the border.

Both belong in odd-suite's `core/border`; until they are there, copying `border/` from odd-suite again must keep
these two files and their lines in `lib.rs`.

## Rules

- No `unsafe` in `engine/`: `#![forbid(unsafe_code)]` stays at its top.
- Names and paths cross the border as UTF-16 in `bytes`, exactly as the system gave them, so a name that is no proper
  text stays whole on Windows and nothing is converted twice.
- A project that starts (the apps, the command line, tests, the measuring program) imports `csharp/Native.targets`.
  The library has to be beside the program: without it the engine does not open, there is no second way in C#.
- Only made-up files in the temp folder are read by tests and measurements.

## Check it

```
cargo fmt --all --check
cargo clippy --workspace --all-targets --locked -- -D warnings
cargo test --workspace --locked
dotnet test ../src/OddExplorer.Engine.Tests
```

`ReadingFoldersTests` there reads awkward files and holds every entry against what .NET's own listing sees.
`FoldTests` folds the same names in C# and in Rust. `SearchTests` are the tests the search in C# had to pass, and
the engine's other tests go through the whole of it. GitHub runs all of it on
Windows, Mac and Linux, each on x64 and Arm64 (`.github/workflows/core.yml`).

## Measure it

```
dotnet run -c Release --project ../src/OddExplorer.Bench -- speed make 200000 <temp>/oddexplorer-speedtree
dotnet run -c Release --project ../src/OddExplorer.Bench -- speed walk <temp>/oddexplorer-speedtree
cargo run --release -p odd-engine --example walks -- <temp>/oddexplorer-speedtree
dotnet run -c Release --project ../src/OddExplorer.Bench -- speed index-tree <temp>/oddexplorer-speedtree
dotnet run -c Release --project ../src/OddExplorer.Bench -- speed index 1000000 5 <temp>/oddexplorer-entries/entries.bin
cargo run --release -p odd-engine --example index -- <temp>/oddexplorer-entries/entries.bin
dotnet run -c Release --project ../src/OddExplorer.Bench -- clean <temp>/oddexplorer-speedtree
dotnet run -c Release --project ../src/OddExplorer.Bench -- clean <temp>/oddexplorer-entries
```
