using System.IO;
using OddExplorer.Services;
using OddExplorer.UI;
using OddSnap.Models;
using OddSnap.Services;
using Xunit;

namespace OddExplorer.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("oddexplorer-settings-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void WhatIsExportedCanBeImported()
    {
        using var one = new SettingsService(Path.Combine(_folder, "one.json"));
        one.Settings.EnterAction = ResultAction.ShowInFolder;
        one.Settings.Explorer.ShowHidden = true;
        one.Settings.Explorer.Tabs = [new("C:\\Secret")];
        string file = Path.Combine(_folder, "exported.json");
        one.Export(file);
        Assert.DoesNotContain("Secret", File.ReadAllText(file));
        Assert.Single(one.Settings.Explorer.Tabs);

        using var two = new SettingsService(Path.Combine(_folder, "two.json"));
        two.Settings.HasSetUp = true;
        two.Settings.Explorer.Tabs = [new("home:")];
        var (settings, explorer) = (two.Settings, two.Settings.Explorer);
        Assert.True(two.Import(file));
        Assert.Same(settings, two.Settings);
        Assert.Same(explorer, two.Settings.Explorer);
        Assert.Equal(ResultAction.ShowInFolder, settings.EnterAction);
        Assert.True(explorer.ShowHidden);
        Assert.True(settings.HasSetUp);
        Assert.Equal("home:", Assert.Single(explorer.Tabs).Left);
    }

    /// <summary>From another version, or from a hand: what is missing or not possible is as usual, and no folder stays empty because of it.</summary>
    [Theory]
    [InlineData("{ \"Group\": \"Kind\" }")]
    [InlineData("{ \"Group\": \"Kind\", \"Columns\": null, \"Widths\": null, \"GridSize\": 7 }")]
    public void AViewWithMissingPartsWorks(string view)
    {
        string file = Path.Combine(_folder, "settings.json");
        File.WriteAllText(file, $"{{ \"Explorer\": {{ \"Standard\": {view} }} }}");
        using var service = new SettingsService(file);
        service.Load();
        var read = service.Settings.Explorer.Standard;
        Assert.Equal(new Explorer.ViewSettings { Group = Explorer.GroupKey.Kind }, read);
        Assert.Equal(new Explorer.ViewSettings { Group = Explorer.GroupKey.Kind }.GetHashCode(), read.GetHashCode());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[1, 2]")]
    [InlineData("{\"Explorer\": 5, \"EnterAction\": \"Open\"}")]
    [InlineData("a shopping list")]
    public void AnotherFileChangesNothing(string text)
    {
        using var service = new SettingsService(Path.Combine(_folder, "settings.json"));
        service.Settings.StayOpen = true;
        string file = Path.Combine(_folder, "other.json");
        File.WriteAllText(file, text);
        Assert.False(service.Import(file));
        Assert.True(service.Settings.StayOpen);
    }

    [Fact]
    public void ResetKeepsWhatIsNotASetting()
    {
        using var service = new SettingsService(Path.Combine(_folder, "settings.json"));
        var settings = service.Settings;
        (settings.StayOpen, settings.UiScale, settings.HasSetUp) = (true, 1.4, true);
        (settings.Explorer.Favorites, settings.Explorer.ShowHidden) = ([_folder], true);
        service.Reset();
        Assert.Same(settings, service.Settings);
        Assert.False(settings.StayOpen);
        Assert.Equal(1, settings.UiScale);
        Assert.False(settings.Explorer.ShowHidden);
        Assert.Equal(_folder, Assert.Single(settings.Explorer.Favorites!));
        Assert.True(settings.HasSetUp);
    }

    [Fact]
    public void FindsASettingWithItsPageAndSection() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = (SettingsWindow)Rooms.Open("Settings", files);
        window.SettingsSearchBox.Text = "discord";
        AppThread.Settle();
        var found = Assert.IsType<System.Windows.Controls.ListBoxItem>(Assert.Single(window.SettingsSearchResults.Items.Cast<object>()));
        Assert.Equal("Discord, About > Links", System.Windows.Automation.AutomationProperties.GetName(found));
        window.Close();
    });

    /// <summary>Each result has its own place, also when the word is changed while they are shown.</summary>
    [Fact]
    public void ResultsStandBelowEachOtherWhileTheWordChanges() => AppThread.Run(() =>
    {
        AppThread.UseLook(AppThread.Looks[0], dark: true);
        using var files = new MadeUpFiles();
        var window = (SettingsWindow)Rooms.Open("Settings", files);
        foreach (string word in (string[])["discord", "se", "sea", "f", "folder", "d", "discord", "click", "p", "preview", "", "discord", "open"])
        {
            window.SettingsSearchBox.Text = word;
            AppThread.Wait(150);
            if (word.Length < 2)
                continue; // it closes, and opens again with others in it
            double below = -1;
            foreach (var row in window.SettingsSearchResults.Items.Cast<System.Windows.FrameworkElement>())
            {
                if (below > 330)
                    break; // further down than the box shows
                double at = row.TranslatePoint(new System.Windows.Point(0, 0), window.SettingsSearchResults).Y;
                Assert.True(at >= below && row.ActualHeight > 30 && row.ActualWidth > 200, $"{word}: a row of {row.ActualWidth} x {row.ActualHeight} at {at}, the one before ends at {below}.");
                below = at + row.ActualHeight;
            }

            Assert.True(window.SettingsSearchPanel.ActualHeight >= Math.Min(below, 330), $"{word}: the box is {window.SettingsSearchPanel.ActualHeight} high for {below}.");
        }

        window.Close();
    });

    [Fact]
    public void A_backup_that_cannot_be_written_does_not_bring_old_settings_back()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows keeps others from a file that is open.");
        string path = Path.Combine(_folder, "held.json");
        Save(true);
        using (var again = new SettingsService(path))
            again.Load(); // this one makes the copy
        Save(false);
        using (new FileStream(path + ".bak", FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var service = new SettingsService(path))
        {
            service.Load();
            Assert.False(service.Settings.HasSetUp);
        }

        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));

        void Save(bool value)
        {
            using var service = new SettingsService(path);
            service.Load();
            service.Settings.HasSetUp = value;
            service.Save();
        }
    }

    [Fact]
    public void A_file_that_is_held_for_a_moment_is_still_read()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows keeps others from a file that is open.");
        string path = Path.Combine(_folder, "busy.json");
        File.WriteAllText(path, """{"HasSetUp":true}""");
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        // A thread of its own: on a busy computer the shared ones can come too late.
        var letGo = new Thread(() => { Thread.Sleep(150); held.Dispose(); }) { Priority = ThreadPriority.Highest };
        letGo.Start();
        using var service = new SettingsService(path);
        service.Load();
        Assert.True(service.Settings.HasSetUp);
        letGo.Join();
    }

    [Fact]
    public async Task Whoever_changes_the_settings_waits_for_its_turn()
    {
        string path = Path.Combine(_folder, "turns.json");
        using var window = new SettingsService(path) { Patience = TimeSpan.FromMinutes(1) }; // this computer can be busy
        window.Settings.HasSetUp = true;
        Task saved;
        using (var command = new SettingsService(path))
        {
            command.TakeTurn();
            command.Load();
            window.Save();
            saved = Task.Run(window.Flush, TestContext.Current.CancellationToken);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.False(File.Exists(path));
            command.Settings.StayOpen = true;
            Assert.Null(command.SaveNow()); // it has the turn already and doesn't wait for itself
            Assert.True(SettingsService.LoadStatic(path)!.StayOpen);
        }

        await saved;
        Assert.True(SettingsService.LoadStatic(path)!.HasSetUp);
    }

    /// <summary>The one that comes second has nothing left to write, and must still let go.</summary>
    [Fact]
    public async Task Two_that_write_at_the_same_time_let_go_of_the_turn()
    {
        string path = Path.Combine(_folder, "both.json");
        using var service = new SettingsService(path);
        for (int i = 0; i < 40; i++)
        {
            service.Save();
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(service.Flush, TestContext.Current.CancellationToken)));
            using var free = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    [Fact]
    public void A_command_hears_that_the_settings_could_not_be_saved()
    {
        string path = Path.Combine(_folder, "blocked.json");
        Directory.CreateDirectory(path); // a folder has the name
        using var service = new SettingsService(path);
        string? told = null;
        service.SaveFailed += message => told = message;
        service.Reset();
        Assert.Contains("could not be saved", service.SaveNow(othersWait: true));
        Assert.NotNull(told);
        Directory.Delete(path);
        Assert.Null(service.SaveNow());
        Assert.True(File.Exists(path));
    }
}
