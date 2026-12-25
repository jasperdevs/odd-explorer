using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>GIO reads mimeapps.list and the .desktop files, the same way as Files, Nemo and Thunar do.</summary>
internal static unsafe class LinuxOpenWith
{
    internal static IReadOnlyList<AppChoice> For(string path)
    {
        var apps = new List<AppChoice>();
        fixed (byte* kind = Glib.Utf8(Glib.KindOf(path, true)))
        {
            nint preferred = Glib.g_app_info_get_default_for_type(kind, 0);
            string? first = preferred == 0 ? null : Id(preferred);
            if (preferred != 0) { Add(preferred); Glib.g_object_unref(preferred); }
            var list = Glib.g_app_info_get_all_for_type(kind);
            for (var item = list; item != null; item = item->Next)
            {
                Add(item->Data);
                Glib.g_object_unref(item->Data);
            }
            Glib.g_list_free(list);

            void Add(nint app)
            {
                // Our own entry for folders is hidden, and offering ourselves makes no sense.
                if (Id(app) is not { } id || Marshal.PtrToStringUTF8(Glib.g_app_info_get_display_name(app)) is not { Length: > 0 } name) return;
                if (Glib.g_app_info_should_show(app) == 0 && id != first || id.StartsWith("oddexplorer-", StringComparison.Ordinal) || apps.Any(other => other.Name == name)) return;
                var icon = Quiet.Try(() => LinuxPictures.FromNames(Glib.IconNames(Glib.g_app_info_get_icon(app)), 32), null);
                apps.Add(new AppChoice(name, icon, id == first, paths => Quiet.Try(() => Open(id, paths))));
            }
        }
        return apps;

        static string? Id(nint app) => Marshal.PtrToStringUTF8(Glib.g_app_info_get_id(app));
    }

    internal static string? Hindrance(string path)
    {
        // Programs are started and not opened with another one.
        if (Directory.Exists(path) || OperatingSystem.IsLinux() && (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0) return null;
        fixed (byte* kind = Glib.Utf8(Glib.KindOf(path, true)), key = "Terminal\0"u8)
        {
            nint app = Glib.g_app_info_get_default_for_type(kind, 0);
            if (app == 0) return "";
            try
            {
                return Glib.g_desktop_app_info_get_boolean(app, key) != 0 && !LinuxWindows.HasTerminal ? Marshal.PtrToStringUTF8(Glib.g_app_info_get_display_name(app)) ?? "" : null;
            }
            finally { Glib.g_object_unref(app); }
        }
    }

    private static void Open(string id, IReadOnlyList<string> paths)
    {
        fixed (byte* name = Glib.Utf8(id))
        {
            nint app = Glib.g_desktop_app_info_new(name);
            if (app == 0) return;
            Glib.List* uris = null;
            nint[] texts = [.. paths.Select(path => Marshal.StringToCoTaskMemUTF8(Glib.Uri(path) ?? FileClipboardFormats.ToUri(path)))];
            foreach (nint text in texts) uris = Glib.g_list_append(uris, text);
            Glib.g_app_info_launch_uris(app, uris, 0, null);
            Glib.g_list_free(uris);
            foreach (nint text in texts) Marshal.FreeCoTaskMem(text);
            Glib.g_object_unref(app);
        }
    }
}
