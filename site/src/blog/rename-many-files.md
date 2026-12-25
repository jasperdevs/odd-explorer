---
title: How to rename many files at once
description: Rename a whole folder of photos or papers on Windows, Mac, and Linux, with a preview, and without installing much.
date: 2026-12-24
order: 2
group: Guides
picture: blog-rename
---
A Mac, GNOME, and KDE can all do this by themselves: select the files and rename them together. On Windows, the best way is PowerRename, which is part of Microsoft's free PowerToys.

Work on a copy if the files matter. Undo works in all of these, but only until you have done something else.

## Windows

1. Install [PowerToys](https://learn.microsoft.com/en-us/windows/powertoys/powerrename) and leave PowerRename on.
2. Select the files in File Explorer, right-click them, and choose **Rename with PowerRename**.
3. Type what to search for and what to put there instead. The list shows every new name.
4. Click **Apply**.

To put the date a file was made in its name, write `$YYYY-$MM-$DD` in the replacement. To number files, turn on **Enumerate items** and write `${padding=3;start=1}`. That gives 001, 002, and so on.

Without PowerToys there is a simple way: select the files, press [[F2]], type a name, and press [[Enter]]. They become Lake (1), Lake (2), Lake (3).

## Mac

1. Select the files in Finder.
2. Control-click one of them and choose **Rename**.
3. Choose **Replace Text**, **Add Text**, or **Format** from the menu. Format gives them one name with a number or a date.
4. Click **Rename**.

## Linux

**GNOME Files:** select the files and press [[F2]]. You can use a template with numbers, or find and replace text. The list shows the new names before anything changes, and [[Ctrl+Z]] takes it back.

**Dolphin:** select the files and press [[F2]]. A `#` in the new name becomes a number.

## Names that stay in order

- **Write dates as 2026-12-24.** Then sorting by name is also sorting by date.
- **Put zeros in front of numbers.** Some programs sort 10 before 2, but 010 always comes after 002.
- **Leave out** `\ / : * ? " < > |`. Windows does not allow them, so such a file cannot be copied to a Windows computer as it is.
- **Keep the ending,** such as .jpg. Without it, your computer no longer knows which app opens the file.

## With OddExplorer

![Renaming the photos of a trip in OddExplorer](blog-rename)

OddExplorer renames many files the same way on all three systems. You replace words, add numbers or dates, and see every new name first. It is [not out yet](/downloads/).

## Questions

### Can I undo it?

Yes, right after it. Press [[Ctrl+Z]], or [[Cmd+Z]] on a Mac.

### Does renaming change the file?

No. Only its name changes. What is in it stays the same.

### Will other programs still find the files?

Not always. A photo app or a playlist that remembers where a file is may lose it. Rename files inside such an app if it can do that.

## Sources

- [PowerRename, Microsoft](https://learn.microsoft.com/en-us/windows/powertoys/powerrename)
- [Rename files, folders, and disks on Mac, Apple](https://support.apple.com/guide/mac-help/rename-files-folders-and-disks-on-mac-mchlp1144/mac)
- [Rename multiple files at once, GNOME](https://help.gnome.org/users/gnome-help/stable/files-rename-multiple.html.en)
- [Quick tips, Dolphin handbook](https://docs.kde.org/trunk_kf6/en/dolphin/dolphin/quick-tips.html)
- [Naming files, paths, and namespaces, Microsoft](https://learn.microsoft.com/en-us/windows/win32/fileio/naming-a-file)
