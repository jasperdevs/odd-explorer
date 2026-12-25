using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>Our own versions of files of the toolkit.</summary>
public class ToolkitTests
{
    /// <summary>Escape during a drag on X reaches into Avalonia by name. Look at DragEscape.cs when this fails after an update of it.</summary>
    [Fact]
    public void AvaloniaStillHasWhatEscapeNeedsDuringADrag()
    {
        var names = DragEscape.Names.Find();
        Assert.NotNull(names);
        // Everything but Escape goes on to Avalonia's own drag. This one has not begun, so it wants nothing.
        var hear = names.Hook.PropertyType.GetMethod("TryHandleEvent")!;
        object listener = DragEscape.Around(RuntimeHelpers.GetUninitializedObject(names.Drag), names, new TaskCompletionSource().Task);
        object moved = Activator.CreateInstance(names.Kind.DeclaringType!)!;
        names.Kind.SetValue(moved, Enum.ToObject(names.Kind.FieldType, 6));
        Assert.Equal(false, hear.Invoke(listener, BindingFlags.DoNotWrapExceptions, null, [moved], null));
    }
}
