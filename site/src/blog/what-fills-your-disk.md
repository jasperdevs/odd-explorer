---
title: What is filling up my disk?
description: How to find the folders and files that take the most room on Windows, Mac, and Linux, and what you can safely delete.
date: 2026-12-24
order: 1
group: Guides
picture: blog-sizes
---
Start with the overview your system has: **Settings**, **System**, **Storage** on Windows, or **System Settings**, **General**, **Storage** on a Mac. It tells you which kind of thing takes the room. Then look for the large files yourself, because a handful of them is often most of the problem.

## Windows

1. Open **Settings**, then **System**, then **Storage**. Click a category to see what is in it.
2. Open **Cleanup recommendations** on the same page. It lists temporary files, large files, and apps you have not used for a while.
3. Empty the Recycle Bin. Until then, deleted files still take up their room.

File Explorer does not show the size of a folder in its list. You can right-click one folder and choose **Properties**, or let PowerShell list the 20 largest files in your own folder:

```
Get-ChildItem $HOME -Recurse -File -ErrorAction SilentlyContinue | Sort-Object Length -Descending | Select-Object -First 20 @{n='MB';e={[int]($_.Length/1MB)}}, FullName
```

It only reads. Nothing is changed.

## Mac

1. Open **System Settings**, then **General**, then **Storage**. Wait until the bar has all of its colors.
2. Click the button next to a category, such as Documents, to see its largest files.
3. Empty the Trash. The room is free only after that.

In Finder, choose the list view, press [[Cmd+J]], and turn on **Calculate all sizes**. From then on you can sort that folder by size, with folders included.

## Linux

On GNOME, open **Disk Usage Analyzer**. On KDE Plasma, open **Filelight**. Both draw your folders as rings, the larger the more they hold. If they are missing, your software center has them.

In a terminal, this lists the folders in your own folder, the largest at the bottom:

```
du -h --max-depth=1 ~ | sort -h
```

## What you can delete

| What | Safe? |
|---|---|
| Downloads you already installed or read | Yes |
| Temporary files that your system offers to remove | Yes |
| Videos and photos that are also somewhere else | Yes, after you opened the other copy |
| Files in the folder of a program | No. Uninstall the program instead |
| Anything in the Windows or System folder | No |

Not sure about a file? Move it to another disk for a month. If nobody misses it, delete it.

## With OddExplorer

![The largest files and folders in OddExplorer](blog-sizes)

OddExplorer shows the size of every folder and all of your large files in one list. It also finds files that are there twice. It is [not out yet](/downloads/).

## Questions

### Why is my disk full again after a week?

Something keeps writing. Usual suspects are a Downloads folder, a chat app that saves every video, phone backups, and a game that updates itself. Sort by size again and look at what is new.

### Does moving files to the cloud free up room?

Only if the cloud app removes the copy on your computer. In OneDrive that is called **Free up space**, and you find it when you right-click a file.

### Do duplicates take much room?

Photos and videos can. Text files hardly do, so start with the large ones.

## Sources

- [Free up drive space in Windows, Microsoft](https://support.microsoft.com/en-us/windows/free-up-drive-space-in-windows-85529ccb-c365-490d-b548-831022bc9b32)
- [Free up storage space on Mac, Apple](https://support.apple.com/en-us/102624)
- [Reveal folder sizes in Finder, MacRumors](https://www.macrumors.com/how-to/reveal-finder-folder-sizes-macos/)
- [Disk Usage Analyzer, GNOME](https://apps.gnome.org/Baobab/)
- [Filelight, KDE](https://apps.kde.org/filelight/)
