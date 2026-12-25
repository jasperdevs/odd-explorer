using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OddExplorer.Explorer;
using Xunit;

namespace OddExplorer.Tests;

public class ScrollBarTests
{
    [Fact]
    public void TheHandleCanBeHeldAmongManyFiles() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        string many = files.PathOf("Documents/Many");
        Directory.CreateDirectory(many);
        for (int i = 0; i < 3000; i++)
            File.WriteAllText(Path.Combine(many, $"{i}.txt"), "");
        var window = new ExplorerWindow(files.Space, [Location.Folder(many)]);
        window.Show();
        AppThread.Until(() => window.Active.Items.Count == 3000, "The files did not come.");
        AppThread.Settle();
        var handle = Below(window.Active.Items).OfType<Thumb>().First(thumb => thumb.IsVisible && thumb.ActualHeight > 0);
        Assert.InRange(handle.ActualHeight, 30, 60);
        window.Close();
    });

    private static IEnumerable<System.Windows.DependencyObject> Below(System.Windows.DependencyObject part)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++)
        {
            var child = VisualTreeHelper.GetChild(part, i);
            yield return child;
            foreach (var deeper in Below(child))
                yield return deeper;
        }
    }
}
