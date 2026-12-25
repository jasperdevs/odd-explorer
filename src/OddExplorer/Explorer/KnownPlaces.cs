using OddExplorer.Files;

namespace OddExplorer.Explorer;

/// <summary>The drives and folders of this computer. Tests and pictures have a made-up computer instead, so nobody's own is seen.</summary>
internal class KnownPlaces
{
    public static KnownPlaces Current { get; set; } = new();
    public virtual IReadOnlyList<Place> Standard() => Places.Standard();
    /// <summary>The drive that Linux itself is on has no name there.</summary>
    public virtual IReadOnlyList<Drive> Drives() => [.. Places.Drives().Select(drive => drive with { Name = drive.Name.Length > 0 ? WithLetter(drive.Name, drive.Path) : Named(drive.Path) })];
    /// <summary>People in Windows know their drives by the letter.</summary>
    internal static string WithLetter(string name, string path) => path is [var letter, ':', '\\'] && !name.Contains(letter + ":", StringComparison.OrdinalIgnoreCase) ? $"{name} ({letter}:)" : name;
    internal static string Named(string path) => path == "/" ? OddExplorer.Services.Words.T("Computer") : path;
    public virtual IReadOnlyList<Place> Cloud() => Places.Cloud();
    /// <summary>Linux has phones among the shares.</summary>
    public virtual IReadOnlyList<Place> Network() => [.. Places.Network().Where(place => Shell.Phones.AtFolder(place.Path) is null)];

    /// <summary>Phones and cameras that are no drive.</summary>
    public virtual IReadOnlyList<Shell.Phone> Phones() => Shell.Phones.Current.Connected();

    public sealed record Everything(IReadOnlyList<Place> Standard, IReadOnlyList<Drive> Drives, IReadOnlyList<Shell.Phone> Phones, IReadOnlyList<Place> Cloud, IReadOnlyList<Place> Network);

    private volatile Everything _last = new([], [], [], [], []);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Since, Task Answer)> _asked = [];

    /// <summary>
    /// All of them at once, for a thread that may wait. A server that does not answer or a drive that fails does not keep the others
    /// away: after a moment there is what is known, and the others follow, if they ever come.
    /// </summary>
    /// <param name="found">Called once more for each that is late.</param>
    public void All(Action<Everything> found)
    {
        var (standard, drives, phones, cloud, network) = (Ask("standard", Standard), Ask("drives", Drives), Ask("phones", Phones), Ask("cloud", Cloud), Ask("network", Network));
        Task[] all = [standard, drives, phones, cloud, network];
        Task.WaitAll(all, 700);
        var late = all.Where(one => !one.IsCompleted).ToList();
        found(Gather());
        foreach (var one in late)
            one.ContinueWith(_ => found(Gather()), TaskScheduler.Default);

        Everything Gather()
        {
            lock (_asked)
                return _last = new(Of(standard, _last.Standard), Of(drives, _last.Drives), Of(phones, _last.Phones), Of(cloud, _last.Cloud), Of(network, _last.Network));
        }

        static IReadOnlyList<T> Of<T>(Task<IReadOnlyList<T>?> answer, IReadOnlyList<T> before) => answer.IsCompletedSuccessfully && answer.Result is { } found ? found : before;
    }

    /// <summary>For the window, which must not wait: what was read the last time.</summary>
    public IReadOnlyList<Place> StandardSoFar => _last.Standard is { Count: > 0 } known ? known : Standard();

    /// <summary>How the system calls the own folder. Null until it was asked, because one of its folders can be on a server.</summary>
    public string? NameOfHome => _last.Standard.FirstOrDefault(place => place.Kind == PlaceKind.Home)?.Name;

    private Task<IReadOnlyList<T>?> Ask<T>(string what, Func<IReadOnlyList<T>> read)
    {
        // What hangs is not asked again and again.
        if (_asked.TryGetValue(what, out var before) && !before.Answer.IsCompleted && Environment.TickCount64 - before.Since > 5000)
            return (Task<IReadOnlyList<T>?>)before.Answer;
        var answer = Task.Run(() =>
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppDiagnostics.LogWarning("places." + what, ex.GetType().Name);
                return null;
            }
        });
        _asked[what] = (Environment.TickCount64, answer);
        return answer;
    }

    /// <summary>The folders in a folder, in no order. Takes as long as the drive or the server does. Throws <see cref="FolderException"/>.</summary>
    public virtual List<Entry> Folders(string path)
    {
        if (Folder.Check(path) is { } problem)
            throw new FolderException(problem, path);
        var found = new List<Entry>();
        Folder.Read(path, portion => found.AddRange(portion.Where(entry => entry.IsFolder && (entry.Flags & EntryFlags.Package) == 0)));
        return found;
    }

    /// <summary>False with what the system says, or with null when files are open there.</summary>
    public virtual (bool Works, string? Problem) Disconnect(Place place) => (Places.Disconnect(place, out string? problem), problem);
}
