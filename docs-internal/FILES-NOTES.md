# OddExplorer files: how it works, decisions, what is not certain

For whoever works on `src/OddExplorer.Files` next. The public API is in `FILES-API.md`, what it must do is in `FILES-SPEC.md`.

## The rules everything follows

1. **There is no call that overwrites.** `Disk` has no "replace": a name that is taken is an answer (`Renaming.Exists`, `false`).
2. **What exists only once is never removed.** A half copy goes only while its original is there; an original goes only when its copy
   is on the disk, was read back, and is still as it was then. Size and date are not enough to know a file again:
   its number (`IsSameFile`) or its content has to agree.
3. **Written down first.** Where a lost line could cost a file, the journal is on the disk before the step.
4. **When in doubt, ask or leave it.** "Replace all" is said about the old files, never about something this job has just brought.

## The parts

- `Disk` is the few system calls, in `Disk.Windows/Unix/Linux/Mac.cs`, chosen at run time. Tests put `FaultDisk` in front, where any
  step can fail, a folder can be a drive, and the app can be "killed" at any step.
- `FileJobs` starts jobs, each on a thread of its own, and holds the undo and redo steps. Jobs start in the order they were asked for;
  one that takes longer than two seconds or has a question lets others by, and long copies wait only for others on the same drives.
- `Worker` does one job: `Worker.Copy.cs` copy and move, `Worker.cs` delete, put back, new, rename, undo.
- `Crew` is the threads that help one job. Not .NET's shared pool: when the app keeps that busy, a copy stood still for a minute.
- `Shelf` is the journal folder, which all running apps and commands share.
- `Journal`, `Recovery`: the diary of a job, and what the next start makes of one that was cut off.
- `Trash.*`, `Places.*`, `Folder*`: the trash, the side bar, reading and watching folders.

## Copying

Each file goes to a hidden part (`.Name.token-1.oddexplorer-part`) beside its target: write, dates and extra parts, flush, read back,
and only then the name, by a rename that never replaces. Files under 4 MB go in batches (up to 96 files or 24 MB, up to 8 side by side)
that share one wait for the disk; larger ones alone, one block being read while the last is written. A file that changes
meanwhile is copied once more, then reported.

**Checked or not.** What was read is hashed (XXH64) and compared with what is on the disk, read past the system's memory where it allows.
- Always for a move to another drive: the original goes away afterwards.
- For a copy to another drive, unless the options say no: cables, sticks and readers are where bytes get lost.
- Not for a copy inside a drive: the original stays, it is the same hardware, and it would double the time of the most common copy.
- Not for clones (ReFS, APFS, Btrfs, XFS): no content was moved.

**Replacing.** The old file goes to the trash when the new one is complete. On a drive without a trash it gets a hidden name
(`.oddexplorer-kept`) until the new one has its place, and only then goes. When the trash exists but fails, a question comes (`CannotTrash`).

**Arrive.** What Outlook or a browser hands over is already written, into a hidden folder in the target. It is moved from there instead of
being copied again, and counts as new: Undo puts it into the trash. On another drive it is copied like anything else. The journal has a
line `Q` for it, so that a continued job knows it too.

## The trash

Things go to the trash together (`ITrash.PutAll`): the shell of Windows needs 15 to 90 ms to begin and end one job of its own, but only
2 to 3 ms for each file in it, and that only when the file is given as a name in a folder it already knows (a whole path takes 5 ms
and more to understand). Each file is written down before it is its turn and after it went, so a stop in the middle leaves an exact
diary. What does not go together is tried again alone, and then asked about or told as always.
Measured with own files and without the bin: 200 files one by one 15 to 18 s; 2,000 together 4.4 to 5.3 s.

## After a cut

The journal has a line before and after each thing. The next start puts half circles of names back, finds what went to or out of the
trash, finishes a replacing whose new file is in place, removes parts whose original is there, and offers the rest as `Interrupted`. A
cut Undo needs no question. Closing the app is the same for the person: jobs that are running, waiting or asking are saved as `.cut` files
and offered at the next start, those that somebody canceled are not.
If a drive is away, its journal waits (60 days). An unwritable journal does not stop work: on a full disk one must
still be able to delete. What is missing then is Undo after a crash, not a file.

## Undo

Every action has an opposite, and doing that is again an action, which makes Redo. Before anything is touched, all is looked at; if a part
is not as it was left, nothing happens and the reason is told. Only deletions are taken back one by one: if some of it is not in the trash any
more, the rest still comes back. Changed files are never put away by Undo. What somebody says no to, or whose name is taken, stays in the
step; only what can never work again (gone, changed, trash emptied) is dropped, so that older steps can be reached.

**Put back** (`Restore`) is a step of its own. The deletion that the thing came from learns of it (`Did.Back`): it does not look for it
any more, and when the putting back is undone it knows the new place in the trash. A deletion with nothing left to do disappears.

**An Undo between drives that was cut off or canceled** can leave a thing in both places. The step stays, and Undo does the rest. A second small step for
the other direction (`HalfOf`) cleans up the other way, and tells the finishing Undo what the first try had brought, so that Redo is about all of it.

## One list for all apps

The window and the commands may run at once. The files in the journal folder are the truth, the lists in memory only follow them.

- `number-token.step` can be undone or done again, `number-token.cut` was cut off; the number is the order. `number-token-session.job` is the diary
  of a job, held open by it.
- To use a step an app renames it to `….step@session`. A rename has one winner. `session.open` is held open for the life of the app, so the
  system itself says when that has ended, and the claims are free again.
- `lock` is held for the moment of a change, and before each change the folder is read again. When it cannot be had within 2 s the work goes on:
  the rename still decides.
