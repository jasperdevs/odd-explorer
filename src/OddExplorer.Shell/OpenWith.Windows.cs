using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OddExplorer.Shell;

[SupportedOSPlatform("windows")]
internal static unsafe class WindowsOpenWith
{
    private const int Recommended = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAsInfo { public nint File, Class; public int Flags; }

    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHAssocEnumHandlers(string extension, int filter, nint* result);
    [DllImport("shell32")] private static extern int SHOpenWithDialog(nint owner, OpenAsInfo* info);
    [DllImport("shlwapi", CharSet = CharSet.Unicode)] private static extern int AssocQueryStringW(uint flags, int what, string extension, string? verb, char* result, uint* length);

    private static readonly ShellThreads Threads = new("Open with", 2, TimeSpan.FromSeconds(30));

    internal static IReadOnlyList<AppChoice> For(string path)
    {
        string extension = Path.GetExtension(path);
        if (extension.Length < 2 || Directory.Exists(path)) return [];
        return Threads.Run(() =>
        {
            // The default app by its program, by its id (apps from the Store), or by its name.
            string? program = Ask(extension, 2), id = Ask(extension, 21), title = Ask(extension, 4);
            var found = new List<(string Name, string Title, Pixels? Icon)>();
            Each(extension, handler =>
            {
                if (Text(handler, 3) is not { Length: > 0 } name || Text(handler, 4) is not { Length: > 0 } label) return true;
                if (found.All(app => app.Title != label)) found.Add((name, label, Icon(handler, name)));
                return true;
            });
            int first = found.FindIndex(app => Same(app.Name, program) || Same(app.Name, id));
            if (first < 0) first = found.FindIndex(app => Same(app.Title, title));
            if (first > 0) (found[0], found[first]) = (found[first], found[0]);
            return found.Select((app, i) => new AppChoice(app.Title, app.Icon, i == 0 && first >= 0, paths => Open(extension, app.Name, paths))).ToArray();
        }) ?? [];

        static bool Same(string a, string? b) => b is { Length: > 0 } && a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    private static void Open(string extension, string name, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        // Not waited for: a slow app must not hold up the window.
        _ = Task.Run(() => Threads.Run(() =>
        {
            Each(extension, handler =>
            {
                if (Text(handler, 3) != name) return true;
                using var data = Selection.Data(paths);
                if (!data.IsNull) _ = ((delegate* unmanaged<nint, nint, int>)handler[8])(handler.Pointer, data.Pointer);
                return false;
            });
            return true;
        }));
    }

    private static void Each(string extension, Func<Com, bool> look)
    {
        nint pointer = 0;
        if (SHAssocEnumHandlers(extension, Recommended, &pointer) < 0) return;
        using var list = new Com(pointer);
        for (bool more = true; more;)
        {
            nint item = 0;
            uint got = 0;
            if (((delegate* unmanaged<nint, uint, nint*, uint*, int>)list[3])(list.Pointer, 1, &item, &got) != 0 || got == 0) return;
            using var handler = new Com(item);
            more = look(handler);
        }
    }

    private static string? Text(Com handler, int slot)
    {
        nint text = 0;
        return ((delegate* unmanaged<nint, nint*, int>)handler[slot])(handler.Pointer, &text) >= 0 ? Win.TakeString(text) : null;
    }

    private static Pixels? Icon(Com handler, string name)
    {
        // Apps from the Store have an id with a "!" and are found in the shell's folder of apps.
        if (name.Contains('!') && WindowsPictures.PictureHere(@"shell:AppsFolder\" + name, 32) is { } app) return app;
        nint text = 0;
        int index = 0;
        if (((delegate* unmanaged<nint, nint*, int*, int>)handler[5])(handler.Pointer, &text, &index) >= 0 && Win.TakeString(text) is { Length: > 0 } place)
        {
            place = Win.Resolve(place);
            if (WindowsPictures.FromIconFile(place, index, 32) is { } icon) return icon;
            if (Path.IsPathFullyQualified(place) && WindowsPictures.PictureHere(place, 32) is { } picture) return picture;
        }
        return Path.IsPathFullyQualified(name) ? WindowsPictures.IconHere(name, 32) : null;
    }

    private static string? Ask(string extension, int what)
    {
        char* buffer = stackalloc char[1024];
        uint length = 1024;
        return AssocQueryStringW(0, what, extension, null, buffer, &length) == 0 ? new string(buffer) : null;
    }

    internal static bool Choose(nint ownerWindow, string path)
    {
        if (!File.Exists(path)) return false;
        fixed (char* file = path)
        {
            // "Always use this app" may be ticked there, and the app is started.
            var info = new OpenAsInfo { File = (nint)file, Flags = 1 | 4 };
            // 0x800704C7: the user changed their mind, but the dialog was there.
            return SHOpenWithDialog(ownerWindow, &info) is >= 0 or unchecked((int)0x800704C7);
        }
    }
}
