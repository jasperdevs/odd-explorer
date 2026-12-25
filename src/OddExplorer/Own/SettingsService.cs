using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OddSnap.Models;

namespace OddSnap.Services;

/// <summary>How settings are read and written, worked out when OddExplorer is built, which makes the start faster.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>
/// The settings of OddExplorer in one file. It is replaced at once, never half written, and a copy of the last good one is
/// used when it cannot be read. It has OddSnap's name because the shared windows save through it.
/// </summary>
public sealed class SettingsService : IDisposable
{
    private readonly string _path;
    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new(), _writing = new();
    private bool _isWriting;
    private string? _failure;
    private string? _pending;
    private bool _keepUnusedFile, _disposed;
    private FileStream? _turn;

    public AppSettings Settings { get; private set; } = new();

    /// <summary>Nothing was saved before: someone starts OddExplorer for the first time.</summary>
    public bool IsNew { get; private set; }

    public event Action<string>? SaveFailed;

    public SettingsService(string? path = null)
    {
        _path = path ?? AppStoragePaths.SettingsPath;
        _timer = new System.Threading.Timer(_ => Flush());
    }

    private string BackupPath => _path + ".bak";

    /// <summary>Only for reading, for the shared code that has no service at hand. Null when there are none.</summary>
    public static AppSettings? LoadStatic(string? path = null)
    {
        try
        {
            path ??= AppStoragePaths.SettingsPath;
            return File.Exists(path) ? Read(TextOf(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Load()
    {
        if (!File.Exists(_path) && !File.Exists(BackupPath))
        {
            IsNew = true;
            return;
        }

        try
        {
            string text = TextOf(_path);
            Settings = Read(text);
            // Without a new copy the settings are still the right ones.
            try { WriteWhole(BackupPath, text); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppDiagnostics.LogError("settings.backup", ex); }
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("settings.load", ex, "The settings could not be read. Using the last good copy, or the usual ones.");
            _keepUnusedFile = true;
            try
            {
                if (File.Exists(BackupPath))
                    Settings = Read(TextOf(BackupPath));
            }
            catch (Exception backup)
            {
                AppDiagnostics.LogError("settings.load-backup", backup);
            }
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            _pending = JsonSerializer.Serialize(Settings, SettingsJson.Default.AppSettings);
            if (!_disposed)
            {
                _timer.Change(350, Timeout.Infinite);
                return;
            }
        }

        Flush();
    }

    /// <summary>Writes what is still waiting, right now.</summary>
    public void Flush() => Write(othersWait: false);

    /// <summary>Saves right now, for somebody who wants to know whether it worked.</summary>
    /// <param name="othersWait">A command asks for it, and holds <see cref="TakeTurn"/> itself until it has the answer.</param>
    /// <returns>Why it could not be saved, as a sentence. Null: it is.</returns>
    public string? SaveNow(bool othersWait = false)
    {
        Save();
        return Write(othersWait) is { } failure ? $"The settings could not be saved. {failure}" : null;
    }

    /// <summary>
    /// Whoever reads the settings to write them again does it in here, so that two of them at the same time don't lose what the
    /// other one changed. Before Load, until Dispose.
    /// </summary>
    /// <exception cref="IOException">Somebody else has it, for longer than anything takes.</exception>
    public void TakeTurn() => _turn = Turn(TimeSpan.FromSeconds(15)) ?? throw new IOException("Another program is changing the settings. Try it again.");

    /// <returns>Null: somebody else has it.</returns>
    private FileStream? Turn(TimeSpan patience)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        long until = Environment.TickCount64 + (long)patience.TotalMilliseconds;
        while (true)
        {
            try
            {
                return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            }
            catch (IOException)
            {
                if (Environment.TickCount64 > until)
                    return null;
                Thread.Sleep(5);
            }
        }
    }

    /// <summary>How long the window waits for a command that changes the settings.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(2);

    private FileStream? TurnOrNone()
    {
        try
        {
            return Turn(Patience);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // then writing doesn't work either, and that is said
        }
    }

    private string? Write(bool othersWait)
    {
        lock (_gate)
            if (_pending is null && !_isWriting)
                return null;
        // Outside of the gate, because the window would stand still while it waits. After two seconds it writes anyway: a
        // command never takes that long, and what somebody chose in the window must not get lost.
        using var turn = othersWait || _turn is not null ? null : TurnOrNone();
        string? failure = null;
        // One writes at a time, and not inside of the gate either: a disk can take many seconds, and the window saves at every step.
        lock (_writing)
        {
            string? text;
            lock (_gate)
                (text, _pending, _isWriting) = (_pending, null, _pending is not null);
            if (text is null)
                return _failure; // somebody else wrote it meanwhile
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                if (_keepUnusedFile && File.Exists(_path))
                    File.Copy(_path, $"{_path}.unused-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
                _keepUnusedFile = false;
                WriteWhole(_path, text);
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogError("settings.save", ex);
                failure = ex.Message;
                lock (_gate)
                    _pending ??= text; // unless there is something newer already
            }

            _failure = failure;
            lock (_gate)
                _isWriting = false;
        }

        if (failure is not null)
            SaveFailed?.Invoke(failure);
        return failure;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Dispose();
        Flush();
        _turn?.Dispose();
    }

    /// <summary>The settings in a file for another computer. Which folders are open is not a setting.</summary>
    public void Export(string path)
    {
        var copy = Read(JsonSerializer.Serialize(Settings, SettingsJson.Default.AppSettings));
        copy.Explorer.Tabs = [];
        WriteWhole(path, JsonSerializer.Serialize(copy, SettingsJson.Default.AppSettings));
    }

    /// <returns>False when the file is not one of ours. Then nothing was changed.</returns>
    public bool Import(string path)
    {
        const long most = 2 << 20;
        if (new FileInfo(path).Length > most)
            return false;
        AppSettings read;
        try
        {
            string text = File.ReadAllText(path);
            using (var document = JsonDocument.Parse(text))
                if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(nameof(AppSettings.Explorer), out _) || !document.RootElement.TryGetProperty(nameof(AppSettings.EnterAction), out _))
                    return false;
            read = Read(text);
        }
        catch (JsonException)
        {
            return false;
        }

        Use(read, keepFavorites: false);
        return true;
    }

    public void Reset() => Use(new AppSettings(), keepFavorites: true);

    /// <summary>Others hold on to these objects, so they stay and get the new values. What is open now stays open.</summary>
    private void Use(AppSettings other, bool keepFavorites)
    {
        var (now, explorer) = (Settings, Settings.Explorer);
        (other.HasSetUp, other.LastNewsSeen) = (now.HasSetUp, now.LastNewsSeen);
        var next = other.Explorer ?? new();
        (next.Tabs, next.CurrentTab, next.Width, next.Height, next.IsMaximized) = (explorer.Tabs, explorer.CurrentTab, explorer.Width, explorer.Height, explorer.IsMaximized);
        if (keepFavorites)
            next.Favorites = explorer.Favorites;
        Copy(SettingsJson.Default.ExplorerSettings, next, explorer);
        other.Explorer = explorer;
        Copy(SettingsJson.Default.AppSettings, other, now);
        Save();

        static void Copy<T>(System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, T from, T to)
        {
            foreach (var property in type.Properties)
                if (property is { Get: { } get, Set: { } set })
                    set(to!, get(from!));
        }
    }

    private static AppSettings Read(string text)
    {
        var settings = JsonSerializer.Deserialize(text, SettingsJson.Default.AppSettings) ?? new AppSettings();
        settings.Repair();
        return settings;
    }

    private static void WriteWhole(string path, string text)
    {
        // A name of its own: the app and a command can write at the same time.
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            Patiently(() => { File.Move(temporary, path, overwrite: true); return true; });
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static string TextOf(string path) => Patiently(() =>
    {
        // Whoever reads must not stand in the way of somebody who replaces the file.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    });

    /// <summary>A virus scanner or another program holds a file for a moment. That is no reason to go on without the settings.</summary>
    private static T Patiently<T>(Func<T> work)
    {
        for (int wait = 10; ; wait *= 2)
        {
            try { return work(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && ex is not (FileNotFoundException or DirectoryNotFoundException) && wait < 700) { Thread.Sleep(wait); }
        }
    }
}
