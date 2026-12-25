using System.Collections;
using System.IO;
using OddExplorer.Files;
using OddSnap.Services;

namespace OddExplorer.Explorer;

/// <summary>
/// Files and folders inside a ZIP file that were copied or are being dragged. As a list of paths they are "C:\a.zip\b.txt", which only
/// OddExplorer understands: here they are extracted straight to where they go.
/// </summary>
internal sealed class Packed(string zip, IReadOnlyList<string> inside) : IReadOnlyList<string>
{
    public string Zip { get; } = zip;
    public IReadOnlyList<string> Inside { get; } = inside;

    public static Packed Of(IReadOnlyList<Item> items) => new(items[0].InZip!.Value.Zip, [.. items.Select(item => item.InZip!.Value.Inside)]);

    /// <summary>"/" in a ZIP file, "\" on Windows.</summary>
    public static string PathOf(string zip, string inside) => inside.Length == 0 ? zip : Path.Combine(zip, inside.Replace('/', Path.DirectorySeparatorChar));

    public int Count => Inside.Count;
    public string this[int index] => PathOf(Zip, Inside[index]);
    public IEnumerator<string> GetEnumerator() => Inside.Select(one => PathOf(Zip, one)).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // What was copied. Other programs get real files, a moment later.

    private static (Packed Packed, IReadOnlyList<string> Files)? s_copied;

    /// <summary>When the list of copied files is what was copied inside a ZIP file.</summary>
    public static Packed? Copied(IReadOnlyList<string> paths) => s_copied is { } copied && (paths.SequenceEqual(copied.Packed) || copied.Files.Count > 0 && paths.SequenceEqual(copied.Files)) ? copied.Packed : null;

    /// <param name="failed">Called on the thread of the window.</param>
    public Task Copy(Action<Exception> failed)
    {
        s_copied = (this, []);
        var put = FileClipboard.Current.Put([.. this], cut: false);
        var window = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Task.Run(() => Unpacked.All(this)).ContinueWith(made => window.BeginInvoke(() =>
        {
            if (s_copied is not { } copied || copied.Packed != this || FileClipboard.Current.Get() is not { } now || !now.Paths.SequenceEqual(this))
                return; // something else was copied meanwhile
            if (made.IsCompletedSuccessfully && made.Result.Count > 0)
            {
                s_copied = (this, made.Result);
                FileClipboard.Current.Put(made.Result, cut: false);
            }
            else if (made.Exception is { } problem)
                failed(problem.GetBaseException());
        }), TaskScheduler.Default);
        return put;
    }

    /// <summary>They are still what the next Paste gives.</summary>
    internal static bool IsInUse => s_copied is { Files.Count: > 0 } copied && FileClipboard.Current.Get() is { } now && now.Paths.SequenceEqual(copied.Files);
}

/// <summary>
/// Files out of a ZIP file or a phone that other programs open, show or paste. They lie in a folder that only this user can read, are marked as "only
/// to read" so that nobody works in them by mistake, and are cleared away with the app or at the next start.
/// </summary>
internal static class Unpacked
{
    /// <summary>More than that is not written in passing: for a preview, or while something is being dragged.</summary>
    public const long MostInPassing = 64 << 20;
    private const string Start = "oddexplorer-unpacked-";
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Known = [];
    private static readonly Dictionary<string, string> Origins = new(StringComparer.Ordinal);
    private static string? s_root;

    /// <summary>One file, to be opened or shown. Asked again it is the same one. Not for the thread of the window.</summary>
    public static string One(string zip, string inside, CancellationToken ct = default)
    {
        string key = $"{zip}|{File.GetLastWriteTimeUtc(zip).Ticks}|{inside}";
        lock (Gate)
        {
            if (Known.TryGetValue(key, out string? there) && File.Exists(there))
                return there;
            string file = ZipFolder.Unpack(zip, [inside], NewFolder(), ct)[0] ?? throw new FileNotFoundException(null, inside);
            new FileInfo(file).IsReadOnly = true;
            lock (Origins)
                Origins[file] = zip;
            return Known[key] = file;
        }
    }

    /// <summary>The same for a file that comes from somewhere else.</summary>
    /// <param name="get">Writes it into the folder, and says how it is called.</param>
    public static string Keep(string key, Func<string, string> get)
    {
        lock (Gate)
            if (Known.TryGetValue(key, out string? there) && File.Exists(there))
                return there;
        // Not within the lock: a phone can take its time.
        string file = get(NewFolder());
        new FileInfo(file).IsReadOnly = true;
        lock (Gate)
            return Known[key] = file;
    }

    public static IReadOnlyList<string> All(Packed packed, CancellationToken ct = default) =>
        [.. ZipFolder.Unpack(packed.Zip, packed.Inside, NewFolder(), ct).OfType<string>()];

    /// <summary>A ZIP file that itself was in one is extracted beside the outer one, not into a folder nobody finds.</summary>
    public static string FolderFor(string zip)
    {
        lock (Origins)
            while (Origins.TryGetValue(zip, out string? outer))
                zip = outer;
        return Path.GetDirectoryName(zip) ?? zip;
    }

    private static string NewFolder()
    {
        lock (Gate)
            s_root ??= Directory.CreateTempSubdirectory(Start).FullName;
        return Directory.CreateDirectory(Path.Combine(s_root, Path.GetRandomFileName())).FullName;
    }

    /// <summary>When the app closes. What was copied stays for whoever pastes it later; the next start takes it away.</summary>
    public static void Close()
    {
        if (s_root is null || Packed.IsInUse || OnPhone.IsInUse)
            return;
        Remove(s_root);
        lock (Gate)
        {
            Known.Clear();
            s_root = null;
        }
    }

    /// <summary>What a last time left behind. Another OddExplorer can be running, so only what is a day old.</summary>
    public static void RemoveOld()
    {
        try
        {
            foreach (string folder in Directory.EnumerateDirectories(Path.GetTempPath(), Start + "*"))
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) > TimeSpan.FromDays(1))
                    Remove(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppDiagnostics.LogWarning("unpacked.old", ex.GetType().Name);
        }
    }

    private static void Remove(string folder)
    {
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                file.IsReadOnly = false;
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another app still has one of them open. The next start tries again.
        }
    }
}
