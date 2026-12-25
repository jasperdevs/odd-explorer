# src/OddExplorer.Shell: the public API

Namespace `OddExplorer.Shell`, targets `net9.0` and `net9.0-windows10.0.19041.0`. Nothing here throws for files that are broken, gone or
locked: null, false or an empty list instead. Slow calls belong on another thread than the window's.

```csharp
public sealed record Pixels(int Width, int Height, byte[] Bgra);   // BGRA, premultiplied, top line first, no gaps between lines

public static class FilePictures
{
    string IconKey(string path, bool isFolder);            // quick, any thread; the same key = the same icon. Cache by (key, size)
    Pixels? Icon(string path, bool isFolder, int size);    // size x size; the path need not exist unless the key is a path
    Pixels? Thumbnail(string path, int size, bool onlyCached, CancellationToken ct);  // fits in size x size, upright; null = show the icon
}

public static class SystemMenu
{
    Task<MenuSession?> OpenAsync(IReadOnlyList<string> paths, string? folderBackground, bool extended, CancellationToken ct);
        // no paths = the empty space of folderBackground. null = nothing, or it took too long. Always null on macOS
}
public sealed class MenuSession : IDisposable { IReadOnlyList<MenuEntry> Entries; }   // dispose when the menu closed, also right after Invoke
public sealed class MenuEntry
{
    string Text; string? Verb;       // Verb in small letters: open, cut, copy, paste, delete, rename, properties, link...: leave out what our menu has
    Pixels? Icon; bool IsSeparator, IsEnabled, IsChecked, IsDefault;
    bool HasChildren;                // without loading them
    IReadOnlyList<MenuEntry> Children;   // loaded when first asked: not on the window's thread. Empty after 3 s; ask again later
    void Invoke(nint ownerWindow, int x, int y);   // screen pixels; does not wait
}

public sealed record AppChoice(string Name, Pixels? Icon, bool IsDefault, Action<IReadOnlyList<string>> Open);   // icon 32 x 32
public static class OpenWith
{
    IReadOnlyList<AppChoice> For(string path);          // the default one first
    bool Choose(nint ownerWindow, string path);         // the system's own dialog; Windows only
}

public static class FileClipboardFormats
{
    const string WindowsFiles = "FileDrop", WindowsEffect = "Preferred DropEffect", Gnome, Kde, UriList, Mac;
    IReadOnlyList<string> Formats;                      // what Read asks for on this system
    IReadOnlyList<(string Format, byte[] Data)> Make(IReadOnlyList<string> paths, bool cut);
        // WPF: SetData(format, new MemoryStream(data)). macOS: one clipboard item per line of the data
    (IReadOnlyList<string> Paths, bool Cut)? Read(Func<string, byte[]?> get);
    void TellSourceItWasMoved();                        // Windows, on the window's thread, after ALL cut files were moved
}

public static class SystemWindows
{
    bool ShowProperties(nint ownerWindow, IReadOnlyList<string> paths);   // Windows, Linux (when a file manager answers)
    bool OpenTerminal(string folder);
    bool RunAsAdministrator(string path);               // Windows
    bool MapNetworkDrive(nint ownerWindow);             // Windows; on the window's thread, returns when the dialog is closed
}

public static class DefaultForFolders
{
    bool IsPossible;  bool IsOn;                        // not possible on macOS
    void TurnOn(string program);  void TurnOff();       // call TurnOff when the app is removed
    string FolderFrom(string argument);                 // the folder in an argument we were started with. "::{...}" is a virtual
                                                        // folder like the Recycle Bin: hand it to explorer.exe
}

public sealed class PdfPages : IDisposable
{
    static PdfPages? Open(string path);  int Count;
    (double Width, double Height) Size(int page);       // points; pages count from 0
    Pixels? Render(int page, int width, CancellationToken ct);
}

public sealed class VideoPlayer : IDisposable                // videos and sounds, played by the system
{
    static bool CanPlay;             // macOS; Linux with GStreamer. Windows: false
    static VideoPlayer? Open(string path, CancellationToken ct = default);   // paused on its first picture, which Take has at once.
                                     // null = can't be played. NEVER wait for it on the window's thread: macOS needs that one meanwhile
    int Width, Height;               // upright, at most 1920; 0 for a sound
    TimeSpan Length;                 // zero when unknown
    TimeSpan Position { get; set; }  // exact; set it as often as a slider moves, only the last one counts
    double Volume { get; set; }      // 0 to 1
    bool IsPlaying;  void Play();  void Pause();     // none of these waits. Play at the end starts again
    event Action? FrameReady, Ended, Failed;         // on a thread of the player: post to the window, do not wait for it
    bool Take(ref byte[]? bgra, out int width, out int height, out int stride);
        // the newest picture, false when there is no newer one. Arrays are exchanged: give the last one back, keep none
}

public static class FileFacts
{
    IReadOnlyList<string> Names;   // Title, Artist, Album, Author, Size, Length, Pages, Taken, Camera, Company, Version: fixed English keys, to translate
    IReadOnlyList<(string Name, string Value)> Read(string path, CancellationToken ct);
}
```
