using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.UI;
using OddSnap.UI;
using MenuItem = System.Windows.Controls.MenuItem;

namespace OddExplorer.Explorer;

/// <summary>
/// The menu of the right button. Our own entries are there at once. Those that other programs added to Windows have their
/// own place at the end, which is there from the start: nothing moves under the mouse while they are asked for.
/// </summary>
internal sealed class ItemMenu(ExplorerWindow window, Commands commands)
{
    // What our own entries do already.
    private static readonly HashSet<string> Ours = ["open", "opennew", "opennewwindow", "opennewtab", "opencontaining", "cut", "copy", "paste", "pastelink", "link", "delete", "rename", "properties", "copyaspath", "openas", "refresh", "new", "undo", "redo", "groupby", "sort", "arrange", "view", "pintohome", "windows.copyaspath", "explore"];

    public static ContextMenu New()
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(FrameworkElement.StyleProperty, "HistoryActionsMenuStyle");
        FileTip.StayAwayFrom(menu);
        AppsKey.Keep(menu);
#if !WINDOWS
        menu.PreviewKeyDown += IntoTheOpenOne;
#endif
        menu.Opened += (_, _) => LineUp(menu);
        menu.Closed += (_, _) => Closed?.Invoke();
        return menu;
    }

#if !WINDOWS
    /// <summary>A menu inside that the mouse opened takes the keys, as on Windows. Without this they went on in the one behind it.</summary>
    private static void IntoTheOpenOne(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (System.Windows.Input.Key.Down or System.Windows.Input.Key.Up or System.Windows.Input.Key.Home or System.Windows.Input.Key.End))
            return;
        var menu = (ItemsControl)sender;
        while (menu.Items.OfType<MenuItem>().FirstOrDefault(entry => entry is { IsHighlighted: true, IsSubmenuOpen: true }) is { } open)
            menu = open;
        if (menu == sender || menu.Items.OfType<MenuItem>().Any(entry => entry.IsHighlighted))
            return;
        e.Handled = true;
        ((UIElement)sender).RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Key.Right, true) { RoutedEvent = UIElement.KeyDownEvent });
    }
