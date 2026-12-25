// The settings of the app are read by the app's own code. These two are all that it needs besides.
namespace OddSnap.Services;

/// <summary>Only the app asks for this. A command always says which file it means.</summary>
internal static class AppStoragePaths
{
    public static string SettingsPath => throw new InvalidOperationException("Say which settings.");
}

/// <summary>A command says what is wrong itself, and writes no log.</summary>
internal static class AppDiagnostics
{
    public static void LogError(string context, Exception exception, string? message = null) { }
}
