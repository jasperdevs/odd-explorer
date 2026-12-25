using Xunit;

namespace OddExplorer.Files.Tests;

public class ShortcutTests
{
    [Fact]
    public void ShortcutsSayWhereTheyLead()
    {
        string folder = Directory.CreateTempSubdirectory("oddexplorer-links-").FullName;
        try
        {
            string file = Path.Combine(folder, "report ü.txt"), link = Path.Combine(folder, "to it" + (OperatingSystem.IsWindows() ? ".lnk" : ""));
            File.WriteAllText(file, "x");
            if (OperatingSystem.IsWindows())
                new WindowsShortcuts().Make(file, link);
            else
                File.CreateSymbolicLink(link, file);
            Assert.Equal(file, Shortcuts.TargetOf(link));
            File.Delete(file);
            Assert.Equal(file, Shortcuts.TargetOf(link)); // and that is said, not looked for
            Assert.Null(Shortcuts.TargetOf(Path.Combine(folder, "nothing.txt")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
