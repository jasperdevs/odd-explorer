# What comes from OddSnap, and what is ours

`external/odd-snap` is a submodule, pinned to a commit of its `main`. Our project files compile what they need straight
from there. **Never change anything in that folder.** To get improvements to the look, move the pin:

```
git -C external/odd-snap fetch --depth 1 origin main
git -C external/odd-snap checkout FETCH_HEAD
```

Then build and test all three systems, look at the pictures, and commit the new pin. When the versions of Avalonia or
SkiaSharp changed in `OddSnap.Toolkit.csproj`, change them in our Toolkit and Desktop projects too.

## Compiled as it is

`SharedCode` in `src/OddExplorer/OddExplorer.csproj` and `src/OddExplorer.Desktop/OddExplorer.Desktop.csproj` is the list: theme,
look, sizes, motion, window parts and chrome, dialogs, tray menu, icons, shortcuts, translation, the text recognition of
each system. `OddExplorer.Toolkit` and `OddExplorer.Generator` are project files of ours around the sources of OddSnap's
toolkit and XAML generator, because those show their insides only to programs that are called OddSnap.

## Compiled with our name in it

`Renamed` in the same two files. `src/Renamed.targets` writes a copy with "OddExplorer" for "OddSnap" into `obj`, so nothing
is copied into the repository: updates, What's new, and how the app introduces itself to Linux and macOS. The
styles in `App.xaml` go the same way.

## Our own version instead of theirs

| Ours | Theirs | Why, and what is different |
| --- | --- | --- |
| `src/OddExplorer/Own/AppSettings.cs` | `Models/AppSettings.cs` | Theirs is about captures. Ours keeps the names the shared code asks for |
| `src/OddExplorer/Own/SettingsService.cs` | `Services/SettingsService.cs` | The same safe writing, without the moves from old versions and without secrets. Writing to the disk does not hold the lock that the window needs, so `Save` never waits for a slow drive |
| `src/OddExplorer/Own/AppStoragePaths.cs` | `Services/AppStoragePaths.cs` | Our folders, and one that is only on this computer for the list of files |
| `src/OddExplorer/Own/AppDiagnostics.cs` | `Services/AppDiagnostics.cs` | The same log, but names of files never get into it: what the system says about a file has its name |
| `src/OddExplorer/Own/AppLogo.cs` | `UI/AppLogo.cs` | Our logo |
| `src/OddExplorer/Own/PanelWindow.cs` | `UI/CaptureToolbarWindow.cs` | The search needs only a window without a frame that stays off the taskbar |
| `src/OddExplorer/Own/OddSnapUiCaptureVisibility.cs` | the same | Hiding from recordings makes no sense here. It does nothing |
| `src/OddExplorer/Own/ReadingParts.cs` | parts of `PrivateInfoHider.cs`, `CaptureOutputService.cs` | The text recognition needs one type and one function from there |
| `src/OddExplorer/Own/WebpCodec.Windows.cs` | `Services/WebpCodec.cs` | Theirs brings SkiaSharp, 10 MB, only to read WebP on Windows |
| `src/OddExplorer.Desktop/Own/Systems.cs` | `Platform/Systems.cs` | Without sound, which belongs to recordings |
| `src/OddExplorer.Desktop/Own/OddSnapWindowChrome.cs` | `UI/OddSnapWindowChrome.cs` | A question on Linux has a line around it and the shade of a menu. It has no shadow there, and could not be told from the window behind it |
| `src/OddExplorer.Desktop/Own/MacIcons.cs` | `UI/MacIcons.cs` | More icons have a counterpart from macOS |
| `src/OddExplorer.Desktop/Own/MacApp.cs` | none | We are in the Dock, with a menu. OddSnap is only in the menu bar |
| `src/OddExplorer.Toolkit/Fonts/Icons.ttf` | `Fonts/Icons.ttf` | More icons. Made by `build-icons.py` next to it; an icon that is not in there shows nothing on Linux |
| `src/OddExplorer.Toolkit/Wpf/DragDrop.cs`, `DragEscape.cs` | `Wpf/DragDrop.cs` | What is held over a window also answers for the formats of the system (`text/x-moz-url`, `image/png`, `XdndDirectSave0`): its class `Dropped` is different. Escape stops a drag on X: `DoDragDrop` listens with the new `DragEscape` |
| `src/OddExplorer.Toolkit/Wpf/Surface.cs`, `Hosting.cs` | the same | The layout is done before each picture, and windows are not black where nothing is drawn yet. A list over a window is drawn again after its rows got their places, and what changed in it while it was closed is laid out when it opens again. A window behind a question takes no keys when somebody clicks on it. A click beside a menu closes it, also in a real window (Avalonia only does that in one with a layer for it), and what is open over a window goes with it |
| `src/OddExplorer.Toolkit/Wpf/WindowFrame.cs` | the same | A dialog has its heading once. A long one in the title bar made the frame wider than the window |
| `src/OddExplorer.Toolkit/Wpf/Scrolling.cs` | the same | One line: on Linux a scroll bar comes when the mouse goes to the edge, and can be grabbed there |
| `src/OddExplorer.Toolkit/Wpf/XWindows.cs` | new | What Avalonia 12.2.2 keeps to itself about windows on X, by name. A test fails when an update changes those names |
| `src/OddExplorer.Desktop/Own/SystemParts.cs` | `Services/SystemParts.cs` | Only the parts that the shared code asks for |
| `src/OddExplorer.Desktop/Services/HotkeyService.cs` | `Services/HotkeyService.cs` | One shortcut |
| `src/OddExplorer/UI/SettingsWindow.xaml`, `.xaml.cs` | the same | Frame, sidebar and cards are theirs. The pages are ours and are built in code |
| `src/OddExplorer.Desktop/UI/SettingsWindow.Desktop.cs` | the same | Without the parts about their pages |
| `src/OddExplorer/UI/SetupWizard.xaml`, `.xaml.cs` | the same | The frame is theirs, the two pages are ours, as in "First start" of the design |

