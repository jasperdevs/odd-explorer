using System.Windows.Automation;
using System.Windows.Controls;

namespace OddExplorer.UI;

internal enum SpokenKind { Line, Tab, Heading }

/// <summary>
/// A box that is a control for the person and so has to be one for a screen reader too: a tab, a line of the sidebar, or the name of a column. WPF
/// leaves plain boxes out of what it tells.
/// </summary>
internal sealed partial class Spoken : Border
{
    private readonly SpokenKind _kind;
    private readonly Func<bool> _isChosen;
    private readonly Action _choose;

    public Spoken(SpokenKind kind, string name, Func<bool> isChosen, Action choose)
    {
        (_kind, _isChosen, _choose) = (kind, isChosen, choose);
        AutomationProperties.SetName(this, name);
    }

    /// <summary>A line with folders under it: whether they are shown. null: there are none.</summary>
    public Func<bool?>? IsOpen { get; init; }
    public Action<bool>? Open { get; init; }

    /// <summary>After it was opened or closed.</summary>
    partial void SayOpen(bool isOpen);
    public void OpenChanged(bool isOpen) => SayOpen(isOpen);
}
