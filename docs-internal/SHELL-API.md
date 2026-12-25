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
    bool ShowProperties(nint ownerWindow, IReadOnlyList<string> paths);   // Windows, Mac. Linux has our own window
    bool OpenTerminal(string folder);
    bool RunAsAdministrator(string path);               // Windows
    bool MapNetworkDrive(nint ownerWindow);             // Windows; on the window's thread, returns when the dialog is closed
}

public static class Permissions                              // Linux. None of it on the window's thread
{
    IUnixFiles? Files;                                  // null on Windows and macOS. Read, names of owner and group, WhyNot, Set. Never through a link
    Access Of(mode, isFolder, who);  UnixFileMode With(mode, isFolder, who, access);  WithProgram(mode, runs);     // special bits stay
    PermissionProblem? Change(files, path, wanted);     // reads before and after
    InsideCount Count(files, paths, withThem, so, ct);  InsideChange ChangeInside(files, folder, chosen, so, ct);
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

// What is dragged or copied without being a file: WindowsLoose.From(pointer) / OnClipboard(), MacLoose.Dragged() / OnClipboard(), new LinuxLoose(has, get)
public abstract class LooseSource : IDisposable              // made and closed on the window's thread
{
    IReadOnlyList<LooseKind> Kinds;  // Files, Picture, Address, Text. Reads nothing
    bool Begin(LooseFolder folder);  // in the drop. true: Receive runs on another thread. false: Receive has to run right here, before the drop is answered
    void Receive(LooseFolder folder);                        // throws only when canceled or when the folder can't be written
    (byte[] Data, string Extension)? Picture();  (string Address, string? Title)? Address();  string? Text();
}
public sealed class LooseFolder(string target, CancellationToken cancel, Action? changed)    // hidden, in the target
{
    IReadOnlyList<string> Results;   // complete files and folders in it, to be copied to their place
    IReadOnlyList<LooseProblem> Problems;  int Items, ItemsDone;  long Bytes, BytesDone;  void Delete();
}
public static class WebLinks { (string Name, byte[] Content)? Make(string address, string? title); }     // .url, .webloc or .desktop

public static class CloudFiles                               // Windows (Cloud Files API) and macOS. None of it on the window's thread
{
    bool IsSynced(string folder);    // once for a folder. false for nearly all, and then nothing else has to be asked
    CloudFacts Look(string path, bool isFolder);   // State None, Here, Online, Kept or Syncing; CanKeep, CanDownload, CanFree. Downloads nothing
    bool Keep(string path, bool on = true);  bool FreeUp(string path);     // the program of the cloud does it later
}
public sealed class Phones(IPhoneLink link, TimeSpan? patience)   // phones and cameras without a drive. Phones.Current is the system's. None of it on the window's thread
{
    event Action? Changed;           // one came or went, on any thread. Not on Linux
    IReadOnlyList<Phone> Connected();                        // Id, Name, Kind, and Folder on Linux: then it is an ordinary folder, and nothing below is needed
    IReadOnlyList<PhoneItem> Read(string phone, string inside, CancellationToken ct);   // "Internal storage/DCIM". Throws PhoneException: Locked, Gone, Missing, NoAnswer, BrokeOff
    PhoneItem Now(phone, inside, item, ct);                  // the same file with the id that it has now
    byte[]? Picture(phone, item, ct);  void Copy(phone, item, Stream output, ct);
    static Phone? AtFolder(string path);                     // Linux: the phone that a mounted folder is
}
public sealed class PhoneSource(string phone, string inside, items, Phones? phones) : LooseSource;   // copying out, then Arrive. What did not come is in its Problems
public interface IPhoneLink;         // the calls themselves, each may hang. Tests have MadeUpPhone.cs

public static class FolderPictures { Pixels? Of(string folder, int size, CancellationToken ct); }   // null: only the icon. Not in the network

public static class SystemActions                            // what the system does with files. Can... is quick enough for a menu
{
    bool CanShare(files);  Task<bool> ShareAsync(nint window, files);      // Windows 10 2004 and later, macOS. On the window's thread
    bool CanPrint(files);  bool Print(nint window, files);   // can take long on Windows and Linux. macOS: on the window's thread
    string? Printer();               // Linux only: it prints without a window of its own, so ask first and name the printer
    bool CanBeBackground(string file);  bool SetBackground(string file);   // macOS: on the window's thread
}
public static class PictureTurner { bool CanTurn(string path); }           // JPEG and PNG, by the name
public sealed class TurnedPictures(paths of one folder, bool right) : LooseSource;   // then a copy with Choice.Replace, so undo has the old ones
public static class NewFiles { IReadOnlyList<NewFileKind> Kinds(); }       // not on the window's thread. ShellNew on Windows, templates on Linux, none on macOS
public sealed record NewFileKind(string Name, string Extension, string? FileName) { byte[]? Content(); }

public static class FileFacts
{
    IReadOnlyList<string> Names;   // Title, Artist, Album, Author, Size, Length, Pages, Taken, Camera, Company, Version: fixed English keys, to translate
    IReadOnlyList<(string Name, string Value)> Read(string path, CancellationToken ct);
}
```
