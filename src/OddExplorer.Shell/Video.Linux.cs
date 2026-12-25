using System.Runtime.InteropServices;

namespace OddExplorer.Shell;

/// <summary>
/// GStreamer's playbin, which finds the decoders and the sound output. The pictures go to us instead of to a window.
/// https://gstreamer.freedesktop.org/documentation/playback/playbin.html https://gstreamer.freedesktop.org/documentation/app/appsink.html
/// </summary>
internal sealed unsafe class LinuxVideo : VideoEngine
{
    private const string Core = "libgstreamer-1.0.so.0", App = "libgstapp-1.0.so.0", GObject = "libgobject-2.0.so.0";
    private const int StateNull = 1, StatePaused = 3, StatePlaying = 4, TimeFormat = 3;
    private const uint End = 1, Error = 2, Application = 1 << 14, Element = 1 << 15, Tags = 80 << 8 | 0b11110, DurationChanged = 1 << 18, AsyncDone = 1 << 21;

    // The first three functions of GstAppSinkCallbacks, then room for those of later versions.
    [StructLayout(LayoutKind.Sequential)] private struct Callbacks { public nint End, FirstSample, Sample; public fixed long More[8]; }
    [StructLayout(LayoutKind.Sequential)] private struct Map { public nint Memory; public int Flags; public byte* Data; public nuint Size, Room; public fixed long More[8]; }
    [StructLayout(LayoutKind.Sequential)] private struct Value { public nuint Type; public long A, B; }

    [DllImport(Core)] private static extern int gst_init_check(nint count, nint arguments, nint error);
    [DllImport(Core)] private static extern nint gst_element_factory_make(byte* factory, byte* name);
    [DllImport(Core)] private static extern nint gst_parse_bin_from_description(byte* description, int openPads, nint* error);
    [DllImport(Core)] private static extern nint gst_bin_get_by_name(nint bin, byte* name);
    [DllImport(Core)] private static extern nint gst_object_ref_sink(nint item);
    [DllImport(Core)] private static extern void gst_object_unref(nint item);
    [DllImport(Core)] private static extern void gst_mini_object_unref(nint item);
    [DllImport(Core)] private static extern void gst_util_set_object_arg(nint item, byte* name, byte* value);
    [DllImport(Core)] private static extern int gst_element_set_state(nint element, int state);
    [DllImport(Core)] private static extern int gst_element_get_state(nint element, int* state, int* pending, ulong limit);
    [DllImport(Core)] private static extern int gst_element_seek_simple(nint element, int format, int flags, long position);
    [DllImport(Core)] private static extern int gst_element_query_position(nint element, int format, long* position);
    [DllImport(Core)] private static extern int gst_element_query_duration(nint element, int format, long* length);
    [DllImport(Core)] private static extern nint gst_element_get_bus(nint element);
    [DllImport(Core)] private static extern nint gst_bus_timed_pop_filtered(nint bus, ulong limit, uint kinds);
    [DllImport(Core)] private static extern int gst_bus_post(nint bus, nint message);
    [DllImport(Core)] private static extern nint gst_message_new_application(nint source, nint structure);
    [DllImport(Core)] private static extern nint gst_message_get_structure(nint message);
    [DllImport(Core)] private static extern nint gst_structure_new_empty(byte* name);
    [DllImport(Core)] private static extern nint gst_structure_to_string(nint structure);
    [DllImport(Core)] private static extern int gst_structure_get_int(nint structure, byte* name, int* value);
    [DllImport(Core)] private static extern nint gst_caps_get_structure(nint caps, uint index);
    [DllImport(Core)] private static extern nint gst_sample_get_buffer(nint sample);
    [DllImport(Core)] private static extern nint gst_sample_get_caps(nint sample);
    [DllImport(Core)] private static extern int gst_buffer_map(nint buffer, Map* map, int flags);
    [DllImport(Core)] private static extern void gst_buffer_unmap(nint buffer, Map* map);
    [DllImport(Core)] private static extern nint gst_element_get_static_pad(nint element, byte* name);
    [DllImport(Core)] private static extern nint gst_pad_get_sticky_event(nint pad, uint kind, uint index);
    [DllImport(Core)] private static extern void gst_event_parse_tag(nint said, nint* list);
    [DllImport(Core)] private static extern int gst_tag_list_get_string(nint list, byte* name, nint* value);
    [DllImport(App)] private static extern void gst_app_sink_set_callbacks(nint sink, Callbacks* callbacks, nint data, nint destroyed);
    [DllImport(App)] private static extern nint gst_app_sink_pull_preroll(nint sink);
    [DllImport(App)] private static extern nint gst_app_sink_pull_sample(nint sink);
    [DllImport(GObject)] private static extern nint g_value_init(Value* value, nuint type);
    [DllImport(GObject)] private static extern void g_value_unset(Value* value);
    [DllImport(GObject)] private static extern void g_value_set_double(Value* value, double number);
    [DllImport(GObject)] private static extern void g_value_set_object(Value* value, nint item);
    [DllImport(GObject)] private static extern void g_object_set_property(nint item, byte* name, Value* value);

