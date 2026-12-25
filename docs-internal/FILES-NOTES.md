# OddExplorer files: how it works, decisions, what is not certain

For whoever works on `src/OddExplorer.Files` next. The public API is in `FILES-API.md`, what it must do is in `FILES-SPEC.md`.

## The rules everything follows

1. **There is no call that overwrites.** `Disk` has no "replace": a name that is taken is an answer (`Renaming.Exists`, `false`).
2. **What exists only once is never removed.** A half copy goes only while its original is there; in a move an original goes only when
   its copy is on the disk, was read back, and is still as it was then. Size and date are not enough to know a file again:
   its number (`IsSameFile`) or its content has to agree.
3. **Written down first.** Where a lost line could cost a file, the journal is on the disk before the step.
4. **When in doubt, ask or leave it.** "Replace all" is said about the old files, never about something this job has just brought.

## The parts

- `Disk` is the few system calls, in `Disk.Windows/Unix/Linux/Mac.cs`, chosen at run time. Tests put `FaultDisk` in front, where any
  step can fail, a folder can be a drive, and the app can be "killed" at any step.
- `FileJobs` starts jobs, each on a thread of its own, and holds the undo and redo steps. Jobs start in the order they were asked for;
  one that takes longer than two seconds or has a question lets others by, and long copies wait only for others on the same drives.
- `Behind` is the slow end of the copies: one quiet thread that waits for the disk and reads back, after the job has ended.
- `Worker` does one job: `Worker.Copy.cs` copy and move, `Worker.cs` delete, put back, new, rename, undo.
- `Crew` is the threads that help one job. Not .NET's shared pool: when the app keeps that busy, a copy stood still for a minute.
- `Shelf` is the journal folder, which all running apps and commands share.
- `Journal`, `Recovery`: the diary of a job, and what the next start makes of one that was cut off.
- `Trash.*`, `Places.*`, `Folder*`: the trash, the side bar, reading and watching folders.

## Copying

Each file goes to a hidden part (`.Name.token-1.oddexplorer-part`) beside its target, with dates and extra parts, and gets its name by a
rename that never replaces. Small files go in batches, up to 8 side by side; larger ones alone, one block being read while the last
is written. A file that changes meanwhile is copied once more, then reported. What happens before the name depends on what is at stake:

- **A move, and a copy that replaces something: strict.** Write all files of the batch (up to 1,024 or 64 MB), then flush all, one wait for the
  drive, read back, and only then the names. When all have their names, one more wait for those, and then the originals (or the old file) go.
  How they are flushed matters. On a quiet Windows computer 2,000 files took 2.2 s when all were written and closed first and then only their
  content was flushed (flag 1), with one wait at the end; 10 s when they stayed open and were flushed with everything about them (flag 2); 15 s
  when each was flushed before the next one began. So a part is closed when it is written (`Part.Rest`), and opened again for its name. Drives
  without a diary of their own (FAT, servers) still get the second way, because there one wait would not make names and sizes certain.
- **An ordinary copy: the person does not wait for the disk.** The original stays, so a file gets its name as soon as it is written, and
  the job is done. `Behind` then flushes in groups (10,000 files or 1 GB, or the end of the job) and reads back. `Job.IsChecking` is true
  that long, and `Job.Checked` ends with it. If a copy is wrong, it is copied once more; if that is wrong too, it is removed, the job gets
  the problem `CheckFailed`, and its undo step forgets that file. What somebody changed, moved or took back meanwhile is left alone.
  Reading back waits while another job uses a disk. Deleting the original waits until the copy is flushed (see below).
  From the moment a file has its name it belongs to this list, also when it cannot be looked at just then and the job reports a problem for it.

**What the person sees at the end of a large file.** One that needs the disk before its name (it replaces another, or is moved) goes there in portions of
about a second while it is copied (`WriteOutNowAndThen`). Otherwise all of it was waited for at 100 %, and Cancel could not cut that. What the system
still does after the last byte (closing a file on a slow drive, a virus scanner) is `JobState.Finishing`; Cancel shows as `IsStopping` until the job ends.

**After Cancel** folders go that the job had made and into which nothing has come yet, the deepest first, only when they are empty. One that is empty at
its source is done, and stays.

**One count.** `DoneCount`/`DoneFolders` and `UndoStep.Count`/`Folders` count what was chosen and done, without what was skipped or failed. The step has
the number of folders at the end of its line `N`; older versions do not read it.

