using System.Runtime.InteropServices;
using Odd.Core;
using Border = Odd.Core.Engine;
using Question = Odd.Core.Ask;

namespace OddExplorer.Engine;

/// <summary>
/// The Rust side of the engine (core/engine/src/lib.rs): every function there has its caller here, and nowhere else.
/// </summary>
internal static class Core
{
    private static readonly Lazy<bool> s_there = new(IsThere);

    /// <summary>For tests and measurements: false does the work the old way, in C#.</summary>
    internal static volatile bool Allowed = true;

    /// <summary>
    /// False when the library is not beside the program. Every project that starts has to import
    /// core/csharp/Native.targets for that. Until all of them do, the C# code stays as the way that always works.
    /// </summary>
    public static bool Use => Allowed && s_there.Value;

    private static bool IsThere()
    {
        try
        {
            // The smallest question there is: a folder without a name, which is nowhere.
            return Border.Run("list", new Question().Bytes([]).Number(0), static (ref Answer answer) =>
            {
                answer.Number();
                int state = answer.Count();
                return answer.Count() == 0 && state == Gone;
            });
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException or EngineException or InvalidDataException)
        {
            return false;
        }
    }

    // How a folder could be read. The same numbers as `State` in list.rs.
    public const int Read = 0, Gone = 1, Unreadable = 2;

    private static ReadOnlySpan<byte> Units(string text) => MemoryMarshal.AsBytes(text.AsSpan());

    /// <summary>A name or a path: UTF-16 as it is, so also a name that is no proper text stays whole.</summary>
    private static ReadOnlySpan<char> Name(ref Answer answer) => MemoryMarshal.Cast<byte, char>(answer.Bytes());

    /// <summary>What is in one folder. Gives how it could be read, and its own time (0 when the system doesn't say).</summary>
    public static int List(string path, long knownTime, Scanner.Listing into, out long time)
    {
        long changed = 0;
        int state = Border.Run("list", new Question().Bytes(Units(path)).Number(knownTime), (ref Answer answer) =>
        {
            changed = answer.Number();
            return Folder(ref answer, into);
        });
        time = changed;
        return state;
    }

    /// <summary>State, count and entries of one folder, as `folder` in lib.rs writes them.</summary>
    private static int Folder(ref Answer answer, Scanner.Listing into)
    {
        int state = answer.Count();
        int count = answer.Count();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<char> name = Name(ref answer);
            long size = answer.Number(), mtime = answer.Number();
            into.Add(name, size, mtime, (ushort)answer.Count());
        }
        return state;
    }

    /// <summary>Names as they are searched (see fold.rs): the same bytes as Folding.FoldToBytes gives.</summary>
    public static byte[][] Fold(IReadOnlyCollection<string> names) =>
        Border.Run("fold", new Question().List(names, static (ask, name) => ask.Bytes(Units(name))),
            static (ref Answer answer) => answer.List(static (ref Answer one) => one.Bytes().ToArray()));

    /// <summary>One folder of a walk. The listing is only good until this is back.</summary>
    public delegate void Visit(string path, int state, long time, Scanner.Listing listing);

    /// <summary>
    /// Everything below the roots, read with that many threads. A folder always comes before the folders inside it,
    /// one at a time. With one thread it is the thread that asks, so its priority counts.
    /// </summary>
    public static void Walk(IReadOnlyCollection<string> roots, int threads, bool ignoreCase, IReadOnlyCollection<string> excluded,
        IReadOnlyCollection<string> mounts, IReadOnlyCollection<string> otherRoots, Visit visit, CancellationToken cancel)
    {
        static void Text(Question ask, string text) => ask.Bytes(Units(text));
        Question ask = new Question().List(roots, Text).Number(threads).Yes(ignoreCase).List(excluded, Text).List(mounts, Text).List(otherRoots, Text);
        var listing = new Scanner.Listing();
        Border.Run("walk", ask, static (ref Answer _) => true, (ref Answer part) =>
        {
            while (part.More)
            {
                string path = Name(ref part).ToString();
                long time = part.Number();
                listing.Clear();
                int state = Folder(ref part, listing);
                visit(path, state, time, listing);
            }
        }, null, cancel);
    }
}
