using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OddExplorer.Files;
using OddExplorer.Services;
using OddSnap.Services;

namespace OddExplorer.Explorer;

/// <summary>
/// How each folder was shown the last time. Only what someone changed is kept, for the folders that were used last.
/// A folder without its own settings is shown like the standard says.
/// </summary>
internal sealed class ViewMemory
{
    private const int Most = 3000;
    private static readonly JsonSerializerOptions Format = new() { Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    private readonly string _file;
    private readonly Dictionary<string, Kept> _kept;
    private readonly object _gate = new(), _writing = new();
    private long _clock;
    private Task _saving = Task.CompletedTask;
    private bool _isDirty;

    private sealed record Kept(ViewSettings View, long Used);

    public ViewMemory(string? file = null)
    {
        _file = file ?? Path.Combine(AppStoragePaths.DataDirectory, "folders.json");
        _kept = new Dictionary<string, Kept>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(_file) && JsonSerializer.Deserialize<Dictionary<string, Kept>>(File.ReadAllBytes(_file), Format) is { } read)
                foreach (var (folder, kept) in read)
                    if (kept?.View is not null)
                        _kept[folder] = kept;
            _clock = _kept.Count == 0 ? 0 : _kept.Values.Max(kept => kept.Used);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            AppDiagnostics.LogWarning("folders.read", ex.Message); // damaged: every folder starts again with the standard
        }

        _known = (KnownPlaces.Current, Task.Run(KnownPlaces.Current.Standard)); // so that the first folder does not wait for it
    }

    public ViewSettings Standard { get; set; } = new();

    public ViewSettings For(string folder)
    {
        lock (_gate)
            if (_kept.TryGetValue(folder, out var kept))
                return kept.View;
        foreach (var place in Known())
            if (place.Kind == PlaceKind.Pictures && (Finder.Same(folder, place.Path) || folder.StartsWith(Path.TrimEndingDirectorySeparator(place.Path) + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)))
                return Standard with { View = ViewKind.Grid };
            // What was just downloaded is what people look for there. Unless they chose an order for every folder.
            else if (place.Kind == PlaceKind.Downloads && Finder.Same(folder, place.Path) && Standard is { Sort: SortKey.Name, Group: GroupKey.None })
                return Standard with { Sort = SortKey.Modified, Descending = true, Group = GroupKey.Modified };
        return Standard;
    }

    private (KnownPlaces From, Task<IReadOnlyList<Place>> Places)? _known;

    private IReadOnlyList<Place> Known()
    {
        if (_known is not { } known || known.From != KnownPlaces.Current)
            _known = known = (KnownPlaces.Current, Task.Run(KnownPlaces.Current.Standard));
        // A folder of these can be on a computer that is off. Then the folder that is opened now looks like any other.
        return Task.WaitAny([known.Places], 150) == 0 && known.Places.IsCompletedSuccessfully ? known.Places.Result : [];
    }

    public void Keep(string folder, ViewSettings view)
    {
        lock (_gate)
        {
            _kept[folder] = new Kept(view, ++_clock);
            if (_kept.Count > Most)
                foreach (var old in _kept.OrderBy(pair => pair.Value.Used).Take(Most / 10).Select(pair => pair.Key).ToList())
                    _kept.Remove(old);
            _isDirty = true;
            if (_saving.IsCompleted)
                _saving = SaveSoon();
        }
    }

    public void Forget()
    {
        lock (_gate)
        {
            _kept.Clear();
            _isDirty = true;
        }

        Task.Run(Save);
    }

    private async Task SaveSoon()
    {
        await Task.Delay(1500).ConfigureAwait(false);
        Save();
    }

    public void Save()
    {
        lock (_writing)
        {
            byte[] all;
            // The window asks for the next folder meanwhile, and a disk can take long.
            lock (_gate)
            {
                if (!_isDirty)
                    return;
                _isDirty = false;
                all = JsonSerializer.SerializeToUtf8Bytes(_kept, Format);
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                string beside = _file + ".new";
                File.WriteAllBytes(beside, all);
                File.Move(beside, _file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppDiagnostics.LogWarning("folders.write", ex.Message);
            }
        }
    }
}
