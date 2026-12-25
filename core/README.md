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

The index in memory and on disk, and searching and ranking, are still C#.

## The one thing that differs from odd-suite

`border/src/folder.rs` (Windows only) lists a folder through one handle and asks that same handle for the folder's own
time. Rust's standard library has no way to do that, so it needs `GetFileInformationByHandleEx`, and that needs `unsafe`,
which is only allowed in the border. Why one handle: opening a folder is the expensive part of a scan (every open passes
the virus scanner), and on NTFS the time a parent's listing gives for a subfolder can be out of date, so the folder
itself has to be asked. It belongs in odd-suite's `core/border`; until it is there, copying `border/` from odd-suite
again must keep this file and its line in `lib.rs`.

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

`ReadingFoldersTests` there reads the same awkward files both ways and compares every entry. GitHub runs all of it on
Windows, Mac and Linux, each on x64 and Arm64 (`.github/workflows/core.yml`).

## Measure it

```
dotnet run -c Release --project ../src/OddExplorer.Bench -- speed make 200000 <temp>/oddexplorer-speedtree
dotnet run -c Release --project ../src/OddExplorer.Bench -- speed walk <temp>/oddexplorer-speedtree
cargo run --release -p odd-engine --example walks -- <temp>/oddexplorer-speedtree
dotnet run -c Release --project ../src/OddExplorer.Bench -- clean
```
