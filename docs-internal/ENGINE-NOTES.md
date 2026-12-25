# OddExplorer engine: how it works, limits, numbers

For whoever works on `src/OddExplorer.Engine` next. The public API is in `ENGINE-API.md`; what it must do is in
`ENGINE-SPEC.md`. This file says how it is built, what was decided and why, what was measured, and what is not done.

## How it works

**Where the work is done.** The index of names, reading folders into it, the index file and the search are in Rust
(`core/engine`, see `core/README.md`). C# holds one index by its number (`CoreIndex.cs`, the only file that calls
Rust) and does what goes on around it: the public API, what is scanned when, watching for changes and asking the
disk about them, what was opened before, the text inside files, the pipe. All of it was C# first. It moved part by
part, each part only when Rust gave the same on the same made-up files and was faster or smaller, and the C# of
a part was deleted when the app switched to Rust for it (`SPEED.md`, "The move to Rust"). The Rust library has to
be beside the program: there is no second way in C#.

**The index of names** (`core/engine/src/index.rs`) is a handful of parallel arrays, one slot per file or folder:
parent, size, modified time, flags, extension number, a location score and the depth. Names live in two byte pools:
the real name (WTF-8, so names that are not valid Unicode survive) and a folded copy (lower case, accents of Latin,
Greek and Cyrillic letters removed, a zero byte after each name). A hash table of (parent, name) finds an entry by
path. There is no tree of objects and no string per file.

- Which letter folds to which is one table that is part of the program, written twice by one run of
  `OddExplorer.Bench fold-table`: `core/engine/src/fold_table.rs` for Rust and `src/OddExplorer.Engine/FoldTable.cs`
  for C#. Nothing asks the system the app runs on. It did before in C# (`ToLowerInvariant`, `Normalize`), and a Mac
  with a newer Unicode folded two letters differently than Windows (U+1C89 and U+10D50 got small letters there), so
  the same index file would have been searched differently from system to system. The table is the one .NET 9.0.23
  gave on Windows 11. Writing it anew on another system can change it: then the format number of the index file has
  to go up, because the folded names are in the file.
- An entry's number stays the same until the index is compacted. A removed entry is only flagged. A rename makes a
  new entry (its children move to it); a move keeps the number. `compact` squeezes out removed entries when they are
  more than a tenth (the engine asks for it before it saves), renumbers parents first and raises `epoch`, which old
  `SearchResults` notice: their rows then say "gone".
- A folder's size slot holds the number of entries in it, not bytes. Sums of bytes below folders are computed in
  one pass when asked for (`FolderSizes`, `FolderSize`, `Find`) and kept until the index changes.
