using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OddSnap.Toolkit;
using OddSnap.UI;
using Desktop = OddSnap.Toolkit.Desktop;

namespace OddExplorer.UI;

// OddSnap's file of this name, without what is about its pages.

public partial class SettingsWindow : IWindowMenuOwner
{
    // Which pages were open, and which of these is open now
    private readonly List<int> _visited = [];
    private int _visit = -1;
    private bool? _isRightToLeft;

    partial void MenuChanged()
    {
        if (Look.SystemMenuWidth == 0 || !IsLoaded || new System.Windows.Interop.WindowInteropHelper(this).Handle is not (not 0 and var window))
            return;
        var pages = MenuPages;
        int open = pages.FindIndex(page => page.IsChecked == true);
        if (_visit < 0 || _visited[_visit] != open)
        {
            _visited.RemoveRange(_visit + 1, _visited.Count - _visit - 1);
            _visited.Add(open);
            _visit++;
        }

        var items = new List<WindowMenuItem>();
        bool newGroup = false;
        foreach (UIElement child in NavItems.Children)
        {
            if (child is System.Windows.Controls.RadioButton page)
                items.Add(new WindowMenuItem((string)page.Tag!, page.Content as string ?? "", newGroup));
            newGroup = child is not System.Windows.Controls.RadioButton;
        }

        Desktop.Current.SetMenu(window, new WindowMenu(this, items)
        {
            Chosen = open,
            Title = PageTitleText.Text,
            AppName = "OddExplorer",
            AppVersion = SidebarVersionText.Text,
            AppPicture = MenuLogo(AppLogo.Picture),
            Search = SettingsSearchBox.Text,
            SearchHint = SettingsSearchBox.PlaceholderText,
            CanGoBack = _visit > 0,
            CanGoForward = _visit < _visited.Count - 1,
            IsDark = Theme.IsDark
        });
    }

    private List<System.Windows.Controls.RadioButton> MenuPages => [.. NavItems.Children.OfType<System.Windows.Controls.RadioButton>()];

    private static (ImageSource Picture, byte[] Png)? _menuLogo;

    private static byte[] MenuLogo(ImageSource picture)
    {
        if (_menuLogo is not { } last || !ReferenceEquals(last.Picture, picture))
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create((System.Windows.Media.Imaging.BitmapSource)picture));
            using var png = new System.IO.MemoryStream();
            encoder.Save(png);
            _menuLogo = last = (picture, png.ToArray());
        }

        return last.Png;
    }

    void IWindowMenuOwner.Open(int item)
    {
        SettingsSearchPopup.IsOpen = false;
        SelectMainTab(MenuPages[item]);
    }

    void IWindowMenuOwner.Go(bool back)
    {
        int visit = _visit + (back ? -1 : 1);
        if (visit < 0 || visit >= _visited.Count)
            return;
        _visit = visit;
        ((IWindowMenuOwner)this).Open(_visited[visit]);
    }

    void IWindowMenuOwner.Search(string text) => SettingsSearchBox.Text = text;

    bool IWindowMenuOwner.SearchKey(MenuKey key)
    {
        var results = SettingsSearchResults;
        if (!SettingsSearchPopup.IsOpen || results.Items.Count == 0)
            return false;
        switch (key)
        {
            case MenuKey.Escape:
                SettingsSearchPopup.IsOpen = false;
                return false; // and the box empties itself
            case MenuKey.Enter:
                var chosen = results.Items[Math.Max(0, results.SelectedIndex)];
                Dispatcher.BeginInvoke(() => Go(chosen));
                return true;
            default:
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + (key == MenuKey.Down ? 1 : -1), 0, results.Items.Count - 1);
                (results.SelectedItem as ListBoxItem)?.BringIntoView();
                return true;
        }
    }

    /// <summary>The room for the menu of the system, with our search box where the one of the system is: the results open below it.</summary>
    private void MakeRoomForSystemMenu()
    {
        double scale = UiScale.Current;
        MinWidth = Look.SystemMenuWidth + 484 * scale;
        SidebarPane.Width = Look.SystemMenuWidth / scale;
        SidebarPane.Padding = new Thickness(10 / scale, 60 / scale, 10 / scale, 0);
        Grid.SetRow(SidebarPane, 0);
        Grid.SetRowSpan(SidebarPane, 2);
        var search = (Grid)SettingsSearchBox.Parent!;
        foreach (UIElement part in ((Grid)search.Parent!).Children)
            if (Grid.GetRow(part) < 2)
                Grid.SetRow(part, ReferenceEquals(part, search) ? 0 : 1);
        // The toolbar has the same height at every scale. The page begins 8 below it, and 48 of that is its own.
        ((Grid)TitleStrip.Parent!).RowDefinitions[0].Height = new GridLength(Math.Max(0, 60 / scale - 48));
        TitleText.Visibility = PageTitleText.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// In macOS 26 it is a panel with some room around it. Before and after, it is the left side of the window, as in GNOME. The
    /// buttons of a Mac are on it, those of GNOME are over the page, and the title of the page says where one is.
    /// </summary>
    partial void PutSidebarOnGlass(bool narrow)
    {
        if (Desktop.Current.IsRightToLeft is { } rightToLeft && rightToLeft != _isRightToLeft)
            LocalizationService.KeepSides((Grid)SidebarPane.Parent!, (_isRightToLeft = rightToLeft).Value);
        if (Look.SystemMenuWidth > 0)
        {
            MakeRoomForSystemMenu();
            return;
        }

        var glass = Desktop.Current.Glass;
        if (SystemLook.IsMac && glass == GlassKind.None)
            return;
        bool panel = glass == GlassKind.Liquid && !OperatingSystem.IsMacOSVersionAtLeast(27);
        SidebarPane.SetResourceReference(Border.BackgroundProperty, "SidebarBackgroundBrush");
        SidebarPane.CornerRadius = new CornerRadius(panel ? 18 : 0);
        SidebarPane.Margin = new Thickness(panel ? 8 : 0);
        Grid.SetRow(SidebarPane, narrow ? 1 : 0);
        Grid.SetRowSpan(SidebarPane, narrow ? 1 : 2);
        SidebarPane.Padding = new Thickness(10, narrow || !SystemLook.IsMac ? 10 : panel ? 46 : glass == GlassKind.Liquid ? 52 : 40, 10, 0);
        // The page beside the menu starts next to the window buttons, a narrow one below them.
        ((Grid)TitleStrip.Parent!).RowDefinitions[0].Height = new GridLength(narrow ? OddSnapWindowChrome.TitleBarHeight : 14);
        System.Windows.Controls.Panel.SetZIndex(TitleStrip, 22);
        TitleText.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }
}
