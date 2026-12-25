using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.UI;
using Point = System.Windows.Point;

namespace OddExplorer.Explorer;

/// <summary>Groups can be closed. What is in a closed one is not shown, not chosen, and not where the arrow keys go.</summary>
internal sealed partial class ItemsView
{
    private double BoxRoom => ShowsBoxes && _view.View is (ViewKind.Details or ViewKind.List) ? ItemCell.BoxWidth : 0;

    private Arranged WithoutFolded(Arranged all)
    {
        if (_folded.Count == 0 || all.Groups.Count == 0)
            return all;
        var items = new List<Item>(all.Items.Length);
        var groups = new List<Group>(all.Groups.Count);
        foreach (var group in all.Groups)
        {
            bool isFolded = _folded.Contains(group.Title);
            groups.Add(new Group(group.Title, items.Count, isFolded ? 0 : group.Count, group.Count));
            if (!isFolded)
                items.AddRange(all.Items.AsSpan(group.First, group.Count));
        }

        return new Arranged([.. items], groups);
    }

    private (Group Group, bool OnArrow)? HeadingAt(Point at)
    {
        foreach (var section in _sections)
            if (section.Group is { } group && at.Y >= section.Top + 6 && at.Y < section.Top + GroupHeight && _titles.FirstOrDefault(title => title.Visibility == Visibility.Visible && title.Group == group) is { } shown
                && at.X >= Edge && at.X < Edge + 12 + shown.ActualWidth)
                return (group, at.X < Edge + 26);
        return null;
    }

    private IEnumerable<Item> GroupItems(Group group) => _shown.Items.Skip(group.First).Take(group.Count);

    internal void Fold(int group) => Fold(_shown.Groups[group]);

    private void Fold(Group group)
    {
        if (!_folded.Remove(group.Title))
            _folded.Add(group.Title);
        Show(_all, _view, fromTop: false);
    }

    public bool HasGroups => _all.Groups.Count > 0;

    public void FoldAll(bool closed)
    {
        _folded.Clear();
        if (closed)
            _folded.UnionWith(_all.Groups.Select(group => group.Title));
        Show(_all, _view, fromTop: false);
    }

    /// <summary>The arrow, the name of the group and how many are in it.</summary>
    private sealed class GroupTitle : StackPanel
    {
        private readonly TextBlock _arrow = Icons.Of(Icons.Down, 10), _name = new() { FontSize = Sizes.Text, FontWeight = FontWeights.SemiBold };

        public GroupTitle()
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal;
            IsHitTestVisible = false; // the list itself looks where the mouse is
            _arrow.Width = 20;
            _arrow.VerticalAlignment = VerticalAlignment.Center;
            _arrow.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            Children.Add(_arrow);
            Children.Add(_name);
        }

        public Group? Group { get; private set; }

        public void Show(Group group)
        {
            Group = group;
            _arrow.Text = group.IsClosed ? "\uE76C" : Icons.Down;
            _name.Text = $"{group.Title}  {Math.Max(group.Count, group.All).ToString("N0", LocalizationService.CurrentCulture)}";
            AutomationProperties.SetName(this, _name.Text);
        }
    }
}