## Where we differ from the design of the family

From `odd-suite/design`, and why. Rules that are missing there are marked, so that they can be added.

| Rule | Ours |
| --- | --- |
| Missing: contrast themes | Every surface has the same color there, so what is chosen could not be told apart. It gets an outline of 2 in the highlight color: file, tab, place, filter, switched-on button (`UI/Marks.cs`) |
| Missing: things chosen in a list | 24 % of the accent, 12 % when the list does not have the keyboard |
| On a Mac 46 above the first line of the sidebar | The same in Settings. In the main window the sidebar goes from top to bottom, beside the tabs |

## For OddSnap

Found here, and to be fixed there, because the toolkit is theirs:

- On a Linux desktop that does not blend windows (X11 without a compositor) the round corners of menus and lists are black.
  `HostApp` asks for a see-through window without looking at `Desktop.Current.BlendsWindows`, as `WindowHost` does.
- On Linux Escape does not stop a drag: letting go of the mouse afterwards still moves the files. Avalonia's X11 drag swallows
  the key. Take `DragEscape.cs`, and the one line in `DragDrop.DoDragDrop`.
- What is new or moved is drawn once before it has its place, in the corner and on top of each other. `Surface.Post` puts the
  layout beside the pictures of Avalonia, and which comes first is chance. Now `SurfaceView.ArrangeOverride` does it, which
  Avalonia always calls before a picture.
- On X without a compositor a menu opens as a black box, and a window that gets larger has black stripes: the server fills what
  is not drawn yet with the background of the window, and Avalonia sets none. `HostApp.FillEmpty` sets it. Here
  `Own/EmptyWindows.cs` does it with a connection of its own; in OddSnap it can be a method of `IDesktop`.
  What stays: when a window or a list has just grown, Avalonia first draws its old picture, and black beside it (`Clear` in
  `ServerCompositionTarget`), for up to 20 ms.
- On X a window sometimes never hears that it is active: dim buttons, and keys do nothing until the first click. It has the
  number of the window that was active last, and Avalonia only tells about another number. `XWindows.IsNew`, called for each
  new `WindowHost`.
- On Linux the desktop is told the smallest size of a window without the edge or shadow around it, so making a window as small
  as possible has the desktop and Avalonia undo each other. `XWindows.SetSmallest`, called when the frame or the size changes.
- On Linux with a compositor, as every desktop has one, what opens at the mouse is 24 pixels too far to the left and too high:
  Avalonia's `PlacementMode.Pointer` counts the shadow around the window. A menu has an entry under the mouse at once, and a tip
  lies under it: the window hears that the mouse left, closes the tip, and so on, so tips are never seen and the row blinks.
  `PopupSurface` now takes the place from `Mouse.GetPosition`.
