using System.Windows.Interop;

namespace OddExplorer.UI;

internal sealed partial class SearchWindow
{
    /// <summary>A Mac leaves it out for windows without a frame.</summary>
    partial void AddShadow() => OddSnap.Toolkit.Desktop.Current.AddShadow(new WindowInteropHelper(this).Handle);
}
