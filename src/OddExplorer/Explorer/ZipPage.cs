using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace OddExplorer.Explorer;

/// <summary>What is in one folder of a ZIP file.</summary>
internal static class ZipPage
{
    /// <summary>null: there is no such folder in it anymore.</summary>
    public static Arranged? Build(ZipFolder zip, string inside, ViewSettings view, ExplorerSettings settings, DateTime now)
    {
        if (zip.In(inside) is not { } entries)
            return null;
        string folder = Packed.PathOf(zip.Path, inside);
        var items = new List<Arranger.Copy>(entries.Count);
        foreach (var entry in entries)
        {
            string name = ZipFolder.Join(inside, entry.Name);
            var item = new Item(folder, entry) { InZip = (zip.Path, name), FolderSize = entry.IsFolder ? zip.SizeOf(name) : null };
            items.Add(new Arranger.Copy(item, entry, item.Size));
        }

        return Arranger.Arrange(items, ItemFacts.Has(view.Sort) ? view with { Sort = SortKey.Name, Descending = false } : view, settings.ShowHidden, settings.FoldersFirst, now);
    }
}

/// <summary>The line above what is in a ZIP file: what can be done here, and the one thing most people want.</summary>
internal sealed class ZipBar : Border
{
    public ZipBar()
    {
        Padding = new Thickness(12, 4, 12, 6);
        Visibility = Visibility.Collapsed;
        var text = new TextBlock { Text = Words.T("You are looking into a ZIP file"), FontSize = Sizes.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Extract = WindowParts.Answer("Extract all", () => Requested?.Invoke());
        Extract.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(Extract, Dock.Right);
        Child = new DockPanel { Children = { Extract, text } };
        AutomationProperties.SetName(this, text.Text);
    }

    public event Action? Requested;
    internal Wpf.Ui.Controls.Button Extract { get; }
}

/// <summary>The line above what is in the trash. Both can be done in the menu of the right button too, but nobody looks for them there.</summary>
internal sealed class TrashBar : Border
{
    public TrashBar()
    {
        Padding = new Thickness(12, 4, 12, 6);
        Visibility = Visibility.Collapsed;
        var text = new TextBlock { Text = Words.T(Words.OnWindows ? "What you deleted is kept here" : "What you moved to the Trash is kept here"), FontSize = Sizes.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        PutBack = WindowParts.Answer("Put back", () => PutBackRequested?.Invoke());
        Empty = WindowParts.Answer("Empty", () => EmptyRequested?.Invoke());
        var answers = WindowParts.Row(8, PutBack, Empty);
        DockPanel.SetDock(answers, Dock.Right);
        Child = new DockPanel { Children = { answers, text } };
        AutomationProperties.SetName(this, text.Text);
    }

    public event Action? PutBackRequested, EmptyRequested;
    internal Wpf.Ui.Controls.Button PutBack { get; }
    internal Wpf.Ui.Controls.Button Empty { get; }
}