    // Nothing is started for this question: the first start of GStreamer can take a second.
    internal static bool IsHere => NativeLibrary.TryLoad(Core, out _) && NativeLibrary.TryLoad(App, out _);

    private static readonly Lazy<bool> IsReady = new(() => gst_init_check(0, 0, 0) != 0);

    private nint _playbin, _bus;
    private GCHandle _self;
    // Wake comes from any thread, also while the player is closing.
    private readonly Lock _busGate = new();

    internal static LinuxVideo? Open(string path, CancellationToken ct)
    {
        if (!IsReady.Value) return null;
        // First with sound. If a sound card that does not work spoils it, a silent video is better than none.
        foreach (string parts in (string[])["video+audio+soft-volume+deinterlace", "video+deinterlace"])
        {
            var video = new LinuxVideo();
            if (Quiet.Try(() => video.Prepare(path, parts, ct), false)) return video;
            video.Free();
            if (ct.IsCancellationRequested) break;
        }
        return null;
    }

    private bool Prepare(string path, string parts, CancellationToken ct)
    {
        fixed (byte* kind = "playbin\0"u8) _playbin = gst_element_factory_make(kind, null);
        if (_playbin == 0) return false;
        gst_object_ref_sink(_playbin);
        nint pictures = MakeSink();
        if (pictures == 0) return false;
        gst_object_ref_sink(pictures);
        Set(_playbin, "video-sink"u8, pictures);
        gst_object_unref(pictures);
        fixed (byte* uri = Glib.Utf8(Glib.Uri(path) ?? FileClipboardFormats.ToUri(path)), flags = Glib.Utf8(parts), uriName = "uri\0"u8, flagsName = "flags\0"u8)
        {
            gst_util_set_object_arg(_playbin, uriName, uri);
            gst_util_set_object_arg(_playbin, flagsName, flags);
        }
        _bus = gst_element_get_bus(_playbin);

        // Paused means: decoded up to the first picture.
        if (gst_element_set_state(_playbin, StatePaused) == 0) return false;
        for (long until = Environment.TickCount64 + 10_000; ;)
        {
            int state, pending, result = gst_element_get_state(_playbin, &state, &pending, 50_000_000);
            if (!IsFine()) return false;
            // Reading the messages once more leaves none of the opening behind for the first jump.
            if (result == 1) { if (IsFine()) break; return false; }
            if (result == 0 || ct.IsCancellationRequested || Environment.TickCount64 > until) return false;
        }
        ReadLength();
        (Width, Height) = Frames.Size;
        return true;

        bool IsFine()
        {
            nint message;
            while ((message = gst_bus_timed_pop_filtered(_bus, 0, Error | Element)) != 0)
            {
                // Without the decoder for its pictures a video would go on as a sound.
                string? about = KindOf(message) == Element && gst_message_get_structure(message) is not 0 and var structure ? Glib.Take(gst_structure_to_string(structure)) : null;
                bool isBad = KindOf(message) == Error || about?.StartsWith("missing-plugin", StringComparison.Ordinal) == true && about.Contains("video/x-", StringComparison.Ordinal);
                gst_mini_object_unref(message);
                if (isBad) return false;
            }
            return true;
        }
    }

