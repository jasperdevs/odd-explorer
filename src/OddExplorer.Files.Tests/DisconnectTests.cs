using OddExplorer.Files;
using Xunit;

namespace OddExplorer.Files.Tests;

public class DisconnectTests
{
    [Theory, InlineData(0), InlineData(2401), InlineData(2402), InlineData(2404)]
    public void Open_files_have_a_sentence_of_the_app(int result) => Assert.True(!OperatingSystem.IsWindows() || Places.Why(result) is null);

    /// <summary>Nothing is called that, so nothing can go away.</summary>
    [Fact]
    public void What_is_not_connected_says_so()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.False(Places.Disconnect(new Place(PlaceKind.Network, "nobody", @"\\oddexplorer-nobody\nothing"), out string? problem));
        Assert.False(string.IsNullOrWhiteSpace(problem));
    }
}
