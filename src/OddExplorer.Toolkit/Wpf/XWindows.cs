using System.Reflection;

namespace System.Windows;

/// <summary>What Avalonia (12.2.2) keeps to itself about its windows on X, and has to be put right there. By name, so a test says when an update has other ones.</summary>
internal static class XWindows
{
    internal const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static Type? Find(string name) => Type.GetType($"Avalonia.X11.{name}, Avalonia.X11");
    internal static PropertyInfo? Tracker => Find("AvaloniaX11Platform")?.GetProperty("ActiveWindowTracker", Any);
    internal static FieldInfo? Active => Find("X11ActiveWindowTracker")?.GetField("_activeWindow", Any);

    /// <summary>Null when the windows are those of another system.</summary>
    internal static object? Platform
    {
        get
        {
            if (Find("AvaloniaX11Platform") is not { } type)
                return null;
            var services = Type.GetType("Avalonia.AvaloniaLocator, Avalonia.Base")?.GetProperty("Current", Any)?.GetValue(null);
            return services?.GetType().GetMethod("GetService", [typeof(Type)])?.Invoke(services, [type]);
        }
    }

    /// <summary>
    /// For a window that was just made. X gives the number of a closed window to the next one, also of another program, and some
    /// window managers still name the closed one as the active one. Avalonia only tells about another number, so the new window
    /// would never hear that it became active: its buttons stay dim, and it does nothing with the keys.
    /// </summary>
    public static void IsNew(nint window)
    {
        if (OperatingSystem.IsLinux() && window != 0 && Platform is { } platform && Tracker?.GetValue(platform) is { } tracker)
            Forget(tracker, window);
    }

    internal static void Forget(object tracker, nint window)
    {
        if (Active is { } active && active.GetValue(tracker) is nint last && last == window)
            active.SetValue(tracker, (nint)0);
    }
}