- The kind of a file is not stored: it follows from the extension number.
- One reader-writer lock, in Rust. Searches take it shared for a few milliseconds; scans and the watcher take it
  exclusive for short batches (one folder's listing, one batch of events). C# never holds it: every question is
  one call that takes the lock and lets go of it, so what belongs together is asked in one call (`index_apply` for
  a batch of changes, `index_refresh` for one row, `index_find` with the sums below a folder).
- Nothing of the index is in C#'s memory, and C# has no pointer into Rust's. An answer is copied across the border.

**Searching** (`core/engine/src/search.rs`; `QueryParser.cs` takes the typed text apart, `Searcher.cs` asks). The
longest word of the query is looked for in the whole folded pool with the `memchr` library, on up to 8 threads
that are started once and wait for work (`core/border/src/crew.rs`). Each hit offset is mapped back to its entry,
and only that entry is checked against everything else (other words, excluded words, wildcards, filters) and
scored. Filters about where something is (`in:`, `path:`, words with a slash) are turned into one bit per entry
before the pass. Each thread keeps only the best 1,000 while it looks and counts the rest, so a list in another
order than "the best first" costs no sorting of everything. The answer is the count, the numbers of the best
1,000 entries, and the rows that were asked for (`CoreIndex.Search`). Rows further down are asked for by number
(`CoreIndex.Show`); C# marks the letters that fit in each row.

- Past the best 1,000 of a long list the search runs once more and gives the whole order, a number for each
  result (4 bytes), which the list keeps (`SearchResults.Order`). That takes as long as a search, so it is begun
  beside as soon as somebody comes to row 500, and nobody who scrolls waits for it. Only who jumps straight to
  the far end of a list waits, once (10 ms at 100,000 names, up to 100 ms at a million, measured).
- Score: how the words sit in the name (whole name 4, start 3, start of a word 2, anywhere 1; camelCase and
  letter/digit borders count as word starts), a big bonus for exact over typo matches, then location (Desktop,
  Documents and the like up; `node_modules`, caches, hidden folders down), depth, name length, how recent, a bonus
  for programs, and what the user opened before (`UsageStore.cs`: half-life 30 days; the file picked for exactly
  this text comes first). The list of what was opened stays in C#. Rust gets it once, each path with its points,
  whenever it changed (`CoreIndex.Usage`), and with a search only which of them were picked for this text.
- Typos: a second try, only when nothing at all matches as typed. Exact results and look-alikes are never in one
  list (the spec said "under 20 exact results"; changed after a test of the window found "2026-02" next to
  "2026-03"). Bit-parallel (Wu-Manber with swapped neighbours), counted in letters not bytes, only for Latin, Greek
  and Cyrillic words. Only letters can be typos: digits and signs of the typed word must be in the name as typed,
  a digit in the name is never skipped or taken for a letter, and the number of letters alone decides how many
  typos are allowed (4 to 7 letters one, 8 or more two; `IMG_2041` has three letters and gets none). This pass
  looks at every name and is the slowest kind of query (see the numbers).
- Sorting by path with many results uses a table of every entry's place in path order, built on first use and
  kept until the index changes (4 bytes per entry while it lives). Before that, comparing paths pair by pair took
  seconds for half a million results.

**Scanning** (`core/engine/src/fill.rs`, `list.rs`, `rules.rs`; `SearchEngine.cs` decides what is scanned when). A
first index or a full scan is one call (`CoreIndex.Scan`), in which a few threads take folders from a shared pile,
decide by the rules which folders stay closed, and put what they found straight into the index, a folder at a time
in a short write lock, compared with what the index had for it. A new folder that the watcher reports is read the
same way, below that folder only. Links (symbolic links, junctions) are entries but are never followed. Mount
points, excluded folders and online-only cloud folders are listed as entries and not opened.

- On Windows a folder is opened once: the same handle gives the folder's own time and its listing
  (`GetFileInformationByHandleEx`, in `core/border/src/folder.rs`, the only `unsafe` this needed). Opening is the
  expensive part of a scan there, because every open passes the virus scanner; asking for the time by path and
  then listing opened each folder twice.
- On Linux and macOS the parent's listing already gave the folder's time exactly, so the walk passes it down and
  does not ask again.
- Names and paths cross the border as UTF-16, as the system gave them, so a name that is no proper text stays
  whole.
- On Linux a name is any bytes. A byte that is no text is kept as half a sign, U+DC00 and the byte, the same way as in
  `src/OddExplorer.Files` (`Libc`), and becomes that byte again when the disk is asked. So two names that differ
  only there stay two files, and folders with such names are read. .NET cannot ask for such a path (it asks with
  U+FFFD and hears "not there"): `DiskNow` lets Rust ask (`disk_look`), or the file would leave the index as soon as
  its row is shown.
- `ReadingFoldersTests` reads awkward files (long paths, names that end in a dot, names that are no text, links in
  a circle, folders without rights) and holds every entry against what .NET's own listing sees.
- The scan says how many entries it has read ten times a second (`EngineStatus.ScannedEntries`). It does not say
  which folder it is in: `EngineStatus.CurrentFolder` is the root that is being read. How many folders could not be read and
  how many are in a cloud is known when a scan is through.
- Catching up after a restart: a folder whose own modified time is the same as last time is not listed, only its
  subfolders are looked at the same way. The time is asked from the folder itself, before listing it (the time in the
  parent's listing can be stale on NTFS). Only on file systems known to keep that time finely (NTFS, ReFS, APFS,
  ext2/3/4, btrfs, xfs, zfs, f2fs, bcachefs, tmpfs, overlay); elsewhere (FAT, exFAT, HFS+ with its whole seconds,
  network, unknown) everything is listed again.
- The clock that stamps folders goes in steps (up to a sixtieth of a second), so a change right after a folder was
  read can leave the same time on it. A folder whose time is less than two seconds old when it is read is marked
  (`JUST_CHANGED`), and the next catch-up reads it whatever its time says. On a Linux machine four out of five changes
  made at once after a scan were missed without that.
- That finds new, removed and renamed entries. It does not find a file that only grew: for that, after a catch-up,
  every folder is listed once more on one thread at low priority (`EngineOptions.BackgroundRefresh`), and it steps
  aside whenever a real scan waits.

**Watching** (`Watcher.cs`, `DiskNow.cs`). One `FileSystemWatcher` per root. Events are only hints: they are
collected for 200 ms, then the index is asked once which of the paths concern it (`index_look`), every one of
those is looked at on disk in C#, with the index free, and the index is made to agree in one call and one lock
(`index_apply` in `core/engine/src/asked.rs`). So lost, doubled or wrongly ordered events cannot make the index wrong, and renames of
folders keep everything below. A buffer overflow or a watcher error asks for a catch-up scan of that root. No timer
runs while nothing happens.

- While folders are read, a change can be looked at and put into the index between the moment in which its folder is
  read and the one in which the names go in; those older names then undo it. So what is reported during a scan
  counts at once and is looked at once more when the scan is through (`ReadingBegins`, `ReadingEnded`).
- What was made in a folder right before the folder got another name is reported with the old path, where nothing is
  any more. So a folder that was renamed or moved is caught up with (`CatchUpWith`): one question about the time of every
  folder in it. And a scan that comes to a folder's old path only takes it for gone when the index still has it there.
- Linux watches every folder on its own. A scan can read a new folder before .NET gets to watching it, and nobody
  reports what is made in it between the two. So an event that says a folder was made is no news when the index has
  the folder already, but it is caught up with too: .NET reports it after it has set the watch.
- Windows lets nobody rename a folder while anything below it is open, however shortly and with whatever rights.
  Installers, unpackers and git fill a folder and rename it right after, which is when the engine looks at what is
  new: about five in a thousand of those renames were refused because of us. So (`core/border/src/quiet.rs`):
  - A single path is asked about without opening it (`NtQueryInformationByName`, Windows 10 1709 and later; where it is
    not known, the path is opened as before). That goes for the watcher, for rows on the screen and for the time of a
    folder when catching up. It also takes an eighth of the time, as no virus scanner looks at it.
  - A folder that has to be listed has to be open. The engine asks for an oplock on it (read and handle), so whoever
    wants to rename a folder above it waits until it is closed, some tens of microseconds, and is not refused. Between
    the opening and the oplock a rename can still be refused; `FILE_FLAG_OPEN_REQUIRING_OPLOCK` did not help there.
  - A scan leaves a folder in which something changed within the last quarter of a second for last, for a second at
    the longest (`BUSY` in `core/engine/src/fill.rs`).
  - What the watcher has read (new folders, renamed ones, everything after lost events) waits until nothing has happened
    in it for a quarter of a second, two seconds at the longest. Files made in a new folder are reported one by one
    and do not wait; only what a folder brought along when it was moved here does.
- Where capitals do not count, a rename that only changes capitals leaves the old path "there", and asking for a
  file by path gives back the spelling one asked with. Windows reports such a rename with both names. macOS often
  reports two separate events, which arrive as "made" for a file the index already has (the first run on Actions
  failed on exactly that). So when an event is about a name, or spells an indexed name differently, the names of
  the folder are read to see how the disk writes it (`DiskNow.TrueName`).
- Linux: every folder costs one inotify watch out of a budget per user (`fs.inotify.max_user_watches`). When it is
  used up, .NET reports an error per folder that got none; the first one puts the root on a look every few minutes
  (`EngineStatus.WatchLimit` says so), the rest are ignored. A folder without rights is reported the same way and
  ignored: the scan cannot list it either. Setting up the watches walks the whole tree once; that is .NET's doing
  and costs about as much as a listing.
- A watcher that dies (drive unplugged) is dropped and the root is scanned, which starts a new one. If that fails
  again within a minute the root is left to the look every few minutes instead of scanning in a circle.
- On Linux the watches are set up beside the first scan of a root, not before it (`WatchBesideFirstScan`): both
  walk the whole tree, and nothing could be found until the first walk was through. What changed before a folder was
  watched is caught up with right after, and then every folder is listed once more in the background, as after
  every start. Where folder times cannot be trusted, the watching still comes first.
- A changed name that is no text arrives with U+FFFD in it. Then the names of its folder are read again
  (`LookAgainIn`). A folder whose own name is no text cannot be watched by .NET: what changes in it is seen by the next scan.
- When is an entry gone? A stick that is pulled out, a computer on the network that is off and a root that was
  moved away all answer "not there" or an error for every file on them. Taking that for "deleted" threw the files out
  of the index one by one, as fast as the list on the screen asked about its rows, and a later catching up did not
  bring them back, because the times of their folders had not changed. So there is one rule in one place
  (`DiskNow.ReallyGone`): an entry leaves only when the disk clearly says that nothing has its name (not found, and
  no other error) and the root it lies in is there and answers. It is asked wherever something used to be removed
  because the disk did not answer: `RefreshEntry` (which then also marks the root as not connected, and takes the
  mark away when a file on it answers again), and a scan that cannot list a folder because it is "not there". The
  changes that the system reports (`ChangeFeed`) follow the same rule with what they have already: `DiskNow.Probe`
  says whether "nothing" was the system's answer or an error, and each root is asked once for a batch, because a
  deleted folder reports thousands of paths at once. The root is what decides: .NET also answers "nothing there"
  for a drive that is not ready and a computer that cannot be reached. The scan in Rust has the same rule
  (`list::really_gone`).

**Saving** (`core/engine/src/store.rs`). The arrays are written as they are: a header, the sections each with its
length and a sum, an end mark. Written to a temporary file beside the target (for the user only), then moved into
place. Loading reads them back and checks that they make sense together; anything odd and the file is not used,
and the disk is read again. Saved after the first scan, five minutes after a change, and on stop. The file is
`index.odx` as before, with format number 2: the file that the engine in C# wrote (number 1) is not read, so the
first start after the update reads the disk once more.

**Inside files** (`ContentIndex.cs`, `FileText.cs`, `SearchEngine.Content.cs`). Off by default, only in folders the
user picked. A thread at lowest priority compares the index of names with a SQLite database (path, size, time per
file), reads what is new or changed, and forgets what is gone. It waits on an event, lets bursts settle, and pauses
while searches come in. Files that cannot be read are remembered with their size and time so they are not tried
again until they change. The FTS5 table is contentless (`content=''`, `contentless_delete=1`): the text is not
stored a second time. Text is folded like names before it goes in.

**The pipe and the command `oddexplorer`** (`SearchEngine.Pipe.cs`, `Requests.cs`). A named pipe that only the same user
can open, named after a hash of the data folder. A request is an `EngineRequest` as JSON; the answer is any number of
`EngineAnswer`s, each with its length in front. The pipe and a command without the app both call `SearchEngine.Answer`, so
the answers are the same. The engine knows nothing about command lines.

**Threads.** One work thread does loading, scans, compaction and saves in order. A search runs on the caller's thread
and on Rust's waiting threads. The watcher's batches run on a timer thread. The content worker and the pipe have their own.
`IndexChanged` is raised at most four times a second, `StatusChanged` about ten times a second while scanning.

## Decisions worth knowing

- **Trigram tokenizer for text inside files.** It finds text anywhere in a word and works for Chinese and Japanese,
  which the name search also does. The price is size (see the measurement). Words under three letters cannot be
  looked up: all-short queries give `ResultNotice.ContentNeedsThreeLetters`; short words next to longer ones are
  left out of the question. Several words must all be in the file, in any order (also when typed as a phrase).
- **`week`, `month`, `year` in `date:`** mean the last 7, 31 and 365 days, not the calendar week.
- **Rename is a new entry number**, so results that were open keep pointing at the old, now removed entry and show
  it as gone until the search is run again.
- **Case of names** follows the system by default: Linux exact, Windows and macOS not. A case-sensitive APFS volume
  or a case-insensitive folder on Linux is the exception; `EngineOptions.CaseSensitiveNames` overrides it for the
  whole engine, not per root.
- **Roots inside roots**: adding a folder that is already indexed below another root is refused.
- **`/tmp` and the temp folder are not excluded** by default (the tests live there).
- **The data folder** is `LocalApplicationData/OddExplorer/index`, the same as the app's
  `AppStoragePaths.IndexDirectory`. Portable: `<folder>/OddExplorer Data/index` when the program runs from
  `<folder>/<something>`.
- **`Find` returns a `SearchRow`** (no separate row type); for a folder its `Size` is the sum of everything below.
- **`BiggestFolders` counts every level**, but a folder that has 90 % of its bytes in one folder inside it is not in the
  list, only the inner one. More are asked for than are wanted, because the index gives them by size and a folder at the
  end of its answer could have such a one that did not fit in any more.
- **What belongs to the system** (`SystemPlaces.cs`) is known by its path, without the disk. The window never offers it for
  deleting. A folder of the system is only shown when somebody asks for it by itself.
- **Duplicates** hash with XXH128: first and last 64 KB, on several threads, then the middle in pieces that grow, for as
  long as a file still has a twin. Large files come first: once their ends are known, so is what is left to read, and
  how long it takes yet can be told. Folders of the system and of the apps are left out.
  Empty files, links and cloud placeholders are left out; two names of one file (hard link) count once.

## Numbers

Measured on 24 December 2026 with `src/OddExplorer.Bench`.

**The computer.** 20 logical processors (Intel64 Family 6 Model 198), 31 GB memory, Windows 11 (10.0.26300), .NET
9.0.23, Release build, the temp folder on the system drive (NTFS) with the virus scanner on. The search uses 8
threads. **The computer was not quiet**: other builds and tests ran on it the whole time, and the benchmark ran
hidden at below-normal priority, as agreed. The same measurement differs by a factor of 3 to 10 between runs for
that reason, so every line gives the best and the worst run, not an average. Nothing was measured on Linux or macOS.

**To repeat** (from the repo folder; one at a time; each takes one to five minutes):

```
pwsh -NoProfile -File tools/build.ps1 src/OddExplorer.Bench -More "-c Release"
$bench = "dotnet src/OddExplorer.Bench/bin/Release/net9.0/OddExplorer.Bench.dll"
$tree = "$env:TEMP\oddexplorer-benchtree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 580 -Log $env:TEMP\bench.txt -Run "$bench names 1000000"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 590 -Log $env:TEMP\bench.txt -Run "$bench names 5000000"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 580 -Log $env:TEMP\bench.txt -Run "$bench tree 200000 $tree --keep"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 300 -Log $env:TEMP\bench.txt -Run "$bench start $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 500 -Log $env:TEMP\bench.txt -Run "$bench scan $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 300 -Log $env:TEMP\bench.txt -Run "$bench clean $tree"
pwsh -NoProfile -File .claude/hidden.ps1 -TimeoutSeconds 580 -Log $env:TEMP\bench.txt -Run "$bench content 5000"
```

The result is in the log as a table and beside it as `%TEMP%\oddexplorer-bench-<what>.json`. `names` puts made-up
names straight into the index (no disk). `tree` makes real empty files in a folder directly in the temp folder
whose name starts with `oddexplorer-` (it refuses any other place) and removes them unless `--keep` is given;
`start` and `scan` use a kept tree; `clean` removes it and its data folder. "Typing" means words from a fixed list
typed letter by letter, a search after every key: 1020 searches.

**One million names** (four runs)

| what | measured | goal |
|---|---|---|
| memory of the index | 78.0 bytes per entry (74.4 MB) | under 100: met |
| a search after a key, median | 3.0 to 7.2 ms | under 15: met |
| a search after a key, 95th percentile | 12 to 38 ms | under 50: met in all four runs |
| the same, 99th percentile / slowest key | 18 to 121 ms / 27 to 469 ms | |
| one letter (533,000 results), median | 9 to 30 ms | |
| nothing matches as typed, so the typo pass runs: median / 95th | 17 to 55 ms / 61 to 123 ms | under 50: **missed** when the computer is busy |
| a word with a slash (looked for in the whole path), median | 9 to 23 ms | |
| 533,000 results sorted by name, size or date, median (one run) | 39 to 84 ms | |
| the same sorted by path | 9 to 24 ms (375 to 870 ms before the table of path places) | |
| scrolling to the middle of 670,000 results, once | 42 to 91 ms | |
| memory handed out per search | 0.7 MB | |
| saving / size of the file | 123 to 250 ms / 73.3 MB | |
| loading the saved index, checksums verified, median | 78 to 175 ms | under 300: met |
| filling in a million names, one thread | 2.9 to 3.7 s | |

**Five million names** (two runs)

| what | measured | goal |
|---|---|---|
| memory of the index | 78.1 bytes per entry (373 MB) | under 100: met |
| a search after a key, median | 21 to 45 ms | |
| a search after a key, 95th percentile | 112 to 289 ms | under 100: **missed** |
| one letter (2.7 million results), median | 66 to 225 ms | |
| one word / two words (75,000 results), median | 15 ms / 8 ms | |
| typo pass, median | 96 to 282 ms | |
| memory handed out per search | 3.4 MB (10.5 MB before the hit buffers were pooled) | |
| loading the saved index, median | 524 to 671 ms | |
| saving / size of the file | 0.8 to 1.7 s / 367 MB | |

What is slow at five million are the first one or two letters: millions of results are all kept (8 bytes each, a
new 21 MB array per key), and the garbage collector answers with full collections (7 in 1020 searches, 0.56 s of
pauses together in the worse run). Longer words are fast. The fix would be to keep only the best few thousand per
thread and the count, and to search again when someone really scrolls past them; that is not built.

**200,000 real empty files in 12,001 folders** (four runs of `tree`, two of `start`, three of `scan`)

| what | measured | goal |
|---|---|---|
| first index, 8 threads, watching, including the save | 0.46 to 3.6 s: 58,000 to 462,000 entries per second | a million in under 15 s: 2 to 17 s by this rate; never measured with a real million |
| the same in one run, each folder opened once / twice (before): 1 thread | 85,000 to 108,000 / 42,000 to 55,000 entries per second | |
| the same, 8 threads | 140,000 to 528,000 / 119,000 to 287,000 entries per second | |
| plain recursive listing with .NET, one thread, for comparison | 26,000 to 182,000 entries per second | |
| memory of the index / saved file | 78.9 bytes per entry / 15.7 MB | |
| a search after a key, median / 95th percentile | 0.4 to 3.4 ms / 5 to 31 ms | |
| processor time in 20 s of watching while nothing happens | 0 ms in every run | none: met |
| a new file is in the results after | 267 to 902 ms (events are collected for 200 ms, on purpose) | |
| new process, saved index: first results after | 73 to 319 ms | |
| new process: caught up with the disk after / processor time | 0.27 to 1.5 s / 0.6 to 1.9 s | |
| the reread of every folder after that, one slow thread | 1.1 to 13.7 s more, 1.1 to 4.2 s of processor time | |

Reading folders moved to Rust on December 25, 2026. Measured in turns on the same tree (the middle of 5, other
programs using 79 % of the processors): the first index with 8 threads took 0.54 s with C# and 0.42 s with Rust,
reading into the index alone 0.40 s and 0.30 s. With one thread, and with one question for each folder, both take
the same time. The whole table, the try that lost, and the comparison with odd-suite's walk are in
[SPEED.md](SPEED.md#the-move-to-rust-part-by-part).

The index moved to Rust the same day. It gave entry for entry what the one in C# gave. It is smaller: 72.4 bytes
for each entry in memory instead of 78.0, 70.3 instead of 76.9 in the file, because a name that is the same after
folding is kept once. In speed nothing certain came out on a computer that was fully busy: scans the same, filling
alone 0.51 s for a million entries.

Searching and ranking moved last (`core/engine/src/search.rs`), after they gave the same rows in the same order as
the search in C# for about 190 questions on 30,000 made-up entries and for the 250 questions of the measuring
program on a million. The method is the same. Three things differ: each thread keeps only the best 1,000 results
and counts the rest, so nothing is sorted that nobody looks at, and the whole order of a long list is only made
when somebody goes past them; the threads wait between searches instead of being started for each one
(`core/border/src/crew.rs`), which a short search needed to not lose against C#; and what was opened before is
given to Rust once as paths and looked up there when the index changes, not for every search. Taking the typed
text apart and marking letters stay in C#.

What decided the switch was measured on quiet computers, the runners of GitHub with 4 processors (Windows, Linux,
a Mac with Intel), C# and Rust in turns, a million names: a key press took 1.50 ms in C# and 1.11 ms in Rust on
Windows, 2.06 and 1.44 on Linux, 3.64 and 2.82 on the Mac, and 95 of 100 key presses were faster than 16.5 and
12.3 ms, 15.1 and 14.4 ms, 31.5 and 23.2 ms. At 100,000 names the middle key press is 0.02 to 0.04 ms slower in
Rust on Windows and Linux (0.23 against 0.27 ms), which nobody can notice, and the slow ones are three times
faster (95 of 100 under 4.2 ms in C#, under 1.5 ms in Rust). Lists by name, size or time are 3 to 6 times faster.
Since then the app uses Rust for all of it and the C# is deleted. All tables are in
[SPEED.md](SPEED.md#the-move-to-rust-part-by-part).

**Text inside files**: 5000 made-up documents, 27.6 MB of text, one run

| | trigram (used) | unicode61 (whole words) |
|---|---|---|
| size of the database | 61.5 MB, 2.2 times the text | 8.4 MB, 0.3 times the text |
| reading in | 1.5 MB of text per second | 23.8 MB per second |
| one word in nearly every file | 6 ms | 1.3 ms |
| two words | 21 ms | 2.9 ms |
| part of a word ("ecip") | 2.3 ms, 4579 files | 0 files |

**What misses the goals, plainly**

- Five million entries: the 95th percentile per key is over 100 ms (first letters; see above).
- Whenever nothing matches as typed, the typo pass looks at every name: 17 to 55 ms at one million, 0.1 to 0.3 s at
  five million. A search that is typed over is cancelled, so the window stays quick, but the pass itself has no
  shortcut yet.
- "A million real files in under 15 s" is only shown by the rate of 200,000 files, and that rate depends on what
  else the disk and the virus scanner are doing.
- The trigram text index is seven times as big as a whole-word one and sixteen times as slow to build. It is what
  finds parts of words and text without spaces; `ContentIndex` can build the other kind, nothing switches to it.
- After each start every folder is listed once more in the background: seconds of one processor at low priority
  for 200,000 files, about five times that for a million.

## The Windows change journal and file table: tried, not used

Tried once on this machine, not elevated, on the NTFS volume of the temp folder (only counts were looked at, no
names):

| call | volume opened with | result |
|---|---|---|
| open `\\.\C:` | `GENERIC_READ` | access denied (5) |
| open `\\.\C:` | `SYNCHRONIZE \| FILE_TRAVERSE` | works |
| `FSCTL_QUERY_USN_JOURNAL` | that handle | works (journal id, first and next number) |
| `FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` | that handle | works: version 3 records with file id, parent id, reason and time, **the name field is empty** |
| `FSCTL_READ_USN_JOURNAL` | that handle | access denied (5) |
| `FSCTL_ENUM_USN_DATA` (the file table) | that handle | access denied (5) |
| any of them | a handle opened with `FILE_READ_ATTRIBUTES` or no access | invalid function (1) |

So without administrator rights there is no way to read all names from the file table: the fast first index is
not possible for an app that does not run elevated, and the stub for it, `EngineOptions.UseElevatedFastPath` and
`EngineStatus.ElevatedFastPath` are removed. Nothing in the engine reads the journal or the file table.

What the unprivileged journal could still do, if someone builds it later: after a restart, read the records since
the saved position, open each changed parent folder by its id (`OpenFileById`, then the path of the handle) and
list exactly those folders. That would replace the look at every folder's time and the slow reread of sizes. It
was left out on purpose rather than half built: it needs a saved journal position that is provably older than
everything in the saved index, a check that the root's path is the canonical one the ids resolve to, a fallback
for a journal that wrapped or was recreated, and tests for all of that. Catching up by folder times is correct
without it.

## Linux and macOS

Run on Actions for the first time while this was written: Linux passed; macOS failed one test (capitals-only
rename, fixed as described under Watching, not run there again yet). Read through once more for these systems:

- Capitals: the index follows the system (Linux exact, macOS not). A case-sensitive APFS volume needs
  `CaseSensitiveNames = true`; nothing detects it.
- Accented names on macOS: the disk keeps a name in the form it was made with, and programs hand out the same
  name composed ("é") or decomposed ("e" + accent). Finding an entry by path accepts both there
  (`same_in_any_form` in `core/engine/src/fold.rs`, and `NameRules.SameInAnyForm` where C# looks at the names of
  a folder); searching folds both to the same letters anyway. Not covered: scripts where the two
  forms fold differently (Korean); such a file is found by search, but an event with the other form adds a second
  entry until the next scan.
- The data folder is made with rights for the user only (0700). If it was there already and open to others, it is
  closed when it is empty or holds our files. Files in it are written to a temporary name and moved.
- Online-only files on macOS are recognised by a flag that only `lstat` shows. That goes through the runtime's own
  helper library, checked against a known file before it is trusted; if it cannot be reached (a single-file app),
  macOS's `lstat` is called directly, with the same check. If neither works, everything under
  `~/Library/Mobile Documents` and `~/Library/CloudStorage` counts as online-only, so nothing is read there by
  mistake. The test `File_identity_can_be_read_on_every_system` fails when the check fails.
- Folder times are trusted for the catch-up on APFS and the usual Linux file systems, not on HFS+ (whole seconds).
- The temp folder on macOS is `/var/...`, a link to `/private/var/...`; the system reports changes with the real
  path. The tests use the real path. A root added through a link path is watched by whatever path .NET reports;
  this was not tried.
- Not tried anywhere: more folders than inotify watches on a real machine, a root on a network share, FSEvents
  dropping events under load (it then says so, and the root is scanned).

## Limits and things not done

- Developed and measured on Windows only. Linux and macOS run the tests on Actions; nothing was measured there.
- Results that are equally good (the same score, or the same size when sorted by size) come in the order in which
  their folders were read. Several threads read in an order that is new every time, so after an index is built
  again such rows can change places. It was so before the move to Rust and is so after it. Ranking could break
  such ties by path; it does not.
- The engine in Rust was built and run by hand on Windows only. On Linux and macOS it builds, passes the linter,
  and runs the tests and the search measurement on the runners of Actions.
- `EngineStatus.CurrentFolder` is the root that is being read and no longer the folder inside it, since the scan
  is one call into Rust, which says how many entries it has read but not where it is. Nothing in the app shows it.
- The index file of the engine in C# (format 1) is not read by the one in Rust (format 2): the first start after
  that update reads the disk again.
- After every start that loads a saved index, all folders are listed once more on one slow thread, because a file
  that only grew does not change its folder's time. That is processor time after each start (see the numbers);
  `EngineOptions.BackgroundRefresh = false` switches it off at the price of stale sizes until a file is touched.
- Without the change journal a catch-up asks every folder for its time: about a tenth of a millisecond per folder
  on the machine below, so seconds for a large disk, during which the saved index already answers.
- 2 147 483 647 bytes per name pool: about 60 million names. Big-endian machines are refused (the saved file is
  the arrays as they are).
- A file that changes size without its folder's time changing shows the old size until the watcher sees it or the
  background reread gets there. `RefreshRows` and `RefreshEntry` read the truth for what is on screen.
- File systems with coarse times (two seconds on FAT) are always listed in full, so they are slow to catch up.
- Text inside files: no OCR of its own (`ITextInPictures` is the app's), no old `.doc`/`.xls`/`.ppt`, no mail
  stores, no archives. At most 2 million characters per file are read. RTF is the simple kind (text, paragraphs,
  `\'hh` and `\uN`); bytes in `\'hh` are read as Latin-1. PDF text comes in PdfPig's word order.
- Who jumps straight to the far end of a list with more than 1,000 results waits once for its whole order: as
  long as the search itself took, 10 ms at 100,000 names and up to 100 ms at a million on the runners (160 ms on
  the Mac). Who scrolls there does not wait: the order is made beside from row 500 on.
- Names that are not valid Unicode on Linux come out of .NET and of Rust with replacement characters; such a file is listed
  but cannot be opened by that path, and a change event for it removes and re-adds the entry.
- The command `oddexplorer` reaches the running app only when both see the same temp folder (the pipe is a socket there on Linux and
  macOS). In a sandbox (Flatpak, Snap) it reads the saved index instead.
- The pipe has no version number in its messages. App and command come from the same package.
