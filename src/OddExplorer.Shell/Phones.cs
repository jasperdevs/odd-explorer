using System.Collections.Concurrent;

namespace OddExplorer.Shell;

public enum PhoneKind { Phone, Camera, Player }

/// <param name="Id">How the system calls it. The same one again gets the same id.</param>
/// <param name="Name">Empty when the system does not know one.</param>
/// <param name="Folder">Where Linux has put it among the folders. Then it is used like any other folder. null: ask <see cref="Phones"/>.</param>
public sealed record Phone(string Id, string Name, PhoneKind Kind, string? Folder = null);

/// <param name="Id">Only good for as long as the phone is connected.</param>
/// <param name="Size">-1: not known.</param>
public sealed record PhoneItem(string Id, string Name, bool IsFolder, long Size = -1, DateTime? Modified = null, DateTime? Created = null, bool IsHidden = false);

public enum PhoneTrouble
{
    /// <summary>It is there, but shows nothing until somebody unlocks it and allows it.</summary>
    Locked,
    Gone,
    /// <summary>The phone is there, and this file or folder is not.</summary>
    Missing,
    /// <summary>It took too long, and was given up.</summary>
    NoAnswer,
    /// <summary>It stopped in the middle, or said something else.</summary>
    BrokeOff,
}

public sealed class PhoneException(PhoneTrouble why, Exception? inner = null) : IOException(why.ToString(), inner)
{
    public PhoneTrouble Why { get; } = why;

    /// <summary>The next file would have the same trouble.</summary>
    public bool IsForAll => Why is PhoneTrouble.Locked or PhoneTrouble.Gone or PhoneTrouble.NoAnswer;
}

/// <summary>
/// The way to phones and cameras: the one of the system, or a made-up one for tests. Each call may hang for good, that is taken care
/// of in <see cref="Phones"/>. What does not work is a <see cref="PhoneException"/>. Nothing here can change what is on a phone.
/// </summary>
public interface IPhoneLink
{
    /// <summary>One came or went. On any thread.</summary>
    event Action? Changed;
    IReadOnlyList<Phone> Connected();
    /// <summary>One after the other, so that each one shows that the phone still answers.</summary>
    /// <param name="folder">null: the storages of the phone.</param>
    IEnumerable<PhoneItem> Read(string phone, string? folder);
    /// <summary>What has this id now. null: nothing.</summary>
    PhoneItem? Look(string phone, string id);
    /// <summary>The small picture that the phone has of it, as a JPEG file.</summary>
    byte[]? Picture(string phone, string file);
    /// <summary>Its Length is what the phone says, or -1.</summary>
    Stream Open(string phone, string file);
}

/// <summary>
/// Phones and cameras that have no drive. All of this waits, so it is nothing for the window's thread. The phone itself is asked on
/// threads that nobody waits for longer than the patience: one that is locked, asleep or pulled out leaves only such a thread behind.
/// </summary>
public sealed class Phones(IPhoneLink link, TimeSpan? patience = null)
{
    private const int MostStuck = 3;
    private static Phones? s_current;
    public static Phones Current
    {
        get => s_current ?? Interlocked.CompareExchange(ref s_current, new Phones(OperatingSystem.IsWindows() ? new WindowsPhones() : OperatingSystem.IsLinux() ? new LinuxPhones() : new NoPhones()), null) ?? s_current;
        set => s_current = value;
    }

    // A folder with ten thousand pictures takes its time before the first name comes.
    private readonly TimeSpan _patience = patience ?? TimeSpan.FromSeconds(40);
    private readonly ConcurrentDictionary<(string Phone, string Inside), string> _ids = [];
    private readonly ConcurrentDictionary<string, int> _stuck = [];
    private readonly SemaphoreSlim _pictures = new(1);
    private readonly object _gate = new();
    private IReadOnlyList<Phone> _last = [];
    private bool _follows;
    private Action? _changed;

