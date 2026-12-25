using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace OddSnap.Services;

/// <summary>
/// The log for bug reports, with the same calls as OddSnap's. It says what went wrong and where in the program, and never
/// which file it was: every message of the system about a file has its name in it, so everything that looks like a name or
/// a path is taken out here, in the one place where the log is written.
/// </summary>
public static partial class AppDiagnostics
{
    private const int MostFiles = 30;
    private const long MostBytes = 5 * 1024 * 1024;
    private static readonly object Gate = new();
    private static bool s_tidied;

    // From the first quotation mark or path to the end of the line: a name can have any letter in it, so nothing says where it ends.
    [GeneratedRegex("""(['"\u2018\u201C\u00AB\u201E]|\b[A-Za-z]:[\\/]|\\\\|(?<=^|[\s(=:])(~|\.{1,2})?/).*""")]
    private static partial Regex Names();

    [GeneratedRegex(@"\) in .*$", RegexOptions.Multiline)]
    private static partial Regex Sources();

    /// <summary>When false nothing is written and no folder is made.</summary>
    public static bool Enabled { get; set; } = true;

    public static string CurrentLogPath => Path.Combine(AppStoragePaths.LogDirectory, $"oddexplorer-{DateTime.Now:yyyyMMdd}.log");
    public static void LogInfo(string context, string message) => Write("INFO", context, message, null);
    public static void LogWarning(string context, string message, Exception? exception = null) => Write("WARN", context, message, exception);
    public static void LogError(string context, Exception exception, string? message = null) => Write("ERROR", context, message ?? "", exception);

    internal static string WithoutNames(string? text) => string.IsNullOrEmpty(text) ? "" : string.Join("\n", text.Split('\n').Select(line => Names().Replace(line.TrimEnd('\r'), "[left out]")));

    private static void Describe(StringBuilder text, Exception? exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            text.Append("  ").Append(ex.GetType().FullName).Append(" 0x").Append(ex.HResult.ToString("X8")).Append(": ").AppendLine(WithoutNames(ex.Message).ReplaceLineEndings(" "));
            if (ex.StackTrace is { } where)
                text.AppendLine(Sources().Replace(where, ")"));
        }
    }

    internal static string Entry(string level, string context, string message, Exception? exception)
    {
        var text = new StringBuilder($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {context}: {WithoutNames(message)}").AppendLine();
        Describe(text, exception);
        return text.ToString();
    }

    private static void Write(string level, string context, string message, Exception? exception)
    {
        if (!Enabled)
            return;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppStoragePaths.LogDirectory);
                string path = CurrentLogPath;
                if (new FileInfo(path) is { Exists: true, Length: > MostBytes })
                    File.WriteAllLines(path, [.. File.ReadAllLines(path).TakeLast(5000)]);
                File.AppendAllText(path, Entry(level, context, message, exception));
                if (s_tidied)
                    return;
                s_tidied = true;
                foreach (string old in Directory.GetFiles(AppStoragePaths.LogDirectory, "oddexplorer-*.log").OrderDescending().Skip(MostFiles))
                    File.Delete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A log that can't be written must not stop anything.
        }
    }
}
