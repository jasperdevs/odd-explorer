using System.Windows.Automation;
using System.Windows.Controls;

namespace OddExplorer.UI;

internal enum SpokenKind { Line, Tab }

/// <summary>
/// A box that is a control for the person and so has to be one for a screen reader too: a tab, or a line of the sidebar. WPF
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
}
