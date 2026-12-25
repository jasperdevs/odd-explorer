using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using OddExplorer.Explorer;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>What a screen reader is told on Windows about the folders in the sidebar and the names of the columns.</summary>
public class TreeReaderTests
{
    [Fact]
    public void PlacesOpenAndClose() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents"))]);
        window.Show();
        try
        {
            AppThread.Until(() => window.Active.Items.Count > 0 && window.Sidebar.ShownTree.Any(), "The folder stayed empty.");
            var documents = UIElementAutomationPeer.CreatePeerForElement(window.Sidebar.LineOf(files.PathOf("Documents")));
            Assert.Equal(AutomationControlType.TreeItem, documents.GetAutomationControlType());
            Assert.Equal("Documents", documents.GetName());
            Assert.Equal("Open now", documents.GetHelpText());
            var opens = (IExpandCollapseProvider)documents.GetPattern(PatternInterface.ExpandCollapse);
            Assert.Equal(ExpandCollapseState.Collapsed, opens.ExpandCollapseState);
            opens.Expand();
            AppThread.Until(() => window.Sidebar.LineOf(files.PathOf("Documents/Taxes")) is not null, "It did not open.");
            Assert.Equal(ExpandCollapseState.Expanded, opens.ExpandCollapseState);
            var taxes = UIElementAutomationPeer.CreatePeerForElement(window.Sidebar.LineOf(files.PathOf("Documents/Taxes")));
            Assert.Equal("Taxes", taxes.GetName());
            ((IInvokeProvider)taxes.GetPattern(PatternInterface.Invoke)).Invoke();
            AppThread.Until(() => window.Active.Folder == files.PathOf("Documents/Taxes"), "It was not gone to.");
            Assert.Equal("Open now", taxes.GetHelpText());
            opens.Collapse();
            AppThread.Until(() => opens.ExpandCollapseState == ExpandCollapseState.Collapsed, "It did not close.");

            var header = UIElementAutomationPeer.CreatePeerForElement(window.Active.Items).GetChildren()[0];
            Assert.Equal(AutomationControlType.Header, header.GetAutomationControlType());
            var headings = header.GetChildren();
            Assert.All(headings, heading => Assert.Equal(AutomationControlType.HeaderItem, heading.GetAutomationControlType()));
            Assert.Equal(["Name", "Changed", "Kind", "Size"], headings.Select(heading => heading.GetName()));
            Assert.Equal("Sorted by this", headings[0].GetHelpText());
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });
}
