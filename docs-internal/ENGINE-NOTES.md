# OddExplorer engine: how it works, limits, numbers

For whoever works on `src/OddExplorer.Engine` next. The public API is in `ENGINE-API.md`; what it must do is in
`ENGINE-SPEC.md`. This file says how it is built, what was decided and why, what was measured, and what is not done.

## How it works

**The index of names** (`NameIndex.cs`) is a handful of parallel arrays, one slot per file or folder: parent, size,
modified time, flags, extension number, a location score and the depth. Names live in two byte pools: the real name
(WTF-8, so names that are not valid Unicode survive) and a folded copy (lower case, accents of Latin, Greek and
Cyrillic letters removed, a zero byte after each name). A hash table of (parent, name) finds an entry by path. There
is no tree of objects and no string per file: 78 bytes per entry with realistic names.

- An entry's number stays the same until the index is compacted. A removed entry is only flagged. A rename makes a
  new entry (its children move to it); a move keeps the number. `Compact` squeezes out removed entries when they are
  more than a tenth, renumbers parents first and raises `Epoch`, which old `SearchResults` notice.
- A folder's size slot holds the number of entries in it, not bytes. Sums of bytes below folders are computed in
  one pass when asked for (`FolderSizes`, `FolderSize`, `Find`) and kept until the index changes.