    /// <summary>One came or went. On any thread.</summary>
    public event Action? Changed
    {
        add { lock (_gate) { Follow(); _changed += value; } }
        remove { lock (_gate) _changed -= value; }
    }

    /// <summary>After it was connected again, a phone can give the old ids to other files.</summary>
    private void Follow()
    {
        lock (_gate)
        {
            if (_follows)
                return;
            _follows = true;
            link.Changed += () =>
            {
                _ids.Clear();
                _changed?.Invoke();
            };
        }
    }

    /// <summary>When the system does not answer soon, the ones from the last time.</summary>
    public IReadOnlyList<Phone> Connected()
    {
        try
        {
            var limit = _patience < TimeSpan.FromSeconds(2) ? _patience : TimeSpan.FromSeconds(2);
            return _last = [.. Ask("", () => link.Connected(), limit, default)];
        }
        catch (PhoneException) { return _last; }
    }

    /// <param name="inside">The names from the storage on, with "/" between them. "": the storages.</param>
    public IReadOnlyList<PhoneItem> Read(string phone, string inside, CancellationToken ct = default)
    {
        Follow();
        try { return ReadAt(phone, inside, ct); }
        catch (PhoneException ex) when (ex.Why == PhoneTrouble.Missing && inside.Length > 0)
        {
            // Where it was is known from before, and that can be old.
            _ids.Clear();
            return ReadAt(phone, inside, ct);
        }
    }

    private List<PhoneItem> ReadAt(string phone, string inside, CancellationToken ct)
    {
        string? id = null;
        if (inside.Length > 0 && !_ids.TryGetValue((phone, inside), out id))
        {
            int cut = inside.LastIndexOf('/');
            id = ReadAt(phone, cut < 0 ? "" : inside[..cut], ct).Find(item => item.IsFolder && item.Name == inside[(cut + 1)..])?.Id ?? throw new PhoneException(PhoneTrouble.Missing);
        }

        var found = Children(phone, id, ct).ToList();
        // A phone that is locked has no storage at all. That is all it says.
        if (id is null && found.Count == 0)
            throw new PhoneException(PhoneTrouble.Locked);
        foreach (var item in found)
            if (item.IsFolder)
                _ids[(phone, Join(inside, item.Name))] = item.Id;
        return found;
    }

