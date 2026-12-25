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

Both tables are from before the search moved to Rust. Since then the owner's computer was too busy to measure the
first one again in a way that says anything. On a quiet machine of GitHub with 4 processors the middle key press
among a million names took 1.1 ms with the search in Rust, and 1.5 ms with the one in C#
([part 4](#4-the-switch-the-app-searches-in-rust-the-c-of-reading-index-and-search-is-gone)).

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

## On quiet machines

The tables above are from a computer that was busy. These are from machines of GitHub, which do nothing else: the
workflow "Speed", run 51766663478 on branch `next`, December 25, 2026. Each machine has 4 processors and 14 to 15 GB
of memory, so the search ran on 4 threads, not on 8 as above. Windows is Windows Server (10.0.26100, an AMD
processor, the measuring ran at below-normal priority), Linux is Ubuntu 22.04, the Mac is macOS 15 on an Intel
processor. Other programs used 0.5 to 4 % of the processors during the measured stretches on Windows and Linux; on
the Mac that could not be read, and its numbers jump more. 5 repetitions, the middle one, with the lowest and the
highest in brackets.

**These are from before the switch (part 4 below)**: reading folders in Rust, index and search still in C#. The
next run of the workflow measures the engine as it is now, and these tables are what it has to be held against.
100,000 made-up names, without a disk:

| | Windows | Linux | Mac (Intel) |
|---|---|---|---|
| A key press, the middle one | 0.2 ms (0.2 to 0.21) | 0.21 ms (0.2 to 0.22) | 3.94 ms (2.41 to 5.76) |
| A key press, 95 of 100 are under | 3.97 ms (3.91 to 4.15) | 4.51 ms (4.26 to 4.76) | 12.6 ms (9.61 to 29.9) |
| A key press, 99 of 100 are under | 4.73 ms (4.63 to 4.76) | 5.28 ms (5.23 to 5.4) | 27 ms (13.8 to 74.2) |
| The slowest key press | 5.2 ms (5.1 to 5.36) | 6.36 ms (5.49 to 6.48) | 105 ms (20.1 to 190) |
| One letter | 4.49 ms (4.41 to 4.59) | 4.76 ms (4.73 to 4.8) | 10.8 ms (8.19 to 18.1) |
| A word with a typing mistake | 4.55 ms (4.54 to 4.83) | 4.83 ms (4.81 to 4.85) | 12.6 ms (10.8 to 20.9) |
| Nothing fits (the search for typing mistakes runs too) | 6.19 ms (6.17 to 6.19) | 6.52 ms (6.45 to 6.56) | 21.8 ms (12.2 to 31.5) |
| Putting the names into the index, one thread | 0.06 s (0.06 to 0.26) | 0.07 s (0.06 to 0.44) | 0.33 s (0.14 to 0.84) |
| Saving the index | 46 ms (42 to 72) | 13 ms (11 to 29) | 27 ms (23 to 70) |
| Loading the index file, checksums verified | 3 ms (3 to 18) | 3 ms (3 to 27) | 4 ms (4 to 21) |

1,000,000 made-up names, without a disk:

| | Windows | Linux | Mac (Intel) |
|---|---|---|---|
| A key press, the middle one | 1.61 ms (1.59 to 1.63) | 2.02 ms (1.96 to 2.06) | 4.42 ms (3.47 to 8.02) |
| A key press, 95 of 100 are under | 14.2 ms (14.1 to 14.3) | 14.2 ms (14 to 14.9) | 32.5 ms (23 to 48.8) |
| A key press, 99 of 100 are under | 17.6 ms (16.3 to 18.1) | 16.2 ms (15.8 to 17.8) | 94.9 ms (43.8 to 113) |
| The slowest key press | 20.4 ms (18.8 to 20.9) | 18.5 ms (17.8 to 20) | 234 ms (167 to 351) |
| One letter | 15.7 ms (14.5 to 16.8) | 15.4 ms (15.2 to 15.9) | 22.5 ms (21.7 to 35) |
| A word with a typing mistake | 47.1 ms (46.9 to 47.2) | 48.1 ms (47.6 to 48.5) | 73.8 ms (52 to 97.4) |
| Nothing fits (the search for typing mistakes runs too) | 64.4 ms (64.3 to 64.5) | 63.5 ms (63.4 to 63.6) | 91.8 ms (57.9 to 124) |
| Putting the names into the index, one thread | 0.92 s (0.9 to 1.37) | 0.97 s (0.95 to 1.53) | 2.62 s (1.23 to 2.68) |
| Saving the index | 493 ms (396 to 499) | 104 ms (102 to 109) | 208 ms (169 to 524) |
| Loading the index file, checksums verified | 29 ms (29 to 42) | 27 ms (27 to 40) | 85 ms (34 to 125) |

5,000,000 made-up names, without a disk:

| | Windows | Linux | Mac (Intel) |
|---|---|---|---|
| A key press, the middle one | 8.99 ms (8.94 to 9.03) | 10.6 ms (10.6 to 10.9) | 12.2 ms (12 to 13.8) |
| A key press, 95 of 100 are under | 72.4 ms (69.8 to 73) | 73.5 ms (72 to 74.7) | 102 ms (90.8 to 113) |
| A key press, 99 of 100 are under | 90.3 ms (84 to 91.8) | 86 ms (84.8 to 88.4) | 129 ms (119 to 135) |
| The slowest key press | 98.8 ms (93.2 to 106) | 97 ms (92.1 to 100) | 148 ms (138 to 264) |
| One letter | 76 ms (75.1 to 76.3) | 77.1 ms (74.9 to 79.3) | 108 ms (91.6 to 138) |
| A word with a typing mistake | 248 ms (237 to 269) | 241 ms (238 to 241) | 275 ms (266 to 342) |
| Nothing fits (the search for typing mistakes runs too) | 324 ms (323 to 325) | 330 ms (329 to 330) | 323 ms (317 to 332) |
| Putting the names into the index, one thread | 5.39 s (5.25 to 5.87) | 6.06 s (6.05 to 6.73) | 8.65 s (7.08 to 25.5) |
| Saving the index | 3,758 ms (3,421 to 3,922) | 1,075 ms (1,027 to 1,088) | 1,654 ms (822 to 2,732) |
| Loading the index file, checksums verified | 157 ms (149 to 174) | 150 ms (146 to 162) | 241 ms (230 to 300) |

200,000 empty files in 12,001 folders on the machine's disk:

| | Windows | Linux | Mac (Intel) |
|---|---|---|---|
| First index: every folder read, the index saved, changes watched from then on | 0.52 s (0.44 to 3.13) | 0.67 s (0.65 to 1.07) | 1.87 s (0.89 to 2.89) |
| The same as files and folders in a second | 404,378 | 316,702 | 113,313 |
| During the first index, the first result for "report" is there after | 11 ms (10 to 34) | 340 ms (334 to 346) | 105 ms (88 to 130) |
| The app starts again with the saved index: it can be searched after | 10 ms (8 to 24) | 7 ms (7 to 26) | 16 ms (15 to 80) |
| The same, counted from the start of a new process to its first results | 147 ms (147 to 151) | 144 ms (133 to 148) | 505 ms (331 to 989) |
| Catching up after a start when nothing changed | 119 ms (111 to 142) | 359 ms (356 to 377) | 147 ms (129 to 246) |
| Catching up after 1,000 new files and 1,000 removed ones | 233 ms (229 to 532) | 407 ms (395 to 410) | 287 ms (189 to 549) |
| A new file shows up in the results after (changes are collected for 200 ms) | 216 ms (208 to 221) | 202 ms (201 to 207) | 279 ms (240 to 282) |
| Processor time in 10 s of watching while nothing happens | 0 ms (0 to 0) | 0.4 ms (0.1 to 1.2) | 1.5 ms (0.4 to 65.5) |
| Making the files, for comparison | 81 s | 9 s | 29 s |

Reading the same folders, C# beside Rust in turns (part 1 below):

| | Windows | Linux | Mac (Intel) |
|---|---|---|---|
| First index, 1 thread: C# | 0.94 s (0.93 to 0.95) | 1.2 s (1.18 to 1.2) | 2.36 s (1.76 to 3.54) |
| First index, 1 thread: Rust | 0.96 s (0.96 to 0.99) | 0.9 s (0.88 to 0.91) | 1.42 s (1.32 to 1.83) |
| First index, 8 threads: C# | 0.48 s (0.46 to 0.49) | 0.48 s (0.47 to 0.49) | 0.89 s (0.86 to 0.93) |
| First index, 8 threads: Rust | 0.47 s (0.47 to 0.49) | 0.35 s (0.33 to 0.36) | 0.6 s (0.54 to 0.62) |
| Reading into the index, 8 threads: C# index | 0.4 s (0.4 to 0.42) | 0.43 s (0.42 to 0.49) | 0.75 s (0.6 to 1.41) |
| Reading into the index, 8 threads: Rust index | 0.39 s (0.37 to 0.4) | 0.29 s (0.29 to 0.29) | 0.44 s (0.39 to 0.73) |
| One question for each folder, 8 threads: C# index | 0.41 s (0.4 to 0.41) | 0.43 s (0.42 to 0.43) | 0.67 s (0.59 to 0.89) |
| One question for each folder, 8 threads: Rust index | 0.43 s (0.41 to 0.44) | 0.34 s (0.33 to 0.34) | 0.46 s (0.46 to 0.62) |

What they say:

- **The goal of 100 ms for a key press holds on a quiet machine with 4 processors up to five million names** for 99
  of 100 key presses on Windows and Linux (90 and 86 ms). On the Mac it holds for a million and misses for five
  million (129 ms).
- **A typing mistake among five million names takes a quarter of a second on 4 processors**, and a text that fits
  nothing a third of a second: the slower search that allows a wrong letter runs over everything. That is the
  slowest thing the search does.
- **Saving the index is 3 to 5 times slower on Windows than on Linux** (493 ms against 104 ms for a million entries).
  It is written to a new file and then put in the place of the old one. Not looked into.
- **On Linux the first result during the first index came after 340 ms**, on Windows after 11 ms. That is half of
  the first index, so the search waited for something there. Not looked into before the switch, and to be read
  again from the next run, because the index that the search waits for is another one now.
- **Reading folders: Rust is ahead on Linux and the Mac** (first index on 8 threads 0.35 s against 0.48 s, and 0.60 s
  against 0.89 s) and level on Windows (0.47 s and 0.48 s). With one thread on Windows C# was ahead by 2 %
  (0.94 s against 0.96 s).

In the same run the Mac with Apple's own processor never got a machine, and the comparison with Everything was not
part of it. The window was measured too; that belongs to [The window](#the-window).

## The move to Rust, part by part

The search moved from C# to Rust (`core/`), one part after the other. A part only moved when Rust gave the same as
C# on the same made-up files and was not slower. Both were measured in turns in one run, so that a computer that
gets busier or quieter in between did not decide it. The move is done: part 4 is the switch, and since then the
C# of reading folders, of the index and of the search is deleted. The tables of parts 1 to 3 stay as they were
measured, C# beside Rust, because that C# can only be measured again from the commits named there.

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

### 2. The index in memory and on disk: Rust kept

The index exists in Rust now (`core/engine/src/index.rs`, `fill.rs`, `store.rs`) and gives entry for entry what the
one in C# gives (`IndexTests`: the same 21,000 made-up changes three times over, the same scans of the same awkward
files, saving and loading). When this was measured the app did not use it yet: the search in C# read the index
directly, and an index on the other side of the border would have had to be copied for every search. So the switch
waited until searching and ranking had moved. It came with part 4, and the index in C# is deleted since then.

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
twice. Comparing the two entry by entry found a fault that the index in C# had as well, now
mended in both: an entry that was added just when the table of names grew was in that table twice, and was still
found after it was removed.

Not measured: a quiet computer, Linux and macOS (the code builds and passes the linter for both, and the comparison
for the Mac's way with accents has its test, but none of it has run there), more than a million entries, an index
file that is not in the system's cache, and memory mapping of the file, which is not built.

### 3. Searching and ranking: Rust kept

The search exists in Rust now (`core/engine/src/search.rs`). C# still takes the typed text apart and marks the
letters that fit; Rust finds the entries, ranks them and gives back the rows. `SearchInRustTests` asks both sides
about 190 questions on the same 30,000 made-up entries (words, capitals, accents, Cyrillic, Greek, Japanese, Korean,
typing mistakes, quotes, stars, minus, every filter, `in:`, `path:`, `a/b`, every order both ways, rows further
down, one thread, files opened before, text inside files, a search that is stopped) and wants the same number of
results and the same rows in the same order with the same letters marked. The measuring program checks the same for
its 250 questions on a million entries before it measures. The app uses it since part 4, and the comparing test
went with the search in C#: its last green run is commit `12a8d22`.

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

### 4. The switch: the app searches in Rust, the C# of reading, index and search is gone

Since this step the engine keeps its index in Rust and asks Rust for everything that is done with it: reading
folders into it, the changes that the watcher reports, saving and loading, searching and ranking, the rows of a
result list, the sizes of folders, the biggest files, files of the same size, and the list of files to read for
the search inside files. What the app sees of the engine (`Api.cs`) is as it was. The C# that did the same is
deleted (`NameIndex.cs`, `Scanner.cs`, `IndexFile.cs`, the old `Searcher.cs`, the border of part 1 in `Core.cs`): the
engine in C# went from 8,900 lines to 6,000. What stays in C#: taking the typed text apart, the letters to mark in a
name, the system's watcher, the list of opened files, the search inside files, the settings, and questions about
one path on the disk.

**What decided it** is the job "Searching" of the run on quiet machines named [above](#on-quiet-machines): C# and
Rust in turns in one process, on the same made-up names, checked to give the same results before anything is
measured. 5 repetitions, the middle one, 4 threads. The Mac with Apple's own processor never got a machine (the job
was cancelled while it waited), so nothing is known for it.

100,001 names, each cell C# / Rust in ms, **slower** where Rust took over 2 % longer:

| | Windows | Linux | Mac, Intel |
|---|---|---|---|
| A key press, the middle one | 0.229 / 0.266 **slower** | 0.201 / 0.221 **slower** | 3.75 / 0.619 |
| A key press, 95 of 100 are faster than | 4.18 / 1.51 | 4.50 / 1.72 | 14.1 / 4.06 |
| A key press, 99 of 100 are faster than | 5.15 / 1.68 | 5.72 / 1.92 | 49.7 / 7.67 |
| A key press, the slowest | 5.57 / 2.13 | 6.31 / 2.17 | 142 / 38.2 |
| One letter (53,007 results) | 4.74 / 1.63 | 4.71 / 1.85 | 11.5 / 6.16 |
| Three letters (3,151 results) | 0.28 / 0.343 **slower** | 0.237 / 0.242 **slower** | 5.29 / 0.666 |
| One word (1,545 results) | 0.269 / 0.307 **slower** | 0.265 / 0.231 | 3.67 / 0.529 |
| Two words (1,461 results) | 0.136 / 0.187 **slower** | 0.108 / 0.143 **slower** | 4.30 / 0.359 |
| A typing mistake (1,575 results) | 3.83 / 3.66 | 4.99 / 4.50 | 14.8 / 8.06 |
| Only a filter (10,506 results) | 0.617 / 0.584 | 0.716 / 0.6 | 3.85 / 1.73 |
| A word and a filter (228 results) | 0.22 / 0.294 **slower** | 0.206 / 0.197 | 4.09 / 0.45 |
| A path (1,149 results) | 0.674 / 0.587 | 0.721 / 0.559 | 5.11 / 1.29 |
| Stars and question marks (2,990 results) | 0.286 / 0.339 **slower** | 0.272 / 0.246 | 3.60 / 0.783 |
| Nothing found | 4.83 / 4.37 | 6.49 / 5.72 | 17.1 / 10.9 |
| A long list by name (28,894 results) | 2.46 / 0.893 | 2.83 / 0.928 | 13.8 / 2.46 |
| A long list by path (28,894 results) | 1.51 / 1.81 **slower** | 1.43 / 1.18 | 8.31 / 4.96 |
| A long list by size | 1.19 / 0.682 | 1.25 / 0.698 | 17.2 / 1.74 |
| A long list by time | 1.23 / 0.639 | 1.48 / 0.67 | 5.92 / 1.60 |
| 50 rows from row 500 of a list that is there | 0.024 / 0.044 **slower** | 0.025 / 0.037 **slower** | 0.071 / 0.151 **slower** |
| The first 50 rows beyond the best 1,000 (row 20,000), the middle one | 0.001 / 1.04 **slower** | 0 / 1.05 **slower** | 0.002 / 5.28 **slower** |
| The same, the slowest | 0.1 / 9.56 **slower** | 0.084 / 8.89 **slower** | 0.184 / 25.7 **slower** |
| 50 rows from anywhere after that | 0.023 / 0.045 **slower** | 0.027 / 0.038 **slower** | 0.088 / 0.149 **slower** |

1,000,001 names, each cell C# / Rust in ms:

| | Windows | Linux | Mac, Intel |
|---|---|---|---|
| A key press, the middle one | 1.50 / 1.11 | 2.06 / 1.44 | 3.64 / 2.82 |
| A key press, 95 of 100 are faster than | 16.5 / 12.3 | 15.1 / 14.4 | 31.5 / 23.2 |
| A key press, 99 of 100 are faster than | 21.7 / 14.2 | 18.1 / 16.1 | 47.5 / 29.3 |
| A key press, the slowest | 23.5 / 17.9 | 20.7 / 20.4 | 110 / 102 |
| One letter (532,781 results) | 18.1 / 13.2 | 16.4 / 16.0 | 35.6 / 25.4 |
| Three letters (31,720 results) | 1.95 / 1.51 | 2.19 / 1.49 | 3.61 / 2.86 |
| One word (15,542 results) | 1.86 / 1.31 | 2.13 / 1.48 | 3.68 / 2.94 |
| Two words (14,794 results) | 1.18 / 1.21 | 1.43 / 1.01 | 2.48 / 2.25 |
| A typing mistake (15,833 results) | 36.2 / 34.5 | 47.9 / 43.0 | 84.6 / 63.4 |
| Only a filter (104,747 results) | 5.02 / 2.83 | 5.92 / 3.84 | 7.24 / 4.58 |
| A word and a filter (2,352 results) | 1.14 / 1.13 | 1.41 / 1.03 | 1.86 / 1.80 |
| A path (14,292 results) | 5.89 / 5.61 | 7.11 / 6.35 | 10.9 / 9.30 |
| Stars and question marks (30,399 results) | 1.85 / 1.72 | 2.12 / 1.64 | 2.88 / 2.40 |
| Nothing found | 46.5 / 43.2 | 63.5 / 56.7 | 80.9 / 55.4 |
| A long list by name (287,692 results) | 18.9 / 4.12 | 22.5 / 4.92 | 37.9 / 5.97 |
| A long list by path (287,692 results) | 5.92 / 4.45 | 6.55 / 4.42 | 7.12 / 7.90 **slower** |
| A long list by size | 12.9 / 3.06 | 14.9 / 4.00 | 16.7 / 4.55 |
| A long list by time | 11.7 / 2.99 | 14.5 / 3.94 | 18.2 / 4.21 |
| 50 rows from row 500 of a list that is there | 0.022 / 0.047 **slower** | 0.026 / 0.061 **slower** | 0.054 / 0.124 **slower** |
| The first 50 rows beyond the best 1,000 (row 20,000), the middle one | 0.14 / 8.46 **slower** | 0.148 / 8.73 **slower** | 0.154 / 14.1 **slower** |
| The same, the slowest | 45.4 / 99.0 **slower** | 50.0 / 94.7 **slower** | 58.3 / 159 **slower** |
| 50 rows from anywhere after that | 0.04 / 0.072 **slower** | 0.051 / 0.066 **slower** | 0.071 / 0.103 **slower** |

The rows from "A long list by name" on are six broad questions ("a", "e", `kind:folder`, "report", `ext:pdf`,
`date:year`). With 100,001 names several of those lists are shorter than 20,000 rows and give nothing there, so
the middle of "the first 50 rows beyond the best 1,000" says little for that size. The slowest is the number to read.

The rule was: switch only if a key press is not worse in Rust, the middle one and the one that 95 of 100 are faster
than.

- **A million names: Rust is better in both on all three systems.** The middle key press 1.50 → 1.11 ms on Windows,
  2.06 → 1.44 ms on Linux, 3.64 → 2.82 ms on the Mac. 95 of 100: 16.5 → 12.3 ms, 15.1 → 14.4 ms, 31.5 → 23.2 ms.
- **100,000 names: the slow key presses are a third as long** (95 of 100: 4.2 → 1.5 ms on Windows, 4.5 → 1.7 ms on
  Linux, 14 → 4 ms on the Mac), **and the middle one is slower in Rust on Windows and Linux**: 0.229 → 0.266 ms and
  0.201 → 0.221 ms. By the letter of the rule Rust loses that row. It was switched all the same: 0.04 ms is nothing
  a person can notice, and the slow key presses are what one does notice.
- On the Mac C# was slow and unsteady with few names (3.75 ms in the middle with 100,000 names, as much as with a
  million), Rust was not (0.62 ms). A reason that fits, not proven: C# borrows its threads from .NET's shared
  pool for every search, and Rust's threads do nothing else.

**Where Rust loses**, all of it:

- Short questions among 100,000 names on Windows: three letters, one word, two words, a word and a filter, stars,
  each 0.03 to 0.07 ms slower. On Linux two words (0.108 → 0.143 ms). Every question crosses the border and wakes the
  waiting threads, and with so few names that is a part of the whole.
- A long list in the order of the path: Windows with 100,000 names (1.51 → 1.81 ms), the Mac with a million
  (7.12 → 7.90 ms). Faster on Linux in both.
- 50 rows of a list that is there: 0.02 → 0.04 ms (the Mac 0.07 → 0.15 ms). Every call crosses the border and
  builds its rows from the index, where C# read its own memory.
- **The first rows beyond the best 1,000**: 8.5 ms in the middle and 99 ms at worst with a million names on Windows
  (95 ms on Linux, 159 ms on the Mac), where C# took 0.14 ms in the middle and 45 to 58 ms at worst (C# sorted
  everything only when somebody went that far). Rust searches once more there, for the whole order. This was
  changed after the run, see below.

**Rows far down, after that run.** A result list keeps the numbers of its best 1,000 entries. When rows from 500 on
are asked for, the list begins the search for the whole order beside, on another thread, and gives the rows that it
has at once. The whole order is a number for each result (4 bytes, 2 MB for half a million results), kept for that
one list. Whoever scrolls down gets there after it is ready. Only a jump straight from the top to far down waits
once, as long as one search. The app asks for rows away from the window's thread in any case.

Measured after the switch, on the owner's computer (20 logical processors, 8 threads search), hidden and at
below-normal priority, `speed search 1000000 3`: a million made-up names, 3 repetitions, the middle one with the
lowest and highest. **The computer was busy**: other programs used 71 % of all processors in the middle and up to
99 %, and no repetition began in a quiet moment.

| | Rust, after the switch |
|---|---|
| A key press, the middle one | 2.96 ms (1.68 to 3.80) |
| A key press, 95 of 100 are faster than | 15.0 ms (9.3 to 16.6) |
| A key press, 99 of 100 are faster than | 26.5 ms (19.2 to 34.9) |
| A key press, the slowest | 90 ms (28 to 111) |
| 50 rows from row 400 of a list that is there | 0.04 ms |
| 50 rows from row 500, where the whole order is begun beside | 0.19 ms, at worst 0.62 ms (0.38 to 1.05) |
| The first 50 rows beyond the best 1,000, half a second after row 500 | 0.28 ms, at worst 0.43 ms (0.43 to 0.71) |
| The same for who jumps straight there, without having been at row 500 | 5.3 ms, at worst 63 ms (63 to 63) |
| 50 rows from anywhere after that | 0.07 ms |

So who scrolls waits for nothing: the rows beyond the best 1,000 came in under a millisecond at worst. Who jumps
to the end at once waits once, 63 ms on this computer for the longest of the six lists (99 ms on the quiet Windows
machine with its 4 processors, before the change, which did not make that case faster).

The same million names through `speed names 1000000 5`, a few minutes later, when other programs used 93 % of all
processors: the middle key press was 10.3 ms (1.56 to 42.1 over the 5 repetitions), 95 of 100 under 296 ms (6.0 to
1,343), the slowest 1.8 s (0.013 to 4.9 s). **That says how busy the computer was, not how fast the search is**: a
program at below-normal priority gets its threads late when all processors are taken, and the quietest repetitions
(a middle key press of 1.56 ms, 95 of 100 under 6.0 ms) are nearer to what the search takes. The search in C# had single key presses of 5.7 s under the same
kind of load (part 3). The table at the top of this file is therefore left as it was measured before the switch,
when the computer was less busy. The sizes do not depend on that: 72.4 bytes of memory and 70.3 bytes of file for
each entry (C#: 78.0 and 76.9).

Real files after the switch, `speed tree 200000` on the same computer: 200,000 empty files in 12,001 folders in the
temp folder, 5 repetitions. Other programs used 55 % of all processors in the middle and up to 90 %. Beside it
what the same measurement gave before any part had moved ("Real files" above, with other programs at 74 %). The two
are **not** in turns and a day apart, so a small difference means nothing:

| | Before the move, all C# | After the switch |
|---|---|---|
| First index: every folder read, the index saved, changes watched from then on (8 threads) | 0.45 s (0.31 to 1.31) | 0.25 s (0.20 to 0.62), which is 855,000 files and folders in a second |
| During the first index, the first result for "report" is there after | 32 ms (12 to 156) | 13 ms (12 to 32) |
| The app starts again with the saved index: it can be searched after | 12 ms (10 to 32) | 11 ms (11 to 26) |
| The same, counted from the start of a new process to its first results | 230 ms (149 to 259) | 116 ms (111 to 120) |
| Catching up after a start when nothing changed | 185 ms (169 to 247) | 155 ms (108 to 333) |
| Catching up after 1,000 new files in 200 folders and 1,000 removed from 200 others | 235 ms (226 to 237) | 240 ms (230 to 240) |
| A new file shows up in the results after (changes are collected for 200 ms) | 218 ms (217 to 230) | 218 ms (216 to 232) |
| Processor time in 10 s of watching while nothing happens | 0 ms | 0 ms |
| The index file | 15.7 MB | 14.0 MB |
| Memory of the whole measuring process with the index loaded (working set) | 125 MB | 79 MB |

The first index takes about half the time, and so does a new process until its first results. Catching up and
a new file are as they were: there the time is the disk's and the 200 ms of collecting.


What changed besides the speed:

- **The index file has a new form**, the one of part 2, 70 bytes for an entry and not 77, and the index takes 72
  bytes of memory for an entry and not 78. A file that the app
  wrote before the switch is not read: the folders are read once more after the update, and the file is written
  anew.
- **The program needs the library in Rust beside it** (`odd_engine`). Without it the engine does not start. Before,
  only reading folders fell back to C#.
- While folders are read the engine no longer says which folder it is in (`EngineStatus.CurrentFolder` is the
  root that is being read), only how many entries it has. How many folders could not be read is known when the reading is done.
- The tests that held C# against Rust went with the C#. In their place: reading folders is held against what .NET
  itself lists on the same awkward files, the index against a simple list kept beside it in the test, the count of
  typing mistakes against the textbook way of counting them (4,000 made-up pairs, in `search.rs`).

Not measured: the switched engine on a quiet machine (the next run of the workflow does that for names, real files
and reading; its job "Searching" now measures Rust alone), the Mac with Apple's own processor, the rows far down on
a quiet machine since they are made beside, five million names, and the window of the app with the search in Rust.

## Against the goals

Measured before the search moved to Rust, on the busy computer. For the quiet machines see
[On quiet machines](#on-quiet-machines).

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
- Both were the first things the move to Rust had to make better. It is done (part 4): only the best 1,000 are
  kept beside the count, and no garbage collector runs in the search. Five million names were not measured again
  since, so the table above still shows the search in C#.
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

Reading folders into the index, and Rust's walk beside the shared one. `speed make` only makes the files, when
`speed tree` has not left them there:

```
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 600 -Log $env:TEMP\speed.txt -Run "$bench speed make 200000 $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 1700 -Log $env:TEMP\speed.txt -Run "$bench speed walk $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 500 -Folder core -Run "cargo run --release --locked -p odd-engine --example walks -- $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 300 -Log $env:TEMP\speed.txt -Run "$bench clean $tree"
```

The index. `speed index` needs no files on the disk, only the list of made-up entries that it writes for the
measuring in Rust alone. `speed index-tree` needs the tree of `speed make`:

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

Searching, with the long lists and the rows far down, on made-up names without a disk:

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

## Copying files

Seconds until the copy is done for the person who waits: every file is there under its name. The same files with the programs of the system, in turns,
on machines of GitHub with 4 processors: workflow "Speed" with `only_copying`, run 51779996888 on `next`, December 25, 2026. The middle of 3
rounds, with the lowest and the highest in brackets. "Checked" means that the copy is afterwards read back and compared.

| Windows Server (10.0.26100) | OddExplorer | OddExplorer, checked | Explorer | robocopy | robocopy /MT:8 |
|---|---|---|---|---|---|
| 2,000 files of 4 KB | 2.24 (1.98 to 2.33) | 1.81 (1.77 to 2.15) | 4.97 (4.92 to 5.12) | 1.62 (1.58 to 2.05) | 1.25 (1.18 to 1.45) |
| 10,000 files of 4 KB | 11.22 (10.88 to 13.13) | 11.11 (10.74 to 11.25) | 25.06 (24.97 to 25.09) | 9.59 (9.01 to 20.92) | 7.52 (7.21 to 11.17) |
| 1 file of 1 GB | 0.45 (0.44 to 0.45) | 0.54 (0.53 to 0.55) | 0.43 (0.43 to 0.43) | 0.43 (0.43 to 0.43) | 0.43 (0.43 to 0.43) |
| 3,000 mixed files | 3.12 (2.84 to 3.23) | 3.35 (3.22 to 3.93) | 8.08 (7.87 to 8.16) | 2.32 (2.28 to 2.82) | 1.81 (1.71 to 1.85) |

| Linux (Ubuntu 22.04) | OddExplorer | OddExplorer, checked | cp -r |
|---|---|---|---|
| 2,000 files of 4 KB | 0.12 (0.11 to 0.12) | 0.11 (0.10 to 0.11) | 0.07 (0.07 to 0.07) |
| 10,000 files of 4 KB | 0.42 (0.41 to 0.43) | 0.43 (0.42 to 0.45) | 0.30 (0.30 to 0.30) |
| 1 file of 1 GB | 0.50 (0.50 to 0.54) | 0.57 (0.56 to 0.59) | 0.66 (0.66 to 0.66) |
| 3,000 mixed files | 0.47 (0.47 to 0.47) | 0.56 (0.56 to 0.85) | 0.75 (0.75 to 0.76) |

| Mac (macOS 15, Intel) | OddExplorer | OddExplorer, checked | cp -R | cp -Rc (clones) | ditto |
|---|---|---|---|---|---|
| 2,000 files of 4 KB | 0.98 (0.86 to 1.14) | 1.54 (1.38 to 1.72) | 1.47 (1.46 to 1.62) | 0.63 (0.63 to 0.65) | 1.87 (1.68 to 2.03) |
| 10,000 files of 4 KB | 5.50 (4.43 to 6.03) | 8.54 (7.20 to 12.34) | 8.55 (8.38 to 9.87) | 3.54 (3.13 to 3.64) | 9.75 (9.38 to 9.85) |
| 1 file of 1 GB | 0.08 (0.04 to 0.10) | 3.47 (2.64 to 4.11) | 1.28 (1.07 to 1.29) | 0.02 (0.01 to 0.15) | 1.21 (1.14 to 1.40) |
| 3,000 mixed files | 1.51 (1.50 to 1.51) | 5.50 (4.44 to 5.52) | 4.79 (3.70 to 5.29) | 1.14 (0.99 to 1.18) | 4.47 (4.37 to 33.61) |

What they say:

- **On Windows a copy takes less than half the time of Explorer** for small and mixed files, and the same for one large file (0.02 s more).
  robocopy is quicker with small files: 9.6 s against 11.2 s for 10,000 of them, and 7.5 s with 8 threads.
- **On Linux it is quicker than `cp` for large and mixed files, and slower for many tiny ones**: 0.42 s against 0.30 s for 10,000.
- **On the Mac it is quicker than `cp -R` and `ditto`** everywhere, and slower than `cp -Rc`, which makes clones as Finder does: 5.5 s against 3.5 s
  for 10,000 tiny files. "Checked" makes no clones there, so it is a real copy.
- These programs do not wait for the disk, and since December 25, 2026 neither does OddExplorer's copy: it does that behind the job. On Windows the
  10,000 files were on the disk after 13.9 s, the 1 GB after 6.6 s and the mixed files after 12.3 s. If somebody pulls the plug before that,
  OddExplorer looks at the copies at the next start; the others do not.
- Before that change the same copies took 84.0, 6.46 and 23.9 s on Windows (run 51766663478).

### Moving to another drive

From C: to D: on the same kind of machine, run 51792567071 on `next`, December 25, 2026. The middle of 3 rounds, with the lowest and the highest in
brackets. The runners with Linux and macOS had no second drive, so `mv` was not measured.

| Windows Server (10.0.26100) | OddExplorer | Explorer | robocopy /MOVE |
|---|---|---|---|
| 2,000 files of 4 KB | 1.48 (1.38 to 2.27) | 6.45 (6.28 to 7.35) | 1.66 (1.41 to 1.78) |
| 10,000 files of 4 KB | 8.11 (7.81 to 8.68) | 32.79 (32.55 to 33.43) | 8.03 (6.85 to 9.11) |
| 1 file of 1 GB | 6.14 (6.14 to 6.16) | 0.33 (0.32 to 0.34) | 0.34 (0.33 to 0.37) |
| 3,000 mixed files | 8.03 (7.43 to 8.17) | 10.22 (10.12 to 10.47) | 1.84 (1.83 to 1.88) |

- OddExplorer deletes an original only when its copy is on the disk and was read back. **With small files it still takes a quarter of the time of
  Explorer**, about as long as robocopy.
- **With one large file it is much slower**: of about 6 s, 3.8 s are the wait for the disk and 2.0 s are reading, mostly reading the copy back. The
  0.33 s of Explorer are too short to write 1 GB to that disk, so it does not seem to wait. The same wait makes the mixed files slower than robocopy.
- Up to run 51779996888 a move flushed every file by itself. Since then many files are flushed together. To a second folder on C: that only counts as
  another drive, one round each, before and after: 2,000 files 15.4 and 5.4 s, 10,000 files 83.5 and 35.9 s, 1 GB 11.0 and 8.8 s, mixed files 23.3
  and 17.2 s.

## Finding duplicates

44,024 made-up files on the owner's computer (see [How it was measured](#how-it-was-measured), as busy as then, below-normal
priority), Release build, December 25, 2026. The middle of 3 rounds, with the lowest and the highest in brackets. "From the
drive" means that the files were not in the memory of the system.

| | From the drive | From memory | Read | Groups |
|---|---|---|---|---|
| Before, every folder | 15.34 s (15.15 to 20.3) | 8.08 s (7.1 to 8.51) | 1,018 MB | 4,008 |
| Now, every folder | 3.64 s (3.5 to 3.98) | 2.54 s | 835 MB | 4,008 |
| Now, without the system and the apps, as in the window | 0.69 s (0.62 to 0.88) | 0.39 s | 424 MB | 608 |

The last line looks at fewer files, so it is not a quicker way to do the same. How long a real computer with 750,000 files
takes was not measured, and neither was a hard disk.

To repeat it: `OddExplorer.Bench speed duplicates 40000 <a new folder in the temp folder> 3`.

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

**The workflow** is `.github/workflows/speed.yml` ("Speed"), started by hand only, never by a push. It ran for the
first time on December 25, 2026, without the part for Everything, which has **not run yet**. Its numbers are in
[On quiet machines](#on-quiet-machines). On Windows it builds the measuring program, runs all of the above for OddExplorer, then downloads
Everything 1.4.1.1032 and `es.exe` from voidtools.com and measures both in turns with
`src/OddExplorer.Bench/compare-everything.ps1`, and at the end measures the window. On Linux and macOS it
measures OddExplorer alone, engine and window. The tables end
up in the summary of the run and as files. What the first run has to show, because it could not be tried here:
that Everything takes its settings from the file the script writes (`folders=` for the one folder, no drives),
and that `es.exe -get-result-count` counts every entry. The script warns when Everything lists fewer entries
than the tree has, and then its time must not be used.

## What is still open

- The engine as it is since the switch has not been measured on a quiet machine. The next run of the workflow
  does it; [On quiet machines](#on-quiet-machines) is what it has to be held against. Until then the tables
  "Names only" and "Real files" and the table of the goals are the engine before the switch on a busy computer.
- The Mac with Apple's own processor is not measured at all: its machine never came in the first run.
- No other program is measured yet.
- Rows far down a long list, since the whole order is made beside: only measured on the busy computer.
- [On quiet machines](#on-quiet-machines) still shows two numbers from before they were looked into (run
  51781691643, before and after in turns on one machine, 200,000 files):
  - On Linux the first result during a first index waited until the system watched every folder. Both now run at
    once: 115 to 119 ms before, 9 ms after. The whole first index took 0.30 to 0.32 s before and 0.24 s after.
  - Saving on Windows wrote the whole file in one call, and that took twice as long as pieces of 1 MB: 73 MB took
    about 890 ms and now 440 ms, 367 MB 5.0 s and now 2.3 s (the parts measured alone, in Rust). What is left is
    the disk of the machine: the Linux machine of the same run took 400 ms and 2.0 s. Nobody waits for it, the index can be
    searched and changed meanwhile.
- Rust loses the middle key press among 100,000 names by 0.02 to 0.04 ms on Windows and Linux (the border and
  the waking of the threads). Nothing was done about it.
