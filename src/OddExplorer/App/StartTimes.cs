using System.Diagnostics;

namespace OddExplorer;

/// <summary>Where the time of a start goes, for the diagnostic log. Only names of steps and milliseconds.</summary>
internal static class StartTimes
{
    private static readonly List<string> Steps = [];
    private static long _last = Environment.TickCount64;

    /// <summary>The step that ends now.</summary>
    public static void Done(string step)
    {
        long now = Environment.TickCount64;
        if (Steps.Count == 0)
            Steps.Add($"before {(long)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds - (now - _last)} ms");
        Steps.Add($"{step} {now - _last} ms");
        _last = now;
    }

    public static void Write()
    {
        OddSnap.Services.AppDiagnostics.LogInfo("startup.times", string.Join(", ", Steps));
        Steps.Clear();
    }
}
