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
        var letGo = Task.Delay(150, TestContext.Current.CancellationToken).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        using var service = new SettingsService(path);
        service.Load();
        Assert.True(service.Settings.HasSetUp);
        letGo.Wait(TestContext.Current.CancellationToken);
    }
}
