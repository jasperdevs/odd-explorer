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
    private readonly object _gate = new();
    private string? _pending;
    private bool _keepUnusedFile, _disposed;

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
            return File.Exists(path) ? Read(File.ReadAllText(path)) : null;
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
            string text = File.ReadAllText(_path);
            Settings = Read(text);
            WriteWhole(BackupPath, text);
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("settings.load", ex, "The settings could not be read. Using the last good copy, or the usual ones.");
            _keepUnusedFile = true;
            try
            {
                if (File.Exists(BackupPath))
                    Settings = Read(File.ReadAllText(BackupPath));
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
    public void Flush()
    {
        string? failure = null;
        lock (_gate)
        {
            if (_pending is null)
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                if (_keepUnusedFile && File.Exists(_path))
                    File.Copy(_path, $"{_path}.unused-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
                _keepUnusedFile = false;
                WriteWhole(_path, _pending);
                _pending = null;
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogError("settings.save", ex);
                failure = ex.Message;
            }
        }

        if (failure is not null)
            SaveFailed?.Invoke(failure);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Dispose();
        Flush();
    }

    private static AppSettings Read(string text)
    {
        var settings = JsonSerializer.Deserialize(text, SettingsJson.Default.AppSettings) ?? new AppSettings();
        settings.Repair();
        return settings;
    }

    private static void WriteWhole(string path, string text)
    {
        string temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
