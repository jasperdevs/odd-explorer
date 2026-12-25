using System.Windows;
using OddExplorer.Services;
using OddExplorer.UI;
using Xunit;

namespace OddExplorer.Tests;

/// <summary>The search does what the keys say.</summary>
public class WindowTests
{
    private static void WithSearch(Action<SearchWindow, MadeUpFiles> test) => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        files.Settings.StayOpen = true;
        var window = new SearchWindow(files.Settings, files.Start());
        window.Open();
        try
        {
            test(window, files);
        }
        finally
        {
            window.Close();
            AppThread.Settle();
        }
    });

    [Fact]
    public void FindsWhileTyping() => WithSearch((window, files) =>
    {
        AppThread.Type(window, "sunset");
        AppThread.Until(() => window.List.Current is not null, "Nothing was found.");
        Assert.Equal("Sunset from the boat.png", window.List.Current!.Name);
        window.Box.Text = "invoce"; // a letter is missing
        AppThread.Until(() => window.List.Current?.Name.Contains("nvoice") == true, "A typing mistake finds nothing.");
        window.Box.Text = "请求"; // nothing has these letters
        AppThread.Until(() => window.List.Count == 0, "Something else was found.");
        window.Box.Text = "請求書";
        AppThread.Until(() => window.List.Count == 1, "Japanese was not found.");
    });

    [Fact]
    public void NothingFoundOffersToLookInsideFiles() => WithSearch((window, files) =>
    {
        int asked = 0;
        window.InsideFilesRequested += () => asked++;
        files.Settings.ContentFolders = [];
        window.Box.Text = "zzzzqqqq";
        AppThread.Until(() => Offered() is not null, "Nothing is offered.");
        Click();
        Assert.Equal(1, asked); // no folder is chosen for it yet: that is in the settings
        files.Settings.ContentFolders = [files.PathOf("Documents")];
        Click();
        AppThread.Until(() => Offered() is null, "It is not looked for inside.");
        Assert.Equal(1, asked);

        void Click() => Offered()!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        System.Windows.Controls.Button? Offered() => Find(window);
        static System.Windows.Controls.Button? Find(DependencyObject from)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(from); i++)
                if (System.Windows.Media.VisualTreeHelper.GetChild(from, i) is var child && (child as System.Windows.Controls.Button is { IsVisible: true, Content: "Look inside files" } button ? button : Find(child)) is { } found)
                    return found;
            return null;
        }
    });

    [Fact]
    public void ArrowsMoveAndStopAtTheEnds() => WithSearch((window, files) =>
    {
        window.Box.Text = "invoice";
        AppThread.Until(() => window.List.Count > 3, "Too little was found.");
        AppThread.Press(window, "Up");
        Assert.Equal(0, window.List.CurrentIndex);
        AppThread.Press(window, "Down");
        AppThread.Press(window, "Down");
        Assert.Equal(2, window.List.CurrentIndex);
        for (int i = 0; i < window.List.Count + 3; i++)
            AppThread.Press(window, "Down");
        Assert.Equal(window.List.Count - 1, window.List.CurrentIndex);
    });

    [Fact]
    public void ANewFileAppearsByItself() => WithSearch((window, files) =>
    {
        window.Box.Text = "brandnew";
        AppThread.Until(() => window.List.Count == 0, "It is there too early.");
        File.WriteAllText(files.PathOf("Documents/A brandnew note.txt"), "hello");
        AppThread.Until(() => window.List.Count == 1, "A new file did not appear.");
        File.Delete(files.PathOf("Documents/A brandnew note.txt"));
        AppThread.Until(() => window.List.Count == 0, "A deleted file is still there.");
    });

    [Fact]
    public void EscapeHidesAndTheWordsStay() => WithSearch((window, files) =>
    {
        window.Box.Text = "lake";
        AppThread.Press(window, "Escape");
        Assert.False(window.IsVisible);
        window.Open();
        Assert.True(window.IsVisible);
        Assert.Equal(("lake", 4), (window.Box.Text, window.Box.SelectionLength));
    });

    [Fact]
    public void ThePageHasItsOwnTitle() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = (SettingsWindow)Rooms.Open("Settings", files);
        window.OpenPage("Inside");
        AppThread.Settle();
        Assert.Equal("Inside files", window.PageTitleText.Text);
        window.Close();
    });

    [Fact]
    public void TheFirstStartHasTwoPages() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = (SetupWizard)Rooms.Open("Setup", files);
        int read = 0;
        window.FilesChosen += () => read++;
        Assert.Equal("Next", window.NextBtn.Content);
        window.NextBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal((1, "Start"), (read, window.NextBtn.Content));
        Assert.StartsWith("Press ", window.TryText.Text);
        window.ShowHotkey(HotkeyState.Taken);
        Assert.Equal("Another app or the system has these keys", window.TryText.Text);
        // It is not promised by a copy that leaves it alone either.
        window.ShowHotkey(HotkeyState.LeftAlone);
        Assert.DoesNotContain("Press", window.TryText.Text);
        window.ShowHotkey(HotkeyState.Works);
        window.Tried();
        Assert.Equal("That was it", window.TryText.Text);
        window.NextBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.True(files.Service.Settings is { HasSetUp: true, StartWithSystem: true });
    });

    [Fact]
    public void ClosingTheFirstStartChangesNothingInTheSystem() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = Rooms.Open("Setup", files);
        window.Show();
        window.Close();
        Assert.Equal((true, false), (files.Service.Settings.HasSetUp, files.Service.Settings.StartWithSystem));
    });
}
