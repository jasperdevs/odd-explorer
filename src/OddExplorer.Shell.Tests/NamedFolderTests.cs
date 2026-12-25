using Xunit;

namespace OddExplorer.Shell.Tests;

public class NamedFolderTests
{
    /// <summary>Only the names are asked. Nothing is opened or read.</summary>
    [Fact]
    public void Names_that_people_type_in_Explorer_lead_to_their_folder()
    {
        Assert.Null(SystemWindows.FolderNamed("shell:no such name"));
        Assert.Null(SystemWindows.FolderNamed("shell:"));
        Assert.Null(SystemWindows.FolderNamed("startup"));
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.Startup), SystemWindows.FolderNamed("shell:startup"), ignoreCase: true);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), SystemWindows.FolderNamed("Shell:SendTo"), ignoreCase: true);
        Assert.Null(SystemWindows.FolderNamed("shell:MyComputerFolder")); // no folder on a drive
    }
}
