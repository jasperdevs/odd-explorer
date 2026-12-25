# Research: what OddExplorer has to be

Written on 24 December 2026. The long versions with every source: [RESEARCH-explorers.md](RESEARCH-explorers.md) about file
explorers, [RESEARCH-competition.md](RESEARCH-competition.md) about searching.

## Why OddSnap works

- **One job, one first action.** You press a key and take a screenshot. Everything else comes after.
- **Nothing in the way.** No account, no ads, no window at the start that wants something.
- **Small and quick.** 19 MB to download, about 35 MB of memory, ready in 0.1 seconds.
- **It looks like it came with the computer**, on each of the three systems, and says things in everyday words.
- **Sensible from the start.** The settings are there for the few who look. Nobody has to.
- **It keeps what you have.** Settings and pictures survive crashes and full disks.

A file explorer is different in one thing: people already know how one works. So the keys, the menus and the places are those
of their system, and what is new needs no explanation: the search box finds the file, undo brings it back.

## What others get wrong, and what we do

| What people complain about | What we do |
| --- | --- |
| Windows that wait for a disk, the network or a program that added a menu entry | Nothing that touches a disk runs on the thread of the window. Entries of other programs come late and may be left out |
| Search that is slow or does not find it | Our own list of names, in memory. It answers between two key presses |
| Copies that stop at the first problem, or leave files out without a word | One queue goes on with the rest and lists what did not work, and why |
| Undo with holes: replaced files are gone, and history ends with a restart | Replaced files go to the trash and come back with undo, also after a restart |
| "Replace" on a Mac deletes what was only in the old folder | Merging is what is offered first |
| Views that are forgotten, tabs that are lost | Each folder keeps its view, and the tabs of last time come back |
| Common entries one click deeper, menus that move under the pointer | Our own short menu is there at once, and what others added has a place of its own in it |
| Windows only, or paid | Free, open and the same on Windows, Mac and Linux |

## What every good one has, and so do we

Tabs, two sides, the keys of the system, undo and redo, folders that show changes at once, a preview with the space bar,
renaming many with a preview, network and cloud folders, drives with their free space, thumbnails, file names in every
alphabet, everything by keyboard and for screen readers.

## What this decides for the first version

1. **Never lose a file.** This comes before every other quality. See [FILES-SPEC.md](FILES-SPEC.md).
2. **Our own list of names** on all three systems, never the index of the system. Good order first: how well it matches, what was
   opened often or lately, what is new.
3. **No administrator rights.** Reading the table of the disk directly is quicker, but [Windows allows it only to
   administrators](https://learn.microsoft.com/en-us/windows/win32/fileio/using-the-change-journal-identifier).
4. **Inside files** only in folders that someone chose, one file at a time, with low priority.
5. **Files that are only in the cloud** are listed and never opened, so nothing is downloaded by itself.
6. **It never makes itself the default.** That is one switch in the settings, and turning it off puts everything back.
7. **Not in the first version:** looking into archives like into folders, servers (FTP, SFTP), tags, themes, plugins, starting
   programs, a tree of folders. A tree is asked for most in other explorers, so it comes first afterwards.

## What not to say

"The only free explorer for all three systems" (Ferail, Sigma File Manager and Double Commander exist) and "nobody checks copies"
(Total Commander can).
