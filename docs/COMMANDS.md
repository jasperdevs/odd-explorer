# Commands

Made from the commands themselves. Don't edit it by hand.

`oddexplorer` finds, copies, renames, and deletes files, and looks after them.

| Command | |
|---|---|
| [`search`](#search) | Finds files and folders by name, or by what is written in them. Best first. |
| [`list`](#list) | Lists what is in a folder. |
| [`recent`](#recent) | Lists the files that were opened from OddExplorer last. |
| [`copy`](#copy) | Copies files and folders into a folder. |
| [`move`](#move) | Moves files and folders into a folder. |
| [`duplicate`](#duplicate) | Makes a copy beside each file, with a number behind the name. |
| [`rename`](#rename) | Gives one file or folder another name. |
| [`rename-many`](#rename-many) | Renames many files by a rule. With a name that doesn't work, none is renamed. |
| [`new-folder`](#new-folder) | Makes new folders. |
| [`new-file`](#new-file) | Makes new files, empty or with what comes through a pipe. |
| [`link`](#link) | Makes a link to each file in a folder. On Windows it is a shortcut. |
| [`delete`](#delete) | Deletes files and folders. They go to the trash. |
| [`zip`](#zip) | Puts files and folders into one new ZIP file. |
| [`extract`](#extract) | Takes out what is in ZIP files, each into a folder of its own. |
| [`rotate`](#rotate) | Turns pictures to the right without losing anything of them. JPEG and PNG. |
| [`print`](#print) | Prints files. On Linux on the usual printer, elsewhere with the app of each. |
| [`background`](#background) | Puts a picture behind the windows of the desktop. |
| [`keep-here`](#keep-here) | Downloads files of OneDrive, iCloud, and others. On Windows they stay here for good. |
| [`free-up`](#free-up) | Takes the content away here. It stays in the cloud. |
| [`trash`](#trash) | Lists what is in the trash, or what has this text in its name. |
| [`put-back`](#put-back) | Puts files from the trash back where they were. Takes the old path, or only the name. |
| [`empty-trash`](#empty-trash) | Empties the trash, or deletes only these in it. This can't be undone. |
| [`undo`](#undo) | Takes back what was done last, here or in the window. |
| [`redo`](#redo) | Does again what was undone last. |
| [`unfinished`](#unfinished) | Lists what was cut off when the computer stopped. go-on does the rest, undo takes it back, leave keeps it as it is. |
| [`sizes`](#sizes) | Shows what is in a folder, with everything below, the largest first. |
| [`largest`](#largest) | Lists the largest files, everywhere or in a folder. |
| [`duplicates`](#duplicates) | Finds files that are there more than once. Every byte is compared. Leaves out the system and the apps, unless you name a folder of theirs. |
| [`compare`](#compare) | Checks whether a copy is the same as the original, every byte. Works for whole folders. |
| [`facts`](#facts) | Shows what the window shows about a file: size, dates, length, camera, and more. |
| [`text`](#text) | Writes the words that are in documents, PDF files, and other texts. |
| [`places`](#places) | Lists drives with free space, phones, favorites, clouds, and the network. |
| [`eject`](#eject) | Makes it safe to take a drive out, or disconnects a network drive. |
| [`phone`](#phone) | Lists what is on a phone or camera, or copies it. places shows their names. |
| [`open`](#open) | Opens folders in the window, and files with their app. The only command that opens a window. |
| [`quit`](#quit) | Closes OddExplorer, also where it waits for its shortcut. |
| [`index`](#index) | Shows what is in the list of your files, or brings it up to date with build. |
| [`folders`](#folders) | Lists the folders and drives that are searched, or changes them with add and remove. With none, all drives are. |
| [`left-out`](#left-out) | Lists the folders in which nothing is found, or changes them with add and remove. |
| [`inside-files`](#inside-files) | Lists the folders in which the words inside files are searched, or changes them. |
| [`favorites`](#favorites) | Lists the folders in the sidebar, or changes them with add and remove. |
| [`settings`](#settings) | Shows all settings, shows one, or changes one. |
| [`update`](#update) | Gets the newest version of OddExplorer. |
| [`news`](#news) | Shows what changed in this version, or in another one. |
| [`about`](#about) | Shows the version, where OddExplorer keeps its things, and where to get help. |
| [`completions`](#completions) | Writes completions for powershell, bash, zsh, or fish. |

Ends with 0 when it is done, 1 when something did not work, 2 when the command is wrong, 3 when nobody said yes, and 130 when it was stopped.

## search

Finds files and folders by name, or by what is written in them. Best first.

```
oddexplorer search [WORDS...]
```

| Option | |
|---|---|
| `--kind folder\|document\|picture\|video\|audio\|archive\|code\|app\|other` | only this kind |
| `--extension EXT...` | only with this extension. Can be there more than once |
| `--in FOLDER` | only in this folder, with everything below |
| `--changed today\|week\|month\|year\|older` | when it was changed. older is more than a year ago |
| `--changed-after DATE` | on this day or later, such as 2026-12-24 |
| `--changed-before DATE` | before this day |
| `--larger SIZE` | at least this large, such as 10MB |
| `--smaller SIZE` | at most this large |
| `--inside` | look for the words inside files, in the folders of inside-files |
| `--excerpts` | also show the words around, with --inside |
| `--exact` | no names that are only similar |
| `--sort best\|name\|folder\|size\|date` | in which order. The largest and the newest are first |
| `--reverse` | the other way round |
| `--limit NUMBER` | at most this many |
| `--count` | only say how many there are |
| `--details` | also the size and the date |
| `--print0` | a zero byte behind each path instead of a new line, for --files-from and xargs -0 |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer search budget 2026
oddexplorer search report ext:pdf date:month -draft
oddexplorer search --kind picture --larger 10MB --sort size --details
oddexplorer search "annual meeting" --inside --excerpts
oddexplorer search *.log --in Projects --print0 | xargs -0 grep ERROR
search *.tmp --in Projects --print0 | oddexplorer delete --files-from -
oddexplorer search holiday --json
```

## list

Lists what is in a folder.

```
oddexplorer list [FOLDER...]
```

| Option | |
|---|---|
| `--sort name\|modified\|size\|kind\|created` | in which order. Settings says what is usual |
| `--reverse` | the other way round |
| `--hidden` | also what is kept out of sight |
| `--sizes` | also how much is in each folder |
| `--details` | also the size and the date |
| `--print0` | a zero byte behind each path instead of a new line, for --files-from and xargs -0 |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer list
oddexplorer list Pictures --sort modified --details
oddexplorer list Projects --sizes --sort size
list Scans --print0 | oddexplorer copy --files-from - -o Backup
```

## recent

Lists the files that were opened from OddExplorer last.

```
oddexplorer recent
```

| Option | |
|---|---|
| `--limit NUMBER` | at most this many |
| `--forget` | forget them, and the order that was learned from them |
| `--yes` | don't ask, the answer is yes |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer recent
oddexplorer recent --limit 5
```

## copy

Copies files and folders into a folder.

```
oddexplorer copy FILE...
```

| Option | |
|---|---|
| `-o, --output FOLDER` | the folder that they go into. It can be a new one |
| `--if-exists replace\|newer\|keep-both\|skip` | what to do when the name is taken, instead of asking |
| `--check on\|off` | read copies on another drive back and compare them. Settings says what is usual |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer copy report.pdf -o Backup
oddexplorer copy *.jpg -o Pictures --if-exists skip
oddexplorer search ext:pdf --print0 | oddexplorer copy --files-from - -o PDF
```

## move

Moves files and folders into a folder.

```
oddexplorer move FILE...
```

| Option | |
|---|---|
| `-o, --output FOLDER` | the folder that they go into. It can be a new one |
| `--if-exists replace\|newer\|keep-both\|skip` | what to do when the name is taken, instead of asking |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer move report.pdf -o Archive
oddexplorer move *.pdf -o Archive --if-exists keep-both
```

## duplicate

Makes a copy beside each file, with a number behind the name.

```
oddexplorer duplicate FILE...
```

| Option | |
|---|---|
| `--dry-run` | show what would happen, and change nothing |
| `--yes` | don't ask, the answer is yes |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer duplicate budget.xlsx
```

## rename

Gives one file or folder another name.

```
oddexplorer rename FILE NAME
```

| Option | |
|---|---|
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer rename draft.txt final.txt
```

## rename-many

Renames many files by a rule. With a name that doesn't work, none is renamed.

```
oddexplorer rename-many FILE...
```

| Option | |
|---|---|
| `--find TEXT` | what to look for in the names |
| `--replace TEXT` | what comes in its place. Without it, the text goes |
| `--regex` | what to look for is a regular expression, and $1 works in --replace |
| `--match-case` | tell capitals from small letters |
| `--front TEXT` | text in front |
| `--end TEXT` | text at the end, before the extension |
| `--capitals lower\|upper\|words\|sentence` | lower case, CAPITALS, Each Word, or only the first letter |
| `--number` | number them, in the order in which they are given |
| `--start NUMBER` | the first number |
| `--step NUMBER` | how much is between two numbers |
| `--digits NUMBER` | how many digits, so that 3 is 001 |
| `--number-front` | the number stands in front |
| `--drop-name` | leave the old name out |
| `--date` | put the date of the file in front, as 2026-12-24 |
| `--date-format FORMAT` | write the date in another way, such as yyyyMMdd |
| `--date-end` | the date stands at the end |
| `--cut NUMBER` | take away this many letters from the front |
| `--cut-from NUMBER` | take them away from this letter on. 1 is the first |
| `--cut-end` | count from the end |
| `--extension EXT` | another extension, or lower, or upper |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer rename-many *.jpg --front Beach --number --drop-name --dry-run
oddexplorer rename-many *.txt --find draft --replace final
oddexplorer rename-many *.mp3 --regex --find '^(\d+) - ' --replace '$1 '
```

## new-folder

Makes new folders.

```
oddexplorer new-folder PATH...
```

| Option | |
|---|---|
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer new-folder Holiday
oddexplorer new-folder 2026/January 2026/February
```

## new-file

Makes new files, empty or with what comes through a pipe.

```
oddexplorer new-file PATH...
```

| Option | |
|---|---|
| `--from FILE` | what is in it. - reads a pipe |
| `--template` | begin with what the apps of this computer have for this kind of file |
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer new-file notes.txt
echo Milk | oddexplorer new-file list.txt --from -
oddexplorer new-file Letter.docx --template
```

## link

Makes a link to each file in a folder. On Windows it is a shortcut.

```
oddexplorer link FILE...
```

| Option | |
|---|---|
| `-o, --output FOLDER` | the folder that they go into. It can be a new one |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer link report.pdf -o Desktop
```

## delete

Deletes files and folders. They go to the trash.

```
oddexplorer delete FILE...
```

| Option | |
|---|---|
| `--forever` | delete for good, not to the trash. This can't be undone |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer delete old.txt
oddexplorer delete *.tmp --dry-run
oddexplorer delete Cache --forever --yes
```

## zip

Puts files and folders into one new ZIP file.

```
oddexplorer zip FILE...
```

| Option | |
|---|---|
| `-o, --output FILE` | the ZIP file, or a folder for it. Without it, it lies beside the first one and is called like that |
| `--add` | add them to the ZIP file that is there, instead of making another one |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer zip Holiday
oddexplorer zip *.pdf -o Papers.zip
oddexplorer zip more.pdf -o Papers.zip --add
```

## extract

Takes out what is in ZIP files, each into a folder of its own.

```
oddexplorer extract ZIP...
```

| Option | |
|---|---|
| `-o, --output FOLDER` | the folder that it goes into. Without it, beside the ZIP file |
| `--list` | only say what is in it |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer extract Papers.zip
oddexplorer extract Papers.zip -o Desktop
oddexplorer extract Papers.zip --list
```

## rotate

Turns pictures to the right without losing anything of them. JPEG and PNG.

```
oddexplorer rotate FILE...
```

| Option | |
|---|---|
| `--left` | to the left instead |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer rotate photo.jpg
oddexplorer rotate *.jpg --left
```

## print

Prints files. On Linux on the usual printer, elsewhere with the app of each.

```
oddexplorer print FILE...
```

| Option | |
|---|---|
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer print report.pdf
```

## background

Puts a picture behind the windows of the desktop.

```
oddexplorer background FILE
```

| Option | |
|---|---|
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer background Beach.jpg
```

## keep-here

Downloads files of OneDrive, iCloud, and others. On Windows they stay here for good.

```
oddexplorer keep-here FILE...
```

| Option | |
|---|---|
| `--off` | let the cloud take them away again when there is no room |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer keep-here Holiday
oddexplorer keep-here Holiday --off
```

## free-up

Takes the content away here. It stays in the cloud.

```
oddexplorer free-up FILE...
```

| Option | |
|---|---|
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer free-up Holiday/Film.mp4
```

## trash

Lists what is in the trash, or what has this text in its name.

```
oddexplorer trash [TEXT...]
```

| Option | |
|---|---|
| `--limit NUMBER` | at most this many, the latest first |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer trash
oddexplorer trash report
```

## put-back

Puts files from the trash back where they were. Takes the old path, or only the name.

```
oddexplorer put-back FILE...
```

| Option | |
|---|---|
| `--all` | all that fit, not only the one that was deleted last |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer put-back report.pdf
oddexplorer put-back *.jpg --all
```

## empty-trash

Empties the trash, or deletes only these in it. This can't be undone.

```
oddexplorer empty-trash [FILE...]
```

| Option | |
|---|---|
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer empty-trash
oddexplorer empty-trash old.txt --yes
```

## undo

Takes back what was done last, here or in the window.

```
oddexplorer undo
```

| Option | |
|---|---|
| `--times NUMBER` | more than one step |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer undo
oddexplorer undo --dry-run
```

## redo

Does again what was undone last.

```
oddexplorer redo
```

| Option | |
|---|---|
| `--times NUMBER` | more than one step |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer redo
```

## unfinished

Lists what was cut off when the computer stopped. go-on does the rest, undo takes it back, leave keeps it as it is.

```
oddexplorer unfinished [DO] [NUMBER]
```

| Option | |
|---|---|
| `--yes` | don't ask, the answer is yes |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer unfinished
oddexplorer unfinished go-on 1
oddexplorer unfinished leave
```

## sizes

Shows what is in a folder, with everything below, the largest first.

```
oddexplorer sizes [FOLDER]
```

| Option | |
|---|---|
| `--limit NUMBER` | at most this many |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer sizes
oddexplorer sizes Downloads --limit 10
```

## largest

Lists the largest files, everywhere or in a folder.

```
oddexplorer largest [FOLDER]
```

| Option | |
|---|---|
| `--folders` | the largest folders instead |
| `--limit NUMBER` | at most this many |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer largest
oddexplorer largest Videos --limit 20
oddexplorer largest --folders
```

## duplicates

Finds files that are there more than once. Every byte is compared. Leaves out the system and the apps, unless you name a folder of theirs.

```
oddexplorer duplicates [FOLDER...]
```

| Option | |
|---|---|
| `--larger SIZE` | only files of at least this size. It is 1KB otherwise |
| `--delete` | keep one of each, and move the others to the trash |
| `--keep first\|newest\|oldest\|shortest` | which one stays, with --delete. shortest is the shortest path |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer duplicates Pictures
oddexplorer duplicates Downloads --delete --keep oldest --dry-run
```

## compare

Checks whether a copy is the same as the original, every byte. Works for whole folders.

```
oddexplorer compare FILE COPY
```

| Option | |
|---|---|
| `--all` | also show what is the same |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer compare Photos E:/Photos
oddexplorer compare film.mov Backup/film.mov
```

## facts

Shows what the window shows about a file: size, dates, length, camera, and more.

```
oddexplorer facts FILE...
```

| Option | |
|---|---|
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer facts photo.jpg
oddexplorer facts *.mp3 --json
```

## text

Writes the words that are in documents, PDF files, and other texts.

```
oddexplorer text FILE...
```

| Option | |
|---|---|
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer text letter.docx
oddexplorer text *.pdf --json
```

## places

Lists drives with free space, phones, favorites, clouds, and the network.

```
oddexplorer places
```

| Option | |
|---|---|
| `--kind drive\|phone\|favorite\|cloud\|network\|trash` | only these |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer places
oddexplorer places --kind drive --json
```

## eject

Makes it safe to take a drive out, or disconnects a network drive.

```
oddexplorer eject DRIVE
```

| Option | |
|---|---|
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer eject E:
```

## phone

Lists what is on a phone or camera, or copies it. places shows their names.

```
oddexplorer phone PLACE...
```

| Option | |
|---|---|
| `-o, --output FOLDER` | copy it into this folder. Folders come with all that is in them |
| `--if-exists replace\|newer\|keep-both\|skip` | what to do when the name is taken, instead of asking |
| `--yes` | don't ask, the answer is yes |
| `--dry-run` | show what would happen, and change nothing |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer phone "Pixel 7"
oddexplorer phone "Pixel 7/Internal storage/DCIM/Camera"
oddexplorer phone "Pixel 7/Internal storage/DCIM" -o Pictures
```

## open

Opens folders in the window, and files with their app. The only command that opens a window.

```
oddexplorer open [FILE...]
```

| Option | |
|---|---|
| `--show` | show files in their folder instead of opening them |
| `--with APP` | open files with this app instead of the usual one |
| `--new-window` | a window of its own instead of a tab |
| `--search TEXT` | open the search with these words |
| `--settings` | open Settings |
| `--large-files` | open the page with the largest files |
| `--large-folders` | open the page with the largest folders |
| `--duplicates` | open the page with files that are there more than once |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer open
oddexplorer open Pictures
oddexplorer open report.pdf --show
oddexplorer open photo.jpg --with GIMP
oddexplorer open --search "budget 2026"
```

## quit

Closes OddExplorer, also where it waits for its shortcut.

```
oddexplorer quit
```

| Option | |
|---|---|
| `--yes` | don't ask, the answer is yes |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer quit
```

## index

Shows what is in the list of your files, or brings it up to date with build.

```
oddexplorer index [build]
```

| Option | |
|---|---|
| `--full` | with build, look into every folder again |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer index
oddexplorer index build
oddexplorer index build --full
```

## folders

Lists the folders and drives that are searched, or changes them with add and remove. With none, all drives are.

```
oddexplorer folders [DO] [FOLDER...]
```

| Option | |
|---|---|
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer folders
oddexplorer folders add Projects
oddexplorer folders remove Projects
```

## left-out

Lists the folders in which nothing is found, or changes them with add and remove.

```
oddexplorer left-out [DO] [FOLDER...]
```

| Option | |
|---|---|
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer left-out
oddexplorer left-out add Projects/Old
```

## inside-files

Lists the folders in which the words inside files are searched, or changes them.

```
oddexplorer inside-files [DO] [FOLDER...]
```

| Option | |
|---|---|
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer inside-files
oddexplorer inside-files add Documents
```

## favorites

Lists the folders in the sidebar, or changes them with add and remove.

```
oddexplorer favorites [DO] [FOLDER...]
```

| Option | |
|---|---|
| `--at NUMBER` | where it stands in the list. 1 is the top. Also moves one that is there |
| `--files-from FILE` | take the names from this file, one on each line, or with a zero byte between them. - reads a pipe |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer favorites
oddexplorer favorites add Projects --at 1
```

## settings

Shows all settings, shows one, or changes one.

```
oddexplorer settings [NAME] [VALUE]
```

| Option | |
|---|---|
| `--export FILE` | save the settings in a file, for another computer |
| `--import FILE` | use the settings from such a file |
| `--reset` | every setting as it was at the start. Files, tabs, and favorites stay |
| `--forget-views` | show every folder in the usual way again |
| `--yes` | don't ask, the answer is yes |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer settings
oddexplorer settings check-copies on
oddexplorer settings --export settings.json
```

## update

Gets the newest version of OddExplorer.

```
oddexplorer update
```

| Option | |
|---|---|
| `--check` | only say whether there is one |
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer update
oddexplorer update --check
```

## news

Shows what changed in this version, or in another one.

```
oddexplorer news [VERSION]
```

| Option | |
|---|---|
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer news
oddexplorer news 0.1.0
```

## about

Shows the version, where OddExplorer keeps its things, and where to get help.

```
oddexplorer about
```

| Option | |
|---|---|
| `--json` | write the result as JSON, one object on each line |
| `--quiet` | no progress and no notes, only results and errors |
| `-h, --help` | show how it works |

```
oddexplorer about
```

## completions

Writes completions for powershell, bash, zsh, or fish.

```
oddexplorer completions SHELL
```

| Option | |
|---|---|
| `-h, --help` | show how it works |

```
oddexplorer completions powershell >> $PROFILE
oddexplorer completions bash > ~/.local/share/bash-completion/completions/oddexplorer
oddexplorer completions zsh > ~/.zfunc/_oddexplorer
oddexplorer completions fish > ~/.config/fish/completions/oddexplorer.fish
```

## What --json writes

One object on each line. A field is missing when there is nothing to say. More may be added, but none goes away.

| Command | Fields |
|---|---|
| search, list, recent, phone | `path`, `name`, `folder`, `kind`, `isFolder`, `size`, `modified`, `created`, `hidden`, `link`, `excerpt` |
| search --count | `count` |
| copy, move, duplicate, rename, rename-many, new-folder, new-file, link, delete, zip, extract, rotate, print, background, keep-here, free-up, put-back, empty-trash, duplicates --delete, eject, phone -o | `file`, `output`, `error`, `message` |
| trash | `file`, `name`, `trashed`, `isFolder`, `size`, `deleted` |
| undo, redo | `step`, `count`, `name`, `outputs` |
| unfinished | `number`, `step`, `files`, `toFolder`, `started`, `canUndo` |
| sizes, largest | `path`, `name`, `isFolder`, `size`, `files` |
| duplicates | `size`, `wasted`, `files` |
| compare | `file`, `copy`, `state` |
| places | `name`, `path`, `kind`, `size`, `free`, `format`, `canEject` |
| facts | `file`, `kind`, `isFolder`, `size`, `modified`, `created`, `facts` |
| text | `file`, `text` |
| index | `state`, `files`, `folders`, `unreadableFolders`, `searched`, `inside`, `saved`, `data`, `isAppOpen`, `notes` |
| each part of searched | `folder`, `isConnected`, `isWatched` |
| inside | `isOn`, `read`, `waiting`, `skipped`, `size` |
| folders, left-out, inside-files, favorites | `folder` |
| settings | `name`, `value`, `values`, `about` |
| update | `version`, `newest`, `isNewer` |
| news | `version`, `text` |
| about | `version`, `data`, `index`, `log`, `website`, `source`, `help`, `support` |

Sizes are bytes, dates are ISO 8601 with their zone, and paths are full.

| Field | |
|---|---|
| `path` | where it is, in full |
| `name` | what it is called |
| `folder` | the folder it is in, or a folder of the list |
| `kind` | `folder`, `document`, `picture`, `video`, `audio`, `archive`, `code`, `app`, or `other`. For `places`: `drive`, `phone`, `camera`, `favorite`, `cloud`, `network`, or `trash` |
| `isFolder` | `true` for a folder |
| `size` | bytes |
| `modified` | when it was changed |
| `created` | when it was made |
| `hidden` | it is kept out of sight |
| `link` | it leads to something else |
| `excerpt` | the words around what was found in it |
| `count` | how many |
| `file` | what the command worked on, in full |
| `output` | where it is now, or the new one |
| `error` | a short word that never changes, see below |
| `message` | the same for people. It can change |
| `trashed` | where it is in the trash |
| `deleted` | when it was deleted |
| `step` | `copy`, `move`, `delete`, `delete-forever`, `rename`, `new`, `link`, or `put-back` |
| `outputs` | what is there now |
| `number` | its number for `unfinished` |
| `files` | the files, or how many |
| `toFolder` | where it was going |
| `started` | when it began |
| `canUndo` | nothing of it was deleted for good |
| `wasted` | bytes that the extra copies take |
| `copy` | the other file |
| `state` | `same`, `different`, `missing`, or `extra`. For `index`: `ready`, `loading`, or `reading` |
| `free` | free bytes |
| `format` | how the drive is formatted |
| `canEject` | it can be taken out |
| `facts` | what the file says about itself, such as `Title`, `Length`, or `Camera` |
| `text` | the words |
| `folders` | how many folders |
| `unreadableFolders` | folders that need more rights |
| `searched` | the folders that are searched |
| `inside` | the search inside files |
| `saved` | when the list was saved |
| `data` | where OddExplorer keeps its things |
| `isAppOpen` | the app answered, so the list is up to date |
| `notes` | what is worth knowing |
| `isConnected` | the drive is there |
| `isWatched` | changes are seen at once |
| `isOn` | it is used |
| `read` | files that were read |
| `waiting` | files that are still to be read |
| `skipped` | files that could not be read |
| `value` | how it is set |
| `values` | what it can be |
| `about` | what it does |
| `version` | the version that you have, or that the news are about |
| `newest` | the newest version |
| `isNewer` | there is a newer one |
| `index` | where the list of your files is |
| `log` | where the logs are |
| `website` | the website |
| `source` | the source code |
| `help` | where to ask |
| `support` | where to donate |

`error` is one of `not-found`, `no-access`, `in-use`, `name-taken`, `name-empty`, `name-not-allowed`, `name-too-long`, `no-space`, `too-large`, `not-read`, `not-written`, `check-failed`, `may-be-torn`, `copy-not-safe`, `changed`, `drive-gone`, `into-itself`, `kind-differs`, `no-trash`, `not-in-trash`, `place-unknown`, `online-only`, `damaged`, `needs-password`, `needs-rights`, `lost-parts`, `not-a-file`, `not-a-folder`, `not-ready`, `offline`, `other`.

## Where things are

`ODDEXPLORER_DATA` can name another folder for the settings, the list of the files, and the steps for undo. Then nothing of the usual ones is read or changed.

## Examples for the README

Find files by name, kind, and age:

```
oddexplorer search budget --kind document --changed year
```

Copy without replacing anything:

```
oddexplorer copy *.jpg -o Backup --if-exists skip
```

Rename many at once, and look first:

```
oddexplorer rename-many *.jpg --front Beach --number --digits 3 --drop-name --dry-run
```

See what takes the most room:

```
oddexplorer sizes Downloads --limit 10
```

Move the extra copies to the trash:

```
oddexplorer duplicates Pictures --delete --keep oldest
```

Give what was found to another command:

```
oddexplorer search ext:pdf --changed week --print0 | oddexplorer copy --files-from - -o Papers
```

Open a folder in the window:

```
oddexplorer open Pictures
```
