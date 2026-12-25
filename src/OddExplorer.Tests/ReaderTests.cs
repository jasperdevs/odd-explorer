using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using OddExplorer.Explorer;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>What a screen reader is told on Windows.</summary>
public class ReaderTests
{
    [Fact]
    public void TheFilesAreAListThatCanBeWalkedThrough() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = new ExplorerWindow(files.Space, [Location.Folder(files.PathOf("Documents/Taxes"))]);
        window.Show();
        AppThread.Until(() => window.Active.Items.Cells.Count() == 3, "The folder stayed empty.");
        var list = UIElementAutomationPeer.CreatePeerForElement(window.Active.Items);
        Assert.Equal(AutomationControlType.List, list.GetAutomationControlType());
        var rows = list.GetChildren().Where(part => part.GetAutomationControlType() == AutomationControlType.ListItem).ToList();
        Assert.Equal(3, rows.Count);
        Assert.StartsWith("Invoice 2026-02 Lindner.txt", rows[0].GetName());
        Assert.Equal((2, 3), (rows[1].GetPositionInSet(), rows[1].GetSizeOfSet()));
        var second = (ISelectionItemProvider)rows[1].GetPattern(PatternInterface.SelectionItem);
        second.Select();
        Assert.Equal("Invoice 2026-03 Lindner.txt", Assert.Single(window.Active.Chosen).Name);
        Assert.True(second.IsSelected);
        ((ISelectionItemProvider)rows[2].GetPattern(PatternInterface.SelectionItem)).AddToSelection();
        Assert.Equal(2, window.Active.Chosen.Count);
        window.Close();
        AppThread.Settle();
    });
}
