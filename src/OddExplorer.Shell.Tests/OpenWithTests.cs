namespace OddExplorer.Shell.Tests;

public class OpenWithTests(ITestOutputHelper output)
{
    [Fact]
    public void AppsAreListedWithNameAndIcon()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "Linux: see LinuxTests");
        using var files = new TestFiles();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var apps = OpenWith.For(files.Text("a.txt"));
        output.WriteLine($"{watch.ElapsedMilliseconds} ms: " + string.Join(", ", apps.Select(app => app.Name + (app.IsDefault ? "*" : ""))));
        Assert.NotEmpty(apps);
        Assert.All(apps, app => Assert.False(string.IsNullOrWhiteSpace(app.Name)));
        Assert.Contains(apps, app => app.Icon is not null);
        Assert.True(apps.Count(app => app.IsDefault) <= 1);
        TestFiles.Keep("open-with", apps.Select(app => app.Icon));
    }

    [Fact]
    public void NoAppsForWhatNobodyKnows()
    {
        using var files = new TestFiles();
        Assert.DoesNotContain(OpenWith.For(files.Folder), app => app.IsDefault && OperatingSystem.IsWindows());
        Assert.NotNull(OpenWith.For(Path.Combine(files.Folder, "gone.oddunknown")));
        Assert.Empty(OpenWith.For(""));
        Assert.False(OpenWith.Choose(0, Path.Combine(files.Folder, "gone.txt")));
    }
}
