using System.Windows.Automation.Peers;

namespace OddExplorer.Explorer;

internal sealed partial class ColumnHeader
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ColumnHeader header) : FrameworkElementAutomationPeer(header)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Header;
        protected override string GetClassNameCore() => nameof(ColumnHeader);
        protected override List<AutomationPeer> GetChildrenCore() => [.. header.Shown.Select(column => CreatePeerForElement(header._parts[column.Key].Back))];
    }
}