#endif

    /// <summary>Any of our menus went away.</summary>
    public static event Action? Closed;

    /// <summary>
    /// As in the menus of Windows 11: where one entry has a picture, the names of the others begin at the same place. And the keys can be
    /// read, which are as pale as something switched off there.
    /// </summary>
    private static void LineUp(ItemsControl menu)
    {
        var entries = menu.Items.OfType<MenuItem>().ToList();
#if !WINDOWS
        // The tick on Linux is narrower than a picture. Beside pictures it is one.
        if (!OperatingSystem.IsMacOS() && entries.Any(entry => entry.Icon is not null))
            foreach (var entry in entries.Where(entry => entry.IsCheckable && entry.Icon is null))
            {
                bool isOn = entry.IsChecked;
                entry.IsCheckable = entry.IsChecked = false;
                entry.Icon = isOn ? Icons.Of(Icons.Check, Sizes.TextIcon) : null;
                System.Windows.Automation.AutomationProperties.SetHelpText(entry, isOn ? Words.T("On") : "");
            }
#endif
        if (entries.Any(entry => entry.Icon is not null))
            foreach (var entry in entries.Where(entry => entry.Icon is null && !entry.IsCheckable))
                entry.Icon = new Border { Width = Sizes.TextIcon, Height = Sizes.TextIcon };
        foreach (var entry in entries)
        {
            if (entry.HasItems)
                entry.SubmenuOpened += LineUpInside;
            if (OperatingSystem.IsWindows() && entry.IsEnabled && !string.IsNullOrEmpty(entry.InputGestureText))
                entry.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => KeyOf(entry, entry)?.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush"));
        }
    }

    private static void LineUpInside(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || !ReferenceEquals(e.OriginalSource, sender))
            return;
        menu.SubmenuOpened -= LineUpInside;
        LineUp(menu);
    }

    /// <summary>The last one that says it: "Delete" is also the name of an entry, which stands before its key.</summary>
    internal static TextBlock? KeyOf(DependencyObject part, MenuItem entry)
    {
        for (int i = VisualTreeHelper.GetChildrenCount(part) - 1; i >= 0; i--)
        {
            var child = VisualTreeHelper.GetChild(part, i);
            if (child is TextBlock text && text.Text == entry.InputGestureText)
                return text;
            if (KeyOf(child, entry) is { } found)
                return found;
        }

        return null;
    }

    public static MenuItem Entry(string name, Action? clicked = null, string? key = null, bool isEnabled = true, string? glyph = null)
    {
        var item = new MenuItem { Header = Words.T(name), InputGestureText = key is null ? "" : HotkeyFormatter.Shown(key), IsEnabled = isEnabled };
        item.SetResourceReference(FrameworkElement.StyleProperty, "HistoryActionsMenuItem");
        if (glyph is not null)
            item.Icon = Icons.Of(glyph, Sizes.TextIcon);
        if (clicked is not null)
            item.Click += (_, _) => clicked();
        return item;
    }

    /// <summary>
    /// One of several of which only one counts, with a tick. For Windows a check box would stand there, as if any number of them could be on;
    /// on a Mac and on Linux it is a tick anyway.
    /// </summary>
    public static MenuItem OneOf(string name, bool isOn, Action clicked, string? key = null)
    {
        var item = Entry(name, clicked, key);
        (item.IsCheckable, item.IsChecked) = (!OperatingSystem.IsWindows(), isOn);
        if (OperatingSystem.IsWindows())
        {
            item.Icon = isOn ? Icons.Of(Icons.Check, Sizes.TextIcon) : null;
            System.Windows.Automation.AutomationProperties.SetHelpText(item, isOn ? Words.T("On") : "");
        }

        return item;
    }

    /// <summary>A name that is not one of our own words: of a file, a folder or another program.</summary>
    public static MenuItem Named(string name, Action? clicked = null, ImageSource? icon = null)
    {
        var item = Entry("", clicked);
        LocalizationService.SetSkipContentLocalization(item, true);
        item.Header = new TextBlock { Text = name, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis };
        System.Windows.Automation.AutomationProperties.SetName(item, name);
        if (icon is not null)
            item.Icon = new System.Windows.Controls.Image { Source = icon, Width = 16, Height = 16 };
        return item;
    }

    public void Open(Pane pane, UIElement? beside)
    {
        var menu = New();
        var chosen = pane.Chosen;
        if (pane.Place.Kind == PageKind.Trash)
            Trash(menu, pane, chosen);
        else if (pane.Place.Kind == PageKind.Zip)
            InZip(menu, pane, chosen);
        else if (pane.Place.Kind == PageKind.Phone)
            OnPhone(menu, pane, chosen);
        else if (chosen.Count > 0 && chosen.All(item => item.OnPhone is not null))
            Phone(menu, pane);
        else if (chosen.Count == 0)
            Background(menu, pane);
        else
            Items(menu, pane, chosen);
        if (menu.Items.Count == 0)
            return;
        menu.PlacementTarget = beside ?? pane;
        if (beside is null)
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        else
            PutBelow(menu, beside);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Under the file. WPF only looks for room under and above it, and cuts a long menu off when there is not enough on either side. From a point
    /// it also moves it up until all of it can be seen, as on the other systems.
    /// </summary>
    private static void PutBelow(ContextMenu menu, UIElement beside)
    {
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        if (OperatingSystem.IsWindows())
            (menu.Placement, menu.VerticalOffset) = (System.Windows.Controls.Primitives.PlacementMode.Relative, beside.RenderSize.Height);
    }

    private void Items(ContextMenu menu, Pane pane, IReadOnlyList<Item> chosen)
    {
        bool one = chosen.Count == 1, canChange = commands.CanChange;
        var first = chosen[0];
        menu.Items.Add(Entry("Open", () => pane.Items.OpenChosen(elsewhere: false), OperatingSystem.IsMacOS() ? "Ctrl+Down" : "Enter", glyph: Icons.Open));
        if (chosen.All(item => item.Opens))
        {
            menu.Items.Add(Entry("Open in a new tab", () => pane.Items.OpenChosen(elsewhere: true), OperatingSystem.IsMacOS() ? null : "Ctrl+Enter"));
            if (one)
            {
                menu.Items.Add(Entry("Open in a new window", () => window.OpenElsewhere(Location.Folder(first.Path)), OperatingSystem.IsMacOS() ? null : "Shift+Enter"));
                menu.Items.Add(Entry("Open beside", () => window.OpenBeside(Location.Folder(first.Path))));
            }
        }
        else if (one && !first.IsFolder)
        {
            menu.Items.Add(OpenWithMenu(first.Path));
        }

        if (pane.Place.Kind == PageKind.Search && one || pane.Place.Kind == PageKind.Home && one && !first.IsFolder)
            menu.Items.Add(Entry("Show in its folder", () => pane.Go(Location.Folder(first.Folder), [first.Name])));
        if (one && (first.IsLink || OperatingSystem.IsWindows() && first.Extension.Equals("lnk", StringComparison.OrdinalIgnoreCase)))
            menu.Items.Add(Entry(OperatingSystem.IsWindows() ? "Open file location" : "Show the original", () => ShowOriginal(pane, first)));
        menu.Items.Add(Entry("Quick preview", window.ShowQuickPreview, "Space", glyph: "\uE7B3"));
        menu.Items.Add(new Separator());
        if (canChange)
            menu.Items.Add(Entry("Cut", () => commands.Copy(cut: true), "Ctrl+X", glyph: "\uE8C6"));
        menu.Items.Add(Entry("Copy", () => commands.Copy(cut: false), "Ctrl+C", glyph: Icons.Copy));
        menu.Items.Add(Entry("Copy path", commands.CopyPath, "Ctrl+Shift+C"));
        if (commands.ChosenFolder is { } into && (FileClipboard.Current.HasFiles || Commands.HasLoose))
            menu.Items.Add(Entry("Paste into this folder", () => commands.Paste(into: into), "Ctrl+Shift+V", glyph: "\uE77F"));
        if (canChange)
        {
            if (window.HasTwoSides)
            {
                menu.Items.Add(Entry("Copy to the other side", () => commands.ToOtherSide(move: false), "Shift+F5"));
                menu.Items.Add(Entry("Move to the other side", () => commands.ToOtherSide(move: true), "Shift+F6"));
            }

            if (pane.Folder is not null)
            {
                menu.Items.Add(Entry("Duplicate", commands.Duplicate, OperatingSystem.IsMacOS() ? "Ctrl+D" : null));
                if (!one)
                    menu.Items.Add(Entry("New folder with these", () => commands.NewFolder(withChosen: true)));
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(Entry(one ? "Rename" : "Rename them all", commands.Rename, OperatingSystem.IsMacOS() ? "Enter" : "F2", glyph: Icons.Rename));
            menu.Items.Add(Entry("Delete", () => commands.Delete(), OperatingSystem.IsMacOS() ? "Ctrl+Back" : "Delete", glyph: Icons.Delete));
        }

        menu.Items.Add(new Separator());
        if (commands.CanExtract)
            menu.Items.Add(Entry("Extract all", commands.ExtractAll));
        else if (canChange)
            menu.Items.Add(Entry("Compress to a ZIP file", commands.Compress));
        menu.Items.Add(new Separator());
        if (commands.CanRotate)
        {
            menu.Items.Add(Entry("Rotate left", () => commands.Rotate(right: false)));
            menu.Items.Add(Entry("Rotate right", () => commands.Rotate(right: true)));
        }

        if (commands.CanBeBackground)
            menu.Items.Add(Entry("Set as background", commands.SetBackground));
        menu.Items.Add(new Separator());
        if (one && first.Opens)
        {
            menu.Items.Add(window.IsFavorite(first.Path) ? Entry("Remove from favorites", () => window.SetFavorite(first.Path, false)) : Entry("Add to favorites", () => window.SetFavorite(first.Path, true), glyph: "\uE734"));
            menu.Items.Add(Entry("Open in the terminal", commands.Terminal, glyph: "\uE756"));
            if (first.IsFolder)
                menu.Items.Add(Entry("What takes up space", () => window.ShowSpace(first.Path)));
        }

        var cloud = commands.Cloud;
        if (cloud.CanKeep)
        {
            var keep = Entry("Always keep on this computer", () => commands.KeepHere(!cloud.IsKept), glyph: Icons.Cloud);
            keep.IsChecked = cloud.IsKept;
            menu.Items.Add(keep);
        }

        if (cloud.CanDownload)
            menu.Items.Add(Entry("Download now", () => commands.KeepHere(true), glyph: Icons.Cloud));
        if (cloud.CanFree)
            menu.Items.Add(Entry("Free up space", commands.FreeUp));
        if (commands.CanShare)
            menu.Items.Add(Entry("Share", () => commands.Share(window.Handle)));
        if (commands.CanPrint)
            menu.Items.Add(Entry("Print", () => commands.Print(window.Handle)));
        if (OperatingSystem.IsWindows() && one && first.Extension.ToUpperInvariant() is "EXE" or "BAT" or "CMD" or "MSI" or "LNK")
            menu.Items.Add(Entry("Run as administrator", () => Task.Run(() => SystemWindows.RunAsAdministrator(first.Path))));
        menu.Items.Add(PropertiesEntry());
        AddSystem(menu, [.. chosen.Select(item => item.Path)], null);
        TidyLines(menu);
    }

    private MenuItem PropertiesEntry() => OperatingSystem.IsMacOS()
        ? Entry("Get Info", () => commands.Properties(window.Handle), "Ctrl+I", glyph: "\uE946")
        : Entry("Properties", () => commands.Properties(window.Handle), "Alt+Enter", glyph: "\uE946");

    /// <summary>To the file that a shortcut leads to.</summary>
    private void ShowOriginal(Pane pane, Item link) => Task.Run(() => Shortcuts.TargetOf(link.Path) is { } target ? (target, System.IO.Path.Exists(target)) : (null, false)).ContinueWith(found => pane.Dispatcher.BeginInvoke(() =>
    {
        if (found.Result is not ({ } target, var isThere))
            window.Say(Words.T("This does not lead to a file"));
        else if (!isThere || System.IO.Path.GetDirectoryName(target) is not { Length: > 0 } folder)
            window.Say(Words.T("{0} is not there anymore", target));
        else
            pane.Go(Location.Folder(folder), [System.IO.Path.GetFileName(target)]);
    }), TaskScheduler.Default);

    private void Background(ContextMenu menu, Pane pane)
    {
        if (pane.Folder is not { } folder)
            return;
        menu.Items.Add(Entry("New folder", () => commands.NewFolder(), "Ctrl+Shift+N", glyph: "\uE8F4"));
        menu.Items.Add(NewMenu(commands));
        menu.Items.Add(new Separator());
        bool hasFiles = FileClipboard.Current.HasFiles;
        menu.Items.Add(Entry("Paste", () => commands.Paste(), "Ctrl+V", hasFiles || Commands.HasLoose, "\uE77F"));
        menu.Items.Add(Entry("Paste as links", commands.PasteLinks, isEnabled: hasFiles));
        if (space.Jobs.NextUndo is not null)
            menu.Items.Add(Entry("Undo", commands.Undo, "Ctrl+Z", glyph: "\uE7A7"));
        menu.Items.Add(new Separator());
        menu.Items.Add(window.SortMenu(pane));
        menu.Items.Add(window.GroupMenu(pane));
        if (pane.CanNarrow)
            menu.Items.Add(Entry("Filter this folder", pane.Narrow, "Ctrl+Shift+F", glyph: Icons.Search));
        menu.Items.Add(Entry("Refresh", pane.Refresh, OperatingSystem.IsMacOS() ? "Ctrl+R" : "F5", glyph: "\uE72C"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Entry("Copy path", commands.CopyPath));
        menu.Items.Add(window.IsFavorite(folder) ? Entry("Remove from favorites", () => window.SetFavorite(folder, false)) : Entry("Add to favorites", () => window.SetFavorite(folder, true), glyph: "\uE734"));
        menu.Items.Add(Entry("Open in the terminal", commands.Terminal, glyph: "\uE756"));
        menu.Items.Add(Entry("What takes up space", () => window.ShowSpace(folder)));
        menu.Items.Add(PropertiesEntry());
        AddSystem(menu, [], folder);
        TidyLines(menu);
    }

    /// <summary>Everything in it can be read and taken out, and nothing changed.</summary>
    private void InZip(ContextMenu menu, Pane pane, IReadOnlyList<Item> chosen)
    {
        if (chosen.Count > 0)
        {
            menu.Items.Add(Entry("Open", () => pane.Items.OpenChosen(elsewhere: false), OperatingSystem.IsMacOS() ? "Ctrl+Down" : "Enter", glyph: Icons.Open));
            menu.Items.Add(Entry("Quick preview", window.ShowQuickPreview, "Space", glyph: "\uE7B3"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry("Copy", () => commands.Copy(cut: false), "Ctrl+C", glyph: Icons.Copy));
            if (window.HasTwoSides)
                menu.Items.Add(Entry("Copy to the other side", () => commands.ToOtherSide(move: false), "Shift+F5"));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(Entry("Extract all", commands.ExtractAll));
        if (chosen.Count > 0)
            return;
        menu.Items.Add(new Separator());
        menu.Items.Add(window.SortMenu(pane));
        menu.Items.Add(window.GroupMenu(pane));
        menu.Items.Add(Entry("Copy path", commands.CopyPath));
        menu.Items.Add(PropertiesEntry());
    }

    /// <summary>Everything on it can be looked at and copied, and nothing changed.</summary>
    private void OnPhone(ContextMenu menu, Pane pane, IReadOnlyList<Item> chosen)
    {
        if (chosen.Count > 0)
        {
            Phone(menu, pane);
            menu.Items.Add(Entry("Quick preview", window.ShowQuickPreview, "Space", glyph: "\uE7B3"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry("Copy", () => commands.Copy(cut: false), "Ctrl+C", glyph: Icons.Copy));
            if (window.HasTwoSides)
                menu.Items.Add(Entry("Copy to the other side", () => commands.ToOtherSide(move: false), "Shift+F5"));
        }
        else
        {
            menu.Items.Add(window.SortMenu(pane));
            menu.Items.Add(window.GroupMenu(pane));
        }

        menu.Items.Add(Entry("Copy path", commands.CopyPath, chosen.Count > 0 ? "Ctrl+Shift+C" : null));
    }

    private static void Phone(ContextMenu menu, Pane pane)
    {
        menu.Items.Add(Entry("Open", () => pane.Items.OpenChosen(elsewhere: false), OperatingSystem.IsMacOS() ? "Ctrl+Down" : "Enter", glyph: Icons.Open));
        if (pane.Chosen.All(item => item.Opens))
            menu.Items.Add(Entry("Open in a new tab", () => pane.Items.OpenChosen(elsewhere: true), OperatingSystem.IsMacOS() ? null : "Ctrl+Enter"));
    }

    private void Trash(ContextMenu menu, Pane pane, IReadOnlyList<Item> chosen)
    {
        // A Mac only tells where things were that OddExplorer deleted itself.
        if (chosen.Any(item => item.Trashed?.From is not null))
            menu.Items.Add(Entry("Put back", () => window.RestoreTrashed(pane, chosen), glyph: "\uE7A7"));
        if (chosen.Count > 0)
            menu.Items.Add(Entry("Delete forever", () => window.DeleteTrashed(pane, chosen), OperatingSystem.IsMacOS() ? "Ctrl+Back" : "Delete"));
        if (pane.Items.Count > 0)
            menu.Items.Add(Entry(Words.OnWindows ? "Empty the Recycle Bin" : "Empty the Trash", () => window.EmptyTrash(pane), glyph: Icons.Delete));
    }

    /// <summary>Files that this computer has a beginning for. They are looked for when someone goes there, and come below what is there already.</summary>
    public static MenuItem NewMenu(Commands commands)
    {
        // A Mac has nothing to add.
        if (OperatingSystem.IsMacOS())
            return Entry("New text file", commands.NewFile, isEnabled: commands.CanPutHere, glyph: "\uE8A5");
        var all = Entry("New", isEnabled: commands.CanPutHere, glyph: "\uE8A5");
        all.Items.Add(Entry("Text file", commands.NewFile));
        bool asked = false;
        all.SubmenuOpened += async (_, _) =>
        {
            if (asked)
                return;
            asked = true;
            var kinds = await Task.Run(() => NewFiles.Kinds().Select(kind => (Kind: kind, Icon: FilePictures.Icon("new" + kind.Extension, isFolder: false, 16))).ToList());
            foreach (var (kind, icon) in kinds)
                all.Items.Add(Named(kind.Name, () => commands.NewFile(kind), icon is null ? null : ItemPictures.ToPicture(icon)));
        };
        return all;
    }

    /// <summary>The programs that open files like this one. They are looked for when someone goes there.</summary>
    private MenuItem OpenWithMenu(string path)
    {
        var all = Entry("Open with");
        all.Items.Add(Entry("Looking for apps", isEnabled: false));
        bool asked = false;
        all.SubmenuOpened += async (_, _) =>
        {
            if (asked)
                return;
            asked = true;
            var apps = await Task.Run(() => OpenWith.For(path));
            all.Items.Clear();
            foreach (var app in apps.Take(12))
                all.Items.Add(Named(app.IsDefault ? Words.T("{0} (usual)", app.Name) : app.Name, () => Task.Run(() => app.Open([path])), app.Icon is { } icon ? ItemPictures.ToPicture(icon) : null));
            if (OperatingSystem.IsWindows())
            {
                if (all.Items.Count > 0)
                    all.Items.Add(new Separator());
                all.Items.Add(Entry("Choose another app", () => OpenWith.Choose(window.Handle, path)));
            }

            if (all.Items.Count == 0)
                all.Items.Add(Entry("No app was found", isEnabled: false));
        };
        return all;
    }

    private Workspace space => window.Space;

    /// <summary>What other programs added to the menu of the system.</summary>
    private void AddSystem(ContextMenu menu, IReadOnlyList<string> paths, string? background)
    {
        if (OperatingSystem.IsMacOS() || !SystemMenuIsOn)
            return;
        var more = Entry(OperatingSystem.IsWindows() ? "More from Windows" : "More from other apps", glyph: "\uE712");
        more.Items.Add(Entry("Asking the other apps", isEnabled: false));
        menu.Items.Add(new Separator());
        menu.Items.Add(more);
        MenuSession? session = null;
        var gone = new CancellationTokenSource();
        bool isClosed = false, asked = false;
        // Not before the menu is on the screen: loading their code must never hold it up.
        menu.Opened += async (_, _) =>
        {
            if (asked)
                return;
            asked = true;
            session = await SystemMenu.OpenAsync(paths, background, System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Shift, gone.Token);
            if (isClosed)
            {
                session?.Dispose();
                return;
            }

            more.Items.Clear();
            Fill(more, session?.Entries ?? []);
            if (more.Items.Count == 0)
                more.Items.Add(Entry("Other apps added nothing here", isEnabled: false));
        };
        menu.Closed += (_, _) =>
        {
            isClosed = true;
            gone.Cancel();
            var last = session;
            // A click closes the menu first and is done after that.
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => last?.Dispose());
        };
    }

    /// <summary>Tests and pictures do not load the code of other programs.</summary>
    public static bool SystemMenuIsOn { get; set; } = true;

    private bool IsOurs(string verb) => Ours.Contains(verb) || verb switch
    {
        "print" => commands.CanPrint,
        "setdesktopwallpaper" => commands.CanBeBackground,
        "rotate90" or "rotate270" => commands.CanRotate,
        "windows.modernshare" => commands.CanShare,
        _ => false,
    };

    private void Fill(MenuItem into, IReadOnlyList<MenuEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                if (into.Items.Count > 0 && into.Items[^1] is not Separator)
                    into.Items.Add(new Separator());
                continue;
            }

            if (entry.Verb is { } verb && IsOurs(verb.ToLowerInvariant()))
                continue;
            var item = Named(entry.Text, entry.HasChildren ? null : () => Invoke(entry), entry.Icon is { } icon ? ItemPictures.ToPicture(icon) : null);
            item.IsEnabled = entry.IsEnabled;
            item.IsChecked = entry.IsChecked;
            if (entry.HasChildren)
            {
                item.Items.Add(Entry("Asking the other apps", isEnabled: false));
                bool asked = false;
                item.SubmenuOpened += async (_, _) =>
                {
                    if (asked)
                        return;
                    asked = true;
                    var children = await Task.Run(() => entry.Children);
                    item.Items.Clear();
                    Fill(item, children);
                };
            }

            into.Items.Add(item);
        }

        while (into.Items.Count > 0 && into.Items[^1] is Separator)
            into.Items.RemoveAt(into.Items.Count - 1);
    }

    private void Invoke(MenuEntry entry)
    {
        var at = System.Windows.Forms.Cursor.Position;
        entry.Invoke(window.Handle, at.X, at.Y);
    }

    private static void TidyLines(ContextMenu menu)
    {
        for (int i = menu.Items.Count - 1; i >= 0; i--)
            if (menu.Items[i] is Separator && (i == 0 || i == menu.Items.Count - 1 || menu.Items[i - 1] is Separator))
                menu.Items.RemoveAt(i);
    }
}
