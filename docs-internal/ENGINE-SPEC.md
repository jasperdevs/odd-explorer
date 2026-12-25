# OddExplorer engine: what it has to do

The engine is `src/OddExplorer.Engine`, a .NET 9 class library (`net9.0`, no window code, no Avalonia, no WPF) that runs
the same on Windows, macOS and Linux. `src/OddExplorer.Cli` is its command line (`oddex`), `src/OddExplorer.Engine.Tests`
its xUnit tests and `src/OddExplorer.Bench` its measurements. The app (`src/OddExplorer`) only calls the engine.

## Targets (measured by `OddExplorer.Bench`, on made-up trees, never on someone's real files)

| What | Target |
|---|---|
| Results after a key, 1 million files | under 50 ms at the 95th percentile, under 15 ms typical |
| Results after a key, 5 million files | under 100 ms |
| Memory for the index | under 100 bytes per file (1 million files: under 100 MB) |
| Loading a saved index of 1 million files | under 300 ms |
| First index of 1 million real files without administrator rights, on an SSD | under 15 s, and results from the first second on |
| Processor time while nothing changes | none (no polling) |

## The index of names

- Struct-of-arrays in memory, not one object per file: parent (int), name (offset into one UTF-8 pool), size, modified
  time, flags (folder, hidden, system, link, cloud placeholder, ...), kind and extension id. Paths are built from the
  parent chain when shown.
- A second pool holds the names folded for search: lower case (invariant), and marks stripped from Latin, Greek and
  Cyrillic letters so `resume` finds `résumé`. Do not strip marks from other scripts (Japanese voiced kana must stay).
  Queries are folded the same way. Other alphabets, emoji, right-to-left names and names that are not valid UTF-16 must
  not break anything.
- Searching is a vectorized scan of the folded pool on several threads (`Span.IndexOf`), not a tree: one needle is found
  in the whole pool and the hit offset mapped back to its entry. Check that this meets the targets and say so if not.
- Entries are added, removed, renamed and moved while searches run. Searches never block for long and never see a
  half-applied change (reader/writer design is yours: snapshot, epochs or a short lock). Removed slots are reused or
  compacted on save.

## Queries

Plain words, as someone would type them:

