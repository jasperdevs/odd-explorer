using OddExplorer.Shell;

namespace OddExplorer.Tests;

/// <summary>A phone that does not exist. No test asks a real one.</summary>
internal sealed class MadeUpPhone : IPhoneLink
{
    public const string Id = "usb#made-up", Name = "Pixel 7";
    public static readonly DateTime Taken = new(2026, 5, 17, 14, 30, 0, DateTimeKind.Utc);

    private sealed record Thing(PhoneItem Item, string? Parent, byte[] Data, byte[]? Picture);
    private readonly Dictionary<string, Thing> _things = [];
    private readonly ManualResetEventSlim _wakes = new(true);
    private int _next, _reads, _pictures;

    public MadeUpPhone()
    {
        string storage = Folder(null, "Internal storage"), camera = Folder(Folder(storage, "DCIM"), "Camera");
        Folder(storage, "Music");
        File(storage, "notes.txt", "Milk"u8.ToArray());
        for (int i = 1; i <= 3; i++)
            File(camera, $"IMG_{i}.jpg", [.. Enumerable.Repeat((byte)i, 100_000 * i)]);
    }

    public event Action? Changed;
    public bool IsLocked { get; set; }
    public bool IsAway { get; set; }
    /// <summary>It is pulled out when so many bytes were read.</summary>
    public long EndsAfter { get; set; } = long.MaxValue;
    /// <summary>What a slow cable does to each piece of a file.</summary>
    public TimeSpan Slow { get; set; }
    public int Reads => _reads;
    public int Pictures => _pictures;

    /// <summary>It answers nothing at all, until it goes on.</summary>
    public void Hang() => _wakes.Reset();
    public void GoOn() => _wakes.Set();

    public string Folder(string? parent, string name) => Add(new PhoneItem($"o{++_next}", name, true), parent, []);
    public string File(string parent, string name, byte[] data, byte[]? picture = null, bool isHidden = false) => Add(new PhoneItem($"o{++_next}", name, false, data.Length, Taken, Taken, isHidden), parent, data, picture);
    public string Find(string name) => _things.Values.First(thing => thing.Item.Name == name).Item.Id;
    public void Remove(string id) => _things.Remove(id);

    private string Add(PhoneItem item, string? parent, byte[] data, byte[]? picture = null)
    {
        _things[item.Id] = new Thing(item, parent, data, picture);
        return item.Id;
    }

    /// <summary>Pulled out and put in again: the ids belong to other files now.</summary>
    public void ConnectAgain()
    {
        var old = _things.Values.OrderByDescending(thing => int.Parse(thing.Item.Id[1..])).ToList();
        var ids = old.Zip(old.AsEnumerable().Reverse()).ToDictionary(pair => pair.First.Item.Id, pair => pair.Second.Item.Id);
        _things.Clear();
        foreach (var thing in old)
            _things[ids[thing.Item.Id]] = thing with { Item = thing.Item with { Id = ids[thing.Item.Id] }, Parent = thing.Parent is null ? null : ids[thing.Parent] };
        Changed?.Invoke();
    }

    public void PullOut()
    {
        IsAway = true;
        Changed?.Invoke();
    }

    private void Answer(string phone)
    {
        _wakes.Wait();
        if (IsAway || phone != Id)
            throw new PhoneException(PhoneTrouble.Gone);
    }

    public IReadOnlyList<Phone> Connected() => IsAway ? [] : [new Phone(Id, Name, PhoneKind.Phone)];

    public IEnumerable<PhoneItem> Read(string phone, string? folder)
    {
        Interlocked.Increment(ref _reads);
        Answer(phone);
        if (IsLocked)
            yield break;
        if (folder is not null && !_things.ContainsKey(folder))
            throw new PhoneException(PhoneTrouble.Missing);
        foreach (var thing in _things.Values.Where(thing => thing.Parent == folder).ToList())
        {
            Answer(phone);
            yield return thing.Item;
        }
    }

    public PhoneItem? Look(string phone, string id)
    {
        Answer(phone);
        return _things.GetValueOrDefault(id)?.Item;
    }

    public byte[]? Picture(string phone, string file)
    {
        Interlocked.Increment(ref _pictures);
        Answer(phone);
        return _things.GetValueOrDefault(file)?.Picture;
    }

    public Stream Open(string phone, string file)
    {
        Answer(phone);
        return new Slowly(this, _things.GetValueOrDefault(file)?.Data ?? throw new PhoneException(PhoneTrouble.Missing));
    }

    private sealed class Slowly(MadeUpPhone phone, byte[] data) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer)
        {
            if (phone.Slow > TimeSpan.Zero)
                Thread.Sleep(phone.Slow);
            phone.Answer(Id);
            int got = base.Read(buffer[..Math.Min(buffer.Length, 50_000)]);
            if ((phone.EndsAfter -= got) >= 0)
                return got;
            phone.PullOut();
            throw new PhoneException(PhoneTrouble.Gone);
        }
    }
}
