namespace OddExplorer.Services;

/// <summary>What this copy tells the system about itself: start with it, and be in its menu.</summary>
internal static partial class Installation
{
    /// <summary>A copy from a build folder must not take over what belongs to the installed one, and neither must a test.</summary>
    internal static bool IsDevelopmentCopy
    {
        get
        {
            string program = Program.Replace('\\', '/');
            return AppStoragePaths.Override is not null || program.Length == 0
                || new[] { "/bin/Debug/", "/bin/Release/", "/obj/", "/artifacts/", "/dotnet" }.Any(part => program.Contains(part, StringComparison.OrdinalIgnoreCase));
        }
    }
}