- The kind of a file is not stored: it follows from the extension number.
- One reader-writer lock. Searches take it shared for a few milliseconds; scans and the watcher take it exclusive
  for short batches (one folder's listing, one batch of events).

**Searching** (`Searcher.cs`). The longest word of the query is looked for in the whole folded pool with the
runtime's vectorized `IndexOf`, on up to 8 threads that pull chunks of entries. Each hit offset is mapped back to its
entry, and only that entry is checked against everything else (other words, excluded words, wildcards, filters) and
scored. Filters about where something is (`in:`, `path:`, words with a slash) are turned into one bit per entry
before the pass. Results are 64-bit keys (score and entry number); up to 100 000 are sorted completely, beyond that
only the best 1000 are picked with a heap and the rest is sorted when someone scrolls there. Rows (strings) are
built only for the window that is asked for.

- Score: how the words sit in the name (whole name 4, start 3, start of a word 2, anywhere 1; camelCase and
  letter/digit borders count as word starts), a big bonus for exact over typo matches, then location (Desktop,
  Documents and the like up; `node_modules`, caches, hidden folders down), depth, name length, how recent, a bonus
  for programs, and what the user opened before (`UsageStore.cs`: half-life 30 days; the file picked for exactly
  this text comes first).
- Typos: only when fewer than 20 exact results. Bit-parallel (Wu-Manber with swapped neighbours), counted in
  letters not bytes, only for Latin, Greek and Cyrillic words, never for numbers. 4 to 7 letters allow one error, 8
  or more allow two. This pass looks at every name and is the slowest kind of query (see the numbers).
- Sorting by path with many results uses a table of every entry's place in path order (`NameIndex.PathRanks`),
  built on first use and kept until the index changes (4 bytes per entry while it lives). Before that, comparing
  paths pair by pair took seconds for half a million results.
- Buffers for hits come from the shared array pool. A one-letter query at a million files has half a million hits.

**Scanning** (`Scanner.cs`). One folder is listed at a time with `FileSystemEnumerable`, by a few threads taking
folders from a shared pile, and compared with what the index has for it. Links (symbolic links, junctions) are
entries but are never followed. Mount points, excluded folders and online-only cloud folders are listed as entries
and not opened.

- Catching up after a restart: a folder whose own modified time is the same as last time is not listed, only its
  subfolders are looked at the same way. The time is asked from the folder itself, before listing it (the time in the
  parent's listing can be stale on NTFS). Only on file systems known to keep that time finely (NTFS, ReFS, APFS,
  ext2/3/4, btrfs, xfs, zfs, f2fs, bcachefs, tmpfs, overlay); elsewhere (FAT, exFAT, HFS+ with its whole seconds,
  network, unknown) everything is listed again.
- That finds new, removed and renamed entries. It does not find a file that only grew: for that, after a catch-up,
  every folder is listed once more on one thread at low priority (`EngineOptions.BackgroundRefresh`), and it steps
  aside whenever a real scan waits.

**Watching** (`Watcher.cs`). One `FileSystemWatcher` per root. Events are only hints: they are collected for 200 ms,
then every path that was touched is looked at on disk (outside the lock) and the index is made to agree (inside the
lock, once per batch). So lost, doubled or wrongly ordered events cannot make the index wrong, and renames of
folders keep everything below. A buffer overflow or a watcher error asks for a catch-up scan of that root. No timer
runs while nothing happens.

**Saving** (`IndexFile.cs`). The arrays are written as they are: a header, 14 sections each with length and XXH3
checksum, an end mark. Written to a temporary file, flushed, moved into place. Loading reads them back and checks
that they make sense together (`NameIndex.Adopt`); anything odd and the file is not used. Saved after the first scan,
five minutes after a change, and on stop.

**Inside files** (`ContentIndex.cs`, `FileText.cs`, `SearchEngine.Content.cs`). Off by default, only in folders the
user picked. A thread at lowest priority compares the index of names with a SQLite database (path, size, time per
file), reads what is new or changed, and forgets what is gone. It waits on an event, lets bursts settle, and pauses
while searches come in. Files that cannot be read are remembered with their size and time so they are not tried
again until they change. The FTS5 table is contentless (`content=''`, `contentless_delete=1`): the text is not
stored a second time. Text is folded like names before it goes in.

**The pipe and `oddex`** (`SearchEngine.Pipe.cs`, `CommandLine.cs`). A named pipe that only the same user can open,
named after a hash of the data folder. A request is the command line's words as JSON; the answer is exit code,
output and error text. `oddex` and the pipe server run the same `CommandLine.Execute`, so the answers are the same
with and without the app.

**Threads.** One work thread does loading, scans, compaction and saves in order. Searches run on the caller's thread
plus pool threads. The watcher's batches run on a timer thread. The content worker and the pipe have their own.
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
- **`BiggestFolders` counts every level**: a folder and the folder it is in can both be in the list.
- **Duplicates** hash with XXH128: first and last 64 KB, then the middle only for files that still look the same.
  Empty files, links and cloud placeholders are left out; two names of one file (hard link) count once.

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

## Limits and things not done

- Only Windows was run. Linux and macOS compile from the same code and were read through for it, but no test has
  run there yet (see the list for CI below).
- 2 147 483 647 bytes per name pool: about 60 million names. Big-endian machines are refused (the saved file is
  the arrays as they are).
- A file that changes size without its folder's time changing shows the old size until the watcher sees it or the
  background reread gets there. `RefreshRows` and `RefreshEntry` read the truth for what is on screen.
- File systems with coarse times (two seconds on FAT) are always listed in full, so they are slow to catch up.
- Text inside files: no OCR of its own (`ITextInPictures` is the app's), no old `.doc`/`.xls`/`.ppt`, no mail
  stores, no archives. At most 2 million characters per file are read. RTF is the simple kind (text, paragraphs,
  `\'hh` and `\uN`); bytes in `\'hh` are read as Latin-1. PDF text comes in PdfPig's word order.
- Sorting a result of more than 100 000 by name and then scrolling far sorts everything at that moment (about a
  third of a second per million results).
- Names that are not valid Unicode on Linux come out of .NET with replacement characters; such a file is listed
  but cannot be opened by that path, and a change event for it removes and re-adds the entry.
- `oddex` reaches the running app only when both see the same temp folder (the pipe is a socket there on Linux and
  macOS). In a sandbox (Flatpak, Snap) it reads the saved index instead.
- The pipe has no version number in its messages. App and `oddex` come from the same package.
