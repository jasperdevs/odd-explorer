# src/OddExplorer.Shell: decisions, and what has not run

## Decisions

- **COM without .NET's wrappers.** `Com` calls the functions by their place in the interface and releases them at once. The wrappers wait
  for the garbage collector and keep files open until then.
- **Threads.** Icons, thumbnails, facts and "Open with" each have a few STA threads (`ShellThreads`). One that hangs is given up and
  replaced. Menus have threads with a message loop (`MenuThread`) that stay, because dialogs of extensions live on them.
- **Icons by kind** use a made-up path and tell the shell its attributes, so the disk is not touched. A folder needs one look at its
  attributes on local drives, to see whether it has an icon of its own; in the network it does not.
- **Thumbnails of files that are only online** are taken from the cache only, whatever the caller asks for.
- **Context menu.** The shell fills it (limit 4 s). If that hangs, all extensions are asked at the same time, each on its own thread
  (limit 3 s); those that are late are left out until the app ends. In that second way, commands with conditions (`AppliesTo`) are missing.
  A crash in an extension still ends our process: only a helper process of its own would prevent that.
- **Files of different folders** (search results) get their menu from the desktop folder, with the registry keys of their kind.
- **"Paste Succeeded" only**, never "Performed DropEffect = move": both together ask the source to delete its files. So call
  `TellSourceItWasMoved` only after everything was moved.
- **Default for folders** writes `Directory`, `Folder` and `Drive` as the specification says. `Folder` also covers virtual folders (Control
  Panel, Recycle Bin): the app then gets `::{...}` and must pass that to explorer.exe. Leaving `Folder` out is one word in
  `DefaultForFolders.Windows.cs`. The class takes the registry key to write below; tests give it a registry that is a file in the temp folder.
- **Linux** writes `mimeapps.list` itself, as `xdg-mime` does, because `xdg-mime` cannot take an entry out again.
- **macOS** is not possible as default for folders: Finder ignores it for most ways to open one.
- **Videos** are played by GStreamer (playbin and an appsink) and AVPlayer (with a video output). `VideoEngine` has what both share: wishes
  are noted at once and carried out on a thread of the player, and a jump waits for the one before it. Closing waits until the file is
  free, at most a second. Pictures are copied once, and turned upright by us.
- **AVFoundation tells the main thread** that a video is ready. While that thread is blocked `Open` waits up to 10 s and gives null. The
  tests have a `Program.cs` for that reason: on a Mac they run beside a main thread that handles messages.
- **Linux without GStreamer**, or without the decoder (`gstreamer1.0-libav` for H.264): `CanPlay` is false, or `Open` gives null.
- **Facts** are read from the file's header first (the same on all systems), then from the system.
- `net9.0` on Windows has everything but PDF pages, which need WinRT.

## Things without a file (`Loose*.cs`)

- **Two steps.** The other program writes into a hidden folder (`.<12 letters>.oddexplorer-loose`) in the target. What is complete is
  brought to its place by a normal copy job: that asks, shows, stops and undoes like every other. It writes the data twice. A call in
  OddExplorer.Files that takes the files over by renaming would save that.
- **A note** for each hidden folder is in `arrivals`, beside the journal, and is held open while the app lives. The next start removes what
  a crash left, but not what a copy that was cut off still needs.
- **Who can wait** (`IDataObjectAsyncCapability`) is read on a thread of its own. All others, classic Outlook too, are read in the drop on
  the window's thread: they take everything back after the answer, and Office refuses other threads. Our window paints between two pieces.
