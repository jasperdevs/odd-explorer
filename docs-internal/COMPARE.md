# Ours beside the others

What people do with a file explorer every week, and whether OddExplorer does it as easily as Windows Explorer, Files,
Directory Opus, OneCommander, Finder and Dolphin. Written on 25 December 2026.

**The tables 1 to 5 show how it was before.** What they call missing or worse was then built, see [To build](#to-build), or left out with a reason, see
[Left out](#left-out). Names like `shell:startup` in the address came last. What others still do better stands in
[its own part](#where-others-are-still-better).

How to read it:

- Our side comes from reading the code, not from the documents. No app was started for the tables, ours neither. Ours was then used on Windows and Linux by four testers who had not seen it before, see [TRY.md](TRY.md).
- Line numbers are those of the working tree on that day. Files without a folder are in `src/OddExplorer/Explorer/`. `UI/`, `App/` and `Services/` are in `src/OddExplorer/`. `Shell/` is `src/OddExplorer.Shell/`, `Files/` is `src/OddExplorer.Files/`.
- What is said about others has a link. **Not checked** means: common knowledge or a guess, but I did not see it on a page.
- Steps are counted by me: a click, a double click, a drag, a key or one choice in a menu is one step. Choosing the file first is not counted.
- "More from Windows" is the submenu in our right-click menu that holds the classic menu of Windows.

## 1. Every key on Microsoft's page

The list is the File Explorer part of [Microsoft's page][ms-keys]. Our keys for Windows are in `ExplorerWindow.Keys.cs:50-103`.

| Key | In Explorer | Ours | Where | Verdict |
|---|---|---|---|---|
| Win+E | Opens File Explorer | Not ours. Our global key only opens the search window | `App/App.Startup.cs:107-109` | Missing. Whether our switch "Open folders of other apps" also catches it: not checked |
| Alt+D | Go to the address | Same | `ExplorerWindow.Keys.cs:92` | As good |
| Alt+Enter | Properties | Same | `:88` | As good |
| Alt+Left, Backspace | Back | Same | `:90` | As good |
| Alt+Right | Forward | Same | `:91` | As good |
| Alt+Up | Folder above | Same | `:89` | As good |
| Alt+P | Preview | Same | `:98` | As good |
| Alt+Shift+P | Details pane | Nothing. Our one pane shows preview and facts together | `:98` | Worse, because the known key is dead |
| Alt + drag | Makes a link | Same | `ItemsView.Pointer.cs:296` | As good |
| Ctrl + drag | Copies | Same | `ItemsView.Pointer.cs:296` | As good |
| Shift + drag | Moves | Same | `ItemsView.Pointer.cs:296` | As good |
| Ctrl + arrow, then Space | Moves without choosing, then adds | Ctrl+Up and Ctrl+Down do nothing. Ctrl+Left, Right, Home, End and Page choose the target. Ctrl+Space works | `ItemsView.cs:471-496` | Worse, because single files far apart cannot be chosen by keyboard |
| Shift + arrow | Chooses more | Same | `ItemsView.cs:487` | As good |
| Ctrl+D, Delete | To the bin | Same | `ExplorerWindow.Keys.cs:95` | As good |
| Shift+Delete | Deletes forever | Same | `:96` | As good |
| Ctrl+E, Ctrl+F, F3 | Search | Same | `:60`, `:93` | As good |
| Ctrl+L | Go to the address | Same | `:59` | As good |
| F4 | Address list | Goes to the address, without a list of past places | `:92` | Worse, because there is no list |
| Ctrl + mouse wheel | Size and look of the icons | Nothing | missing | Missing |
| Ctrl+N | New window | Same | `:55` | As good |
| Ctrl+T, Ctrl+W | New tab, close tab | Same | `:52`, `:54` | As good |
| Ctrl+Tab, Ctrl+Shift+Tab | Next and last tab | Same | `:57-58` | As good |
| Ctrl+1 to 9 | Goes to that tab | Same, 9 is the last tab | `:101` | As good |
| Ctrl + Plus on the number pad | Fits all columns | Nothing | missing | Missing |
| Ctrl+Shift+E | Shows the folder in the tree | Nothing, we have no tree | missing | Missing |
| Ctrl+Shift+N | New folder | Same | `:74` | As good |
| Ctrl+Shift+1 to 9 | Changes the view. 2 is large icons, 6 is details | 1 details, 2 list, 3 grid, 4 columns, the rest nothing | `:100` | Worse, because the same key gives another view |
| Home, End | First and last file | Same | `ItemsView.cs:477-478` | As good |
| F2 | Rename | Same. With several files it opens the window for many | `ExplorerWindow.Keys.cs:94`, `Commands.cs:145-153` | As good, better with several |
| F5 | Refresh | Same, also Ctrl+R | `:75` | As good |
| F6 | Next part of the window | Only changes the side when there are two | `:78` | Worse, because with one side it does nothing |
| F11 | Full screen | Nothing in the window, only in the quick preview | `QuickPreview.cs:172` | Missing |
| Left and Right arrow | Close and open a folder in the tree | Only between columns in the column view | `Pane.cs:730-731` | Missing with the tree |
| Shift+F10, Menu key | Right-click menu | Same | `ExplorerWindow.Keys.cs:80` | As good |
| Shift + right click | The longer menu | The longer entries come, but inside "More from Windows" | `ItemMenu.cs:211` | Worse, one level deeper |
| Num Lock + `*`, `+`, `-` | Opens and closes the tree (Windows 10 list) | Nothing, we have no tree | missing | Missing with the tree |
| Ctrl+A, C, X, V, Z, Y | As everywhere | Same | `:67-73`, `:97` | As good |

Keys that ours has and that page does not list for Explorer: Ctrl+Shift+T opens a closed tab again (`:53`), Ctrl+Enter opens in a new tab (`:87`),
Ctrl+Shift+C copies the path (`:70`), Ctrl+H shows hidden files (`:99`), F9 gives two sides (`:79`), Shift+F5 and Shift+F6 copy and
move to the other side (`:76-77`), Space is the quick preview.

### Keys that users of the others will press

| Key | There | Ours | Verdict |
|---|---|---|---|
| Ctrl+Shift+V | Pastes into the chosen folder in [Files][files-src] | Nothing | Missing |
| Ctrl + Plus, Ctrl + Minus | Bigger and smaller in [Files][files-src] and [Dolphin][dol-keys] | Nothing | Missing |
| Ctrl+Shift+F, Ctrl+I | Filters the open folder in [Files][files-site], in [Dolphin][dol-keys] | Nothing (on Linux Ctrl+I is Properties, `ExplorerWindow.Keys.cs:109`) | Missing |
| Ctrl+Shift+A | Turns the selection around in [Dolphin][dol-keys] | Only in the main menu, `ExplorerWindow.cs:786` | Worse, two clicks instead of a key |
| F7 | Folder tree in [Dolphin][dol-keys] | Nothing | Missing with the tree |
| F3 | Split view in [Dolphin][dol-keys] | F9 (`ExplorerWindow.Keys.cs:79`) | Another key, as easy |
| Shift+F5, Shift+F6 | Copy and move to the other view in [Dolphin][dol-keys] | Same (`:76-77`) | As good |
| Cmd+I | Get Info in [Finder][mac-keys] | Nothing | Missing |
| Cmd+Shift+D, Cmd+Shift+O, Option+Cmd+L | Desktop, Documents, Downloads in [Finder][mac-keys] | Cmd+Shift+D gives two sides (`:141`), the others nothing | Worse, because a known key does something else |
| Cmd+E, Cmd+K, Cmd+Shift+Delete | Eject, connect to a server, empty the Trash in [Finder][mac-keys] | Nothing | Missing |
| Cmd+Y, Cmd+D, Cmd+Shift+G, Cmd+Shift+H, Cmd+Shift+., Option+Cmd+V | Quick Look, duplicate, go to folder, home, hidden files, move here in [Finder][mac-keys] | Same (`:135-144`) | As good |

## 2. The mouse

| Job | Best of them | Steps there | Ours | Where | Verdict |
|---|---|---|---|---|---|
| Choose with Ctrl and Shift | Explorer (not checked) | 1 | 1 | `ItemsView.Pointer.cs:64-91` | As good |
| Choose with a frame | Explorer (not checked) | 1 | 1, scrolls along, and starts beside the name in the list | `ItemsView.Pointer.cs:119-137`, `:78` | As good. With Shift it turns files around instead of only adding (`:130`) |
| Rename with a slow second click | [Opus][opus-slow] has it with a switch to turn it off. Explorer and Finder: not checked | 2 | The second click only chooses. F2 or the menu | `ItemsView.Pointer.cs:156-166` | **Missing** |
| Open in a new tab | [Explorer][ms-blog]: middle click, also in the address bar | 1 | 1, middle click or Ctrl+double click | `ItemsView.Pointer.cs:44-47`, `:71` | As good |
| Drag with the right button and be asked | Explorer. Still an open wish in [Files][f1396] | 2 | 2 | `ItemsView.Pointer.cs:168-180`, `ExplorerWindow.cs:391-402` | As good |
| Folders open while files are held over them | [Finder][mac-spring], [Dolphin][dol-conf] | 1 | 1, after 0.9 s | `ItemsView.Pointer.cs:230`, `:260-265` | As good. The time cannot be changed, in Finder it can |
| Drop on a part of the address | Explorer. Microsoft took it away and [brought it back][neowin] | 1 | 1 | `AddressBar.cs:181-187` | As good |
| Move files to another tab | [Explorer][thurrott]: hold over the tab, then drop into the list | 1 | 1, the tab opens after 0.7 s. Letting go on the tab itself does nothing | `TabStrip.cs:114-117` | As good as Explorer |
| Drop on the sidebar | Finder, Dolphin (not checked) | 1 | 1, also on the bin | `Sidebar.cs:256-281` | As good |
| Pin a folder by dragging | [Dolphin][dol-panels] | 1 | 1, but it must be dropped on the title "Favorites" | `Sidebar.cs:76-90` | Worse, because nobody will guess the title |
| Put the pinned folders in order | [Dolphin][dol-panels]: drag | 1 | 2 for each place, "Move up" in the menu | `Sidebar.cs:97-98` | Worse, because dragging does nothing |
| Bigger and smaller pictures | [Explorer][ms-keys]: Ctrl + wheel. [Dolphin][dol-conf]: also a slider | 1 | 2, view menu with four sizes | `ExplorerWindow.cs:721-726` | **Missing** as a mouse habit |
| Type to jump | Explorer. In Nautilus typing [starts a search instead][nautilus-bug] | 1 | 1 | `ItemsView.cs:535-569` | As good |
| Back and forward on the mouse | [Files][files-src] | 1 | 1 | `ExplorerWindow.cs:123-134` | As good |
| Go back several places at once | [OneCommander][oc-notes]: list with the history of the tab | 2 | One press for each place | `ExplorerWindow.cs:70-71` | Missing |
| Double click on empty space goes up | [Files][files-site] | 1 | Nothing | missing | Missing |
| Drop from a mail program or a web page | [OneCommander][oc-notes]: Outlook since 3.107.2 | 1 | Refused, only real files are taken | `ItemsView.Pointer.cs:301` | **Missing** |
| Drop on a program or on a zip | Explorer (not checked) | 1 | Only folders take files | `ItemsView.Pointer.cs:280` | Missing |
| Pull a tab out into its own window | Explorer: seen [in Insider builds][wc-tabs], in the release not checked | 1 | Nothing. `docs/FEATURES.md:31` names "Move to a new window", but no code has it | missing | Missing |

## 3. What you see

| What | Best of them | Steps there | Ours | Where | Verdict |
|---|---|---|---|---|---|
| How many files, how many chosen, how big | [Opus][opus-status]: chosen of all, files and folders apart | 0 | 0, number and size of what is chosen, and how many are hidden | `ExplorerWindow.cs:552-576` | As good as Explorer |
| Free space of this drive | [Finder][mac-status], [Opus][opus-status], [Dolphin][dol-conf] in the status bar | 0 | A tool tip in the sidebar, or the first page | `Sidebar.cs:192`, `HomePage.cs:43` | Worse, because you must look for it |
| Which columns | [Dolphin][dol-view]: many, by right click on the header | 2 | 2, but only changed, made, kind and size | `ColumnHeader.cs:17`, `:161-177` | Worse, because date taken, length, pixels, artist and title are not there |
| Width of columns | Explorer: double click on the edge fits (not checked) | 1 | Only by dragging. It is kept for each folder | `ColumnHeader.cs:107-134`, `ViewSettings.cs:19` | Worse, because nothing fits by itself |
| Order of columns | [Dolphin][dol-view]: drag the header | 1 | Not possible | missing | Missing |
| Sizes | [Explorer][ms-blog] now also uses KB, MB and GB | 0 | 0 | `Services/Words.cs:28-39` | As good |
| Sizes of folders | [Files][files-site], [Opus][opus-basic], [OneCommander][oc] | 0 | 0, in the list view | `Pane.cs:608-622` | As good. Explorer does not have it (not checked) |
| Dates | [Dolphin][dol-conf]: relative or exact, you choose | 0 | "Yesterday" or "3 Mar" without the time. The time is only in the side pane | `Services/Words.cs:42-53`, `Parts.cs:95` | Worse, because two versions from the same day look the same |
| Tool tip on a file | Explorer: kind, size and date (not checked). [Dolphin][dol-conf]: a window with facts | 1 | Only the whole name, and only when it is cut off | `ItemCell.cs:45-52` | Worse |
| Cloud status | [Explorer with OneDrive][onedrive]: only online, on this PC, always kept, syncing, error | 0 | Only "only online", and not in the grid | `ItemCell.cs:208` | Worse, because you cannot see that a file is safe in the cloud |
| Signs of Git and sync programs | Explorer (not checked), [Dolphin][dol-conf] with add-ons, [Files][files-site] for Git | 0 | None. We load the picture of the file without its signs | `Shell/Pictures.Windows.cs:73-84` | **Missing** |
| Pictures of what is in a folder | Explorer (not checked) | 0 | A plain folder | `ItemPictures.cs:70` | Missing |
| Long names in the grid | Still an open wish in [Files][f1033] | 0 | They wrap | `ItemCell.cs:276-278` | Better than Files |
| Groups | [Opus][opus-basic]: can be closed. A wish in [Files][f8694] | 1 | By name, date, size and kind, but they cannot be closed or chosen | `ItemsView.cs:270` | Worse |
| Small rows | [Explorer][ms-fe]: compact view | 2 | All rows are 32 high | `ItemsView.cs:167-172` | Missing |
| New files while you look | Explorer had [trouble with the right place][eleven-sort] | 0 | They go to their place, the file on top and the selection stay | `FolderModel.cs:200-264`, `ItemsView.cs:106-142` | As good or better |
| Each folder keeps its view | Explorer, with [reports that it forgets][ms-forgets]. Dolphin shares one by default | 0 | 0, for 3,000 folders. One choice makes it the view for all | `ViewMemory.cs:48`, `ExplorerWindow.cs:737-747` | As good or better |
| A fitting view by itself | Explorer: [five kinds of folders][templates], which people say do not stick | 0 | Only Pictures starts as a grid. Downloads does not start with the newest | `ViewMemory.cs:48`, `:76-77` | Worse for Downloads |
| Tree of folders | [Dolphin][dol-panels], [Opus][opus-basic], Explorer. [The most wanted thing in Files][files-top], 170 votes | 1 | None. The column view shows the way down | missing | **Missing** |

## 4. Jobs with files

| Job | Best of them | Steps there | Ours | Where | Verdict |
|---|---|---|---|---|---|
| Copy, cut, paste | All | 2 | 2, with progress, pause, retry and undo | `ExplorerWindow.Keys.cs:67-69`, `JobsPanel.cs:236-311` | As good or better |
| Paste into the chosen folder | [Files][files-src]: Ctrl+Shift+V. Explorer: Paste in the menu of the folder (not checked) | 1 | 2, open it first. The menu of a folder has no Paste | `ItemMenu.cs:69-126` | Missing |
| Paste a copied picture or text as a file | None that I saw on a page | not checked | "There are no copied files" | `Commands.cs:63-71` | Missing |
| Two files with one name | Explorer (not checked) | 1 | 1: skip, replace, keep both or merge, also for all others. It says which one is newer | `QuestionDialog.cs:76-77` | As good. "Only when newer" is missing |
| Undo | [Finder][mac-keys], [Opus][opus-undo] with a log | 1 | 1 | `ExplorerWindow.Keys.cs:72-73` | As good |
| Rename one | Explorer | 2 | 2, the ending stays unmarked, Tab goes to the next file | `ItemsView.cs:605-628` | As good |
| Rename many | Opus, OneCommander | 2 and typing | 2 and typing: replace, patterns, numbers, date, capitals, with a preview | `RenameManyWindow.cs:33-147` | As good for most |
| New folder | All | 1 | 1 | `ExplorerWindow.Keys.cs:74` | As good |
| New file of another kind | Explorer: New, then Word, Excel and others (not checked) | 3 | Only an empty text file | `ItemMenu.cs:133` | Worse |
| **Extract a zip** | [Finder][mac-zip]: double click. [Explorer][ms-zip]: right click, Extract All, Extract | 1 | 4: right click, "More from Windows", the entry, Extract. On a Mac a double click gives it to the system, which should unpack it as in Finder (not checked) | `ItemMenu.cs:194-231` | **Worse**, because it is one level deeper and comes late |
| **Make a zip** | [Finder][mac-zip]: right click, Compress | 2 | 3 or more on Windows. On a Mac nothing | `ItemMenu.cs:196` | **Worse**, and missing on a Mac |
| Look into a zip like a folder | [Explorer][ms-zip], [Dolphin][dol-conf], [Opus][opus-basic] | 1 | The quick preview lists the names. Opening gives it to the app of the system | `FileView.cs:173-178`, `Services/FileActions.cs:16-26` | Missing |
| Mount an ISO | [Explorer][iso]: double click | 1 | 1, Windows does it. Eject is there too | `Services/FileActions.cs:16-26`, `Files/Places.Windows.cs:67` | As good |
| Burn a disc | Explorer (not checked) | not checked | Only what "More from Windows" gives (not checked) | `ItemMenu.cs:194-231` | Left out, see below |
| Share | [Explorer][ms-fe]: Share button | 1 | No button of ours | missing | Missing |
| Print | [Explorer][ms-blog]: can be put in the menu | 2 | "More from Windows" (not checked that it shows there) | `ItemMenu.cs:194-231` | Worse, one level deeper |
| Set as wallpaper | [Explorer][wallpaper]: right click. [Files][files-src] too | 2 | "More from Windows" (not checked) | `ItemMenu.cs:194-231` | Worse, one level deeper |
| Rotate a picture | [Explorer][rotate], [Finder][mac-quick], [Files][files-src] | 2 | "More from Windows" (not checked), nothing on a Mac | `ItemMenu.cs:194-231` | Worse |
| Properties | Explorer | 1 | 1 on Windows, also for several files, and on Linux. Nothing on a Mac | `Commands.cs:258`, `Shell/SystemWindows.cs:6-8` | As good. Missing on a Mac |
| Copy as path | [Files][files-src]: with or without quotation marks | 1 | 1, without quotation marks | `Commands.cs:221-228` | As good. Explorer adds the marks (not checked) |
| Open file location of a shortcut | [Files][files-src] and Explorer | 2 | Nothing. We even hide the entry of Windows | `ItemMenu.cs:20`, `:85-86` | **Missing** |
| Open with | Explorer | 3 | 3 | `ItemMenu.cs:164-189` | As good |
| Run as administrator | Explorer | 2 | 2 | `ItemMenu.cs:120-121` | As good |
| Open a folder in a new window | [Files][files-src] | 1 | Not in the menu. New window, then go there | `ExplorerWindow.Keys.cs:55` | Worse |
| Terminal in this folder | [Files][files-src], [Dolphin][dol-keys]: one key | 1 | 2, by menu, or type `cmd` in the address | `ItemMenu.cs:117`, `:147`, `AddressBar.cs:307` | As good as Explorer, no key |
| Look at a file without opening it | Finder: Space | 1 | 1, also video, sound and PDF | `QuickPreview.cs`, `ItemMenu.cs:87` | As good |
| Find a file anywhere | Finder. A better search has [39 votes in Files][files-top] | 1 | 1, own list of all files | `ExplorerWindow.cs:654-677` | As good or better |
| Narrow down the open folder | [Files][files-site], [Dolphin][dol-keys], [Opus][opus-basic] | 1 | The box opens a page with results that also come from the folders below | `ExplorerWindow.cs:654-677` | Worse, because you leave the folder |
| Two folders side by side | Opus, Files, OneCommander, Dolphin | 1 | 1 | `ExplorerWindow.Keys.cs:79` | As good. Explorer does not have it (not checked) |
| Delete one thing from the bin | Explorer (not checked) | 1 | Not possible, only empty it all | `Commands.cs:34`, `ItemMenu.cs:154-161` | **Missing** |
| Empty the bin | Explorer: right click on it (not checked) | 2 | 3, open it, right click, empty | `ItemMenu.cs:160`, `Sidebar.cs:103` | Worse by one step |
| Find what fills the drive, find duplicates | Opus has [a duplicate finder][opus] | 2 | 2 | `ExplorerWindow.cs:793-794` | As good or better |

## 5. Places

| Place | Best of them | Steps there | Ours | Where | Verdict |
|---|---|---|---|---|---|
| Pin a folder | [Explorer][ms-fe]: right click | 2 | 2 | `ItemMenu.cs:116` | As good |
| **Recent files** | [Explorer][ms-fe] on its Home, [Dolphin][dol-panels] in its Places | 0 | Not on the first page. The search window knows them | `HomePage.cs:11-28`, `UI/SearchWindow.cs:390` | **Missing** |
| Libraries | [Explorer][ms-fe]: an option | 2 | None | missing | Left out, see below |
| Drives and Eject | Finder: Cmd+E | 1 | 2 in the sidebar, not on the first page | `Sidebar.cs:108-114` | As good |
| Network drive | Explorer | 2 | 2 to connect. No way to disconnect | `ExplorerWindow.cs:795` | Worse, because there is no way back |
| Look for computers in the network | Explorer, Dolphin (not checked) | 1 | Only shares that are connected. Typing `\\server\share` works as a path | `Files/Places.Windows.cs:96-126` | Missing |
| **Phone or camera on a cable** | Explorer: under This PC ([a user's answer][phone-user]). Dolphin too (not checked) | 1 | 1. Under the drives on Windows and Linux, to look at and to copy from. Not to write or delete, see 14 | `Shell/Phones.cs`, `PhonePage.cs` | As good for reading. Not tried with a real phone |
| Phone without a cable | [Explorer][phone]: a switch in Settings | 1 | It is a folder in the user's folder. If it shows by itself: not checked | missing | Not checked |
| Path with quotation marks, `~` or `%NAME%` | [Explorer][ms-blog] since 2026 for quotation marks | 1 | 1 | `Location.cs:41-77` | As good |
| `shell:startup`, `control` in the address | Explorer (not checked) | 1 | It becomes a search | `Location.cs:41-77` | Missing |
| Copy the address | Explorer (not checked) | 2 | 2, Ctrl+L and Ctrl+C, or Ctrl+Shift+C with nothing chosen | `Commands.cs:221-228` | As good |
| Tabs of last time | Explorer, [with a setting][wl-tabs] | 0 | 0, and it is on from the start | `ExplorerWindow.cs:117`, `ExplorerSettings.cs:15` | As good or better |
| Folders of other apps open here | [Opus][opus-replace] | 0 | 0, after a switch | `Shell/DefaultForFolders.Windows.cs`, `App/App.Startup.cs:349` | As good |

## To build

The tables above show how it was before. Built since then: everything.

In the order of how many people meet it, and how often. The order is my judgement, not a count. S touches one or two files, M touches several, L is a new part of its own.

1. **Slow second click renames.** `ItemsView.Pointer.cs:156`: when the click hits the name of the only chosen file, wait for the double-click time, then rename. S
2. **Own "Extract all" and "Compress to ZIP" in the first menu, on all three systems.** `ItemMenu.cs:108` and a new kind of job in `Files/FileJobs.cs`, so it has progress and undo. M
3. **Date with the time, and a tool tip with kind, size and date.** `Services/Words.cs:42` and `ItemCell.cs:45`. S
4. **Recent files on the first page.** `HomePage.cs:11`, the list is there in `RecentlyOpened` of the engine. S
5. **Ctrl + wheel, Ctrl + Plus and Ctrl + Minus change the size.** `ItemsView.Pointer.cs` and `ExplorerWindow.Keys.cs:65`, through the sizes in `ViewSettings.cs:22`. S
6. **Win+E.** First try whether the folder switch catches it. If not, a switch beside it, `App/App.Startup.cs:107`. Opus has this and [Windows updates broke it][opus-wine], so it must fail quietly. M
7. **Free space in the status bar.** `ExplorerWindow.cs:552`, read away from the window's thread. S
8. **Tree of folders in the sidebar,** with Ctrl+Shift+E and the arrow keys. `Sidebar.cs` and a new `FolderTree.cs`. L
9. **"Open file location" for shortcuts.** `ItemMenu.cs:85`, and reading the target beside the code that writes it in `Files/Trash.Windows.cs:290`. S
10. **Paste into the chosen folder,** in its menu and with Ctrl+Shift+V. `ItemMenu.cs:91`, `Commands.cs:63`. S
11. **Signs of cloud and sync programs,** in the list and in the grid. `ItemCell.cs:208` for the cloud, `Shell/Pictures.Windows.cs:73` for the others, with a time limit as those programs run foreign code. M
12. **Columns: double click fits, Ctrl + Plus on the number pad fits all, drag to reorder.** `ColumnHeader.cs:107`. M
13. **More columns: date taken, length, pixels, artist, title.** `ColumnHeader.cs:17`, `ViewSettings.cs`, values from `Shell/FileFacts.cs`. M
14. **Phones and cameras.** `Files/Places.Windows.cs:36` for the list. They have no paths, so reading and copying needs its own way in `Files/`. L. Until then: show them, and open them in Explorer, as [OneCommander does][oc-notes]. S Built: `Shell/Phones.cs` reads them, copying is a normal job with undo. Writing and deleting are left out, because a phone has no bin and a copy that is cut off leaves half a file, so neither could be undone. On a Mac nothing is shown: the system has no files of a phone, only pictures through Image Capture.
15. **Filter in the open folder.** `Pane.cs` with a small bar above the list. M
16. **Share, Print, Rotate and Set as wallpaper in our own menu.** `ItemMenu.cs:113`, only for kinds of files that fit. M
17. **Delete one thing from the bin.** `Commands.cs:34`, `ItemMenu.cs:154`. Also "Empty" on the bin in the sidebar, `Sidebar.cs:103`. S
18. **Files from mail programs and web pages by dragging.** `ItemsView.Pointer.cs:301`, for Windows the formats that hold the content instead of a path. M
19. **Paste a copied picture or text as a file.** `Commands.cs:67`. S
20. **Downloads starts with the newest, in groups by date.** `ViewMemory.cs:48`. Also `:77` compares without a slash at the end, so a folder "Pictures2" beside Pictures counts as Pictures. S
21. **Zip as a folder.** A new kind of place beside `Location.cs` and `FolderModel.cs`. L
22. **The other keys:** Ctrl + arrows move without choosing (`ItemsView.cs:471`), Ctrl+Shift+2 and 6 as in Explorer, F6, F11, Alt+Shift+P (`ExplorerWindow.Keys.cs:65-103`). S
23. **Mac: "Get Info", and Cmd+I, E, K, Shift+D, Shift+O, Option+L.** `Shell/SystemWindows.cs:6`, `ExplorerWindow.Keys.cs:128`. M
24. **List of past places** on a long press or right click of Back. `ExplorerWindow.cs:70`. S
25. **Drag favorites into order,** and drop a folder anywhere between them. `Sidebar.cs:76`. S
26. **Move a tab to a new window,** and "Open in a new window" for folders. `TabStrip.cs:122`, `ExplorerWindow.cs:311`, `ItemMenu.cs:76`. Until then take it out of `docs/FEATURES.md`. M
27. **Close groups, and choose all in one.** `ItemsView.cs:270`. S
28. **Small rows.** `ItemsView.cs:167` and a switch in `UI/SettingsWindow.Pages.cs`. S
29. **New file of the kinds that Windows knows.** `ItemMenu.cs:133`. M
30. **Disconnect a network drive, and look for computers.** `Sidebar.cs:108`, `Files/Places.Windows.cs:96`. M
31. **Pictures on folders.** `ItemPictures.cs:70`. M
32. **Drop on a program or a zip.** `ItemsView.Pointer.cs:280`, the zip after point 2. S
33. **"Only when newer" for files with the same name.** `QuestionDialog.cs:76`. S
34. **Switches for opening with one click, for check boxes, and for double click on empty space.** `ItemsView.Pointer.cs:65`, `UI/SettingsWindow.Pages.cs`. M

## Where others are still better

Honest, and measured where a number stands. The numbers are in [SPEED.md](SPEED.md).

- **Moving one large file to another drive.** 1 GB took 6.1 s, Explorer 0.3 s. We delete the original only when the copy is on the disk and was read back.
- **Many tiny files on Linux and Mac.** Copying 10,000 files of 4 KB: 0.42 s, `cp` 0.30 s. On a Mac 5.5 s, Finder's way (clones) 3.5 s.
- **RAR and 7z.** Directory Opus and Dolphin look into them. Ours gives them to another app.
- **Phones.** Reading only. Explorer can also delete on them and copy to them.
- **Things to set.** Directory Opus can change every key, button and menu. Ours cannot, and that is meant.
- **Tags in Finder,** servers with a password in Dolphin (SFTP, FTP), and add-ons in both: see the next part.
- **It is not signed.** Windows and macOS warn before the first start.
- **Years of use.** The others had them. Ours was only used by testers and tests.

## Left out

- **Burning discs.** Windows has its own way for it (not checked in Windows 11), and one of ours would do nothing better.
- **Libraries.** They only collect normal folders. Favorites and tabs reach the same folders in one click.
- **FTP, SFTP and WebDAV.** We would have to keep passwords, and there is no bin and no undo on a server. That breaks what we promise for every job.
- **Color tags.** Windows and Linux have no common place for them, so other apps would not see them, and they could get lost when another app moves the file.
- **Add-ons and scripts.** Every add-on [slows down the menu of Explorer][ms-blog], and foreign code in our program can take it down with it.
- **Pull, push and branches of Git.** Git programs do it with all their questions and errors. Signs on files are enough here (point 11).
- **A terminal inside the window.** The real terminal opens in this folder in two steps, with the user's own settings.
- **Editing the facts in music and pictures, converting pictures.** It changes what is in the file, and our undo only knows names and places.
- **Copy programs that hook into Explorer** ([39 votes in Files][files-top]). Our own copying has pause, check and undo. A foreign one would take them away.
- **Looking into RAR and 7z files.** Reading them needs a lot of foreign code that takes files from strangers. They open with the app for them, and Windows itself can extract them.
- **Themes and background pictures.** They change how it looks, not what it can do, and every one has to be checked for readable text.
- **Help with F1.** Explorer opens a web search there. The keys stand in the menus and in the tips of the buttons.
- **The line about files that did not work goes away by itself.** It covers a few files until somebody closes it. Gone by itself, a file that was not copied would be missed.
- **Hiding everything with F11.** F11 makes the window as large as the screen. The tabs stand where a title would be, so there is no title to hide, and pictures and films have a real full screen in the preview.
- **Its own choice of light or dark.** The window looks like the system does. Who wants a dark explorer wants the other windows dark too, and the system can do that.
- **A last column with the preview, as in Finder.** The preview beside the list shows the same, in every view and not only in columns.
- **The same keys on every system.** Ctrl+1 is the first tab on Windows and the first view on Linux and Mac, F3 is the search or the second folder: each as its own explorer has it.

## Not checked

- The others were not tried by hand. Their steps come from their pages or from habit.
- Which entries really show up in "More from Windows" for pictures, zips and discs.
- The most-voted bugs of Dolphin. The list of KDE that I got showed 0 votes for all of them.
- The full list of keys of Directory Opus and OneCommander. Both can be changed by the user.

[ms-keys]: https://support.microsoft.com/en-us/windows/keyboard-shortcuts-in-windows-dcc61a57-8ff0-cffe-9796-cb9706c75eec
[ms-fe]: https://support.microsoft.com/en-us/windows/experience/fileexplorer/file-explorer-in-windows
[ms-zip]: https://support.microsoft.com/en-us/windows/zip-and-unzip-files-8d28fa72-f2f9-712f-67df-f80cf89fd4e5
[ms-blog]: https://blogs.windows.com/windows-insider/2026/08/17/improving-file-explorer-context-menu-faster-simpler-and-more-customizable/
[ms-forgets]: https://techcommunity.microsoft.com/discussions/windows11/file-explorer-forgetting-your-favorite-folder-view/4556687
[onedrive]: https://support.microsoft.com/en-us/onedrive/what-do-the-onedrive-icons-mean
[phone]: https://support.microsoft.com/en-us/windows/experience/fileexplorer/setting-up-and-using-your-phone-in-file-explorer
[phone-user]: https://support.google.com/android/thread/461289034/how-do-you-copy-move-photos-from-a-nord-mobile-to-a-pc?hl=en
[iso]: https://www.howtogeek.com/827333/how-to-mount-an-iso-image-on-windows-11/
[wallpaper]: https://www.makeuseof.com/windows-11-change-desktop-wallpaper/
[rotate]: https://www.elevenforum.com/t/rotate-image-in-windows-11.20158/post-377391
[templates]: https://learn.microsoft.com/en-us/answers/questions/5941769/win-11-pro-folder-type-column-settings
[eleven-sort]: https://www.elevenforum.com/t/new-files-do-not-get-put-in-the-right-sorted-place-when-newly-added.7847
[neowin]: https://www.neowin.net/news/microsoft-removes-address-bar-drag-and-drop-from-the-new-file-explorer/
[thurrott]: https://www.thurrott.com/books/windows-11-field-guide/files/293020/file-explorer-23h2
[wc-tabs]: https://www.windowscentral.com/software-apps/windows-11/hidden-windows-11-file-explorer-feature-lets-you-drag-tabs-into-new-windows-but-only-if-youre-an-insider
[wl-tabs]: https://windowslatest.com/2024/12/09/windows-11-24h2-file-explorer-now-restore-tabs-on-restart-gets-other-new-features
[files-site]: https://files.community/
[files-src]: https://github.com/files-community/Files/tree/main/src/Files.App/Actions
[files-top]: https://github.com/files-community/Files/issues?q=is%3Aissue%20state%3Aopen%20sort%3Areactions-desc
[f1396]: https://github.com/files-community/Files/issues/1396
[f1033]: https://github.com/files-community/Files/issues/1033
[f8694]: https://github.com/files-community/Files/issues/8694
[opus]: https://www.gpsoft.com.au/
[opus-basic]: https://docs.dopus.com/doku.php?id=basic_concepts
[opus-status]: https://docs.dopus.com/doku.php?id=basic_concepts:the_lister:status_bar
[opus-slow]: https://docs.dopus.com/doku.php?id=%3Apreferences%3Apreferences_categories%3Amiscellaneous%3Aadvanced_options
[opus-undo]: https://docs.dopus.com/doku.php?id=file_operations%3Atracking_and_undoing_file_operations
[opus-replace]: https://docs.dopus.com/doku.php?id=basic_concepts%3Aexplorer_replacement
[opus-wine]: https://resource.dopus.com/t/win-e-shortcut-opens-windows-11-file-explorer-instead-of-directory-opus-13/59625
[oc]: https://www.onecommander.com/
[oc-notes]: https://onecommander.com/releasenotes.txt
[dol-keys]: https://docs.kde.org/stable_kf6/en/dolphin/dolphin/command-reference.html
[dol-conf]: https://docs.kde.org/stable_kf6/en/dolphin/dolphin/configuring-dolphin.html
[dol-view]: https://docs.kde.org/stable_kf6/en/dolphin/dolphin/dolphin-view.html
[dol-panels]: https://docs.kde.org/stable_kf6/en/dolphin/dolphin/panels.html
[mac-keys]: https://support.apple.com/en-us/102650
[mac-quick]: https://support.apple.com/guide/mac-help/perform-quick-actions-in-the-finder-on-mac-mchl97ff9142/mac
[mac-zip]: https://support.apple.com/guide/mac-help/zip-and-unzip-files-and-folders-on-mac-mchlp2528/mac
[mac-status]: https://support.apple.com/en-gb/guide/mac-help/mchlp1774/mac
[mac-spring]: https://support.apple.com/guide/mac-help/change-pointer-control-settings-accessibility-unac899/mac
[nautilus-bug]: https://news.ycombinator.com/item?id=36231691
