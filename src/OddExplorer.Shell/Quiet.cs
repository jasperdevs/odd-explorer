using System.Diagnostics;

namespace OddExplorer.Shell;

/// <summary>Files are broken, gone or locked all the time. That is no reason for the window to see an exception.</summary>
internal static class Quiet
{
    internal static T Try<T>(Func<T> work, T otherwise)
    {
        try { return work(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine(ex);
            return otherwise;
        }
    }

    internal static void Try(Action work) => Try(() => { work(); return true; }, false);
}
