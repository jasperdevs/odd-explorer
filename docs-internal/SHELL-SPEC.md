# The library that talks to the desktop: src/OddExplorer.Shell

What Windows, macOS and Linux know about files: icons, thumbnails, the right-click entries of other apps, "Open with", copied
files, properties, PDF pages, being the default for folders. **No window code of ours and no WPF or Avalonia types**: pictures go out as
pixels. `TargetFrameworks`: `net9.0` (Linux, macOS, and it must also load on Windows) and `net9.0-windows10.0.19041.0`. System code in
`Name.Windows.cs`, `Name.Mac.cs`, `Name.Linux.cs`, chosen at run time; only what needs WinRT is behind `#if WINDOWS`. No packages except
`Tmds.DBus.Protocol` 0.94.1 (Linux, the app has it already). Tests: `src/OddExplorer.Shell.Tests` (xunit.v3 3.2.2 executable, both targets).

The window is written against this page. Keep the shape; write changes into `docs-internal/SHELL-API.md`.

```csharp
namespace OddExplorer.Shell;

/// 32 bits, blue green red alpha, premultiplied, top line first.
public sealed record Pixels(int Width, int Height, byte[] Bgra);

public static class FilePictures
{
    /// The icon the system shows. By kind (extension, folder) when that is enough, so it is quick and the file is not touched:
    /// the caller caches by IconKey. Own icons for .exe, .lnk, .ico, .url, .app, .desktop and special folders.
    public static string IconKey(string path, bool isFolder);            // the same key = the same icon
    public static Pixels? Icon(string path, bool isFolder, int size);    // any thread
    /// A small version of the content: pictures, videos, PDF, documents, whatever the system can do. null when there is none.
    /// onlyCached for files that are only online: never downloads. Gives up when canceled. Never locks the file afterwards.
    public static Pixels? Thumbnail(string path, int size, bool onlyCached, CancellationToken ct);
}

public sealed class MenuEntry { string Text (with no & marks), string? Verb, Pixels? Icon, bool IsSeparator, IsEnabled, IsChecked, IsDefault, IReadOnlyList<MenuEntry> Children (may be loaded when asked), void Invoke(nint ownerWindow, int x, int y); }

/// The entries other apps added. Windows: IContextMenu of the selection or of the folder background, read into our own entries (HMENU,
/// submenus through IContextMenu2/3, owner-drawn ones too), on one STA thread with its own message loop, invoked there. A broken or hanging
/// extension must never hang us: time limit, and what is slow is left out and remembered for this run. Standard verbs that our own menu has
/// (open, cut, copy, paste, delete, rename, properties, link…) are marked by Verb, so the window can leave them out.
/// Linux: nautilus scripts and .desktop actions where that is simple; macOS: Services are not needed; an empty list is fine.
public static class SystemMenu
{ public static Task<MenuSession?> OpenAsync(IReadOnlyList<string> paths, string? folderBackground, bool extended, CancellationToken ct); }
public sealed class MenuSession : IDisposable { public IReadOnlyList<MenuEntry> Entries; }

public sealed record AppChoice(string Name, Pixels? Icon, bool IsDefault, Action<IReadOnlyList<string>> Open);
public static class OpenWith
{
    public static IReadOnlyList<AppChoice> For(string path);   // Windows SHAssocEnumHandlers, Linux mimeapps.list and .desktop files, macOS LSCopyApplicationURLsForURL
    public static bool Choose(nint ownerWindow, string path);  // the system's own dialog, false where there is none
}

/// Files that were copied or cut, in the way each system's own explorer understands: Windows CF_HDROP + "Preferred DropEffect" (and it
/// tells the source when a cut was pasted), GNOME "x-special/gnome-copied-files" and text/uri-list, KDE "application/x-kde-cutselection",
/// macOS file URLs (Finder has no cut: "Move here" with Option).
public static class FileClipboardFormats
{   // Only the bytes, both ways: the window puts them on the clipboard with what it has, because the clipboard needs the window's thread.
    public static IReadOnlyList<(string Format, byte[] Data)> Make(IReadOnlyList<string> paths, bool cut);
    public static (IReadOnlyList<string> Paths, bool Cut)? Read(Func<string, byte[]?> get);
}

public static class SystemWindows
{
    public static bool ShowProperties(nint ownerWindow, IReadOnlyList<string> paths); // Windows: the real one. macOS: Finder's Get Info through AppleScript is not wanted (asks for permission): false. Linux: org.freedesktop.FileManager1.ShowItemProperties if somebody answers
    public static bool OpenTerminal(string folder);     // Windows Terminal or the old one, Terminal.app, xdg-terminal-exec / the desktop's own
    public static bool RunAsAdministrator(string path); // Windows, "runas"
    public static bool MapNetworkDrive(nint ownerWindow); // Windows
}

/// Opening folders with OddExplorer by default. Every value that is changed is written down first, and turning it off puts exactly that back.
public static class DefaultForFolders
{
    public static bool IsPossible; public static bool IsOn;
    public static void TurnOn(string program); public static void TurnOff();
    // Windows, for this user only: HKCU\Software\Classes\Directory\shell and Folder\shell with our verb as default (and Drive\shell), never Explorer
    // policies, never HKLM, never the taskbar. Linux: xdg-mime default for inode/directory. macOS: LSSetDefaultRoleHandlerForContentType public.folder
    // only if that works reliably, otherwise IsPossible = false. When OddExplorer is removed, the setting is undone too.
    // The registry sits behind an interface, tests use a pretended one. NEVER run the real one on the owner's PC.
}

/// Pages of a PDF as pictures: Windows.Data.Pdf, CoreGraphics (CGPDFDocument), poppler-glib if it is installed (else null).
public sealed class PdfPages : IDisposable { public static PdfPages? Open(string path); public int Count; public (double Width, double Height) Size(int page); public Pixels? Render(int page, int width, CancellationToken ct); }

/// Facts for the preview and the info pane, read by the system's property system or from the header: picture size, date taken, camera, length of video and sound, artist, title. Only what is cheap.
public static class FileFacts { public static IReadOnlyList<(string Name, string Value)> Read(string path, CancellationToken ct); }
```

Rules: nothing here may throw into the window for a file that is broken, gone or locked (null or empty instead); nothing shows a window unless
it is said to; no process with a visible console; handles are always closed; thousands of thumbnails in a row do not grow the memory.
