using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace OddExplorer.Shell;

/// <summary>Files as the shell counts them. They can be in different folders, as search results are.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class Selection
{
    internal static readonly Guid ForData = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4"), ForWindow = new("3981e225-f559-11d3-8e3a-00c04f6837d5");

    [DllImport("shell32")] private static extern int SHCreateShellItemArrayFromIDLists(uint count, nint* idLists, nint* array);

    [DllImport("shell32")] private static extern int SHCreateDefaultContextMenu(DefaultMenu* menu, Guid* id, nint* result);

    [StructLayout(LayoutKind.Sequential)]
    private struct DefaultMenu { public nint Owner, Callback, FolderId, Folder; public uint Count; public nint* Items; public nint Association; public uint KeyCount; public nint* Keys; }

    /// <summary>The data object or the menu of these files, or nothing when one of them is gone.</summary>
    internal static Com Bind(IReadOnlyList<string> paths, Guid handler, Guid wanted)
    {
        nint[] ids = new nint[paths.Count];
        try
        {
            for (int i = 0; i < ids.Length; i++)
            {
                nint id;
                uint got;
                if (Win.SHParseDisplayName(paths[i].Replace('/', '\\'), 0, &id, 0, &got) < 0) return default;
                ids[i] = id;
            }
            nint array = 0, result = 0;
            fixed (nint* first = ids)
                if (SHCreateShellItemArrayFromIDLists((uint)ids.Length, first, &array) < 0) return default;
            using var items = new Com(array);
            if (handler == ForWindow && paths.Any(path => !string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(paths[0]), StringComparison.OrdinalIgnoreCase)))
            {
                // Files of different folders have no folder that could make the menu. The desktop is above all of them, but it has to
                // be told which entries belong to these files.
                nint pointer;
                if (Win.SHGetDesktopFolder(&pointer) < 0) return default;
                using var desktop = new Com(pointer);
                RegistryKey[] keys = [.. MenuSources.Kinds(paths, null).Select(kind => Registry.ClassesRoot.OpenSubKey(kind)).OfType<RegistryKey>()];
                nint[] handles = [.. keys.Select(key => key.Handle.DangerousGetHandle())];
                fixed (nint* first = ids, firstKey = handles)
                {
                    var menu = new DefaultMenu { Folder = pointer, Count = (uint)ids.Length, Items = first, KeyCount = (uint)handles.Length, Keys = firstKey };
                    _ = SHCreateDefaultContextMenu(&menu, &wanted, &result);
                }
                foreach (var key in keys) key.Dispose();
                return new Com(result);
            }
            _ = ((delegate* unmanaged<nint, nint, Guid*, Guid*, nint*, int>)items[3])(items.Pointer, 0, &handler, &wanted, &result);
            return new Com(result);
        }
        finally { foreach (nint id in ids) Marshal.FreeCoTaskMem(id); }
    }

    internal static Com Data(IReadOnlyList<string> paths) => Bind(paths, ForData, Win.DataObject);
}
