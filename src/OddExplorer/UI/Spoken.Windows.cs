using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace OddExplorer.UI;

internal sealed partial class Spoken
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    partial void SayOpen(bool isOpen)
    {
        var (open, closed) = (ExpandCollapseState.Expanded, ExpandCollapseState.Collapsed);
        UIElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, isOpen ? closed : open, isOpen ? open : closed);
    }

    private sealed class Peer(Spoken part) : FrameworkElementAutomationPeer(part), ISelectionItemProvider, IInvokeProvider, IExpandCollapseProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => part._kind switch
        {
            SpokenKind.Tab => AutomationControlType.TabItem,
            SpokenKind.Heading => AutomationControlType.HeaderItem,
            _ => part.IsOpen is null ? AutomationControlType.ListItem : AutomationControlType.TreeItem
        };

        protected override string GetClassNameCore() => nameof(Spoken);
        // Its texts and symbols are said with its name.
        protected override List<AutomationPeer> GetChildrenCore() => [];
        public override object GetPattern(PatternInterface pattern) => pattern == PatternInterface.Invoke || pattern == PatternInterface.SelectionItem && part._kind != SpokenKind.Heading
            || pattern == PatternInterface.ExpandCollapse && part.IsOpen is not null ? this : base.GetPattern(pattern);
        public bool IsSelected => part._isChosen();
        public IRawElementProviderSimple? SelectionContainer => null;
        public void Select() => Invoke();
        public void AddToSelection() => Invoke();
        public void RemoveFromSelection() { }
        public ExpandCollapseState ExpandCollapseState => part.IsOpen?.Invoke() switch { true => ExpandCollapseState.Expanded, false => ExpandCollapseState.Collapsed, _ => ExpandCollapseState.LeafNode };
        public void Expand() => part.Dispatcher.BeginInvoke(() => part.Open?.Invoke(true));
        public void Collapse() => part.Dispatcher.BeginInvoke(() => part.Open?.Invoke(false));
        public void Invoke() => part.Dispatcher.BeginInvoke(part._choose);
    }
}