    /// <summary>Smaller first and then the colors, so that most of the work is done on fewer pixels.</summary>
    private nint MakeSink()
    {
        nint error = 0, bin, sink;
        fixed (byte* text = "videoscale ! video/x-raw,width=[1,1920],height=[1,1920],pixel-aspect-ratio=1/1 ! videoconvert ! video/x-raw,format=BGRA ! appsink name=pictures sync=true max-buffers=1 drop=true\0"u8)
            bin = gst_parse_bin_from_description(text, 1, &error);
        if (error != 0)
        {
            Glib.g_clear_error(&error);
            if (bin != 0) { gst_object_ref_sink(bin); gst_object_unref(bin); }
            return 0;
        }
        if (bin == 0) return 0;
        fixed (byte* name = "pictures\0"u8) sink = gst_bin_get_by_name(bin, name);
        _self = GCHandle.Alloc(this);
        var callbacks = new Callbacks { FirstSample = (nint)(delegate* unmanaged<nint, nint, int>)&FirstSample, Sample = (nint)(delegate* unmanaged<nint, nint, int>)&Sample };
        gst_app_sink_set_callbacks(sink, &callbacks, GCHandle.ToIntPtr(_self), 0);
        gst_object_unref(sink);
        return bin;
    }

    /// <summary>
    /// How many quarters to the right the pictures have to be turned, as a phone writes it into its videos. GStreamer hands it
    /// on in front of the pictures. Its own videoflip left them on their side.
    /// </summary>
    private static int TurnOf(nint sink)
    {
        nint pad;
        fixed (byte* name = "sink\0"u8) pad = gst_element_get_static_pad(sink, name);
        if (pad == 0) return 0;
        int turn = 0;
        for (uint i = 0; gst_pad_get_sticky_event(pad, Tags, i) is not 0 and var said; i++)
        {
            nint list = 0, value = 0;
            gst_event_parse_tag(said, &list);
            fixed (byte* name = "image-orientation\0"u8)
                if (list != 0 && gst_tag_list_get_string(list, name, &value) != 0)
                    turn = Glib.Take(value) switch { "rotate-90" => 1, "rotate-180" => 2, "rotate-270" => 3, _ => 0 };
            gst_mini_object_unref(said);
        }
        gst_object_unref(pad);
        return turn;
    }

    [UnmanagedCallersOnly] private static int FirstSample(nint sink, nint data) => Show(sink, gst_app_sink_pull_preroll(sink), data);
    [UnmanagedCallersOnly] private static int Sample(nint sink, nint data) => Show(sink, gst_app_sink_pull_sample(sink), data);

    /// <summary>On GStreamer's thread. An exception must not go through code that is not ours.</summary>
    private static int Show(nint sink, nint sample, nint data)
    {
        if (sample == 0) return 0;
        Quiet.Try(() => { if (GCHandle.FromIntPtr(data).Target is LinuxVideo video) video.Raise(() => video.Copy(sample, TurnOf(sink))); });
        gst_mini_object_unref(sample);
        return 0;
    }

