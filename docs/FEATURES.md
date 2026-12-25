# Everything the window does, as a command

[COMMANDS.md](COMMANDS.md) explains each command. A test reads these tables: it fails when a button, an entry of a menu or a
setting of the window is not here, and when a command here does not exist.

## Search

| In the window | Command |
|---|---|
| `Search files`: typing words, `ext:pdf`, `date:week`, `-draft`, and quotes | `search WORDS`. The same words mean the same |
| Everything, Folders, Documents, Pictures, and the other kinds | `search --kind picture` |
| `Inside files` | `search WORDS --inside`, with the words around it by `--excerpts` |
| When it was changed, and how large it is | `search --changed week`, `--changed-after DATE`, `--larger 10MB`, `--smaller SIZE` |
| `Everywhere`, `Search only in this folder`, `Choose a folder` | `search --in FOLDER`. Works for a stick or a network drive too |
| `Best match` and the other orders | `search --sort best`, `name`, `folder`, `size`, `date`, with `--reverse` |
| The number of results | `search --count` |
| Names that are only similar | on by itself. `search --exact` turns it off |
| `Open`, `Shows it in its folder`, `Show in folder`, `Show in its folder` | `open FILE`, `open FILE --show` |
| Files that were opened last | `recent` |
| `Clear` | not needed: each search starts empty |

## Folders and tabs

| In the window | Command |
|---|---|
| A folder with its files, `Details`, `List`, `Grid`, `Columns` | `list FOLDER`, `list FOLDER --details`. The forms themselves are only a look |
| `Sort`, `Sort by`, `Reverse order` | `list --sort size --reverse` |
| `Group by`, `Together` | `list --json` has the kind, the date, and the size, so a script can group by them |
| `Open OddExplorer`, `New window` | `open`, `open FOLDER --new-window` |
| `Open in a new window` | `open FOLDER --new-window` |
| `Type an address` | every command takes a path, also `~` and `.` |
| `New tab`, `Open in a new tab` | `open FOLDER` opens a tab in the window that is there |
| `Close tab`, `Close the other tabs`, `Open a closed tab again`, `Duplicate tab`, `Move to a new window`, `All tabs`, `Close this side`, `Open beside`, `Side by side` | not here: they only arrange the window |
| `Back`, `Forward`, `Up`, `Refresh`, `View`, `More` | not needed: each command reads the folder anew, and starts in the one you name |
| `Select all`, `Invert selection` | `*` takes all. `search -word` finds what does not have a word |
| `Computer`, `Drives`, `Folders`, `Cloud`, `Network` | `places`, `places --kind drive` |
| Phones and cameras on a cable, under the drives. On Windows and Linux: a Mac gives no files of them | `places --kind phone`, `phone "Pixel 7"` |
| `Eject`, `Disconnect` | `eject DRIVE` |
| The folders under a place, `Show the open folder` | `list FOLDER` has them. The tree itself is only a look |
| The columns `Date taken`, `Length`, `Pixels`, `Artist`, `Title`, `Folder` | `facts FILE`, for all files at once `facts *.mp3 --json` |
| `Fit this column`, `Fit all columns` | not needed: a terminal has no columns that are too narrow |
| `Filter this folder`, `Show all files again` | `list FOLDER` with `*word*` behind it, as every terminal does |
| `Close all groups`, `Open all groups` | not here: they only change the look |
| `Recent files` on the first page | `recent` |
| `Open file location`, `Show the original` | `facts FILE` says where a link leads |
| `Connect a network drive` | not here: Windows asks for the name and the password in a window of its own. In a terminal it is `net use` |
| `Add to favorites`, `Remove from favorites`, `Move up`, `Move down` | `favorites add FOLDER`, `favorites remove FOLDER`, `favorites add FOLDER --at 1` |
| `Preview`, `Quick preview`, `Full screen` | `facts FILE` has what stands beside the picture, and `text FILE` the words. The picture itself needs a window |
| `Next page`, `Page before`, `Play or pause`, `Sound` | not here: reading, looking, and listening need a window. `open FILE` does it with the app for it |
| `Properties`, `Get Info` | `facts FILE` |
| On Linux, in `Properties`: `Where`, `Size`, `Changed`, `Created`, `Leads to`, `Properties of the original` | `facts FILE`, and `sizes FOLDER` for a folder |
| On Linux, in `Properties`: `Last opened`, `Opens with` | not needed: `ls -lu` and `xdg-mime query default` say it in every terminal |
| On Linux, in `Properties`: the permissions of `Owner`, `Group`, `Others`, `Can be run as a program`, `Use for everything inside` | not needed: `chmod` is there in every terminal, and `ls -l` shows them |
| `Open with`, `Choose another app` | `open FILE --with APP` |
| `Run as administrator` | not here: Windows has to ask on the screen. A terminal that runs as administrator does the same |
| `Open in the terminal` | not needed: you are in it |
| `More from Windows`, `More from other apps` | not here: other apps put these into menus, and they open windows |