**Nobody is refused a copy because of that work.** From its name on a copy belongs to the person: they open it, start it, rename its folder,
delete it, while `Behind` still flushes it. On Windows, to flush a file it must be open for writing, and most programs do not open what somebody
else may write to: "the file is in use". So `Courtesy` asks for an oplock (read and handle) before every such opening. A program that wants the
file, or its folder under another name, then waits until we have closed it, and is not refused. What had to be found out:
- The question goes over a second handle that may only look at attributes, because that handle can stand in nobody's way. When the question came
  after the real opening, a few opens in a thousand fell between the two, also with `FILE_FLAG_OPEN_REQUIRING_OPLOCK`.
- The real opening must not wait for oplocks (`FILE_COMPLETE_IF_OPLOCKED`, only in `NtOpenFile`): when somebody has the file, Windows waits for
  us to give up our own oplock, and we wait for Windows, for ever.
- A flush cannot be broken off. So above 8 MB the file is read past the memory of the system first, which writes it out piece by piece and can stop
  between two pieces; the flush then has little left. When somebody waits for the flush (eject, deleting the original), it is done at once.
- `Part.Place` asks too, and closes the file with the rename.
- If a program has the copy open and lets others only read (a document, for hours), reading through it writes it out instead of a flush. If it lets
  nobody in, we try again: 10 s for the flush (the system writes by itself meanwhile), 2 minutes for reading back.
- Servers and some sticks know no oplocks. There a program can still be refused for the moment of a flush. Not tried on such a drive.

Linux and Mac refuse nobody a file that is open. But they do not start a program that anybody has open for writing ("text file busy"), so the part
is closed before it gets its name, and later it is only opened for reading. `NeighborTests` has all of this. It allows a few refusals: files that .NET
had copied, without us, were refused 3 to 6 times in 130,000 openings on the owner's PC, most likely because of the virus scanner.

**When the power goes away before that.** The diary of such a copy lives on as `.late` until all is on the disk (a line `Y` counts what is).
After a crash of the app alone the system still has everything, and the next start only flushes. After the power was gone (the diary has
the time the computer was started) every copy that was not settled is compared with its original: same date, but shorter or with
zeros where the original has none means torn, and it is copied again without a question. Anything else in it is somebody's work and stays.
Original and copy can have another name or place by then: `Trail` follows both through the papers in the journal folder, also to another drive.
When no original is found, and the copy is too short or has an empty sector, the person is told (`Job.IsReport`, `MayBeTorn`, a `.report` file until
`Forget`). Such a copy is never deleted: it may be all there is.

**An original goes only when its copies are on the disk** (`Behind.WaitForCopiesOf`): before it is deleted for good, goes to the trash, or makes room for
something else. That also counts for copies of a job that still runs, and for those of another app, which are written from here. An original
that was renamed or moved meanwhile is known by its old names (`NamesOf`). Renaming and moving wait for nothing. A copy that gets another name before it was
flushed is flushed there. On the owner's PC the wait is about half a second for a copy of 1 GB, and nothing that can be measured for 2,000 small files.
What is left: who copies, deletes the original or renames the copy with *another* program, and loses the power within the same few seconds, can lose that
file. That is so with every file manager, and here for a shorter time.

**Checked or not.** What was read is hashed (XXH64) and compared with what is read back. What that proves:
- Windows: read past the system's memory (`FILE_FLAG_NO_BUFFERING`), so it comes from the drive. The drive's own memory may still answer.
- Linux: flushed, then the system is asked to forget the file (`posix_fadvise`). It nearly always does, but promises nothing.
- Mac: `F_NOCACHE`, after a flush. Pages that are still in memory may be used all the same.
So it finds bytes lost by cables, readers, memory and drivers; it does not prove that a dying cell will hold them tomorrow.

When it is done:
- Always for a move to another drive: the original goes away afterwards.
- For a copy to another drive, behind the job, unless the options say no: cables, sticks and readers are where bytes get lost.
- Not for a copy inside a drive: the original stays, it is the same hardware, and it would double the time of the most common copy.
- Not for clones (ReFS, APFS, Btrfs, XFS): no content was moved.

**Replacing.** The old file goes to the trash when the new one is complete. On a drive without a trash it gets a hidden name
(`.oddexplorer-kept`) until the new one has its place, and only then goes. When the trash exists but fails, a question comes (`CannotTrash`).

