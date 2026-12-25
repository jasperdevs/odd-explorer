using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>
/// The libraries that nearly every Linux desktop has: GIO (kinds of files, apps), gdk-pixbuf (pictures, SVG icons), cairo and
/// poppler (PDF). Where one is missing the call ends in a DllNotFoundException, and the caller gives back nothing.
/// https://docs.gtk.org/gio/ https://docs.gtk.org/gdk-pixbuf/ https://poppler.freedesktop.org/api/glib/
/// </summary>
internal static unsafe class Glib
{
    private const string G = "libglib-2.0.so.0", Object = "libgobject-2.0.so.0", Gio = "libgio-2.0.so.0", Pixbuf = "libgdk_pixbuf-2.0.so.0";

    [StructLayout(LayoutKind.Sequential)]
    internal struct List { public nint Data; public List* Next, Previous; }

    [DllImport(G)] internal static extern void g_free(nint memory);
    [DllImport(G)] internal static extern void g_clear_error(nint* error);
    [DllImport(G)] internal static extern nint g_filename_to_uri(byte* path, nint host, nint* error);
    [DllImport(G)] internal static extern nint g_get_user_special_dir(int kind);
    [DllImport(G)] internal static extern List* g_list_append(List* list, nint data);
    [DllImport(G)] internal static extern void g_list_free(List* list);
    [DllImport(Object)] internal static extern void g_object_unref(nint item);
    [DllImport(Object)] internal static extern int g_type_check_instance_is_a(nint item, nuint type);

    [DllImport(Gio)] internal static extern nint g_content_type_guess(byte* name, byte* data, nuint length, int* uncertain);
    [DllImport(Gio)] internal static extern nint g_content_type_get_icon(byte* type);
    [DllImport(Gio)] internal static extern int g_content_type_is_a(byte* type, byte* parent);
    [DllImport(Gio)] internal static extern nuint g_themed_icon_get_type();
    [DllImport(Gio)] internal static extern nint* g_themed_icon_get_names(nint icon);
    [DllImport(Gio)] internal static extern nint g_icon_to_string(nint icon);
    [DllImport(Gio)] internal static extern List* g_app_info_get_all_for_type(byte* type);
    [DllImport(Gio)] internal static extern nint g_app_info_get_default_for_type(byte* type, int mustTakeAddresses);
    [DllImport(Gio)] internal static extern nint g_app_info_get_id(nint app);
    [DllImport(Gio)] internal static extern nint g_app_info_get_display_name(nint app);
    [DllImport(Gio)] internal static extern nint g_app_info_get_icon(nint app);
    [DllImport(Gio)] internal static extern int g_app_info_should_show(nint app);
    [DllImport(Gio)] internal static extern int g_app_info_launch_uris(nint app, List* uris, nint context, nint* error);
    [DllImport(Gio)] internal static extern nint g_desktop_app_info_new(byte* id);
    [DllImport(Gio)] internal static extern int g_desktop_app_info_get_boolean(nint app, byte* key);
    [DllImport(Gio)] internal static extern nint g_settings_schema_source_get_default();
    [DllImport(Gio)] internal static extern nint g_settings_schema_source_lookup(nint source, byte* id, int recursive);
    [DllImport(Gio)] internal static extern int g_settings_schema_has_key(nint schema, byte* name);
    [DllImport(Gio)] internal static extern void g_settings_schema_unref(nint schema);
    [DllImport(Gio)] internal static extern nint g_settings_new(byte* id);
    [DllImport(Gio)] internal static extern nint g_settings_get_string(nint settings, byte* key);

    [DllImport(Pixbuf)] internal static extern nint gdk_pixbuf_get_file_info(byte* path, int* width, int* height);
    [DllImport(Pixbuf)] internal static extern nint gdk_pixbuf_new_from_file_at_scale(byte* path, int width, int height, int keepRatio, nint* error);
    [DllImport(Pixbuf)] internal static extern nint gdk_pixbuf_apply_embedded_orientation(nint picture);
    [DllImport(Pixbuf)] internal static extern int gdk_pixbuf_get_width(nint picture);
    [DllImport(Pixbuf)] internal static extern int gdk_pixbuf_get_height(nint picture);
    [DllImport(Pixbuf)] internal static extern int gdk_pixbuf_get_rowstride(nint picture);
    [DllImport(Pixbuf)] internal static extern int gdk_pixbuf_get_n_channels(nint picture);
    [DllImport(Pixbuf)] internal static extern byte* gdk_pixbuf_get_pixels(nint picture);
    [DllImport(Pixbuf)] internal static extern int gdk_pixbuf_savev(nint picture, byte* path, byte* type, nint* keys, nint* values, nint* error);