## Files

| In the window | Command |
|---|---|
| `Copy`, then `Paste`, `Copy here`, `Copy to the other side` | `copy FILE -o FOLDER` |
| `Cut`, then `Paste`, `Move here`, `Move to the other side` | `move FILE -o FOLDER` |
| `Paste into this folder` | `copy FILE -o FOLDER` |
| `Paste`, after a picture, text or an address was copied | not needed: a command writes its text into a file with `>` |
| Letting go a mail, an attachment, or a picture or address from a browser | not here: only the other app has it, and gives it to a window |
| `Paste as links`, `Link here` | `link FILE -o FOLDER` |
| `Duplicate` | `duplicate FILE` |
| `Copy path` | every command writes full paths. `list` and `search` give them to the next command |
| `New folder`, `New text file`, `Text file` | `new-folder PATH`, `new-file PATH` |
| `New`, with the kinds of files that the apps of this computer can begin, or the templates of a Linux desktop | `new-file PATH --template` |
| `Compress to a ZIP file` | `zip FILE`, `zip FILE -o NAME.zip` |
| `Extract all` | `extract NAME.zip`, `extract NAME.zip -o FOLDER` |
| Looking into a ZIP file like into a folder, and copying out of it | `extract NAME.zip --list` |
| Copying from a phone or camera, with `Copy` and `Paste` or by dragging. Nothing on it is changed | `phone "Pixel 7/Internal storage/DCIM" -o FOLDER` |
| Letting go files over a ZIP file: they are added | `zip FILE -o NAME.zip --add` |
| Letting go files over a program | `open FILE --with APP` |
| `Rotate left`, `Rotate right`: JPEG and PNG, without losing anything | `rotate FILE --left`, `rotate FILE` |
| `Set as background` | `background FILE` |
| `Print`, for kinds of files that an app here prints | `print FILE` |
| The signs of OneDrive, iCloud and others: `Only online`, `Not synced yet`, `Always on this computer` | `facts FILE` |
| `Always keep on this computer` on Windows, `Download now` on a Mac | `keep-here FILE`, `keep-here FILE --off` |
| `Free up space`: the content stays in the cloud | `free-up FILE` |
| One or two pictures on the icon of a large folder | not needed: a look |
| `Share`, on Windows and a Mac | not here: the system shows it over a window |
| `New folder with these` | `new-folder PATH`, then `move FILE -o PATH` |
| `Rename` | `rename FILE NAME` |
| `Rename them all`: `New name`, with a number behind it for each | `rename-many FILE --front Holiday --number --drop-name`, with `--digits 2` for more than nine |
| `More ways to rename`: `Find`, `Replace with`, `Regular expression`, `Match case` | `rename-many FILE --find TEXT --replace TEXT`, `--regex`, `--match-case` |
| `Text in front`, `Text at the end`, `Capitals`, `Leave the old name out` | `rename-many FILE --front TEXT --end TEXT --capitals words --drop-name` |
| `Number them`, `Start at`, `Digits` | `rename-many FILE --number --start 1 --digits 3` |
| `Put the date in front` | `rename-many FILE --date` |
| The list of the new names, before anything happens | `rename-many FILE --dry-run` |
| `Delete`, `Delete forever`, and Shift+Delete | `delete FILE`, `delete FILE --forever` |
| `Replace`, `Skip`, `Keep both`, `Merge`, `Only newer` | `copy --if-exists replace`, `skip`, `keep-both`, `newer`. `--yes` replaces, and puts folders together. A file, a folder, and a link to a folder never replace each other |
| `Download`, for a file that is only online | `copy --yes` |
| `Leave it there`, when a drive has no Recycle Bin | what `delete` does. Only `delete --forever` deletes it for good |
| `Pause`, `Go on` | not here: Ctrl+C stops, and `unfinished go-on` does the rest |
| `Cancel`, `Close` | Ctrl+C. Nothing half made stays |
| `Try these again` | the same command again |
| `Undo`, `Redo` | `undo`, `redo`. The window and the commands share one list |
| What was cut off: `Go on`, `Delete the rest`, `Undo it`, `Leave it`, and copies that may not be complete after a power cut | `unfinished go-on`, `unfinished undo`, `unfinished leave` |
| The page of the Recycle Bin or Trash | `trash`, `trash TEXT` |
| `Put back` | `put-back FILE` |
| `Empty`, `Empty the Recycle Bin`, `Empty the Trash` | `empty-trash`, `empty-trash FILE` |
| `Copy as command` | not needed: it is one |