- `NextUndo`, `NextRedo` and `Interrupted` ask for the date of the folder and read it only when that has changed. Only the heads of the steps
  are in memory; the rest is read when the step is used. The first listener of `Changed` starts a `FolderWatcher` on the folder.
- When an app dies, any other one sorts out what it left: within about 2 s when it is running, or at its start. Order: the diary first
  (`Recover`), then the claims (`FreeClaims`). New steps are written before old files go: cut in between there is one too many, and the token tells.
- The system closes the files of a killed app a moment later. Who starts just then looks again for up to 0.25 s, only when another app is at work.
- The newest is taken back first, whoever has it: an older step waits until all newer claimed ones are done (`WaitForNewer`). There is one order
  for all apps, so nobody waits in a circle.
- A claimed file that cannot be deleted or given back, because a scanner has it open for longer than 0.1 s, is tried again until it works
  (`Shelf.PayDebts`). Before that, other apps waited for it until this one was closed.

## A stick that somebody has prepared

The trash of another drive is used only when it is a real folder of this person, with real folders in it: a link could lead to the documents, and
emptying the trash would empty those. What a note there says must lie on that drive, also after following links, or `From` is null
(`PlaceUnknown`): "Put back" must not bring a file to where the computer starts it. On drives where everything belongs to somebody else
there is no trash then, and deleting asks.

## Not certain, or not done

- The shared list has only run on Windows. Elsewhere it needs `flock`, which .NET uses for `FileShare`; on a network home without it,
  two apps at once could take each other for dead. Renames would still give each step to one of them.

- **Never run on this PC, only on GitHub Actions or nowhere:** everything for Linux and macOS, the real Recycle Bin and Trash
  (`ODDEXPLORER_TEST_TRASH=1`), symbolic links on Windows without developer mode. **Never run anywhere:** ejecting, clones on ReFS, network
  drives, cloud files, a real drive that is pulled out, a real power cut.
- Power cuts: we flush and trust the drive. Drives that lie about that can lose what they confirmed. On macOS a rename is flushed with
  `F_FULLFSYNC` on the folder, which not every drive honors.
  Before Linux 5.8, `syncfs` (one wait for a batch) does not tell of write errors; there only reading back notices them.
- On a Mac nobody may look into the Trash without full disk access. After a cut in the very moment of trashing, the file is in
  the Trash but Undo does not know it. "Put back" needs `From`, which macOS does not tell. The undo steps know it for what we
  deleted ourselves, while they are kept (`FileJobs.InTrash`); for the rest the reason is `PlaceUnknown`.
- "Put back" is a rename. A trash on another drive than the old place (only other programs do that, on Linux) gives a problem.
- After a cut in the moment of putting back, the little note in the trash can stay. It is harmless.
- Going on after a cut remembers the names ("Name (2)") of what had begun to arrive, but not the answers "for all": it asks again.
- `FolderWatcher` where capitals do not count: Windows and macOS tell how a name is really written. Linux (a FAT stick) does not; there
  only the renaming itself is known, and `a` to `A` and back within 100 ms can show both until the folder is read again.
- A deletion for good that is cut continues with what is left; there is no undo for it.

## Tests

xunit.v3, an executable. The usual run takes about a minute. `StepTests` do each kind of work again and again, and each time another
step fails, is the last one before the app is killed (before and after the step), or loses the drive. `RandomTests` do random work with
random faults: every file has its own content, and none may be gone unless a question said so. `KillTests` really kill a child process,
also one that undoes while a window does the same. `SharedTests` have two apps in one folder, and let one die at any step.

The tests run at low priority. When other programs use the whole processor, their threads are ready to run but wait seconds for a turn, and the
whole run takes 5 to 10 minutes instead of 1 to 2. That is no hang. So limits are in `Fair` seconds, which only count while our threads get
their turn, and a job that takes too long tells its last steps (`FaultDisk.Trail`). To tell the two apart from outside, look at the threads of the
process: `Ready` is waiting for the processor, `Wait` is waiting for something else.

| Variable | |
|---|---|
| `ODDEXPLORER_ROUNDS=100` | longer: every step instead of every third, 100,000 files, more random worlds |
| `ODDEXPLORER_SEED=n` | repeats a random run (the message of a failure has the number) |
| `ODDEXPLORER_SPEED=1` | the numbers below |
| `ODDEXPLORER_TEST_TRASH=1` | uses the real trash: only where nobody lives |

Run the long random test after every change in `Worker`, `Recovery` or `FileJobs`. It found what no other test did: the second of two files
with one name replacing the first on a drive without a trash.

## Speeds

Release build on the owner's PC (NVMe SSD, NTFS) while other programs kept it busy, so single numbers are off by a factor of two and more.
"Other drive" is a folder on the same SSD that the tests treat as one. Two rounds each, in seconds.

| | 600 MB, one file | 10,000 files of 4 KB |
|---|---|---|
| `File.Copy` | 0.60, 0.29 | 9.0, 11.0 |
| robocopy | 0.29, 0.49 | 7.7, 6.4 |
| robocopy, other options | `/J` 1.03, 2.25 | `/MT:8` 3.7, 3.2 |
| ours, same drive | 2.53, 1.55 | 10.1, 5.5 |
| ours, other drive, not checked | 0.68, 2.72 | 8.3, 8.4 |
| ours, other drive, checked | 1.73, 1.02 | 8.0, 8.3 |

Ours waits until the disk has the file, the others do not. 10,000 small files: deleted for good 2.3 and 1.5, moved to another drive 8.8, taken back 9.2.
1,000 renamed: 2.3.

100,000 tiny files (debug build, a very busy PC): copied in 113 and 169 s, moved to another drive in 299 s, taken back in 205 s, the copy
put in the (made up) trash in 3 s. The whole test takes about 20 minutes, most of it making and reading the test files.
