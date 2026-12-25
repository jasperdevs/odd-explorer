using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddExplorer.Files;
using OddExplorer.Services;
using OddSnap.UI;
using CheckBox = System.Windows.Controls.CheckBox;

namespace OddExplorer.Explorer;

/// <summary>
/// A file is there already. Both are shown with what is different, and each answer says what it does. Escape and Cancel stop all
/// of it, as everywhere. What has arrived until then stays, and Undo takes it back.
/// </summary>
internal sealed class QuestionDialog : Window
{
    private readonly Question _question;
    private readonly CheckBox _all;
    private bool _answered;
#if WINDOWS
    private const double BoxEdge = -8; // the box of WPF-UI has room around it
#else
    private const double BoxEdge = 0;
#endif

    public QuestionDialog(Question question, string? toFolder, JobKind kind = JobKind.Copy)
    {
        _question = question;
        Width = question.Kind == QuestionKind.Exists && question.MoreLikeThis > 0 ? 640 : 560; // all answers stand in one row
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        OddSnapWindowChrome.Apply(this);
        LocalizationService.SetSkipContentLocalization(this, true);

        string name = question.Source.Name, where = Location.Folder(Path.GetDirectoryName(question.TargetPath ?? "") is { Length: > 0 } folder ? folder : toFolder ?? "").Title;
        var (title, about) = question.Kind switch
        {
            QuestionKind.Exists => (Words.T("{0} is already in {1}", name, where), question.SameContent == true ? Words.T("Both have the same content.") : ""),
            QuestionKind.FolderExists => (Words.T("There is already a folder {0} in {1}", name, where), Words.T("Putting them together keeps everything that is in both. When a file is in both, you are asked again.")),
            QuestionKind.DeleteForever => (Words.Count(question.MoreLikeThis + 1, "Delete this forever?", "Delete these {0} forever?"), name + "\n\n" + Words.T("This can't be undone.")),
            QuestionKind.CannotTrash => (Words.T(Words.OnWindows ? "{0} can't go to the Recycle Bin" : "{0} can't go to the Trash", name), Words.T("This drive has none, or the file is too large for it. It can only be deleted forever, and that can't be undone.")),
            QuestionKind.NoSpace => (Words.T("There is not enough room"), Words.T("{0} more is needed. Make some room on that drive and go on, or leave out {1}.", Words.Size(Math.Max(0, question.Bytes)), name)),
            QuestionKind.OnlineOnly => (Words.T("{0} is only online", name), Words.T("It has to be downloaded for this: {0}.", Words.Size(Math.Max(0, question.Bytes)))),
            _ => (name, "")
        };
        Title = title;
        var heading = new TextBlock { Text = title, FontSize = Sizes.Subtitle, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Margin = WindowParts.Edge, Children = { heading } };
        if (about.Length > 0)
        {
            var text = new TextBlock { Text = about, FontSize = Sizes.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            body.Children.Add(text);
        }

        if (question is { Kind: QuestionKind.Exists, Target: { } target })
        {
            var both = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            both.ColumnDefinitions.Add(new ColumnDefinition());
            both.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            both.ColumnDefinitions.Add(new ColumnDefinition());
            var left = Side(kind == JobKind.Move ? "The one you are moving" : kind == JobKind.Copy ? "The one you are copying" : "The new one", question.Source, target);
            var right = Side("The one already there", target, question.Source);
            Grid.SetColumn(right, 2);
            both.Children.Add(left);
            both.Children.Add(right);
            body.Children.Add(both);
        }

        _all = new CheckBox { Content = Words.Count(question.MoreLikeThis, "Do the same with the other one", "Do the same with the other {0}"), FontSize = Sizes.Text, Margin = new Thickness(BoxEdge, 16, 0, 0), Visibility = question.MoreLikeThis > 0 && question.Kind != QuestionKind.DeleteForever ? Visibility.Visible : Visibility.Collapsed };
        body.Children.Add(_all);

        UIElement[] answers = question.Kind switch
        {
            // With several to come: bring what is newer, and leave the rest.
            QuestionKind.Exists when question.MoreLikeThis > 0 => [Answer("Skip", Choice.Skip), Answer("Only newer", Choice.ReplaceOlder), Answer("Replace", Choice.Replace), Answer("Keep both", Choice.KeepBoth, does: true)],
            QuestionKind.Exists => [Answer("Skip", Choice.Skip), Answer("Replace", Choice.Replace), Answer("Keep both", Choice.KeepBoth, does: true)],
            QuestionKind.FolderExists => [Answer("Skip", Choice.Skip), Answer("Keep both", Choice.KeepBoth), Answer("Merge", Choice.Merge, does: true)],
            QuestionKind.DeleteForever => [Answer("Cancel", Choice.Cancel, does: true), Answer("Delete forever", Choice.Continue)],
            QuestionKind.CannotTrash => [Answer("Leave it there", Choice.Skip, does: true), Answer("Delete forever", Choice.Continue)],
            QuestionKind.NoSpace => [Answer("Skip", Choice.Skip), Answer("Go on", Choice.Continue, does: true)],
            _ => [Answer("Skip", Choice.Skip), Answer("Download", Choice.Continue, does: true)]
        };
        var root = new DockPanel();
        // Stopping everything stands apart from the answers about this file.
        UIElement? stop = question.Kind == QuestionKind.DeleteForever ? null : WindowParts.Answer("Cancel", Close);
        if (stop is FrameworkElement apart)
            apart.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        var footer = WindowParts.Footer(stop, answers);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        var border = new Border { Child = root, BorderThickness = Look.Outline };
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        UiScale.ApplyToWindow(this, border, scaleWindowBounds: true);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            Close();
        };
        Closed += (_, _) =>
        {
            if (!_answered)
                _question.Answer(Choice.Cancel, false);
        };
    }

    private UIElement Answer(string text, Choice choice, bool does = false)
    {
        var button = WindowParts.Answer(text, () =>
        {
            _answered = true;
            _question.Answer(choice, _all.IsChecked == true);
            Close();
        }, does: does);
        if (does)
            Loaded += (_, _) => button.Focus();
        if (choice == Choice.Replace)
            button.ToolTip = Words.T(Words.OnWindows ? "The one that is there goes to the Recycle Bin." : "The one that is there goes to the Trash.");
        if (choice == Choice.ReplaceOlder)
            button.ToolTip = Words.T("Replaces the one that is there only when the new one is newer.");
        return button;
    }

    /// <summary>What is newer and what is larger is said in words, because that is what the choice is about.</summary>
    private static Border Side(string title, Entry entry, Entry other)
    {
        var name = new TextBlock { Text = Words.T(title), FontSize = Sizes.SmallText };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var lines = new StackPanel { Children = { name } };
        long apart = entry.ModifiedTicksUtc - other.ModifiedTicksUtc;
        Add(Words.FullDate(new DateTime(entry.ModifiedTicksUtc, DateTimeKind.Utc)), apart > TimeSpan.TicksPerSecond * 2 ? "newer" : "");
        Add(Words.Size(Math.Max(0, entry.Size)), entry.Size > other.Size ? "larger" : "");
        var card = new Border { Child = lines, CornerRadius = new CornerRadius(4), Padding = new Thickness(12), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;

        void Add(string fact, string more)
        {
            var line = new TextBlock { Text = more.Length > 0 ? $"{fact}, {Words.T(more)}" : fact, FontSize = Sizes.Text, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, FontWeight = more.Length > 0 ? FontWeights.SemiBold : FontWeights.Normal };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            lines.Children.Add(line);
        }
    }
}