    private void Copy(nint sample, int turn)
    {
        nint buffer = gst_sample_get_buffer(sample), caps = gst_sample_get_caps(sample);
        if (buffer == 0 || caps == 0) return;
        int width = 0, height = 0;
        nint structure = gst_caps_get_structure(caps, 0);
        fixed (byte* w = "width\0"u8, h = "height\0"u8)
            if (gst_structure_get_int(structure, w, &width) == 0 || gst_structure_get_int(structure, h, &height) == 0) return;
        Map map;
        if (gst_buffer_map(buffer, &map, 1) == 0) return;
        // Four bytes a pixel have no gaps between lines, unless somebody asked for them, and an appsink does not.
        if (width > 0 && height > 0 && map.Size >= (nuint)width * (nuint)height * 4) Frames.Put(map.Data, width, height, width * 4, turn);
        gst_buffer_unmap(buffer, &map);
    }

    /// <summary>In GstMessage, right after the 64 bytes that all of GStreamer's small things have in common.</summary>
    private static uint KindOf(nint message) => *(uint*)(message + 64);

    // 80 is an object and 60 a double in GObject's list of basic types.
    private static void Set(nint item, ReadOnlySpan<byte> name, nint value)
    {
        Value boxed = default;
        g_value_init(&boxed, 80);
        g_value_set_object(&boxed, value);
        fixed (byte* text = Glib.Utf8(System.Text.Encoding.UTF8.GetString(name))) g_object_set_property(item, text, &boxed);
        g_value_unset(&boxed);
    }

    protected override void ApplyVolume(double volume)
    {
        Value boxed = default;
        g_value_init(&boxed, 60);
        g_value_set_double(&boxed, volume);
        fixed (byte* text = "volume\0"u8) g_object_set_property(_playbin, text, &boxed);
        g_value_unset(&boxed);
    }

    private void ReadLength()
    {
        long length = 0;
        if (gst_element_query_duration(_playbin, TimeFormat, &length) != 0 && length > 0) Length = TimeSpan.FromTicks(length / 100);
    }

    protected override TimeSpan ReadPosition()
    {
        long position = 0;
        return gst_element_query_position(_playbin, TimeFormat, &position) != 0 && position > 0 ? TimeSpan.FromTicks(position / 100) : TimeSpan.Zero;
    }

    // 1 throws away what is on its way, 2 is "exactly there" and not only at the next picture that stands for itself.
    protected override bool StartSeek(TimeSpan time) => gst_element_seek_simple(_playbin, TimeFormat, 1 | 2, time.Ticks * 100) != 0;

    protected override void SetPlaying(bool playing)
    {
        if (gst_element_set_state(_playbin, playing ? StatePlaying : StatePaused) == 0) HasFailed();
    }

    protected override void Wake()
    {
        lock (_busGate)
        {
            if (_bus == 0) return;
            fixed (byte* name = "wake\0"u8) gst_bus_post(_bus, gst_message_new_application(0, gst_structure_new_empty(name)));
        }
    }

    protected override void Work(bool isBusy)
    {
        nint message = gst_bus_timed_pop_filtered(_bus, isBusy ? 40_000_000ul : 1_000_000_000ul, End | Error | Application | DurationChanged | AsyncDone);
        // All that are there, so that ten wishes in a row are carried out as one.
        for (; message != 0; message = gst_bus_timed_pop_filtered(_bus, 0, End | Error | Application | DurationChanged | AsyncDone))
        {
            uint kind = KindOf(message);
            gst_mini_object_unref(message);
            if (kind == AsyncDone) SeekIsDone();
            else if (kind == DurationChanged) ReadLength();
            else if (kind == End) HasEnded();
            else if (kind == Error) HasFailed();
        }
        if (Length == TimeSpan.Zero && isBusy) ReadLength();
    }

    protected override void Free()
    {
        // This waits for GStreamer's threads, so nobody calls Show after it, and the file is closed.
        if (_playbin != 0) gst_element_set_state(_playbin, StateNull);
        lock (_busGate)
        {
            if (_bus != 0) gst_object_unref(_bus);
            _bus = 0;
        }
        if (_playbin != 0) gst_object_unref(_playbin);
        _playbin = 0;
        if (_self.IsAllocated) _self.Free();
    }
}
