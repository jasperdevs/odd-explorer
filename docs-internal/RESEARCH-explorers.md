# File explorers: what exists, what they get wrong, what we should build first (2026-12-24)

How sure each claim is:

- No mark: a tool summary of the linked page itself.
- **[s]**: only a search summary of the linked page. Check it before using it in public.
- **[ours]**: our own judgement, no source.

Limits: no Reddit threads came up, and some forums (Eleven Forum, MacRumors, Slant) blocked reading. Nothing here was tried on a computer.

## The apps

| App | Price, license, systems | Praised | Complained about |
|---|---|---|---|
| **Windows File Explorer** | Part of Windows, closed | Everything opens in it. File dialogs of other apps stay Explorer's even when it is replaced ([manual text](https://github.com/Chaoses-Ib/DirectoryOpus/blob/main/Manual/basic_concepts/explorer_replacement.md)) | Hangs: network and disk checks ran on the window's own thread. Microsoft says about 80% of that is gone ([Windows Latest, Nov 2026](https://windowslatest.com/2026/11/29/loading-loading-loading-microsoft-reveals-why-windows-11s-file-explorer-kept-hanging-and-says-it-now-opens-substantially-faster)). Offline drives and shell extensions freeze the window ([HN](https://news.ycombinator.com/item?id=45395827)) |
| **Files** | Free from its site; paid in the Store as support, $8.99 [s] ([Windows Central](https://www.windowscentral.com/software-apps/files-v4-ultimate-file-explorer-replacement-windows-11)). MIT and MPL-2.0 ([GitHub](https://github.com/files-community/Files)). Windows | Looks, dual pane, columns, tags ([site](https://files.community/)) | Slow. 1 to 3 s to change folder or tab; one user removed it after a day ([#14939](https://github.com/files-community/Files/issues/14939)) |
| **Directory Opus 13** | Paid, closed, Windows x64. Prices were not readable. License is perpetual, updates need a subscription ([GPSoftware](https://www.gpsoft.com.au/)) | Does the most, very adjustable, good support ([AlternativeTo](https://alternativeto.net/software/directory-opus/about/)) | Price, upgrade fees, thumbnails limited to 256 px ([same](https://alternativeto.net/software/directory-opus/about/)) |
| **Total Commander 11.58** | 42 EUR plus VAT, 30 day trial, free updates so far ([order](https://www.ghisler.com/order.htm)). Closed. Windows ([site](https://www.ghisler.com/)) | Loyal users for 20 years [s] ([PCWorld](https://www.pcworld.com/article/2791631/a-new-pc-doesnt-feel-like-home-until-ive-installed-this-app.html)) | New users dislike the look [s] ([Softpedia](https://www.softpedia.com/reviews/windows/Total-Commander-13883.shtml)) |
| **OneCommander** | Free at home, Pro $30 once. Closed. Windows 10 and 11 ([site](https://www.onecommander.com/)) | Modern look, columns, free [s] ([WindowsForum](https://windowsforum.com/threads/onecommander-review-the-best-free-modern-file-manager-for-windows-in-2025.367773/)) | Narrow columns in deep trees, old overlay icons, USB eject trouble; some since fixed ([group](https://groups.google.com/g/onecommander/c/B1_mmfjM76A)). Archive extraction was removed ([notes](https://onecommander.com/releasenotes.txt)) |
| **File Pilot** (beta) | Free beta, then paid once ([pricing](https://filepilot.tech/pricing), no figures readable). Reviewers name $50 with a year of updates, $250 for life ([BGR](https://bgr.com/tech/this-windows-app-is-like-file-explorer-on-steroids)). Closed. Windows | Speed: everything feels instant, about 2 MB ([Lock](https://andrewlock.net/windows-explorer-replacement-filepilot-is-awesome)) | No undo yet ([roadmap](https://filepilot.tech/roadmap)). In the 2025 thread: price, no PDF or video preview, no `\\server` paths, CJK names as question marks, no screen reader support ([HN](https://news.ycombinator.com/item?id=43091466)) |
| **Finder** | Part of macOS, closed | Quick Look, column view [s] ([AppleVis](https://www.applevis.com/comment/188491), [Mac Sales](https://eshop.macsales.com/blog/43203-mac-101-customizing-finder-views-part-2/)) | Replacing a folder deletes the old one ([Gruber](https://daringfireball.net/2005/04/replace)). Tahoe broke column resizing, only partly fixed ([Tsai](https://mjtsai.com/blog/2026/01/15/tahoe-broke-resizing-finder-columns-view/)) |
| **ForkLift 4** | $19.95 with a year of updates ([store](https://binarynights.com/store)). Closed. macOS | Dual pane, servers, "New File" ([Mac Sales](https://eshop.macsales.com/blog/86687-forklift-4-does-it-fix-the-finder/)) | View settings per pane only; CPU spikes on an Intel Mac ([same](https://eshop.macsales.com/blog/86687-forklift-4-does-it-fix-the-finder/)). Manual refresh needed [s] ([MacRumors](https://forums.macrumors.com/threads/best-finder-alternatives-file-managers.2258057/page-43)) |
| **Path Finder 26** | $29.95 a year, or from $32.95 once with a year of updates ([pricing](https://cocoatech.io/pricing)). Closed. macOS 13+ | Handles many files, shows paths in results ([Setapp reviews](https://setapp.com/apps/path-finder/customer-reviews)) | Many reports of crashes and freezes in 2026, saved files not showing up ([same](https://setapp.com/apps/path-finder/customer-reviews)) |
| **Nautilus** (GNOME Files 51) | Free, GPL-3.0-or-later ([GNOME](https://apps.gnome.org/Nautilus/)). Linux | Called free of Explorer's lag ([HN](https://news.ycombinator.com/item?id=46011569)) | Typing starts a search and does not jump to the file. Open bug since 2018, 73 people affected ([Launchpad](https://bugs.launchpad.net/ubuntu/+source/nautilus/+bug/1767431)) |
| **Dolphin** | Free, GPL-2.0-or-later. Linux; Windows only as test builds ([KDE](https://apps.kde.org/dolphin/)) | Fast, split view, very adjustable ([HN](https://news.ycombinator.com/item?id=46011569), [KDE forum](https://discuss.kde.org/t/feedback-on-dolphin/41451)) | One view for all folders by default; confusing paths behind links ([KDE forum](https://discuss.kde.org/t/feedback-on-dolphin/41451)). Freezes on slow network storage [s] ([AlternativeTo](https://alternativeto.net/software/dolphin/about/)) |

### New or newly active

- **Ferail** is the closest to us. MIT or Apache-2.0. macOS is the main version, Windows and Linux are ports. It says rename, move, copy and trash can all be undone. Search on a Mac uses Spotlight ([GitHub](https://github.com/jonx/Ferail)).
- **Sigma File Manager**: GPL-3.0-or-later ([license](https://raw.githubusercontent.com/aleksey-hoffman/sigma-file-manager/main/LICENSE.md)). All three systems, tabs, split view. It claims about 2 s for a search over an indexed 1 TB drive ([GitHub](https://github.com/aleksey-hoffman/sigma-file-manager)).
- **Double Commander 1.2** (July 2026): free, dual pane, new checksum dialog ([AlternativeTo](https://alternativeto.net/news/2026/7/double-commander-1-2-brings-support-for-high-dpi-cloud-providers-jpeg-xl-gtk-3-and-more/)).
- **Cmdr**: macOS only for now, source available, free for personal use, $59 for work ([GitHub](https://github.com/vdavid/cmdr)).
- **Windows itself**: a faster right-click menu that people can change came as an optional update in October 2026, rolled out slowly [s] ([gHacks](https://www.ghacks.net/2026/10/29/microsoft-releases-kb5127936-for-windows-11-with-a-faster-customizable-context-menu/), [Microsoft](https://blogs.windows.com/windows-insider/2026/08/17/improving-file-explorer-context-menu-faster-simpler-and-more-customizable/)). "Explorer is slow" is a weaker argument each month.

## 1. What every good one must have

1. **A window that never waits for a disk or network.** This was the root of Explorer's hangs ([source](https://windowslatest.com/2026/11/29/loading-loading-loading-microsoft-reveals-why-windows-11s-file-explorer-kept-hanging-and-says-it-now-opens-substantially-faster)).
2. **Tabs that come back,** and a second pane. Most rivals have both (table below).
3. **The keys people already know** on their own system (table below).
4. **Undo for every file action,** with redo.
5. **Live folders.** New files appear at once, in the right place. Files has an open bug for network folders ([#5869](https://github.com/files-community/Files/issues/5869)).
6. **Quick preview** with the space bar, including PDF and video.
7. **Rename many at once,** with a preview and undo, as GNOME does ([help](https://help.gnome.org/gnome-help/files-rename-multiple.html)).
8. **The system's own right-click entries,** loaded late so they cannot block ours [ours].
9. **Network shares, drives with names, eject, Trash, cloud folders** [ours].
10. **A folder tree.** A tree view is the most wanted open request in Files, as a layout for the list. HN commenters want one in the sidebar ([HN](https://news.ycombinator.com/item?id=43091466)) ([list](https://github.com/files-community/Files/issues?q=is%3Aissue%20state%3Aopen%20sort%3Areactions-desc)).

## 2. What they get wrong

- **Speed.** See Explorer and Files above. A nice window does not save a slow app.
- **Search.** The second most wanted open request in Files is search through Everything ([list](https://github.com/files-community/Files/issues?q=is%3Aissue%20state%3Aopen%20sort%3Areactions-desc)). Its makers now want an index of their own ([#5845](https://github.com/files-community/Files/issues/5845)). File Pilot plans one only after 1.0 ([roadmap](https://filepilot.tech/roadmap)). This is our best opening.
- **Copying stops at the first problem.** Finder's error -36 halts the whole copy ([SLR Lounge](https://slrlounge.com/error-code-36-on-a-mac-what-causes-it-and-how-to-fix-it/)).
- **Silent skipping.** Microsoft documents copies with long paths that stop with no message. That page covers Windows 7 to 8.1, so do not claim it for Windows 11 ([KB2891362](https://support.microsoft.com/kb/2891362)). One author saw Finder finish with files missing and say nothing ([2017 report](https://macperformanceguide.com/blog/2017/20171218_1912-Finder-copy-data-loss-bug.html)).
- **No check after copying.** Directory Opus says no on purpose: disks check themselves, and reading back often only reads the cache ([FAQ](https://resource.dopus.com/t/can-opus-verify-file-copies/41032)). Total Commander has a check that goes around the cache, but it is slow [s] ([forum](https://www.ghisler.ch/board/viewtopic.php?t=37825)). Ours must go around the cache too, or the claim is empty.
- **Undo has holes.** In Explorer, undoing a move does not bring back the file it replaced ([Microsoft Q&A](https://learn.microsoft.com/en-us/answers/a/7075885)). Undoing a copy deletes the copy, with your edits in it ([Gigazine](http://gigazine.net/gsc_news/en/20230515-undo-copy)). One answer says the history is gone after a restart ([Microsoft Q&A](https://learn.microsoft.com/en-us/answers/a/5446427)).
- **View settings are forgotten.** People report Explorer resetting a folder's view. A reply blames a limit of 5,000 remembered folders, which is not confirmed ([Microsoft forum](https://techcommunity.microsoft.com/discussions/windows11/file-explorer-forgetting-your-favorite-folder-view/4556687)). Dolphin shares one view between all folders unless you change it ([handbook](https://docs.kde.org/trunk_kf6/en/dolphin/dolphin/view-properties.html)).
- **Replace or merge.** On a Mac, "Replace" on a folder removes what was only in the old one. Apple offers Merge only while holding Option, and not when both folders hold different versions of the same file ([Apple](https://support.apple.com/guide/mac-help/merge-folders-with-the-same-name-mh26885/mac)). Always offer merge, and send replaced files to the Trash.
- **Lost tabs.** Explorer brings tabs back only with a setting turned on ([Windows Latest](https://windowslatest.com/2024/12/09/windows-11-24h2-file-explorer-now-restore-tabs-on-restart-gets-other-new-features)). A helper app that reopens closed tabs has 3,100 stars ([GitHub](https://github.com/w4po/ExplorerTabUtility)).
- **The short right-click menu.** Common entries sit one click deeper, for example zip and copy as path ([HN](https://news.ycombinator.com/item?id=46011569)). Menus that load late move under the pointer and cause wrong clicks ([Windows Latest](https://windowslatest.com/2026/11/29/loading-loading-loading-microsoft-reveals-why-windows-11s-file-explorer-kept-hanging-and-says-it-now-opens-substantially-faster)).
- **Keyboard.** GNOME took away jump-to-name. In Explorer the first down arrow lands on the second file ([HN](https://news.ycombinator.com/item?id=36231691)).

## 3. Switching, and going back

**What makes someone switch**

1. Folders and search that answer at once. It is the main praise for File Pilot and the main reason people leave Files.
2. Copies that carry on, check themselves, and list what failed [ours].
3. Undo that also brings back replaced files [ours].
4. Free and open. File Pilot's price is a repeated complaint ([HN](https://news.ycombinator.com/item?id=43091466)).
5. The same app on all three systems. File Pilot users ask for Mac and Linux ([HN](https://news.ycombinator.com/item?id=43091466)).

**What makes them go back after a week**

We found few people who describe this directly. Linked points are real complaints. The [ours] points are details to test by hand.

*Keyboard and names*
- Typing letters must **jump to the file**. Search needs its own key. Try "re" then a pause then "p" [ours].
- F2 selects **only the name**, not the extension, as GNOME does ([help](https://help.gnome.org/gnome-help/files-rename.html)). For a folder "v1.2", select it all [ours].
- While renaming, Tab goes to the next file [ours]. Sync must never interrupt the typing. Microsoft had to fix that ([blog](https://blogs.windows.com/windows-insider/2026/08/17/improving-file-explorer-context-menu-faster-simpler-and-more-customizable/)).
- Ctrl+Shift+N makes the folder, selects it and starts renaming [ours].
- On a Mac, Enter renames and Cmd+Down opens. On Windows and Linux, Enter opens (table below).
- The Menu key and Shift+F10 work everywhere, also in the filter. File Pilot missed that ([HN](https://news.ycombinator.com/item?id=43091466)).

*Moving around*
- Back returns to the **same scroll place and selection**. Up selects the folder you came from. Opus users asked for this ([forum](https://resource.dopus.com/t/how-to-remember-scroll-positions-and-file-selections/1297)).
- Breadcrumbs: click a part to go there, click the empty space to type. Take paths with quotation marks and doubled backslashes, which Explorer only learned in 2026 ([blog](https://blogs.windows.com/windows-insider/2026/08/17/improving-file-explorer-context-menu-faster-simpler-and-more-customizable/)). Also `~`, `%APPDATA%` and `\\server\share` [ours].
- Typing `cmd` in the address bar opens a terminal there. People missed it in File Pilot ([HN](https://news.ycombinator.com/item?id=43091466)).
- Middle click opens a folder in a new tab. Ctrl+Shift+T brings a closed tab back. The mouse's back button works [ours].
- A folder opened from another app becomes a tab, not a new window. A reviewer noted this in both Explorer and File Pilot ([Lock](https://andrewlock.net/windows-explorer-replacement-filepilot-is-awesome)).

*Dragging*
- **Drag onto breadcrumbs.** Microsoft removed it in 2023 and had to bring it back [s] ([Neowin](https://www.neowin.net/news/microsoft-removes-address-bar-drag-and-drop-from-the-new-file-explorer/)).
- **Folders open when you hover while dragging,** also on tabs and the sidebar. Dolphin has it as a setting ([handbook](https://docs.kde.org/trunk_kf6/en/dolphin/dolphin/configuring-dolphin.html)).
- Dragging with the right button asks: copy, move or link. It is among the most wanted in Files ([#1396](https://github.com/files-community/Files/issues/1396)).
- Dragging to and from other apps must work, including mail programs. OneCommander had to fix Outlook ([notes](https://onecommander.com/releasenotes.txt)).

*What the list shows*
- New files go to their sorted place, not the end [s] ([Eleven Forum](https://www.elevenforum.com/t/new-files-do-not-get-put-in-the-right-sorted-place-when-newly-added.7847)). Do not move the list while someone is clicking [ours].
- Thumbnails for video, PDF, WebP, SVG and HEIC, and larger than Windows allows ([HN](https://news.ycombinator.com/item?id=43091466)).
- Long names wrap in the grid. File Pilot and Files both get asked ([HN](https://news.ycombinator.com/item?id=43091466), [#1033](https://github.com/files-community/Files/issues/1033)).
- Groups by date: today, last week ([Lock](https://andrewlock.net/windows-explorer-replacement-filepilot-is-awesome)). File 2 sorts before file 10 [ours].
- Folders first, with a switch. Windows users miss it on a Mac ([list](https://gist.github.com/flyinghyrax/0caf0438262fb8b903d6)).
- Names in every script, and screen reader support ([HN](https://news.ycombinator.com/item?id=43091466)).
- Column widths are remembered. Files does not keep them in its columns view ([#6534](https://github.com/files-community/Files/issues/6534)).

*The system around it*
- Shell extensions: 7-Zip, Git, cloud status icons. They must not freeze us.
- Zip opens like a folder, and dragging out of it works. Files made this up to 100 times faster in 4.4.2 [s] ([blog](https://files.community/blog)).
- `\\server\share`, passwords for shares, and an offline drive that does not hold up the window ([Microsoft forum](https://techcommunity.microsoft.com/discussions/windows11/file-explorer-in-windows-11-opens-slowly-especially-on-computers-with-network-dr/4528805)).
- Drives show name, letter, free space and Eject. We must let go of a stick so it can be ejected ([OneCommander group](https://groups.google.com/g/onecommander/c/B1_mmfjM76A)).
- Previews of downloads keep working safely. Explorer has blocked them since October 2025 [s] ([Microsoft](https://support.microsoft.com/help/5070960)).
- Windows return after a restart: same tabs, size and screen [ours].
- **Being the default.** Many rivals need a registry change, and removing one badly can leave folders that do not open [s] ([Yahoo Tech](https://tech.yahoo.com/articles/why-change-default-file-explorer-191514633.html)). Make it one switch, and undo it when we are uninstalled. File dialogs stay the system's own.

## Default keyboard shortcuts

Sources: [Microsoft](https://support.microsoft.com/en-us/windows/keyboard-shortcuts-in-windows-dcc61a57-8ff0-cffe-9796-cb9706c75eec), [Apple](https://support.apple.com/en-us/102650), and Nautilus's own code ([window](https://raw.githubusercontent.com/GNOME/nautilus/main/src/nautilus-window.c), [slot](https://raw.githubusercontent.com/GNOME/nautilus/main/src/nautilus-window-slot.c), [files view](https://raw.githubusercontent.com/GNOME/nautilus/main/src/nautilus-files-view.c), [toolbar](https://raw.githubusercontent.com/GNOME/nautilus/main/src/nautilus-toolbar.c), [app](https://raw.githubusercontent.com/GNOME/nautilus/main/src/nautilus-application.c)). ° = common knowledge or another source, not seen on those pages. Try it before relying on it.

| Action | Windows Explorer | Finder | Nautilus |
|---|---|---|---|
| Open | Enter° | Cmd+Down, Cmd+O° | Enter, Ctrl+O |
| Open in new tab / window | Ctrl+Enter° / not found | Cmd+double-click ([with a setting](https://support.apple.com/guide/mac-help/mchlp2803/mac)) / not found | Ctrl+Enter / Shift+Enter |
| Up | Alt+Up | Cmd+Up | Alt+Up |
| Back | Alt+Left, Backspace | Cmd+[ | Alt+Left |
| Forward | Alt+Right | Cmd+] | Alt+Right |
| New tab | Ctrl+T | Cmd+T° | Ctrl+T |
| Close tab | Ctrl+W | Cmd+W° | Ctrl+W |
| Reopen closed tab | none found | none found | Ctrl+Shift+T |
| Switch tab | Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1 to 9 | Ctrl+Tab, Ctrl+Shift+Tab ([tabs in general](https://support.apple.com/guide/mac-help/use-tabs-in-windows-mchla4695cce/mac)) | Alt+1 to 9, Ctrl+PageUp/PageDown° |
| New window | Ctrl+N (Win+E opens Explorer) | Cmd+N | Ctrl+N |
| Rename | F2 | Return ([Apple](https://support.apple.com/guide/mac-help/rename-files-folders-and-disks-on-mac-mchlp1144/mac)) | F2 |
| Delete (to Bin or Trash) | Delete, Ctrl+D | Cmd+Delete | Delete |
| Delete forever | Shift+Delete | Option+Cmd+Delete [s] ([OSXDaily](https://osxdaily.com/2015/11/23/delete-files-immediately-bypass-trash-mac-os-x/)) | Shift+Delete |
| New folder | Ctrl+Shift+N | Shift+Cmd+N | Ctrl+Shift+N |
| Copy / cut / paste | Ctrl+C / X / V | Cmd+C / no cut for files° / Cmd+V | Ctrl+C / X / V |
| Move here | Ctrl+X, then Ctrl+V | Cmd+C, then Option+Cmd+V | Ctrl+X, then Ctrl+V |
| Select all | Ctrl+A | Cmd+A° | Ctrl+A |
| Address bar | Alt+D, Ctrl+L, F4 | Shift+Cmd+G (Go to Folder) | Ctrl+L, `/`, `~` |
| Search | Ctrl+E, Ctrl+F, F3 | Cmd+F | Ctrl+F, everywhere: Ctrl+Shift+F |
| Properties / Get Info | Alt+Enter | Cmd+I | Alt+Enter, Ctrl+I |
| Quick preview | Alt+P (preview pane) | Space°, Cmd+Y | Space |
| Show hidden files | none found | Shift+Cmd+. ([MacRumors](https://www.macrumors.com/how-to/show-hidden-files-on-a-mac/)) | Ctrl+H |
| View modes | Ctrl+Shift+1 to 9 | Cmd+1 to 4 | Ctrl+1 list, Ctrl+2 grid |
| Refresh | F5, Ctrl+R | none found | F5, Ctrl+R |
| Undo / redo | Ctrl+Z / Ctrl+Y | Cmd+Z / Shift+Cmd+Z | Ctrl+Z / Ctrl+Shift+Z |

Watch out: Ctrl+D deletes in Explorer, bookmarks in Nautilus, and Cmd+D duplicates in Finder. Follow each system.

## Facts for a public comparison

Links go to the app's own site, documents, forum or code. "not found" means we did not see it stated, not that it is missing. Look again on the day we publish.

| App | Price | Systems | Tabs | Dual pane | Open source | Search approach | Undo | Check after copy | Batch rename |
|---|---|---|---|---|---|---|---|---|---|
| Windows Explorer | with Windows | Windows | [yes](https://support.microsoft.com/en-us/windows/keyboard-shortcuts-in-windows-dcc61a57-8ff0-cffe-9796-cb9706c75eec) | not found | no | [PC and cloud, from Home](https://support.microsoft.com/en-us/windows/experience/fileexplorer/file-explorer-in-windows) | [Ctrl+Z](https://support.microsoft.com/en-us/windows/keyboard-shortcuts-in-windows-dcc61a57-8ff0-cffe-9796-cb9706c75eec) | not found | not found |
| Files | not found on its site | [Windows](https://files.community/) | [yes](https://files.community/blog/posts/v4-2-0) [s] | [yes](https://files.community/) | [yes](https://github.com/files-community/Files) | [Windows Search index](https://files.community/blog/posts/v4-0-0) | [last file action](https://raw.githubusercontent.com/files-community/Files/main/src/Files.App/Strings/en-US/Resources.resw) | not found | [yes](https://raw.githubusercontent.com/files-community/Files/main/src/Files.App/Actions/FileSystem/RenameAction.cs) |
| Directory Opus | not found | [Windows x64](https://www.gpsoft.com.au/) | [yes](https://www.gpsoft.com.au/) | [yes](https://www.gpsoft.com.au/) | no | [own, Windows Search, Everything](https://www.gpsoft.com.au/) | [yes, with a log](https://docs.dopus.com/doku.php?id=file_operations%3Atracking_and_undoing_file_operations) | [no](https://resource.dopus.com/t/can-opus-verify-file-copies/41032) | [yes](https://www.gpsoft.com.au/) |
| Total Commander | [42 EUR + VAT](https://www.ghisler.com/order.htm) | [Windows](https://www.ghisler.com/) | [yes](https://www.ghisler.com/) | [yes](https://www.ghisler.com/) | no | [own, or Everything](https://www.ghisler.com/history1100.txt) [s] | not found | [optional](https://www.ghisler.ch/board/viewtopic.php?t=37825) [s] | [yes](https://www.ghisler.com/featurel.htm) |
| OneCommander | [free at home, Pro $30](https://www.onecommander.com/) | [Windows 10, 11](https://www.onecommander.com/) | [yes](https://www.onecommander.com/) | [yes](https://www.onecommander.com/) | no | not found | [some actions](https://onecommander.com/releasenotes.txt) [s] | not found | [yes](https://www.onecommander.com/) |
| File Pilot | [free beta, then paid](https://filepilot.tech/pricing) | [Windows 7 to 11](https://filepilot.tech/) | [yes](https://filepilot.tech/) | [any layout](https://filepilot.tech/) | [no](https://filepilot.tech/pricing) | [reads folders live, fuzzy](https://filepilot.tech/); [index planned](https://filepilot.tech/roadmap) | [planned](https://filepilot.tech/roadmap) | not found | [yes](https://filepilot.tech/) |
| Finder | with macOS | macOS | [yes](https://support.apple.com/guide/mac-help/mchlp2803/mac) | not found | no | [Spotlight](https://support.apple.com/en-us/102650) | [Cmd+Z](https://support.apple.com/en-us/102650) | not found | [yes](https://support.apple.com/guide/mac-help/rename-files-folders-and-disks-on-mac-mchlp1144/mac) |
| ForkLift | [from $19.95](https://binarynights.com/store) | [macOS 14.6+](https://binarynights.com/) | [yes](https://binarynights.com/) | [yes](https://binarynights.com/) | no | [own scan, or Spotlight](https://binarynights.com/manual) | not found | not found | [yes](https://binarynights.com/manual) |
| Path Finder | [$29.95 a year, or from $32.95 once](https://cocoatech.io/pricing) | [macOS 13+](https://cocoatech.io/) | [yes](https://cocoatech.io/features/) | [yes](https://cocoatech.io/features/) | no | [name and other rules](https://cocoatech.io/) | ["almost any" action](https://docs.cocoatech.com/?docs=getting-started) [s] | not found | [yes](https://cocoatech.io/features/) |
| Nautilus | free | Linux | [yes](https://raw.githubusercontent.com/GNOME/nautilus/main/src/nautilus-window.c) | not found | [yes](https://apps.gnome.org/Nautilus/) | [names, full text if chosen](https://help.gnome.org/gnome-help/files-search.html) | [yes](https://raw.githubusercontent.com/GNOME/nautilus/main/src/nautilus-window.c) | not found | [yes](https://help.gnome.org/gnome-help/files-rename-multiple.html) |
| Dolphin | free | [Linux, Windows test builds](https://apps.kde.org/dolphin/) | [yes](https://apps.kde.org/dolphin/) | [yes](https://apps.kde.org/dolphin/) | [yes](https://apps.kde.org/dolphin/) | [live, or KDE's index](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/quick-tips.html) | [yes](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/quick-tips.html) | not found | [yes](https://docs.kde.org/stable_kf6/en/dolphin/dolphin/quick-tips.html) |
| Ferail | free | [macOS, Windows, Linux](https://github.com/jonx/Ferail) | [yes](https://github.com/jonx/Ferail) | [yes](https://github.com/jonx/Ferail) | [yes](https://github.com/jonx/Ferail) | [Spotlight on a Mac](https://github.com/jonx/Ferail) | [yes](https://github.com/jonx/Ferail) | not found | [yes](https://github.com/jonx/Ferail) |
| Sigma | free | [Windows, Linux, macOS](https://github.com/aleksey-hoffman/sigma-file-manager) | [yes](https://github.com/aleksey-hoffman/sigma-file-manager) | [yes](https://github.com/aleksey-hoffman/sigma-file-manager) | [yes](https://raw.githubusercontent.com/aleksey-hoffman/sigma-file-manager/main/LICENSE.md) | [own index, forgives typos](https://github.com/aleksey-hoffman/sigma-file-manager) | [move, rename, some trash](https://github.com/aleksey-hoffman/sigma-file-manager) | not found | not found |

Two claims to avoid: "the only free explorer for all three systems" (Ferail, Sigma and Double Commander exist) and "nobody checks copies" (Total Commander can).
