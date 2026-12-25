using System.Windows;
using System.Windows.Controls;
using OddSnap.UI;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace OddExplorer.UI;

/// <summary>What stands in a window where there is nothing: one title, one quiet sentence, and at most one button.</summary>
internal static class EmptyPage
{
    public const double Widest = 360;

    /// <summary>The words come in the language of the person already.</summary>
    public static void Fill(StackPanel page, string title, string sentence = "", UIElement? button = null)
    {
        page.Children.Clear();
        page.HorizontalAlignment = HorizontalAlignment.Center;
        page.VerticalAlignment = VerticalAlignment.Center;
        page.MaxWidth = Widest;
        // A bit above the middle.
        page.Margin = new Thickness(16, 0, 16, 48);
        page.Children.Add(Line(title, 20, "TextFillColorPrimaryBrush", new Thickness(0), FontWeights.SemiBold));
        if (sentence.Length > 0)
            page.Children.Add(Line(sentence, Sizes.Text, "TextFillColorSecondaryBrush", new Thickness(0, 4, 0, 0), FontWeights.Normal));
        if (button is null)
            return;
        if (button is FrameworkElement framed)
            (framed.HorizontalAlignment, framed.Margin) = (HorizontalAlignment.Center, new Thickness(0, 16, 0, 0));
        page.Children.Add(button);
    }

    private static TextBlock Line(string text, double size, string brush, Thickness margin, FontWeight weight)
    {
        var line = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = margin };
        line.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return line;
    }
}
