using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Services;
using OddSnap.UI;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace OddExplorer.UI;

/// <summary>Asks for another name. What is wrong with it is said under the box, and nothing typed is lost.</summary>
internal sealed class RenameDialog : Window
{
    private readonly string _path;
    private readonly TextBox _name = new() { Height = Sizes.ControlHeight, FontSize = Sizes.Text, Padding = new Thickness(12, 4, 12, 4), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _problem = new() { FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };

    public string? Renamed { get; private set; }

    public RenameDialog(string path)
    {
        _path = path;
        Title = Words.T("Rename");
        Width = Sizes.DialogWidth;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        OddSnapWindowChrome.Apply(this);

        var title = new TextBlock { Text = Words.T("Rename"), FontSize = Sizes.Subtitle, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        _name.Text = Path.GetFileName(path);
        AutomationProperties.SetName(_name, Words.T("New name"));
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        LocalizationService.SetSkipContentLocalization(_name, true);
        var body = new StackPanel { Margin = WindowParts.Edge, Children = { title, _name, _problem } };
        var footer = WindowParts.Footer(null, WindowParts.Answer("Cancel", Close, cancels: true), WindowParts.Answer("Rename", Rename, does: true));
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        var border = new Border { Child = root, BorderThickness = Look.Outline };
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        UiScale.ApplyToWindow(this, border, scaleWindowBounds: true);
        Loaded += (_, _) =>
        {
            _name.Focus();
            // The end says what kind of file it is, and is rarely what someone wants to change.
            _name.Select(0, Directory.Exists(path) ? _name.Text.Length : Path.GetFileNameWithoutExtension(path).Length);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Escape or Key.Enter))
                return;
            e.Handled = true;
            if (e.Key == Key.Escape)
                Close();
            else
                Rename();
        };
    }

    private async void Rename()
    {
        try
        {
            Renamed = await FileActions.RenameAsync(_path, _name.Text);
            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            _problem.Text = ex.Message;
            _problem.Visibility = Visibility.Visible;
            _name.Focus();
        }
    }

    /// <returns>The new path, or null when nothing was renamed.</returns>
    public static string? Ask(Window owner, string path)
    {
        var dialog = new RenameDialog(path) { Owner = owner };
        dialog.ShowDialog();
        return dialog.Renamed;
    }
}
