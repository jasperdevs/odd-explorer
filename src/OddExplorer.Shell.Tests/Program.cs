using System.Runtime.InteropServices;
using Xunit.MicrosoftTestingPlatform;
using Xunit.Runner.InProc.SystemConsole;

namespace OddExplorer.Shell.Tests.Start;

/// <summary>
/// For these tests and those of the windows. What xunit would generate, except that on a Mac the tests run beside the main thread. It has to handle messages, as in an app:
/// AVFoundation says there that a video is ready.
/// </summary>
internal static partial class Program
{
    private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(Foundation)]
    private static partial int CFRunLoopRunInMode(nint mode, double seconds, byte onlyOne);

    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsMacOS()) return Run(args);
        nint mode = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(Foundation), "kCFRunLoopDefaultMode"));
        var tests = Task.Run(() => Run(args));
        while (!tests.IsCompleted)
        {
            // Comes back at once as long as there is nothing it could wait for.
            if (CFRunLoopRunInMode(mode, 0.05, 0) == 1) Thread.Sleep(5);
        }
        return tests.GetAwaiter().GetResult();
    }

    private static int Run(string[] args) => args.Any(arg => arg is "--server" or "--internal-msbuild-node")
        ? TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions).GetAwaiter().GetResult()
        : ConsoleRunner.Run(args).GetAwaiter().GetResult();
}
