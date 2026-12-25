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
  free, at most a second. Pictures are copied once, and turned upright by us on macOS, by videoflip on Linux.
- **AVFoundation tells the main thread** that a video is ready. While that thread is blocked `Open` waits up to 10 s and gives null. The
  tests have a `Program.cs` for that reason: on a Mac they run beside a main thread that handles messages.
- **Linux without GStreamer**, or without the decoder (`gstreamer1.0-libav` for H.264): `CanPlay` is false, or `Open` gives null.
- **Facts** are read from the file's header first (the same on all systems), then from the system.
- `net9.0` on Windows has everything but PDF pages, which need WinRT.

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

## Not run yet

- `Video.Linux.cs`, `Video.Mac.cs` and the calls for them in `Apple.Mac.cs`: written from the documentation. Only `VideoEngine` and
  `FrameStore` ran (on Windows). The rest of the Linux and macOS code runs on Actions.
- Videos on a Mac with an Intel processor, where some calls are made in another way.
- On Windows: invoking an entry of the real menu, the properties window, "Open with" (starting an app and the dialog), the terminal,
  "Run as administrator", the network drive dialog, the real registry, the real clipboard. The first two, the registry and the clipboard
  have tests that run with `ODDEXPLORER_TEST_DESKTOP=1`; the others have none.
- Entries of Store apps in the menu of empty space (like "Open in Terminal") are listed; whether they find the folder is not known.
- ARM64.
