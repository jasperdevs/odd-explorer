namespace Odd.Core;

/// <summary>What the app has to tell apart. The numbers are the same as in trouble.rs.</summary>
public enum Trouble
{
    Canceled = 1,
    NotFound = 2,
    NoAccess = 3,
    /// <summary>Another program has the file open.</summary>
    InUse = 4,
    /// <summary>The disk has no room left.</summary>
    Full = 5,
    Exists = 6,
    /// <summary>A file, or a question, is not what it should be.</summary>
    Damaged = 7,
    /// <summary>A bug in the engine. The app goes on.</summary>
    Crashed = 8,
    Other = 9,
}

/// <summary>
/// The engine has no answer. Find the words for people by <see cref="Trouble"/>, in their language.
/// The message is English, can have a path in it, and is only for the log.
/// </summary>
public sealed class EngineException(Trouble trouble, string function, string path, string detail)
    : Exception($"{function}: {trouble}. {detail}")
{
    public Trouble Trouble { get; } = trouble;

    /// <summary>The file or folder it was about, or nothing.</summary>
    public string? Path { get; } = path.Length == 0 ? null : path;
}