    /// <summary>Two can have the same name on a phone, and a name can have a "/" in it, which stands between the names here.</summary>
    private IEnumerable<PhoneItem> Children(string phone, string? id, CancellationToken ct)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Ask(phone, () => link.Read(phone, id), _patience, ct))
        {
            string name = Plain(item.Name), free = name;
            for (int i = 2; !names.Add(free); i++)
                free = LooseNames.Numbered(name, i);
            yield return free == item.Name ? item : item with { Name = free };
        }
    }

    private static string Plain(string name) => name.Replace('/', '_').Replace('\\', '_');

    internal IEnumerable<PhoneItem> In(string phone, PhoneItem folder, CancellationToken ct) => Children(phone, folder.Id, ct);

    /// <summary>The same file or folder as it is there now. It is looked for by its name when the phone was away meanwhile.</summary>
    public PhoneItem Now(string phone, string inside, PhoneItem item, CancellationToken ct)
    {
        Follow();
        var now = Ask(phone, () => link.Look(phone, item.Id) is { } one ? [one] : (PhoneItem[])[], _patience, ct).FirstOrDefault();
        // The name that is shown can be another one than the phone's.
        if (now is not null && now.IsFolder == item.IsFolder && now.Size == item.Size && now.Modified == item.Modified && LooseNames.IsNumbered(item.Name, Plain(now.Name)))
            return item;
        int cut = inside.LastIndexOf('/');
        return Read(phone, cut < 0 ? "" : inside[..cut], ct).FirstOrDefault(one => one.Name == item.Name && one.IsFolder == item.IsFolder) ?? throw new PhoneException(PhoneTrouble.Missing);
    }

    /// <summary>One after the other, so that copying does not wait for them. null: it has none.</summary>
    public byte[]? Picture(string phone, PhoneItem file, CancellationToken ct = default)
    {
        _pictures.Wait(ct);
        try { return Ask(phone, () => link.Picture(phone, file.Id) is { Length: > 0 } data ? [data] : (byte[][])[], _patience, ct).FirstOrDefault(); }
        catch (PhoneException ex) when (!ex.IsForAll) { return null; }
        finally { _pictures.Release(); }
    }

    /// <summary>Everything in it, or a <see cref="PhoneException"/>.</summary>
    public void Copy(string phone, PhoneItem file, Stream output, CancellationToken ct = default)
    {
        foreach (byte[] part in Ask(phone, Parts, _patience, ct))
            output.Write(part);

        IEnumerable<byte[]> Parts()
        {
            using var input = link.Open(phone, file.Id);
            long done = 0;
            byte[] buffer = new byte[256 << 10];
            while (input.Read(buffer) is > 0 and var got)
            {
                done += got;
                yield return buffer[..got];
            }

            if (input.Length > done)
                throw new PhoneException(PhoneTrouble.BrokeOff);
        }
    }

    /// <summary>For a folder of Linux: the phone that it stands for.</summary>
    public static Phone? AtFolder(string path) => OperatingSystem.IsLinux() ? LinuxPhones.Of(path) : null;

    public static string Join(string inside, string name) => inside.Length == 0 ? name : $"{inside}/{name}";

    /// <summary>The work is done on a thread of its own. Between two answers there may be as much time as the limit says.</summary>
    private IEnumerable<T> Ask<T>(string phone, Func<IEnumerable<T>> work, TimeSpan limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_stuck.GetValueOrDefault(phone) >= MostStuck)
            throw new PhoneException(PhoneTrouble.NoAnswer);
        var line = new BlockingCollection<T>(16);
        var left = new CancellationTokenSource();
        Exception? problem = null;
        int state = 0; // 1: it has ended, 2: it was given up
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var one in work())
                    line.Add(one, left.Token);
            }
            catch (OperationCanceledException) { }
            catch (PhoneException ex) { problem = ex; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { problem = new PhoneException(PhoneTrouble.BrokeOff, ex); }
            line.CompleteAdding();
            if (Interlocked.Exchange(ref state, 1) == 2)
                _stuck.AddOrUpdate(phone, 0, (_, count) => count - 1);
        }) { IsBackground = true, Name = "Phone" };
        if (OperatingSystem.IsWindows())
            thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        try
        {
            while (true)
            {
                if (line.TryTake(out var one, (int)limit.TotalMilliseconds, ct))
                {
                    yield return one;
                    continue;
                }

                if (line.IsCompleted)
                    break;
                _stuck.AddOrUpdate(phone, 1, (_, count) => count + 1);
                if (Interlocked.CompareExchange(ref state, 2, 0) != 0)
                    _stuck.AddOrUpdate(phone, 0, (_, count) => count - 1); // it came to its end just now
                throw new PhoneException(PhoneTrouble.NoAnswer);
            }

            if (problem is not null)
                throw problem;
        }
        finally
        {
            left.Cancel();
        }
    }
}

/// <summary>A Mac gives no files of a phone, and says nothing about it.</summary>
internal sealed class NoPhones : IPhoneLink
{
    public event Action? Changed { add { } remove { } }
    public IReadOnlyList<Phone> Connected() => [];
    public IEnumerable<PhoneItem> Read(string phone, string? folder) => throw new PhoneException(PhoneTrouble.Gone);
    public PhoneItem? Look(string phone, string id) => null;
    public byte[]? Picture(string phone, string file) => null;
    public Stream Open(string phone, string file) => throw new PhoneException(PhoneTrouble.Gone);
}