**Arrive.** What Outlook or a browser hands over is already written, into a hidden folder in the target. It is moved from there instead of
being copied again, and counts as new: Undo puts it into the trash. On another drive it is copied like anything else. The journal has a
line `Q` for it, so that a continued job knows it too.

## ZIP files

.NET packs and unpacks; what makes it safe is around it (`Zip.cs`, `Worker.Zip.cs`, `Worker.Zip.Add.cs`, `ZipFolder.cs`).

- **Compress** writes a hidden part, flushes it, reads it back and unpacks all of it once. It also compares the head of each file with the
  list at the end (`CheckHeads`): .NET reads over damage there, other programs do not.
- **Extract** unpacks into a hidden folder in the target, and then it goes on like `Arrive`. Names with `..` are refused, a file may not be longer
  than the archive says, its check number has to agree, and links come last and may only lead to something inside.
- **AddToZip** never changes the archive. The new one gets the new files first, then the packed bytes of the old ones as they are, then one list for
  both. All of it is compared after reading it back, and only then the old one is put away like any replaced file. What was replaced takes no
  room. A file that could not be read replaces nothing. On a drive without a trash the old one is gone afterwards, and then there is no Undo:
  it would take away the only copy of what was in it.
- Not possible: archives with a password, archives in several files, and adding to one with something in front that its numbers do not count.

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
- The system closes the files of a killed app a moment later. Who starts just then looks again for at least 0.25 s and 15 times, only when another app is at work.
- The newest is taken back first, whoever has it: an older step waits until all newer claimed ones are done (`WaitForNewer`). There is one order
  for all apps, so nobody waits in a circle.
- A step that was just saved counts as the last one also in the moment before others may take it (`_hidden`): who presses Undo then waits for it,
  and does not take the one before it. When an app dies with the last step in hand, whoever waited with an older one gives that back and takes the
  last one; when somebody there said no, that was the answer, and the older one goes on.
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
- Known limit: we cannot make *another* program wait. When that deletes an original in the seconds before our copy is on the disk, and the power goes
  away then, the copy can be torn and there is nothing to mend it from. The next start names it (`MayBeTorn`).
- `FolderWatcher`: no system says for certain that an empty folder that is open has gone. So the folder itself is looked at each second on drives of
  this computer, and every 5 s on others.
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
also one that undoes while a window does the same. `TornTests` end the power while a copy is not on the disk yet and something else has been done with
it or its original. `SharedTests` have two apps in one folder, and let one die at any step.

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

Measured with `CopySpeedTests` beside the programs of the system; `speed.yml` with `only_copying` runs it on quiet computers. Seconds until the
job is done, for the person who waits. **Before** copies stopped waiting for the disk (GitHub's computers, run 51766663478):

| | Windows: ours | Explorer | robocopy | Linux: ours | cp |
|---|---|---|---|---|---|
| 10,000 files of 4 KB | 84.0 | 28.1 | 11.1 | 1.29 | 0.30 |
| 1 file of 1 GB | 6.46 | 0.34 | 0.33 | 6.6 | 0.66 |
| 3,000 mixed files | 23.9 | 9.1 | 3.2 | 7.2 | 0.75 |

**Since then**, the same computers, run 51779996888 (release build, the middle of 3 rounds). All tables are in [SPEED.md](SPEED.md#copying-files):

| | Windows: ours | Explorer | robocopy | Linux: ours | cp | Mac: ours | cp -R | cp -Rc (clones) |
|---|---|---|---|---|---|---|---|---|
| 10,000 files of 4 KB | 11.2 | 25.1 | 9.6 | 0.42 | 0.30 | 5.5 | 8.6 | 3.5 |
| 1 file of 1 GB | 0.45 | 0.43 | 0.43 | 0.50 | 0.66 | 0.08 | 1.28 | 0.02 |
| 3,000 mixed files | 3.1 | 8.1 | 2.3 | 0.47 | 0.75 | 1.5 | 4.8 | 1.1 |

Left as it is: tiny files on Linux and clones on the Mac take 0.01 to 0.2 ms more for each file than `cp`, which writes under the real name at once
and leaves half a file there when it is stopped. Ours makes a part and renames it. `O_TMPFILE` with `linkat` would save one of the three changes
to the folder on Linux, but not every file system has it.

100,000 tiny files (debug build, a very busy PC): copied in 113 and 169 s, moved to another drive in 299 s, taken back in 205 s, the copy
put in the (made up) trash in 3 s. The whole test takes about 20 minutes, most of it making and reading the test files.