## Room on the drive

| In the window | Command |
|---|---|
| `Large files` | `largest`, `largest FOLDER --limit 20`. The command deletes nothing, so it also lists those of the system, which the window leaves out |
| Large folders. Of folders in each other with nearly the same size, only the innermost | `largest --folders`, `sizes FOLDER` |
| `What takes up space`, in the menu of a folder | `largest FOLDER`, `sizes FOLDER` |
| `Look everywhere`, for a folder that is not in the list of files | the same without a folder: `largest`, `duplicates` |
| `Sizes of folders` | `list --sizes`. In the window: `settings folder-sizes on` |
| `Duplicates`, `Look for duplicates`. Without the folders of the system and of the apps | `duplicates FOLDER`, `duplicates --delete --keep oldest`. It leaves out the same ones |
| `Check copies` | `copy --check on`, `compare FILE COPY`. Always: `settings check-copies on` |

## Settings

| In the window | Command |
|---|---|
| `Settings` | `settings`, `open --settings` |
| `Start with the computer` | `settings start-with-computer on` |
| `Language` | `settings language CODE` |
| `Light or dark` | not needed: always as the rest of the computer |
| `Size` | `settings size 120` |
| `Animations` | `settings animations off` |
| `Shortcut` | `settings shortcut Win+Shift+F` |
| `Enter`: `Opens it`, `Shows it in its folder` | `settings enter show` |
| `Preview` beside the results, `Preview` beside a folder | `settings preview off`, `settings preview-pane on` |
| `Keep the last search` | `settings keep-last-search on` |
| `Stay open` | `settings stay-open on` |
| `Learn what you open` | `settings learn off` |
| `What it has learned`, `Forget` | `recent --forget` |
| `Hidden files` | `list --hidden`, `settings hidden-files on` |
| `Small rows` | `settings small-rows on` |
| `Check boxes` | `settings check-boxes on` |
| `Open with one click` | `settings one-click on` |
| `Go up with a double click` | `settings up-with-double-click on` |
| `File extensions` | `settings extensions off` |
| `Folders first` | `settings folders-first off` |
| `Sidebar` | `settings sidebar off` |
| `The tree follows the open folder` | `settings tree-follows on` |
| `Use this view for all folders` | `settings view grid`, `settings sort size`, `settings descending on`, `settings group kind`, `settings picture-size 144`, `settings columns modified,size` |
| `Views of single folders` | `settings --forget-views` |
| `Open the tabs of last time` | `settings open-last-tabs off` |
| `Ask before deleting` | `settings ask-before-deleting on` |
| `Open folders of other apps` | `settings open-folders-here on` |
| `Files and folders`, `Look again` | `index`, `index build` |
| `Add a folder`, and all drives | `folders`, `folders add FOLDER`, `folders remove FOLDER` |
| `Leave out a folder` | `left-out add FOLDER` |
| `Search inside files`, `Browse` | `inside-files add FOLDER` |
| `Words in pictures` | `settings words-in-pictures on`. The app reads them while it is open, `index build` does not |
| `Back up settings`, `Export` | `settings --export FILE` |
| `Restore settings`, `Import` | `settings --import FILE` |
| `Reset settings`, `Reset` | `settings --reset` |
| `Look for updates`, `Update` | `settings look-for-updates off`, `update`, `update --check` |
| `Tell what's new`, `What's new` | `settings tell-whats-new off`, `news` |
| `Write a log`, `Folder with the log`, `The list of your files` | `settings log on`, `about` |
| `Use in the terminal` | `settings terminal on` |
| `Website`, `GitHub`, `Discord`, `Ko-fi`, `PayPal` | `about` |
| `Uninstall OddExplorer` | not here: the command would have to remove itself while it runs. The settings of the system do it as well |
| `Leave this PC`, `Leave`, in a portable copy | `settings start-with-computer off`, `settings open-folders-here off`, `settings terminal off` |
| `Quit` | `quit` |
| The questions of the first start | not needed: `folders add FOLDER` and `index build` work without them |
