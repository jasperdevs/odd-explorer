using OddExplorer.Services;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace OddExplorer.Explorer;

/// <summary>What a screen reader sees: a list with its files, and which one the keyboard is at.</summary>
internal sealed partial class ItemsView
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);

    partial void TellReader()
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.AutomationFocusChanged) || !IsKeyboardFocusWithin || IsRenaming || _current is null || !_cells.TryGetValue(RowOf(_current), out var cell))
            return;
        UIElementAutomationPeer.FromElement(this)?.InvalidatePeer();
        UIElementAutomationPeer.CreatePeerForElement(cell)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
    }

    internal void ChooseForReader(ItemCell cell, bool add)
    {
        if (cell.Row >= 0 && cell.Row < _shown.Items.Length)
            Choose(cell.Row, extend: false, add, scroll: true);
    }

    private sealed class ListPeer(ItemsView view) : FrameworkElementAutomationPeer(view), ISelectionProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
        protected override string GetClassNameCore() => nameof(ItemsView);
        // The element has the name of what is chosen, for the systems that only read that.
        protected override string GetNameCore() => Words.T("Files");
        protected override List<AutomationPeer> GetChildrenCore() => [.. view._header.IsVisible ? [CreatePeerForElement(view._header)] : Array.Empty<AutomationPeer>(), .. view._cells.OrderBy(pair => pair.Key).Select(pair => CreatePeerForElement(pair.Value)).Where(peer => peer is not null)];
        public override object GetPattern(PatternInterface pattern) => pattern == PatternInterface.Selection ? this : base.GetPattern(pattern);
        public bool CanSelectMultiple => true;
        public bool IsSelectionRequired => false;
        public IRawElementProviderSimple[] GetSelection() => [.. view._cells.Values.Where(cell => cell.Item is { } item && view._chosen.Contains(item)).Select(cell => ProviderFromPeer(CreatePeerForElement(cell)))];
    }

    internal sealed class CellPeer(ItemCell cell) : FrameworkElementAutomationPeer(cell), ISelectionItemProvider, IInvokeProvider
    {
        private ItemsView? View
        {
            get
            {
                System.Windows.DependencyObject? parent = cell;
                while (parent is not null and not ItemsView)
                    parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
                return parent as ItemsView;
            }
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(ItemCell);
        protected override List<AutomationPeer> GetChildrenCore() => [];
        protected override bool IsKeyboardFocusableCore() => true;
        protected override bool HasKeyboardFocusCore() => View is { IsKeyboardFocusWithin: true } view && cell.Item is { } item && view._current == item;
        protected override int GetPositionInSetCore() => cell.Row + 1;
        protected override int GetSizeOfSetCore() => View?._shown.Items.Length ?? -1;
        protected override void SetFocusCore() => Select();
        public override object GetPattern(PatternInterface pattern) => pattern is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPattern(pattern);

        public bool IsSelected => cell.Item is { } item && View?._chosen.Contains(item) == true;
        public IRawElementProviderSimple? SelectionContainer => View is { } view && FromElement(view) is { } peer ? ProviderFromPeer(peer) : null;
        public void Select() => View?.ChooseForReader(cell, add: false);
        public void AddToSelection() { if (!IsSelected) View?.ChooseForReader(cell, add: true); }
        public void RemoveFromSelection() { if (IsSelected) View?.ChooseForReader(cell, add: true); }
        public void Invoke() => View?.Dispatcher.BeginInvoke(() => { if (cell.Item is not null && View is { } view) { view.ChooseForReader(cell, add: false); view.OpenChosen(elsewhere: false); } });
    }
}

internal abstract partial class ItemCell
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ItemsView.CellPeer(this);
}