- **WPF hides that interface.** `LooseData.Behind` looks for the object in WPF's private fields. When it is not found, only the waiting is lost.
- **A FileDrop that says no** is a browser that still loads (Chromium's `DownloadURL`). It is asked again for 3 s after the drop.
- **Never "moved"** as the answer, and `EndOperation` says "copy": otherwise Outlook deletes the mail.
- **Names** go through `LooseNames`: no `..`, drive, server, stream or device name gets through, and everything stays in the hidden folder.
- **Marks.** `ZoneIdentifier` of the source, or 3 for formats that only browsers have. Not on a `.url` with only an address in it.
- **Macs.** Avalonia registers only `public.data`, so the types of `NSFilePromiseReceiver` are added to its view, and the pasteboard of the
  drag is read directly. The block for the answers stays in memory: nobody says when the last call was.
- **Linux.** Avalonia keeps the window of the source to itself, so the property of `XdndDirectSave0` is read and written over a second
  connection to X11. Avalonia waits at most 5 s for an answer, and the window stands still meanwhile: a program that saves for longer counts
  as broken off. It takes a `text/uri-list` as files, so a list with only web addresses comes through `text/x-moz-url` or as text.
  A Wayland window without XWayland has no direct save.

## What the test runners need

- `ODDEXPLORER_TEST_DESKTOP=1` turns on the tests that open windows, use the clipboard or change settings. Never on a PC somebody uses.
- Linux: `libgdk-pixbuf2.0-0 librsvg2-common shared-mime-info adwaita-icon-theme-full libpoppler-glib8 xdg-utils
  gstreamer1.0-plugins-base gstreamer1.0-plugins-good gstreamer1.0-libav`.
- `dotnet test src/OddExplorer.Shell.Tests` (Windows runs both targets, the others `net9.0`).

## The test videos

Made on Windows with ffmpeg (N-128251), 3 KB each. `W` is `drawbox=x=0:y=0:w=iw/2:h=ih/2:color=white:t=fill`, `C` is
`scale=out_color_matrix=bt601:out_range=tv,format=yuv420p`, and `X` is `-c:v libx264 -preset veryslow -profile:v main -pix_fmt yuv420p -g 100
-bf 2 -color_primaries smpte170m -color_trc smpte170m -colorspace smpte170m -movflags +faststart -map_metadata -1`.

```
ffmpeg -f lavfi -i "color=red:s=160x120:r=10:d=1,W" -f lavfi -i "color=lime:s=160x120:r=10:d=1,W" -f lavfi -i "color=blue:s=160x120:r=10:d=1,W" -filter_complex "[0][1][2]concat=n=3,C" X colors.mp4
ffmpeg -f lavfi -i "color=red:s=160x120:r=10:d=1,W,C" -f lavfi -i "anullsrc=r=22050:cl=mono" -shortest X -c:a aac -b:a 16k up.mp4
ffmpeg -display_rotation -90 -i up.mp4 -c copy -movflags +faststart turned.mp4
ffmpeg -f lavfi -i "color=blue:s=2560x1440:r=10:d=0.5,W,C" X large.mp4
```

## Share, print, rotate, background, new files

- Rotating a JPEG changes only the note in the Exif part that says which side is up. Programs that do not read it (a few old ones) show the
  picture as before. A JPEG that has pictures behind the first one (MPF) and no such note is refused: they are found by counting bytes.
- A PNG has no such note that programs believe, so its pixels are packed again. Refused: interlaced ones, moving ones, parts that nobody
  knows and that say they belong to the pixels, and more than 1 GB unpacked.
- Printing on Windows is the verb "print" of the shell, asked with `AssocQueryString` (command, drop target or delegate) and invoked for all
  files at once. Explorer stops at 15 files, and so do we.
- Linux has no window for sharing that every desktop knows, so nothing is shown. `lp` prints at once, so the window asks first.
- "New" on Windows leaves out entries with `Command`: they start a program that asks for more, like the one for shortcuts.

## Clouds, and pictures on folders

- Windows: a folder is of a cloud when `CfGetSyncRootInfoByPath` knows it. The state of a file comes from its attributes ("pinned", "recall")
  and from its tag, with `CfGetPlaceholderStateFromAttributeTag`. No program of the cloud is asked. Old versions of Dropbox and Google Drive,
  which only paint over icons, have no signs: that would run foreign code for every file.
- "Always keep" and "Free up space" set the attributes that `attrib +P` and `+U` set. For a folder this goes through everything in it.
- A file that Windows does not call a place of the cloud is "not synced yet". Hidden files are left out: many clouds never take them.
- Nobody tells when a file has arrived. While something is on its way and can be seen, it is asked again every three seconds.
- macOS: the keys `NSURLUbiquitousItem...`. There is no call for "Keep Downloaded", so there is only "Download now".
- Linux has no agreed way to know any of this. Nothing is shown.
- Pictures on folders are drawn by us, the same on all systems. Not for folders with an icon of their own, in the network, or online only.
  On a Mac looking into Documents or Downloads would make the system ask for permission: those have icons of their own.

## Phones and cameras

- Windows: "Windows Portable Devices", which Explorer uses too. The list comes from `CM_Get_Device_Interface_List`, which costs nothing, and only
  when there is a phone in it the rest is loaded. Sticks are in that list too ("wpdbusenum") and are left out: they have a letter.
- Every call runs on a thread of its own, and the one who asks waits 40 seconds from one answer to the next, not for all of it. A thread that hangs
  is left behind. With three of them for one phone nobody asks it any more until one comes back.
- A phone that is locked, or that was not told to give files, says so by having no storage. There is no other sign.
- The ids of files are only good until the phone is pulled out: afterwards the same id can be another file. So before a copy each chosen
  file is looked at again, and looked up by its name when it is not the same.
- **Nothing is written to a phone, and nothing deleted.** There is no bin on it, a copy that is cut off leaves half a file under its real name,
  and the ids change, so undo could hit another file. It is opened only to read.
- Pictures are the small ones that the phone has itself. They are fetched one at a time, for what is seen, on a thread that no other picture needs.
- Linux: gvfs has them under `/run/user/N/gvfs` as `mtp:host=`, `gphoto2:host=` and `afc:host=`. They were among the network places. Now they
  stand with the drives, with a name made out of that. gvfs tells only its own programs when one comes, so the sidebar sees it when it is read again.
- macOS: phones are no folders there, and `ImageCaptureCore` gives only the pictures of a camera, not its files. Apple's Image Capture does that. Nothing is shown.

## Not run yet

- `Phones.Windows.cs` and `PortableDevices.Windows.cs` with a real phone or camera, locked or not, and how long a folder with 10,000 pictures
  takes. What ran on Windows: reading the facts out of the system's own `PortableDeviceValues`, being told of changes, and opening a phone that is not there.
- Phones on Linux with a real gvfs.

- Clouds on both systems with a real OneDrive or iCloud. `CloudFiles.Mac.cs` is written from the documentation and only compiled.

- Sharing on both systems, printing on all three, and changing the background on all three: only what is offered and what would be
  started is tested, never the act. `SystemActions.Mac.cs` is written from the documentation and only compiled.

- `Video.Linux.cs`, `Video.Mac.cs` and the calls for them in `Apple.Mac.cs`: written from the documentation. Only `VideoEngine` and
  `FrameStore` ran (on Windows). The rest of the Linux and macOS code runs on Actions.
- `Loose.Mac.cs`, and the part of `Loose.Linux.cs` that talks to X11: written from the documentation, only compiled. The rest of the Linux
  part ran on Windows with a made-up program.
- `Loose.Windows.cs` with real programs (Outlook, browsers, a phone) and the real clipboard. The tests have a made-up data object.
- `Permissions.Linux.cs`: written from the documentation. Its tests run on a real Linux in Actions. The steps in `Permissions.cs` ran on Windows.
- Videos on a Mac with an Intel processor, where some calls are made in another way.
- On Windows: invoking an entry of the real menu, the properties window, "Open with" (starting an app and the dialog), the terminal,
  "Run as administrator", the network drive dialog, the real registry, the real clipboard. The first two, the registry and the clipboard
  have tests that run with `ODDEXPLORER_TEST_DESKTOP=1`; the others have none.
- Entries of Store apps in the menu of empty space (like "Open in Terminal") are listed; whether they find the folder is not known.
- ARM64.
