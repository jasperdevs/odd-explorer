using System.Runtime.Versioning;

namespace OddExplorer.Shell;

/// <summary>
/// Phones and cameras over "Windows Portable Devices", which is what Explorer has under "This PC" for them. They are opened only to
/// read. The functions of an open phone may be called from several threads, all of the "multi" kind.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPhones : IPhoneLink
{
    /// <summary>Opening one can take a second, so it stays open between two calls.</summary>
    private const int Idle = 15_000;
    private readonly Dictionary<string, Line> _open = [];
    private readonly object _gate = new();
    private Action? _changed;

    public event Action? Changed
    {
        add
        {
            lock (_gate)
            {
                if (_changed is null)
                    PortableDevices.Changed += Happened;
                _changed += value;
            }
        }
        remove
        {
            lock (_gate)
            {
                _changed -= value;
                if (_changed is null)
                    PortableDevices.Changed -= Happened;
            }
        }
    }

    private void Happened()
    {
        CloseAll();
        _changed?.Invoke();
    }

    public IReadOnlyList<Phone> Connected()
    {
        // The list costs nothing. What reads their names is only loaded when there is one.
        string[] ids = PortableDevices.Connected();
        return ids.Length == 0 ? [] : [.. PortableDevices.Describe(ids).OrderBy(phone => phone.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public IEnumerable<PhoneItem> Read(string phone, string? folder)
    {
        using var use = Use(phone);
        using var names = new Closing(use.Try(line => PortableDevices.Children(line, folder ?? PortableDevices.Root)));
        while (use.Try(_ => PortableDevices.Next(names.Pointer)) is { Length: > 0 } ids)
            foreach (string id in ids)
                if (use.Try(line => LookAt(line, id)) is { } item && (folder is not null || item.IsFolder))
                    yield return item;
    }

    public PhoneItem? Look(string phone, string id)
    {
        using var use = Use(phone);
        return use.Try(line => LookAt(line, id));
    }

    /// <summary>One that goes away while its folder is read is only not in the list.</summary>
    private static PhoneItem? LookAt(Line line, string id)
    {
        try { return PortableDevices.Look(line, id); }
        catch (PhoneException ex) when (ex.Why == PhoneTrouble.Missing) { return null; }
    }

    public byte[]? Picture(string phone, string file)
    {
        using var use = Use(phone);
        nint stream = PortableDevices.OpenPicture(use.Line, file);
        if (stream == 0)
            return null;
        using var input = new PhoneStream(stream, null);
        using var data = new MemoryStream();
        input.CopyTo(data);
        return data.ToArray();
    }

    public Stream Open(string phone, string file)
    {
        var use = Use(phone);
        try { return new PhoneStream(use.Try(line => PortableDevices.OpenFile(line, file)), use); }
        catch
        {
            use.Dispose();
            throw;
        }
    }

    // The open ones

    /// <summary>One open phone. Closed when nobody uses it and it was not used for a while.</summary>
    internal sealed class Line
    {
        internal Com Device, Content, Properties, Resources, Keys;
        internal int Users;
        internal long LastUsed;
        internal bool IsLeft;

        internal void Close()
        {
            Keys.Dispose();
            Resources.Dispose();
            Properties.Dispose();
            Content.Dispose();
            Device.Dispose();
        }
    }

    private sealed class Closing(nint pointer) : IDisposable
    {
        internal nint Pointer => pointer;
        public void Dispose() => new Com(pointer).Dispose();
    }

    private Using Use(string phone)
    {
        lock (_gate)
            if (_open.TryGetValue(phone, out var known))
            {
                known.Users++;
                return new Using(this, phone, known);
            }

        var opened = PortableDevices.Open(phone); // may take long, so nobody else waits for it
        lock (_gate)
        {
            // Another thread was faster: then this one is only used once.
            opened.IsLeft = !_open.TryAdd(phone, opened);
            opened.Users = 1;
        }

        return new Using(this, phone, opened);
    }

    private sealed class Using(WindowsPhones owner, string phone, Line line) : IDisposable
    {
        private bool _isDone;
        internal Line Line => line;

        internal T Try<T>(Func<Line, T> work)
        {
            try { return work(line); }
            catch (PhoneException ex) when (ex.Why != PhoneTrouble.Missing)
            {
                owner.Leave(phone, line); // the next try opens it again
                throw;
            }
        }

        public void Dispose()
        {
            if (_isDone)
                return;
            _isDone = true;
            bool isOver;
            lock (owner._gate)
            {
                line.LastUsed = Environment.TickCount64;
                isOver = --line.Users == 0 && line.IsLeft;
            }

            if (isOver)
                line.Close();
            else
                Task.Delay(Idle + 500).ContinueWith(_ => owner.CloseIdle(phone, line), TaskScheduler.Default);
        }
    }

    private void Leave(string phone, Line line)
    {
        lock (_gate)
        {
            line.IsLeft = true;
            if (_open.GetValueOrDefault(phone) == line)
                _open.Remove(phone);
        }
    }

    private void CloseIdle(string phone, Line line)
    {
        lock (_gate)
        {
            if (line.IsLeft || line.Users > 0 || Environment.TickCount64 - line.LastUsed < Idle)
                return;
            Leave(phone, line);
        }

        line.Close();
    }

    private void CloseAll()
    {
        List<Line> free;
        lock (_gate)
        {
            free = [.. _open.Values.Where(line => line.Users == 0)];
            foreach (var (phone, line) in _open.ToList())
                Leave(phone, line);
        }

        foreach (var line in free)
            line.Close();
    }
}
