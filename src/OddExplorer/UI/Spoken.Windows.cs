using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace OddExplorer.UI;

internal sealed partial class Spoken
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(Spoken part) : FrameworkElementAutomationPeer(part), ISelectionItemProvider, IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => part._kind == SpokenKind.Tab ? AutomationControlType.TabItem : AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(Spoken);
        // Its texts and symbols are said with its name.
        protected override List<AutomationPeer> GetChildrenCore() => [];
        public override object GetPattern(PatternInterface pattern) => pattern is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPattern(pattern);
        public bool IsSelected => part._isChosen();
        public IRawElementProviderSimple? SelectionContainer => null;
        public void Select() => Invoke();
        public void AddToSelection() => Invoke();
        public void RemoveFromSelection() { }
        public void Invoke() => part.Dispatcher.BeginInvoke(part._choose);
    }
}
