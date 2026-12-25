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
| `src/OddExplorer/Own/SettingsService.cs` | `Services/SettingsService.cs` | The same safe writing, without the moves from old versions and without secrets |
| `src/OddExplorer/Own/AppStoragePaths.cs` | `Services/AppStoragePaths.cs` | Our folders, and one that is only on this computer for the list of files |
| `src/OddExplorer/Own/AppDiagnostics.cs` | `Services/AppDiagnostics.cs` | The same log, but names of files never get into it: what the system says about a file has its name |
| `src/OddExplorer/Own/AppLogo.cs` | `UI/AppLogo.cs` | Our logo |
| `src/OddExplorer/Own/PanelWindow.cs` | `UI/CaptureToolbarWindow.cs` | The search needs only a window without a frame that stays off the taskbar |
| `src/OddExplorer/Own/OddSnapUiCaptureVisibility.cs` | the same | Hiding from recordings makes no sense here. It does nothing |
| `src/OddExplorer/Own/ReadingParts.cs` | parts of `PrivateInfoHider.cs`, `CaptureOutputService.cs` | The text recognition needs one type and one function from there |
| `src/OddExplorer/Own/WebpCodec.Windows.cs` | `Services/WebpCodec.cs` | Theirs brings SkiaSharp, 10 MB, only to read WebP on Windows |
| `src/OddExplorer.Desktop/Own/Systems.cs` | `Platform/Systems.cs` | Without sound, which belongs to recordings |
| `src/OddExplorer.Desktop/Own/MacIcons.cs` | `UI/MacIcons.cs` | More icons have a counterpart from macOS |
| `src/OddExplorer.Desktop/Own/MacApp.cs` | none | We are in the Dock, with a menu. OddSnap is only in the menu bar |
| `src/OddExplorer.Toolkit/Fonts/Icons.ttf` | `Fonts/Icons.ttf` | More icons. Made by `build-icons.py` next to it; an icon that is not in there shows nothing on Linux |
| `src/OddExplorer.Toolkit/Wpf/DragDrop.cs` | `Wpf/DragDrop.cs` | What is held over a window also answers for the formats of the system (`text/x-moz-url`, `image/png`, `XdndDirectSave0`). Only its class `Dropped` is different |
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
