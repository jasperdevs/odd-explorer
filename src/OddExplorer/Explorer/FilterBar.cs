using System.IO;
using System.Windows;
using System.Windows.Controls;
using OddExplorer.Engine;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;

namespace OddExplorer.Explorer;

/// <summary>What stands over the found files: where it looked, and buttons that say more about what is meant.</summary>
internal sealed class FilterBar : Border
{
    private readonly WrapPanel _chips = new();
    private readonly AppSettings _settings;

    public FilterBar(AppSettings settings)
    {
        _settings = settings;
        Padding = new Thickness(12, 4, 12, 6);
        Child = _chips;
        Visibility = Visibility.Collapsed;
    }

    public event Action<Filters>? Changed;

    /// <param name="folder">Where the search began. It can be widened to everything and back.</param>
    public void Show(Filters filters, string folder)
    {
        _chips.Children.Clear();
        if (folder.Length > 0)
        {
            Add(SearchWindow.Chip(Location.Folder(folder).Title, filters.Folder is not null, () => Set(filters with { Folder = folder }), literal: true));
            Add(SearchWindow.Chip("Everywhere", filters.Folder is null, () => Set(filters with { Folder = null })));
            var line = new Border { Width = 1, Height = 16, Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            line.SetResourceReference(BackgroundProperty, "DividerStrokeColorDefaultBrush");
            Add(line);
        }

        AddChoice(Filters.Name(filters.Kind) is var kind && filters.Kind is null ? "Kind" : kind, filters.Kind is not null, (FileKind?[])[null, FileKind.Folder, FileKind.Document, FileKind.Picture, FileKind.Video, FileKind.Audio, FileKind.Archive, FileKind.Code, FileKind.App], filters.Kind, Filters.Name, value => filters with { Kind = value });
        AddChoice(filters.Changed == WhenChanged.Any ? "Date" : Filters.Name(filters.Changed), filters.Changed != WhenChanged.Any, Enum.GetValues<WhenChanged>(), filters.Changed, Filters.Name, value => filters with { Changed = value });
        AddChoice(filters.Size == HowBig.Any ? "Size" : Filters.Name(filters.Size), filters.Size != HowBig.Any, Enum.GetValues<HowBig>(), filters.Size, Filters.Name, value => filters with { Size = value });
        if (_settings.ContentFolders.Count > 0)
            Add(SearchWindow.Chip("Inside files", filters.InsideFiles, () => Set(filters with { InsideFiles = !filters.InsideFiles })));
    }

    private void Set(Filters filters) => Changed?.Invoke(filters);
    private void Add(UIElement part) => _chips.Children.Add(part);

    private void AddChoice<T>(string name, bool isOn, IEnumerable<T> values, T current, Func<T, string> nameOf, Func<T, Filters> chosen)
    {
        Button chip = null!;
        chip = SearchWindow.Chip(name, isOn, () =>
        {
            var menu = ItemMenu.New();
            foreach (var value in values)
            {
                var item = ItemMenu.Entry(nameOf(value), () => Set(chosen(value)));
                item.IsCheckable = true;
                item.IsChecked = EqualityComparer<T>.Default.Equals(value, current);
                menu.Items.Add(item);
            }

            menu.PlacementTarget = chip;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }, opens: true);
        Add(chip);
    }
}
