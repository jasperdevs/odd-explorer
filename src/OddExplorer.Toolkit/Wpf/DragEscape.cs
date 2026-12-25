using System.Reflection;

namespace System.Windows;

/// <summary>
/// Escape while something is dragged, on X. There the program that drags has to look for that key itself, and Avalonia
/// (12.2.2) swallows it, so letting go of the mouse afterwards still moved the files. Avalonia has nothing to stop a drag
/// with either, so this looks at the events of X before Avalonia's own drag does, in the order in which they came.
/// </summary>
internal class DragEscape : DispatchProxy
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const int KeyPress = 2, EscapeSymbol = 0xFF1B;

    private object _drag = null!;
    private Names _names = null!;
    private Task _whole = null!;

    /// <summary>Waits for a drag that has just begun, and ends it with Escape.</summary>
    public static async Task<Avalonia.Input.DragDropEffects> Listen(Task<Avalonia.Input.DragDropEffects> drag)
    {
        if (!OperatingSystem.IsLinux() || drag.IsCompleted || Names.Find() is not { } names || names.Events() is not { } dispatcher || names.Hook.GetValue(dispatcher) is not { } running || !names.Drag.IsInstanceOfType(running))
            return await drag;
        var listener = Around(running, names, drag);
        names.Hook.SetValue(dispatcher, listener);
        try
        {
            return await drag;
        }
        finally
        {
            // Avalonia only takes away its own.
            if (ReferenceEquals(names.Hook.GetValue(dispatcher), listener))
                names.Hook.SetValue(dispatcher, null);
        }
    }

    internal static object Around(object drag, Names names, Task whole)
    {
        var listener = Create(names.Hook.PropertyType, typeof(DragEscape));
        ((DragEscape)listener)._drag = drag;
        ((DragEscape)listener)._names = names;
        ((DragEscape)listener)._whole = whole;
        return listener;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? arguments)
    {
        if (_whole.IsCompleted)
            return false;
        if (arguments is [{ } happening] && Convert.ToInt32(_names.Kind.GetValue(happening)) == KeyPress && _names.SymbolOf(happening) == EscapeSymbol && _names.Stop(_drag))
            return true;
        return method!.Invoke(_drag, BindingFlags.DoNotWrapExceptions, null, arguments, null);
    }

    /// <summary>What this needs of Avalonia by name. A test says when a new version has other ones.</summary>
    internal sealed class Names
    {
        private static Names? _found;
        private static bool _looked;

        public required Type Platform { get; init; }
        public required PropertyInfo Threads { get; init; }
        public required PropertyInfo Dispatcher { get; init; }
        public required Type Drag { get; init; }
        public required PropertyInfo Hook { get; init; }
        public required FieldInfo Kind { get; init; }
        public required FieldInfo Key { get; init; }
        public required MethodInfo Symbol { get; init; }
        public required FieldInfo Target { get; init; }
        public required FieldInfo Allows { get; init; }
        public required FieldInfo Waits { get; init; }
        public required FieldInfo NextPlace { get; init; }
        public required FieldInfo NextDrop { get; init; }
        public required MethodInfo LetGo { get; init; }

        public static Names? Find()
        {
            if (_looked)
                return _found;
            _looked = true;
            Type? In(string name) => Type.GetType($"Avalonia.X11.{name}, Avalonia.X11");
            if (In("AvaloniaX11Platform") is { } platform && platform.GetProperty("DispatcherImpl", Any) is { } threads && threads.PropertyType.GetProperty("EventDispatcher", Any) is { } dispatcher
                && In("Selections.DragDrop.X11DragSource")?.GetNestedType("Handler", Any) is { } drag && In("X11EventDispatcher")?.GetProperty("EventHook", Any) is { CanWrite: true } hook
                && In("XEvent") is { } happening && happening.GetField("type", Any) is { } kind && happening.GetField("KeyEvent", Any) is { } key && In("XLib")?.GetMethod("XLookupKeysym", Any) is { } symbol
                && drag.GetField("_targetState", Any) is { FieldType: var state } target && state.GetField("AllowsDrop", Any) is { } allows && state.GetField("IsWaitingForStatus", Any) is { } waits
                && state.GetField("PendingPosition", Any) is { } place && state.GetField("PendingDrop", Any) is { } drop && drag.GetMethod("OnPointerReleased", Any) is { } letGo && letGo.GetParameters().Length == 3)
                _found = new Names { Platform = platform, Threads = threads, Dispatcher = dispatcher, Drag = drag, Hook = hook, Kind = kind, Key = key, Symbol = symbol, Target = target, Allows = allows, Waits = waits, NextPlace = place, NextDrop = drop, LetGo = letGo };
            return _found;
        }

        /// <summary>What hands out the events of X. Null when the windows are those of another system.</summary>
        public object? Events()
        {
            var services = Type.GetType("Avalonia.AvaloniaLocator, Avalonia.Base")?.GetProperty("Current", Any)?.GetValue(null);
            var platform = services?.GetType().GetMethod("GetService", [typeof(Type)])?.Invoke(services, [Platform]);
            return platform is null || Threads.GetValue(platform) is not { } threads ? null : Dispatcher.GetValue(threads);
        }

        public int SymbolOf(object happening) => Convert.ToInt32(Symbol.Invoke(null, [Key.GetValue(happening), 0]));

        /// <summary>As if it was let go where nothing can be dropped. False when it was let go before.</summary>
        public bool Stop(object drag)
        {
            var state = Target.GetValue(drag)!;
            if (NextDrop.GetValue(state) is not null)
                return false;
            Allows.SetValue(state, false);
            Waits.SetValue(state, false);
            NextPlace.SetValue(state, null);
            Target.SetValue(drag, state);
            var places = LetGo.GetParameters();
            LetGo.Invoke(drag, [Activator.CreateInstance(places[0].ParameterType), nint.Zero, Enum.ToObject(places[2].ParameterType, 0)]);
            return true;
        }
    }
}
