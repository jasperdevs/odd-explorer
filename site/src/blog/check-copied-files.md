---
title: Did my files copy correctly? How to check
description: Why a copy can be incomplete without anybody noticing, and how to compare it with the original on Windows, Mac, and Linux.
date: 2026-12-24
order: 3
group: Guides
picture: blog-copy
---
Most copies are fine. But a copy can stop halfway, skip a file that is open in another app, or end up on a stick that is failing. So before you delete the originals, compare the two folders. One command does it.

## What goes wrong

- **One file stops the rest.** A file that can't be read ends the copy, and the ones after it are never tried.
- **A file is skipped.** You click Skip once, and a week later nobody remembers which file it was.
- **The stick was pulled out too early.** Your system may still be writing when the window says it is done. Eject it first.
- **The disk is failing.** The file is there and has the right size, but not everything in it is right.

Counting files and comparing sizes finds the first two. For the last one, you have to compare what is in the files.

## Windows

Robocopy comes with Windows. It goes on after an error, counts what failed, and writes down which files those were. Open Command Prompt and type:

```
robocopy "D:\Photos" "E:\Backup\Photos" /e /r:2 /w:5 /log:"%TEMP%\copy.txt"
```

`/e` takes all folders inside too. `/r:2 /w:5` tries a file twice more, with five seconds in between. Without them, robocopy tries a million times. Be careful with `/mir`: it also deletes files in the destination that are not in the original.

To compare a single file, open PowerShell and let it calculate its number, once for the original and once for the copy:

```
Get-FileHash "D:\Photos\lake.jpg"
Get-FileHash "E:\Backup\Photos\lake.jpg"
```

If both numbers are the same, the files are the same.

## Mac and Linux

`diff` compares two whole folders and says nothing if they are equal:

```
diff -rq ~/Photos /Volumes/Backup/Photos
```

On Linux the stick is usually under `/media` or `/run/media` instead of `/Volumes`.

If you copy with a command anyway, use rsync. It checks every file it transfers, and you can run it again to get only what is missing:

```
rsync -a ~/Photos/ /Volumes/Backup/Photos/
```

The `/` at the end of the first folder matters. Without it, you get a Photos folder inside the Photos folder.

## One thing that is easy to miss

Right after copying, your computer may still have the file in memory. Then a comparison reads it from there and not from the disk. For a copy that really matters, eject the disk, plug it in again, and compare then.

## With OddExplorer

![OddExplorer after a copy, with one file that is missing](blog-copy)

OddExplorer goes on after an error, compares every copy with its original, and shows you what is missing and why. It is [not out yet](/downloads/).

## Questions

### Is it enough if the size is the same?

For everyday files, mostly. A failing disk can keep the size and change what is inside, and only a comparison finds that.

### How long does comparing take?

About as long as reading both copies once. For a large folder, let it run while you do something else.

### Is moving safer than copying?

No. When you move files to another disk, your computer copies them and then deletes the originals. Copy, compare, and then delete them yourself.

## Sources

- [Robocopy, Microsoft](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/robocopy)
- [Get-FileHash, Microsoft](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/get-filehash)
- [The manual of rsync](https://download.samba.org/pub/rsync/rsync.1)
- [Why reading a copy back may only read memory, Directory Opus forum](https://resource.dopus.com/t/can-opus-verify-file-copies/41032)
