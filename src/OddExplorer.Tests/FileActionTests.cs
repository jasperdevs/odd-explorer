using OddExplorer.Services;
using Xunit;

namespace OddExplorer.Tests;

public sealed class FileActionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("oddexplorer-files-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string Make(string name, string text = "x")
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void RenamesAndSaysWhere()
    {
        string path = Make("old.txt", "mine");
        string renamed = FileActions.Rename(path, " ny è 名前.txt ");
        Assert.Equal(Path.Combine(_folder, "ny è 名前.txt"), renamed);
        Assert.Equal("mine", File.ReadAllText(renamed));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void NeverRenamesOverAnotherFile()
    {
        string path = Make("one.txt", "one");
        Make("two.txt", "two");
        Directory.CreateDirectory(Path.Combine(_folder, "three"));
        Assert.Throws<IOException>(() => FileActions.Rename(path, "two.txt"));
        Assert.Throws<IOException>(() => FileActions.Rename(path, "three"));
        Assert.Equal("one", File.ReadAllText(path));
        Assert.Equal("two", File.ReadAllText(Path.Combine(_folder, "two.txt")));
    }

    [Fact]
    public void ChangesOnlyTheCapitals()
    {
        string file = FileActions.Rename(Make("photo.txt"), "Photo.TXT");
        Directory.CreateDirectory(Path.Combine(_folder, "folder"));
        FileActions.Rename(Path.Combine(_folder, "folder"), "Folder");
        Assert.Equal("Photo.TXT", Path.GetFileName(file));
        Assert.Equal(["Folder", "Photo.TXT"], Directory.GetFileSystemEntries(_folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("../elsewhere.txt")]
    public void RefusesWhatIsNoName(string name)
    {
        string path = Make("stays.txt");
        Assert.Throws<IOException>(() => FileActions.Rename(path, name));
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("dot.")]
    public void WindowsHasMoreRules(string name)
    {
        Assert.Equal(OperatingSystem.IsWindows(), FileActions.WhyNotAName(name) is not null);
        Assert.Null(FileActions.WhyNotAName("com.txt"));
        Assert.Null(FileActions.WhyNotAName("Communion.txt"));
    }

    [Fact]
    public void SaysWhenAFileIsGone()
    {
        string path = Path.Combine(_folder, "gone.txt");
        Assert.Contains("gone.txt", Assert.Throws<IOException>(() => FileActions.Rename(path, "b")).Message);
        Assert.Throws<IOException>(() => FileActions.Delete(path));
        Assert.Throws<IOException>(() => FileActions.Open(path));
    }

    /// <summary>Only on a test computer: elsewhere it would leave a file in someone's Recycle Bin.</summary>
    [Fact]
    public void DeletesToTheRecycleBin()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "Only on Actions");
        string path = Make("bin.txt");
        FileActions.Delete(path);
        Assert.False(File.Exists(path));
    }
}
