using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace OddExplorer.Shell;

/// <summary>Who adds entries for a kind of file, read from the registry. The registry is only read here.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class MenuSources
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ExecuteInfo
    {
        public int Size;
        public uint Mask;
        public nint Owner, Verb, File, Parameters, Folder;
        public int Show;
        public nint Instance, IdList, Class, ClassKey;
        public uint HotKey;
        public nint Icon, Process;
    }

    [DllImport("shell32")] private static extern bool ShellExecuteExW(ExecuteInfo* info);

    /// <summary>The menu of the empty space in a folder.</summary>
    internal static Com Background(string folder)
    {
        nint id = 0, pointer = 0, menu = 0;
        uint got;
        if (Win.SHParseDisplayName(folder.Replace('/', '\\'), 0, &id, 0, &got) < 0) return default;
        try
        {
            Guid wanted = Win.ShellFolder, context = Win.ContextMenu;
            if (Win.SHBindToObject(0, id, 0, &wanted, &pointer) < 0) return default;
            using var shellFolder = new Com(pointer);
            _ = ((delegate* unmanaged<nint, nint, Guid*, nint*, int>)shellFolder[8])(shellFolder.Pointer, 0, &context, &menu);
            return new Com(menu);
        }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    /// <summary>The extensions for these files, each on its own.</summary>
    internal static IReadOnlyList<WindowsMenu.Source> Of(IReadOnlyList<string> paths, string? background)
    {
        var sources = new Dictionary<Guid, WindowsMenu.Source>();
        foreach (string kind in Kinds(paths, background))
        {
            using var handlers = Registry.ClassesRoot.OpenSubKey(kind + @"\shellex\ContextMenuHandlers");
            foreach (string name in handlers?.GetSubKeyNames() ?? [])
            {
                using var handler = handlers!.OpenSubKey(name);
                // The class is the name of the key, or its value.
                if (Guid.TryParse(name, out Guid id) || Guid.TryParse(handler?.GetValue(null) as string, out id))
                    sources.TryAdd(id, new WindowsMenu.Source(id.ToString("B"), () => Create(id, kind, paths, background)));
            }
        }
        return [.. sources.Values];
    }

    private static Com Create(Guid classId, string kind, IReadOnlyList<string> paths, string? background)
    {
        nint pointer = 0, folder = 0;
        Guid wanted = Win.ShellExtInit;
        if (Win.CoCreateInstance(&classId, 0, 1 | 4, &wanted, &pointer) < 0) return default;
        using var extension = new Com(pointer);
        using var data = paths.Count > 0 ? Selection.Data(paths) : default;
        using var key = Registry.ClassesRoot.OpenSubKey(kind);
        uint got;
        if (paths.Count == 0) _ = Win.SHParseDisplayName(background!, 0, &folder, 0, &got);
        try
        {
            nint handle = key?.Handle.DangerousGetHandle() ?? 0;
            return ((delegate* unmanaged<nint, nint, nint, nint, int>)extension[3])(extension.Pointer, folder, data.Pointer, handle) >= 0 ? extension.As(Win.ContextMenu) : default;
        }
        finally { Marshal.FreeCoTaskMem(folder); }
    }

    /// <summary>Entries that are only a command line in the registry. Those with conditions are left out: only the shell can judge them.</summary>
    internal static IReadOnlyList<MenuEntry> PlainEntries(IReadOnlyList<string> paths, string? background, bool extended)
    {
        var entries = new Dictionary<string, MenuEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (string kind in Kinds(paths, background))
        {
            using var shell = Registry.ClassesRoot.OpenSubKey(kind + @"\shell");
            foreach (string verb in shell?.GetSubKeyNames() ?? [])
            {
                if (verb.Equals("printto", StringComparison.OrdinalIgnoreCase)) continue;   // for programs, not for people
                using var key = shell!.OpenSubKey(verb);
                using var command = key?.OpenSubKey("command");
                if (command is null || key!.GetValueNames().Any(name => name.ToLowerInvariant() is "legacydisable" or "programmaticaccessonly" or "appliesto" or "hidebasedonvelocityid" || !extended && name.Equals("Extended", StringComparison.OrdinalIgnoreCase))) continue;
                string label = MenuPart.Clean(Win.Resolve(key.GetValue("MUIVerb") as string ?? key.GetValue(null) as string ?? verb));
                if (label.Length == 0) continue;
                Pixels? icon = null;
                if (key.GetValue("Icon") is string { Length: > 0 } place)
                {
                    int comma = place.LastIndexOf(',');
                    bool hasNumber = int.TryParse(place.AsSpan(comma + 1), out int index) && comma > 0;
                    icon = WindowsPictures.FromIconFile((hasNumber ? place[..comma] : place).Trim('"', ' '), hasNumber ? index : 0, 16);
                }
                entries.TryAdd(verb, new MenuEntry(label, verb.ToLowerInvariant(), icon, (owner, _, _) =>
                    MenuThread.Free().PostAndReturn(() => { foreach (string path in paths.Count > 0 ? paths : [background!]) Execute(owner, kind, verb, path); })));
            }
        }
        return [.. entries.Values];
    }

    private static void Execute(nint owner, string kind, string verb, string path)
    {
        using var key = Registry.ClassesRoot.OpenSubKey(kind);
        if (key is null) return;
        fixed (char* name = verb, file = path)
        {
            // Look the command up in this key, and wait until the program is started.
            var info = new ExecuteInfo { Size = sizeof(ExecuteInfo), Mask = 0x3 | 0x100, Owner = owner, Verb = (nint)name, File = (nint)file, Show = 1, ClassKey = key.Handle.DangerousGetHandle() };
            ShellExecuteExW(&info);
        }
    }

    /// <summary>The keys in HKEY_CLASSES_ROOT that stand for all of these files.</summary>
    internal static IReadOnlyList<string> Kinds(IReadOnlyList<string> paths, string? background)
    {
        if (paths.Count == 0) return background is null ? [] : [@"Directory\Background"];
        if (paths.All(Directory.Exists))
            return paths.All(path => Path.GetPathRoot(path) == path) ? ["Drive", "Folder"] : ["Directory", "Folder", "AllFilesystemObjects"];
        var kinds = new List<string>();
        string extension = Path.GetExtension(paths[0]).ToLowerInvariant();
        if (extension.Length > 1 && paths.All(path => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        {
            using var choice = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{extension}\UserChoice");
            using var own = Registry.ClassesRoot.OpenSubKey(extension);
            if ((choice?.GetValue("ProgId") ?? own?.GetValue(null)) is string { Length: > 0 } program) kinds.Add(program);
            kinds.Add(@"SystemFileAssociations\" + extension);
            if (own?.GetValue("PerceivedType") is string { Length: > 0 } type) kinds.Add(@"SystemFileAssociations\" + type);
        }
        if (!paths.Any(Directory.Exists)) kinds.Add("*");
        kinds.Add("AllFilesystemObjects");
        return kinds;
    }
}
