# The Rust side of the search

OddExplorer's search moves from C# (`src/OddExplorer.Engine`) to Rust, one part after the other. A part only moves when
Rust reads or answers the same as C# on the same made-up files, and is faster or smaller. The numbers, also where Rust
lost, are in `docs-internal/SPEED.md` and `docs-internal/ENGINE-NOTES.md`.

| | |
|---|---|
| `border/` | The Rust side of the border to C#. From odd-suite's `core/`, plus `src/folder.rs` |
| `csharp/Odd.Core/` | The C# side of the border. From odd-suite, unchanged |
| `csharp/Native.targets` | Builds the library with the app and puts it beside it. From odd-suite, unchanged |
| `walk/` | odd-suite's shared walk. Only here to measure ours beside it (`engine/examples/walks.rs`) |
| `engine/` | Ours: what has moved so far |

## What has moved

| Part | Rust | Called from |
|---|---|---|
| Reading folders | `engine/src/list.rs` (one folder), `scan.rs` (a whole tree, several threads), `rules.rs` (which folders stay closed) | `src/OddExplorer.Engine/Core.cs`, used by `Scanner.cs` |
| Folding names (capitals, accents, the letters that search treats alike) | `engine/src/fold.rs`, tables in `fold_table.rs` (made by `OddExplorer.Bench fold-table`, never by hand; the same table is in `src/OddExplorer.Engine/FoldTable.cs` for C#, and the app never asks the system it runs on) | `Core.Fold`, so far only by tests |
| The index in memory | `engine/src/index.rs` (the entries), `fill.rs` (a scan puts what it reads straight into it), `kept.rs` (how C# holds one and asks it) | `src/OddExplorer.Engine/CoreIndex.cs`, so far only by tests and the measuring program |
| The index on disk | `engine/src/store.rs` | the same |
| Searching and ranking | `engine/src/search.rs` (which entries fit and how well, the best of them in order), `kept.rs` (`index_search`, `index_show` for rows by number, `index_usage` for what was opened before) | `CoreIndex.Search`, `Show`, `Usage`, so far only by tests and the measuring program |

The index and the search in Rust are finished and give what the ones in C# give: entry for entry (`IndexTests`), and
for every question the same rows in the same order (`SearchInRustTests`). **The app still uses the ones in C#.** The
switch is the next step, and then the old code goes. Taking the typed text apart (`QueryParser.cs`) and marking the
letters that fit in a row stay in C#.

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
  Where the library is missing beside a program, the engine does the same work in C# (`Core.Use`).
- Only made-up files in the temp folder are read by tests and measurements.

## Check it

```
cargo fmt --all --check
cargo clippy --workspace --all-targets --locked -- -D warnings
cargo test --workspace --locked
dotnet test ../src/OddExplorer.Engine.Tests
```

`ReadingFoldersTests` there reads the same awkward files both ways and compares every entry. `FoldTests` folds the
same names both ways, `IndexTests` makes the same changes and the same scans in both indexes and compares every
entry, also after saving and loading. GitHub runs all of it on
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