    /// <summary>UTF-8 with a zero at the end, for "fixed".</summary>
    internal static byte[] Utf8(string text) => [.. System.Text.Encoding.UTF8.GetBytes(text), 0];

    /// <summary>A text that belongs to us and is freed here.</summary>
    internal static string? Take(nint text)
    {
        string? result = Marshal.PtrToStringUTF8(text);
        g_free(text);
        return result;
    }

    /// <summary>The address in the way every program here writes it, which decides the name of the thumbnail.</summary>
    internal static string? Uri(string path)
    {
        fixed (byte* name = Utf8(path)) return Take(g_filename_to_uri(name, 0, null));
    }

    /// <summary>"image/png" from the name, and from the first bytes where the name does not say enough.</summary>
    internal static string KindOf(string path, bool look)
    {
        if (look && Directory.Exists(path)) return "inode/directory";
        int uncertain = 0;
        string? kind;
        fixed (byte* name = Utf8(Path.GetFileName(path)))
        {
            kind = Take(g_content_type_guess(name, null, 0, &uncertain));
            if (look && uncertain != 0)
            {
                byte[] start = Quiet.Try(() => { using var file = File.OpenRead(path); byte[] data = new byte[4096]; return data[..file.ReadAtLeast(data, 4096, false)]; }, []);
                if (start.Length > 0)
                    fixed (byte* data = start) kind = Take(g_content_type_guess(name, data, (nuint)start.Length, &uncertain)) ?? kind;
            }
        }
        return kind ?? "application/octet-stream";
    }

    internal static bool IsKind(string kind, string parent)
    {
        fixed (byte* a = Utf8(kind), b = Utf8(parent)) return g_content_type_is_a(a, b) != 0;
    }

    /// <summary>Names in the icon theme, the best first; or the path of a picture. The icon stays.</summary>
    internal static IReadOnlyList<string> IconNames(nint icon)
    {
        if (icon == 0) return [];
        if (g_type_check_instance_is_a(icon, g_themed_icon_get_type()) == 0) return Take(g_icon_to_string(icon)) is { } text ? [text] : [];
        var names = new List<string>();
        for (nint* name = g_themed_icon_get_names(icon); name != null && *name != 0; name++) names.Add(Marshal.PtrToStringUTF8(*name)!);
        return names;
    }

    /// <summary>A setting of GNOME. A schema that is not installed would end our process, so that is asked first.</summary>
    internal static string? Setting(string schema, string key)
    {
        nint source = g_settings_schema_source_get_default();
        if (source == 0) return null;
        fixed (byte* id = Utf8(schema), name = Utf8(key))
        {
            nint found = g_settings_schema_source_lookup(source, id, 1);
            if (found == 0) return null;
            bool has = g_settings_schema_has_key(found, name) != 0;
            g_settings_schema_unref(found);
            if (!has) return null;
            nint settings = g_settings_new(id);
            string? value = Take(g_settings_get_string(settings, name));
            g_object_unref(settings);
            return value;
        }
    }

    /// <summary>A picture that fits into size x size and is never made larger, unless grow says so. The caller releases it.</summary>
    internal static nint LoadPicture(string path, int size, bool grow)
    {
        int width, height;
        fixed (byte* name = Utf8(path))
        {
            if (gdk_pixbuf_get_file_info(name, &width, &height) == 0) return 0;
            int box = grow ? size : Math.Min(size, Math.Max(width, height));
            nint picture = gdk_pixbuf_new_from_file_at_scale(name, box, box, 1, null);
            if (picture == 0) return 0;
            nint upright = gdk_pixbuf_apply_embedded_orientation(picture);
            if (upright == 0) return picture;
            g_object_unref(picture);
            return upright;
        }
    }

    /// <summary>gdk-pixbuf has red first and does not multiply with alpha.</summary>
    internal static Pixels ToPixels(nint picture)
    {
        int width = gdk_pixbuf_get_width(picture), height = gdk_pixbuf_get_height(picture), stride = gdk_pixbuf_get_rowstride(picture), channels = gdk_pixbuf_get_n_channels(picture);
        byte* from = gdk_pixbuf_get_pixels(picture);
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0, to = 0; y < height; y++)
        {
            byte* pixel = from + (long)y * stride;
            for (int x = 0; x < width; x++, pixel += channels, to += 4)
            {
                int alpha = channels == 4 ? pixel[3] : 255;
                pixels[to] = (byte)(pixel[2] * alpha / 255);
                pixels[to + 1] = (byte)(pixel[1] * alpha / 255);
                pixels[to + 2] = (byte)(pixel[0] * alpha / 255);
                pixels[to + 3] = (byte)alpha;
            }
        }
        return new Pixels(width, height, pixels);
    }
}