- Several words: all must match, in any order (`report 2024` = `2024 report`). A word matches anywhere in the name.
  A word with `/` or `\` in it matches against the whole path.
- Typos: when the exact search gives few results (say under 20), a second pass allows one wrong, missing, extra or
  swapped letter for words of 4 to 7 letters and two for longer ones. Exact matches always come first.
- `"exact phrase"`, `-word` to leave out, `*` and `?` wildcards (`*.tmp`, `img_????.jpg`).
- Filters, typed: `kind:picture` (folder, document, picture, video, audio, archive, code, app, other), `ext:pdf`
  (several: `ext:jpg,png`), `size:>10mb` `size:<1kb` `size:1mb..2gb` (also the words empty, tiny, small, medium, large,
  huge), `date:today` `date:yesterday` `date:week` `date:month` `date:year` `date:2024` `date:2024-03`
  `date:>2024-01-31` `date:2024-01-01..2024-02-01`, `in:<folder path or name>`, `path:<text>`, `content:<text>`.
  The same filters exist as plain properties on the query object, because the app has buttons for them.
- A query can also be only filters (all pictures over 10 MB from this month).
- Unknown `word:` prefixes are searched as plain text. A query never throws: what cannot be understood is plain text.
- Sort: relevance (default), name, path, size, date modified, each both ways.

## Ranking (relevance)

Higher is better, cheap integers per hit, sorted fully for up to about 100 000 hits and top-1000 beyond that:

1. Match quality: whole name (without extension) equals the query, name starts with it, a word in the name starts with
   it (after space `-` `_` `.` or a camelCase step), anywhere. Shorter names win ties.
2. Use: the engine records what the user opened from the app (`RecordOpened(path, query)`): how often and how
   recently (frecency with decay), and which result they picked for which typed text. A file picked for `rep` before is
   first for `rep` next time.
3. Recently modified is a small bonus.
4. Where it is: files in the home folder's Desktop, Documents, Downloads, Pictures and the like, and apps, get a bonus;
   hidden folders, caches, `node_modules`, `.git`, `AppData`, `Library/Caches`, `site-packages`, temp folders and
   system folders get a malus. Shallow paths beat deep ones a little.

## Building the index and keeping it current

- Roots are folders the user chose. Defaults (the app decides, the engine has a helper): on Windows all fixed local
  drives, elsewhere the home folder, plus where apps are (`/Applications`, `/usr/share/applications`...).
- First scan: several threads, each directory listed once with `System.IO.Enumeration.FileSystemEnumerable` (no extra
  stat per file on Windows). Results are searchable while it runs. Progress is reported (files so far, current folder).
- Never follow links: symbolic links, junctions and other reparse points are listed as entries and not entered. That
  also rules out circles. On macOS skip `/System/Volumes/Data` and other firmlink doubles.
- Skipped by default, as a list the user can change: `$RECYCLE.BIN`, `System Volume Information`, `/proc`, `/sys`,
  `/dev`, `/run`, `/tmp`?, `.Trash*`, `.Spotlight-V100`, `.fseventsd`, `/private/var/folders`, and other file systems
  mounted below a root unless added as a root themselves (network, FUSE, removable).
- No rights for a folder: skip it, count it, go on. Report the count.
- Cloud files that are only placeholders (OneDrive, iCloud, Dropbox online-only): listing them is safe and they are
  indexed by name and size. Their data is never read: no content indexing, no hashing, no preview. Windows marks them
  with FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS (0x400000), RECALL_ON_OPEN (0x40000) or OFFLINE (0x1000); macOS with
  SF_DATALESS (0x40000000) in st_flags. Expose `IsCloudPlaceholder` per entry and a static check for a path.
- Changes while running: `FileSystemWatcher` per root, recursive, largest buffer. Its error or overflow event means
  "something was missed": then that root is rescanned cheaply (see next point). On Linux, when the system runs out of
  inotify watches, the rest of the tree falls back to a rescan every few minutes, and status says so with the count
  and the sysctl that fixes it. Events are batched (about 200 ms) before they change the index.
- Catching up after a restart without reading everything again: every folder's modified time is saved. A folder whose
  time is unchanged has the same list of names as before; only changed folders are listed again. New folders are
  scanned. (Sizes and times of files in unchanged folders may be stale after a restart: refresh them in the
  background at low priority, and always when a file is shown in results or preview.)
- Windows, optional fast way: reading the NTFS file table (`FSCTL_ENUM_USN_DATA`) and the change journal
  (`FSCTL_READ_USN_JOURNAL`) needs administrator rights. Implement it behind an interface in files that end in
  `.Windows.cs`; it is used only when the process may open the volume (elevated). The app asks the user before it ever
  asks for those rights. It must give the same index as the normal way: a test compares both on the CI runner, which is
  administrator. Check whether `FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` can be used without rights for catching up, and
  use it if so.
- Removable and network roots that are not there keep their entries, marked offline, and are not deleted.

## The saved index

- One file per user in the app's data folder (the caller gives the folder), readable only by that user (0600 on Unix;
  on Windows the folder is under the user's LocalAppData). It holds the names of all of someone's files: never write
  it anywhere else, never log paths at normal log levels.
- Written to a temporary file in the same folder, flushed, then moved into place. Header with magic, version and
  counts; a checksum per section. A file that is cut short, has a wrong checksum or another version is not trusted:
  the engine starts empty and scans again. Never crash on a bad file. Test this with cut and flipped files.
- Saved when dirty every few minutes and on a clean exit. A change journal between saves is not required for the
  first version, because catching up finds what was missed.

## Inside files (optional, off by default)

- Only in folders the user picked, in the background, at low thread priority, pausing while the user types.
- Text and code (by extension and a sniff for binary; cap what is read per file), PDF (UglyToad.PdfPig, Apache-2.0),
  docx, xlsx, pptx, odt (zip and XML, no library), html (tags stripped), rtf if simple. Pictures: text is read by an
  `ITextInPictures` the app provides (the systems' own readers), so the engine has no OCR dependency.
- Stored in SQLite FTS5 (`Microsoft.Data.Sqlite` 9.0.10 with `SQLitePCLRaw.bundle_e_sqlite3` 2.1.12, the same
  versions OddSnap uses) in its own file next to the index, user-only. Choose the tokenizer (trigram gives "anywhere in
  a word" and works for Chinese and Japanese; unicode61 is smaller) by measuring size and speed on a sample, and
  write down the numbers. Prefer a contentless table so the text of someone's documents is not stored twice.
- Changed files are read again (size and time differ), deleted ones removed. A file that cannot be read (locked,
  broken PDF, password, huge) is skipped and counted, never retried in a loop.
- `content:word` or the app's switch searches it. Results can give a short excerpt around the match by reading the
  file again when asked.

## Big files and duplicates

- Biggest files, and sizes of folders (sum of everything below), straight from the index.
- Duplicates in chosen folders: same size, then a hash of the first and last 64 KB, then a full hash (XXH3 or XXH128
  from `System.IO.Hashing`) of what is left. Zero-length files, cloud placeholders and hard links to the same file are
  not duplicates. Progress, cancel. The engine reports groups and never deletes anything.

## Command line (`oddex`)

`oddex <query words and filters>` prints paths, best first. Options: `--limit N` (default 50), `--sort`, `--json`,
`-0` (null between paths), `--count`. Commands: `oddex index` (build or catch up now), `oddex status`, `oddex roots
[add|remove] <folder>`, `oddex big [folder]`, `oddex dupes <folder...>`, `oddex --help`, `oddex --version`.
When the app runs, `oddex` asks it through a pipe only that user can open (`System.IO.Pipes`, `CurrentUserOnly`), so
answers come from the live index; otherwise it loads the saved index itself. Exit code 0 with results, 1 without,
2 for a mistake in the command. `--data <folder>` uses another data folder (tests and benchmarks use it).

## Tests and measurements

- Tests cover: folding and other alphabets, the query parser (every filter, broken input), ranking order, typos,
  scanning made-up trees in the temp folder (deep, wide, odd names, links that go in circles, no rights where the
  system lets a test make that), watching (create, rename, move a folder, delete, burst that overflows), catching up
  after a restart, save and load, damaged files, duplicates, content extraction for each format (make the sample
  files in the test), the pipe, the command line's output.
- Tests only touch the temp folder and never index the real home folder or drives.
- `OddExplorer.Bench`: `names <count>` makes a realistic made-up index in memory (word lists, extensions, depth and
  folder sizes like a real disk, some other alphabets) and measures memory per file, save, load and the query times
  for a fixed list of queries (1 letter, 3 letters, word, two words, typo, filter only, no hits) as percentiles.
  `tree <count> <folder>` makes that many real empty and small files, then measures first scan, catch-up scan after
  changing 1000 files, and watching. `clean <folder>` removes it. It prints a markdown table and writes JSON, so the
  numbers on the website come from a run and nothing is made up.

## Rules

- Nullable on, warnings as errors in the engine, no dependency that is not MIT, Apache-2.0, BSD or public domain
  (the app is GPL-3.0). Pin exact versions.
- No telemetry, no network access in the engine at all.
- English plain-word comments in the style of OddSnap's code: say why, not what.
