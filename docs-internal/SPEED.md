# Speed

What OddExplorer's search takes, measured by us, and how to measure it again. No number here comes from another
program's own page. What may be shown on the website stands between the two marks.

<!-- speed -->
| A search after every key, among 1,000,000 files and folders | Time |
|---|---|
| OddExplorer 0.1.0 | 1.6 ms |

Measured on December 24, 2026, on an Intel Core Ultra 7 265K with an SSD and Windows 11. 1,000,000 made-up names, 20 texts typed letter by letter, a search after each of the 510 keys: the middle key press. 95 of 100 key presses took under 8 ms. The middle of 5 runs. The computer was busy with other work, and the measurement ran at low priority.
<!-- /speed -->

| OddExplorer 0.1.0 with 100,000 files in one folder | Time |
|---|---|
| Opening the folder, until all lines are there | 225 ms |
| Sorting by name | 70 ms |
| Sorting by size | 91 ms |
| One step of scrolling | 6 ms |

Measured on December 24, 2026, on the same computer, in the window of the Windows app: 100,000 empty made-up files in one folder. The middle of 5 runs. Other work ran beside it.

No other program stands in the table, because none was measured by us yet. See [Beside other programs](#beside-other-programs).

## How it was measured

- **Computer.** Intel Core Ultra 7 265K (20 logical processors), 32 GB memory, NVMe SSD with NTFS, Windows 11 Home
  (build 26300), the virus scanner on. .NET 9.0.23, Release build of commit `ecaf131` plus the measuring program.
- **Not quiet.** Other builds and tests ran on the computer the whole time. The measuring program waits for a quiet
  moment before every repetition (under a tenth of the processors busy), for at most 5 minutes in one run. It never
  got one: other programs used 59 to 81 % of all processors during the measured stretches (the middle stretch of
  each run), and up to 100 %. On top of that everything ran hidden at below-normal priority, as agreed for this
  computer. So these numbers are what a loaded computer gives. They have to be taken again on a quiet one, see
  [What is still open](#what-is-still-open).
- **How often.** Every measurement 5 times. The table shows the middle one, with the lowest and the highest in
  brackets.
- **The files.** Made up by the measuring program, the same each time (fixed seed): names like `Report 2024 final.pdf`,
  `IMG_20240312_101502.jpg`, `main.cs`, `Grüße anna café 12.txt`, about one folder per 13 files, up to 12 folders
  deep. "Names only" puts them straight into the index, without a disk. "Real files" makes them as empty files in
  a folder of its own in the temp folder. Nothing else on the computer is read.
- **A key press.** 20 texts ("report", "invoice 2023", "holiday photo", "img_20", ...) are typed letter by letter,
  three times over, and every key is one search that gives the first 50 rows: 510 searches in one repetition.
  The first one or two letters of a word match hundreds of thousands of names, the later ones few. The search uses 8 threads.

## The window

The second table above is the window itself, measured by `src/OddExplorer.Tests/LargeFolderTests.cs`: it makes
100,000 empty files in one made-up folder, opens it in the real window, sorts, scrolls, and does all of it 5 times.
Release build, on the computer above, with other work running beside it.

| | Windows app | The Mac and Linux app, run on this Windows computer |
|---|---|---|
| Opening the folder, until all lines are there | 225 ms | 316 ms |
| Sorting by name | 70 ms | 70 ms |
| Sorting by size | 91 ms | 71 ms |
| One step of scrolling | 6 ms | 1.3 ms |

Before sorting was spread over the processors, the Windows app took 436 ms to open the folder, 117 ms to sort by
name and 151 ms by size. Scrolling was 6 ms then too.

To repeat (the test takes 2,000 files without the variable, and writes nothing):

```
$env:ODDEXPLORER_MEASURE = "$env:TEMP\window.txt"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 900 -Run "dotnet run --project src/OddExplorer.Tests -c Release -- -class OddExplorer.Tests.LargeFolderTests"
```

On Linux and macOS the project is `src/OddExplorer.Desktop.Tests`. The file gets one line for each step, with the
middle and the longest time.

## Names only

| | 100,000 | 1,000,000 | 5,000,000 |
|---|---|---|---|
| A key press, the middle one | 0.28 ms (0.23 to 0.78) | 1.6 ms (1.1 to 3.5) | 6.9 ms (6.1 to 16.2) |
| A key press, 95 of 100 are under | 4.9 ms (3.4 to 11.5) | 7.8 ms (6.2 to 21.1) | 38 ms (35 to 104) |
| A key press, 99 of 100 are under | 7.7 ms (4.3 to 34.7) | 10.4 ms (8.2 to 86.9) | 57 ms (45 to 399) |
| The slowest key press | 20 ms (10 to 99) | 13 ms (9 to 339) | 89 ms (50 to 2,676) |
| One letter | 3.4 ms, 53,000 results | 7.6 ms, 533,000 results | 47 ms, 2,671,000 results |
| Three letters | 0.31 ms | 1.3 ms | 7.2 ms |
| One word | 0.20 ms | 1.4 ms | 6.3 ms |
| Two words | 0.12 ms | 0.87 ms | 3.4 ms |
| A word with a typing mistake | 1.8 ms | 10.1 ms | 47 ms |
| Only a filter, like `kind:picture` | 0.41 ms | 2.5 ms | 4.8 ms |
| A word and a filter | 0.10 ms | 0.71 ms | 3.2 ms |
| A word with a slash (looked for in the whole path) | 0.41 ms | 4.4 ms | 26 ms |
| With `*` or `?` | 0.24 ms | 1.6 ms | 5.6 ms |
| Nothing fits (the search for typing mistakes runs too) | 1.8 ms | 10.3 ms | 53 ms |
| Putting the names into the index, one thread | 0.10 s (0.06 to 0.36) | 2.6 s (1.1 to 3.5) | 9.6 s (8.6 to 20.8) |
| Memory of the index | 7.4 MB | 74.4 MB | 372 MB |
| Memory for each entry | 77.5 bytes | 78.0 bytes | 78.1 bytes |
| Saving the index | 22 ms (20 to 33) | 326 ms (271 to 385) | 865 ms (483 to 1,320) |
| The index file | 7.3 MB | 73.3 MB | 367 MB |
| Loading the index file, checksums verified | 4 ms (4 to 12) | 33 ms (31 to 43) | 231 ms (191 to 298) |
| Other programs used meanwhile, of all processors | 81 % | 59 % | 61 % |

The rows from "One letter" to "Nothing fits" are the middle of 24 searches of that kind (8 different ones, three
times), and of 5 runs of those.
"Loading" reads a file that the system still has in memory, as it is right after a restart of the app, not of the computer.

## Real files

200,000 empty files in 12,001 folders, made in the temp folder on the NTFS SSD.

| | |
|---|---|
| First index: every folder read, the index saved, changes watched from then on (8 threads) | 0.45 s (0.31 to 1.31), which is 475,000 files and folders in a second |
| During the first index, the first result for "report" is there after | 32 ms (12 to 156) |
| The app starts again with the saved index: it can be searched after | 12 ms (10 to 32) |
| The same, counted from the start of a new process to its first results | 230 ms (149 to 259) |
| Catching up after a start when nothing changed (every folder is asked for its time) | 185 ms (169 to 247) |
| Catching up after 1,000 new files in 200 folders and 1,000 removed from 200 others, while the app was closed | 235 ms (226 to 237) |
| A new file shows up in the results after | 218 ms (217 to 230). Changes are collected for 200 ms on purpose |
| Processor time in 10 s of watching while nothing happens | 0 ms (0 to 0) |
| Memory of the index | 16.0 MB, 78.9 bytes for each entry |
| The index file | 15.7 MB |
| Memory of the whole measuring process with the index loaded (working set) | 125 MB. That is .NET, the measuring program and what the earlier steps left, not the app |
| Other programs used meanwhile, of all processors | 74 % |

A first index of a real million files was not measured: this computer is shared, and the agreed limit for made-up
files on its disk is 200,000. At the measured rate a million would take about 2 s here. That is a sum, not a
measurement. The manual workflow below can make more files on a machine that belongs to nobody.

## The move to Rust, part by part

The search moves from C# to Rust (`core/`), one part after the other. A part only moves when Rust gives the same as
C# on the same made-up files (`ReadingFoldersTests` for this part) and is not slower. Both are measured in turns in
one run, so that a computer that gets busier or quieter in between does not decide it.

### 1. Reading folders: Rust kept

The same 200,000 empty files in 12,001 folders as above. Measured on December 25, 2026, on the same computer, 5 times
each, in turns: the middle, with the lowest and highest in brackets. Other programs used 79 % of all processors
meanwhile (up to 97 %), and everything ran hidden at below-normal priority. "C#" is the code as it was: each folder
opened once.

| | C# | Rust | |
|---|---|---|---|
| First index: every folder read, everything in the index, the index saved. 8 threads | 0.541 s (0.471 to 0.622) | 0.423 s (0.361 to 0.485) | Rust is a fifth faster |
| The same with 1 thread, as the slow reread in the background does it | 1.208 s (1.081 to 2.328) | 1.082 s (1.039 to 2.683) | no difference that this computer can show |
| Reading into the index alone, nothing saved, 8 threads | 0.397 s (0.333 to 0.42) | 0.302 s (0.244 to 0.331) | Rust is a quarter faster |
| The same, 1 thread | 1.52 s (1.427 to 1.763) | 1.558 s (1.337 to 1.634) | the same |
| One question for each folder, as the watcher and catching up ask. 8 threads | 0.358 s (0.342 to 0.381) | 0.383 s (0.322 to 0.974) | the same |
| The same, 1 thread | 1.619 s (1.205 to 2.403) | 1.448 s (1.245 to 2.124) | the same |
| Only reading, nothing kept: what Rust found crosses to C# and is thrown away. 8 threads / 1 thread | | 0.269 s (0.249 to 0.292) / 1.51 s (1.18 to 1.553) | |
| For comparison, C# the way .NET lists (each folder opened twice), first index, 8 threads / 1 thread | 0.827 s (0.753 to 1.002) / 1.55 s (1.505 to 2.862) | | |

What it says, plainly:

- **Reading a folder is not faster in Rust.** Both make the same calls to the system: open the folder once, ask that
  handle for the folder's time, list through it in blocks of 64 KB. With one thread, and with one question for each
  folder, C# and Rust take the same time.
- **Rust wins where several threads read a whole tree**, because there reading goes on while the app puts what was
  read into the index. In C# every thread reads a folder and then waits its turn for the index. The first try in
  Rust did not have this (a thread that had a block ready waited until the app had taken it) and **lost**: 0.19 s
  against 0.167 s for C# in the row "reading into the index alone, 8 threads", in a run where other programs used
  54 %. With blocks waiting in a line it was 0.21 s against 0.253 s in the next run (76 % used by others) and
  0.302 s against 0.397 s in the run of the table.
- **Reading is no longer what takes the time.** On 8 threads Rust reads the 212,000 entries in 0.11 s when the
  computer is less busy (0.111 s in the run with 54 %). Putting them into the index in C# takes longer than
  reading them. That is the next part to move.
- Asking for the folder's time by path and listing it the way .NET does, which opens each folder twice, was already
  gone in C# before the move. It stays in the table to show what the one open is worth.
- A root that was never listed is now always read in one go. Before, when the index already held another root,
  each of its folders was first asked for its time by path, which is a second open for every folder.

**Rust's walk beside the shared one of odd-suite** (`core/walk`), reading alone, without C#
(`core/engine/examples/walks.rs`, three runs of 5 rounds each, in turns):

| | The engine's walk | odd-suite's `walk` |
|---|---|---|
| 8 threads | 0.114 s, 0.209 s, 0.281 s | 0.128 s, 0.218 s, 0.316 s |
| 1 thread | 0.774 s, 0.693 s, 1.300 s | 0.908 s, 1.129 s, 1.414 s |

Ours was faster in every run: by 4 to 11 % with 8 threads, by 8 to 39 % with one. It also brings the folder's own
time, which the shared one does not give. How: the shared walk lists with Rust's standard library, which makes a
piece of memory for every name. Ours asks the folder's handle directly (`core/border/src/folder.rs`), in blocks of
64 KB that are used again for every folder, and puts all names of a folder into one piece of memory.

Not measured: Linux and macOS (the Rust code for them builds and passes the linter here, and has never run), a
quiet computer, more than 200,000 files, a slow disk or a network folder.

### 2. The index in memory and on disk: Rust is ready and smaller, the app still uses C#

The index exists in Rust now (`core/engine/src/index.rs`, `fill.rs`, `store.rs`) and gives entry for entry what the
one in C# gives (`IndexTests`: the same 21,000 made-up changes three times over, the same scans of the same awkward
files, saving and loading). **The app does not use it yet.** The search in C# reads the index directly, and an index
on the other side of the border would have to be copied for every search. So the switch waits until searching and
ranking have moved, and no old code is deleted in this part.

Measured on December 25, 2026, on the same computer, 5 times each, in turns: the middle, with the lowest and highest
in brackets. **The computer was fully busy the whole time**: other programs used 97 % of all processors in the first
table and 92 to 96 % in the third, no repetition began in a quiet moment, and everything ran hidden at below-normal
priority. The times are therefore several times what a quiet computer gives, and they jump. Only a difference that
shows in every run means something. The sizes are exact.

1,000,001 made-up entries, 51,012 of them folders, the same for both (`speed index 1000000 5`). C# hands every
entry and every question to Rust across the border, which is not how the app will do it:

| | C# | Rust, asked by C# | |
|---|---|---|---|
| Memory for each entry | 78.0 bytes | 72.4 bytes | Rust is 7 % smaller |
| The saved file for each entry | 76.9 bytes | 70.3 bytes | Rust is 9 % smaller |
| Filling: every entry handed over one by one | 1.186 s (0.797 to 1.249) | 3.234 s (2.241 to 4.379) | **Rust loses**: almost 3 times as long |
| Is this name in this folder? | 837 ns (384 to 14,181) | 994 ns (855 to 6,549) | Rust a little behind, with the way across in it |
| Saving | 160 ms (134 to 492) | 178 ms (130 to 618) | the same |
| Loading the file, sums checked | 109 ms (70 to 156) | 191 ms (63 to 310) | nothing this computer can show |
| Removing every tenth file | 61 ms | 79 ms | one run each |
| Pressing out the removed ones | 1,112 ms | 1,060 ms | one run each |

With 100,001 entries, in a run where other programs used 54 %: filling 0.055 s and 0.053 s, finding a name 405 ns
and 596 ns, saving 13 ms and 10 ms, loading 4 ms and 6 ms, 77.5 and 70.5 bytes for each entry.

The Rust index alone, without C# and the way to it, on the same million entries (`core/engine/examples/index.rs`).
This is a run of its own, right after the one above, so it is **not** in turns with C#:

| | Rust alone |
|---|---|
| Filling | 0.508 s (0.490 to 0.562) |
| Is this name in this folder? | 1,225 ns (891 to 1,534) |
| Saving: copying the index, the only part during which it is held | 27 ms (21 to 126) |
| Saving: the sums | 9 ms (7 to 120) |
| Saving: writing the file and waiting for the disk | 72 ms (67 to 370) |
| Loading the file, sums checked | 81 ms (59 to 433) |
| Removing every tenth file | 19 ms |
| Pressing out the removed ones | 561 ms |

Scans on the 200,000 empty files in 12,001 folders (`speed index-tree`). On the left is what the app does today:
Rust reads the folders, C# keeps the index. On the right Rust reads and puts what it reads straight into its own
index. Two runs of 5 rounds each:

| | Rust reads, C# keeps the index | Rust reads and keeps the index |
|---|---|---|
| Everything into an empty index, 8 threads | 0.580 s (0.327 to 0.755), 0.328 s (0.270 to 1.342) | 0.623 s (0.260 to 0.760), 0.412 s (0.328 to 0.643) |
| The same, 1 thread | 8.225 s (2.564 to 10.738), 1.434 s (1.314 to 2.154) | 2.403 s (2.153 to 5.284), 1.493 s (1.306 to 1.864) |
| Catching up when nothing changed, 8 threads | 0.395 s (0.187 to 0.788), 0.278 s (0.151 to 0.688) | 0.206 s (0.144 to 0.344), 0.225 s (0.127 to 0.300) |
| The same, 1 thread | 1.206 s (0.673 to 1.913), 0.647 s (0.534 to 6.264) | 1.325 s (0.963 to 1.988), 0.605 s (0.499 to 0.749) |
| Reading everything again and comparing, 8 threads | 0.384 s (0.238 to 0.773), 0.326 s (0.260 to 0.627) | 0.386 s (0.250 to 0.696), 0.369 s (0.253 to 0.885) |
| The same, 1 thread | 2.737 s (2.252 to 13.739), 1.614 s (1.231 to 5.008) | 4.237 s (2.678 to 4.739), 1.594 s (1.276 to 1.843) |

What it says, plainly:

- **The Rust index is smaller, and that is certain**: 5.6 bytes less for each entry in memory, 6.6 bytes less in the
  file. How: a name that is the same after folding (small letters, no accents, which most file names are) is kept
  once and not twice. Everything else is laid out as in C#.
- **Handing entries over one by one is where Rust loses**, by almost three times with a million entries. Every entry
  is written into a message, crosses, and is read again. That is why a scan in Rust puts what it reads into the index
  itself, and nothing of it crosses. The watcher hands over a few changes at a time, where 2 to 3 millionths of a
  second for each do not count.
- **Scans: no difference that this computer can show.** Catching up with 8 threads was faster in Rust in both runs
  (0.21 s and 0.23 s against 0.40 s and 0.28 s). A first index with 8 threads was a little slower in Rust in both
  (0.62 s and 0.41 s against 0.58 s and 0.33 s). The ranges lie over each other in every row. With one thread the
  left side has a helper that the right side has not: there Rust reads on its thread while C# keeps the index on
  another, and on the right one thread does both.
- Filling alone took Rust 0.51 s for a million entries, and C# 0.8 to 1.25 s in its own run. They did not run in
  turns, so this is a hint and no result. The same holds for pressing out the removed ones (0.56 s and 1.1 s).
- Finding a name, saving and loading: nothing certain. These are the rows to measure again on a quiet computer.

Kept: the index in Rust, as the one to switch to, because it is smaller and nowhere slower in a way that showed
twice. Not yet used, see above. Comparing the two entry by entry found a fault that the index in C# had as well, now
mended in both: an entry that was added just when the table of names grew was in that table twice, and was still
found after it was removed.

Not measured: a quiet computer, Linux and macOS (the code builds and passes the linter for both, and the comparison
for the Mac's way with accents has its test, but none of it has run there), more than a million entries, an index
file that is not in the system's cache, and memory mapping of the file, which is not built.

### 3. Searching and ranking: Rust is ready and steadier, the app still uses C#

The search exists in Rust now (`core/engine/src/search.rs`). C# still takes the typed text apart and marks the
letters that fit; Rust finds the entries, ranks them and gives back the rows. `SearchInRustTests` asks both sides
about 190 questions on the same 30,000 made-up entries (words, capitals, accents, Cyrillic, Greek, Japanese, Korean,
typing mistakes, quotes, stars, minus, every filter, `in:`, `path:`, `a/b`, every order both ways, rows further
down, one thread, files opened before, text inside files, a search that is stopped) and wants the same number of
results and the same rows in the same order with the same letters marked. The measuring program checks the same for
its 250 questions on a million entries before it measures. **The app does not use it yet**: that is the next step.

What is different inside, and why:

- **Only the best are kept.** C# writes a number for every result (4 MB for half a million) and sorts up to 100,000
  of them. Rust keeps the best 1,000 on each thread while it looks, counts the rest and throws them away. So a list
  in another order than "the best first" costs no sorting of everything. The price: rows beyond the kept ones need
  the search again (last rows of the table).
- **The threads wait.** The first version started its threads anew for every search, as the standard library offers
  it. That cost more than a short search takes: Rust lost every short question by 0.6 to 1.1 ms (first table). Now
  the threads are started once and wait for work (`core/border/src/crew.rs`).
- The longest word is looked for with the `memchr` library, which does what .NET's `IndexOf` does for C#.

Measured on December 25, 2026, on the same computer, a million made-up entries, 8 threads, 5 times each, C# and Rust
in turns (`speed search 1000000 5`): the middle, with the lowest and highest in brackets. Every time is one question
from the typed text to 50 finished rows; for Rust that holds the way across the border and back. **The computer was
fully busy**: other programs used 96 % of all processors in the second and third run (the first did not write it
down), no repetition began in a quiet moment, everything ran hidden at below-normal priority. Times jump by several
times between repetitions. Only what shows in every run means something.

First run, threads started anew for every search. **Rust lost the short questions**:

| | C# | Rust | |
|---|---|---|---|
| A key press, the middle one | 1.41 ms (1.20 to 4.88) | 2.09 ms (1.36 to 3.31) | **Rust loses** |
| One word (15,542 results) | 2.73 ms (2.34 to 3.29) | 3.37 ms (1.84 to 6.08) | Rust loses |
| Two words (14,794) | 1.44 ms (1.14 to 1.97) | 2.24 ms (1.86 to 2.95) | Rust loses |
| A word and a filter (2,351) | 1.22 ms (1.00 to 1.68) | 2.01 ms (1.60 to 2.38) | Rust loses |
| One letter (532,781) | 16.7 ms (10.7 to 18.3) | 11.4 ms (4.9 to 34.9) | Rust ahead |
| A long list by name (287,558) | 18.3 ms (15.7 to 23.5) | 2.7 ms (2.4 to 4.2) | Rust 7 times faster |

Second and third run, with threads that wait. Both runs are in each cell:

| | C# | Rust |
|---|---|---|
| A key press, the middle one | 11.1 ms (5.0 to 18.1), 4.3 ms (1.10 to 17.3) | 2.27 ms (1.74 to 3.64), 2.26 ms (1.43 to 4.13) |
| A key press, 95 of 100 are faster than | 58 ms (24 to 184), 34 ms (7 to 740) | 19 ms (15 to 25), 15 ms (6 to 28) |
| A key press, 99 of 100 are faster than | 107 ms (67 to 488), 73 ms (8 to 3,262) | 47 ms (25 to 84), 42 ms (11 to 57) |
| A key press, the slowest | 268 ms (116 to 1,332), 180 ms (10 to 5,705) | 121 ms (37 to 577), 92 ms (19 to 189) |
| One letter (532,781 results on average) | 27.7 ms, 30.5 ms | 10.5 ms, 15.5 ms |
| Three letters (31,720) | 5.6 ms, 3.5 ms | 1.8 ms, 2.8 ms |
| One word (15,542) | 5.2 ms, 8.4 ms | 2.0 ms, 2.2 ms |
| Two words (14,794) | 2.9 ms, 5.9 ms | 2.0 ms, 1.6 ms |
| A typing mistake (15,833) | 34.9 ms, 77.8 ms | 17.0 ms, 40.3 ms |
| Only a filter (104,759) | 6.7 ms, 15.1 ms | 3.5 ms, 5.0 ms |
| A word and a filter (2,351) | 4.2 ms, 6.5 ms | 2.3 ms, 3.8 ms |
| A path (14,292) | 17.4 ms, 19.6 ms | 10.5 ms, 9.9 ms |
| Stars and question marks (30,399) | 7.6 ms, 9.9 ms | 3.8 ms, 2.7 ms |
| Nothing found | 68.0 ms, 33.7 ms | 22.3 ms, 19.8 ms |
| A long list by name (287,558) | 50.5 ms, 29.3 ms | 4.9 ms, 5.2 ms |
| A long list by path | 12.2 ms, 11.1 ms | 9.0 ms, 5.2 ms |
| A long list by size | 27.5 ms, 21.5 ms | 4.6 ms, 4.0 ms |
| A long list by time | 34.0 ms, 20.9 ms | 5.7 ms, 4.3 ms |
| 50 rows from row 500 of a list that is there | 0.06 ms, 0.02 ms | 0.11 ms, 0.04 ms |
| 50 rows from row 20,000 of a list that is there | 0.06 ms, 0.03 ms | 18.4 ms, 11.8 ms: **Rust loses**, it searches again |

What it says, plainly:

- **On a busy computer Rust is faster in every row but the last two, and much steadier.** Its key press stayed at
  2.3 ms in both runs while C# moved between 4 and 11 ms, and its slow key presses were half as slow. A reason that
  fits, not proven: C# borrows its threads from .NET's shared pool, which gives them late when every processor is
  taken, and then one thread does the work of eight. Rust's threads do nothing else.
- **On a quiet computer the short questions may be a tie or go to C#.** The best repetition of C# had a key press at
  1.10 ms, the best of Rust at 1.43 ms. In the first run, where C# was not disturbed as much, C# stood at 1.41 ms.
  This is the row to take again on a quiet computer. Both are far below what anybody notices.
- **Lists in another order and one letter are faster in Rust in every run**, 4 to 10 times for name, size and time:
  nothing is sorted that nobody looks at.
- **Rows far down a list are where Rust loses**: 12 to 18 ms for rows from 20,000 on, against nothing in C#, because
  the search runs again. Within the best 1,000 it is 0.04 to 0.11 ms. It is the price for keeping no list of half a
  million numbers for every search.
- Starting threads for every search was the try that lost. It is gone.

Not measured: a quiet computer, Linux and macOS (builds and passes the linter for both), more than a million
entries, more or fewer than 8 threads, and the app itself with Rust searching, which comes with the switch.

## Against the goals

| Goal | Measured | |
|---|---|---|
| A key gets its answer within 100 ms: 100,000 names | 99 of 100 key presses under 7.7 ms (35 ms in the worst run). The slowest of all 2,550: 99 ms | met |
| The same: 1,000,000 names | 99 of 100 under 10.4 ms (87 ms in the worst run). The slowest: 339 ms | met in 4 of 5 runs. In the fifth, a few key presses (under 1 of 100) were over 100 ms |
| The same: 5,000,000 names | 95 of 100 under 38 ms (104 ms in the worst run), 99 of 100 under 57 ms (399 ms in the worst run). The slowest: 2.7 s | met in 3 of 5 runs, **missed** in 2: there more than 1 of 100 key presses was over 300 ms |
| Nothing used while waiting in the background | 0 ms of processor time in 5 × 10 s | met |
| As fast as the best known program for it | not known: no other program was measured yet | open |

What misses, plainly:

- **The first letter among five million names.** One letter fits 2.7 million names, and all of them are kept and
  put in order: 47 ms in the middle, 99 ms in the slowest of 5 runs, on 8 threads. Every such search asks for a block of 21 MB,
  and the garbage collector of .NET then stops everything now and then. That is where the single key presses of
  399 ms and 2.7 s come from, together with the other programs that held the processors. From the third letter on
  a key press takes 7 ms.
- **Typing mistakes among five million names.** When nothing fits as typed, the slower search that allows a
  wrong letter runs over everything: 53 ms. Under the goal, but half of it is gone.
- Both are the first things the move to Rust has to make better: keep only the best few thousand and the count
  instead of every result, and no garbage collector.
- Nobody can say from these numbers how often a key press is slow on a quiet computer. The slowest ones here are
  as much the other programs as the search.

## How to repeat it

From the folder of the repository. On the owner's computer everything goes through the hidden script, one at a
time, and takes 6 to 25 minutes each (5 of them are the wait for a quiet moment, if there is none):

```
pwsh -NoProfile -File tools/build.ps1 src/OddExplorer.Bench -More "-c Release"
$bench = "dotnet src/OddExplorer.Bench/bin/Release/net9.0/OddExplorer.Bench.dll"
$tree = "$env:TEMP\oddexplorer-speedtree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 1500 -Log $env:TEMP\speed.txt -Run "$bench speed names 100000"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 1500 -Log $env:TEMP\speed.txt -Run "$bench speed names 1000000"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 3000 -Log $env:TEMP\speed.txt -Run "$bench speed names 5000000"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 2400 -Log $env:TEMP\speed.txt -Run "$bench speed tree 200000 $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 300 -Log $env:TEMP\speed.txt -Run "$bench clean $tree"
```

Reading folders, C# beside Rust, and Rust's walk beside the shared one. `speed make` only makes the files, when
`speed tree` has not left them there:

```
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 600 -Log $env:TEMP\speed.txt -Run "$bench speed make 200000 $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 1700 -Log $env:TEMP\speed.txt -Run "$bench speed walk $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 500 -Folder core -Run "cargo run --release --locked -p odd-engine --example walks -- $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 300 -Log $env:TEMP\speed.txt -Run "$bench clean $tree"
```

The index, C# beside Rust. `speed index` needs no files on the disk, only the list of made-up entries that it
writes for the measuring in Rust alone. `speed index-tree` needs the tree of `speed make`:

```
$entries = "$env:TEMP\oddexplorer-entries"
New-Item -ItemType Directory -Force $entries | Out-Null
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 1500 -Log $env:TEMP\speed.txt -Run "$bench speed index 1000000 5 $entries\entries.bin"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 1200 -Folder core -Run "cargo run --release --locked -p odd-engine --example index -- $entries\entries.bin 5"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 600 -Log $env:TEMP\speed.txt -Run "$bench speed make 200000 $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 1500 -Log $env:TEMP\speed.txt -Run "$bench speed index-tree $tree 5"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 300 -Log $env:TEMP\speed.txt -Run "$bench clean $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 300 -Log $env:TEMP\speed.txt -Run "$bench clean $entries"
```

Searching, C# beside Rust, on made-up names without a disk:

```
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 3000 -Log $env:TEMP\speed.txt -Run "$bench speed search 1000000 5"
```

Anywhere else, the same without the hidden script: `dotnet run -c Release --project src/OddExplorer.Bench -- speed names 1000000`.
A third word sets the repetitions (`speed names 1000000 9`), `--out file.json` also writes every single run.

- The result is a table in the log. Its last three rows say how busy the computer was: what other programs used
  of the processors during the measured stretches, how long the program waited for quiet, and how many
  repetitions started without it. Numbers from a run where that says "0 of ..." are the ones to keep.
- `speed tree` only makes files in a folder directly in the temp folder whose name starts with `oddexplorer-`, and
  refuses every other place. The tree stays for the next run, so `clean` it at the end.
- Which row is which: "first index" is `engine.Start()` on an empty data folder until `WhenIdleAsync` is done.
  "Catching up" is the same on a saved index. "A new file" is from the moment the file is made until a search for
  its name finds it. "A new process" starts the measuring program a second time and counts from the start of
  that process to the rows of its first search.
- A speed test also runs with the other tests (`SpeedTests.cs`): a key press among 200,000 names has to stay
  under 30 ms in the middle and 200 ms for the slow ones (95 of 100). That is many times what is measured here,
  so it only fails when something got really slow.

## Beside other programs

Nothing was downloaded or installed on the owner's computer, so there is no number of another program yet.
What could be measured fairly on a machine of GitHub, which belongs to nobody:

**Everything (voidtools): yes, for two things.** It can be had as a zip without an installer, has a command-line
program (`es.exe`) that asks the running program, and its license lets everybody use it. On the same made-up
files, in turns, on the same machine:

1. From the start of the program until every file and folder of the tree is in its index, with Everything set
   to index that one folder. Both programs then do the same job, reading folders.
2. The memory of the process when all of it is in.
3. One question from the command line and its answer, `es.exe` beside `oddexplorer`. This still waits for the
   command line of the other helper, so the workflow leaves it out for now.

What that leaves out has to be said beside the numbers:

- Everything's usual way is another one. As administrator, or with its service, it reads the file table of a
  whole NTFS drive and not the folders. OddExplorer runs without administrator rights and cannot do that (tried,
  see ENGINE-NOTES.md). On a whole drive Everything will be faster at the first index, and that must be written
  there when it is measured. Measuring it needs a whole drive of real files, which a machine of GitHub does not
  have in a form that says much.
- A key press inside its window cannot be measured from outside without measuring the remote control instead.
  The question from the command line is the nearest thing.
- The machines of GitHub have 4 processors and neighbours. The two programs are fair beside each other there,
  in turns, but the times are that machine's, not this computer's.

**File Pilot: no.** It is a program with a window only: its website tells of no command line and of nothing to
ask it from outside, and its terms forbid passing it on and taking it apart. To measure a search one would have to press keys in its window
by remote control and watch the screen for the result, on a machine without a graphics card. That measures the
remote control and the drawing, not the search. It can only be measured by hand on a real computer, for example
with a recording of the screen at many pictures a second, and that needs the owner's yes because it installs
something.

**The workflow** is `.github/workflows/speed.yml` ("Speed"), started by hand only, never by a push. It has **not
run yet**. On Windows it builds the measuring program, runs all of the above for OddExplorer, then downloads
Everything 1.4.1.1032 and `es.exe` from voidtools.com and measures both in turns with
`src/OddExplorer.Bench/compare-everything.ps1`, and at the end measures the window. On Linux and macOS it
measures OddExplorer alone, engine and window. The tables end
up in the summary of the run and as files. What the first run has to show, because it could not be tried here:
that Everything takes its settings from the file the script writes (`folders=` for the one folder, no drives),
and that `es.exe -get-result-count` counts every entry. The script warns when Everything lists fewer entries
than the tree has, and then its time must not be used.

## What is still open

- The numbers above are from a busy computer. They have to be taken again when it is quiet, or from the workflow.
- Nothing is measured on Linux or macOS yet. The workflow does it.
- No other program is measured yet.
- The move of the engine to Rust starts from these numbers. Every part that moves gets its rows here: C# and
  Rust in turns, and which one was kept. Reading folders has moved. The index in memory and on disk is finished in
  Rust and measured, and so are searching and ranking. The app still uses C# for both: the switch is next.
- The rows of part 2 and part 3 are from a computer that was fully busy. They have to be taken again when it is
  quiet, most of all the key press, where C# and Rust are close.
- The C# way of reading folders is still in the code, for programs that start without the Rust library beside
  them. It goes when the apps bring the library too.
