using System.Collections.Concurrent;
using System.Windows.Threading;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

/// <summary>
/// Whether the files that can be seen are here or only in a cloud. Of a folder that no cloud keeps, which is nearly every one, this
/// is asked once, and then its files cost nothing.
/// </summary>
internal sealed class ItemClouds
{
    private sealed record Wish(Item Item, Func<bool> IsWanted, Action Got);

    private const int Most = 400;
    private static readonly ConcurrentDictionary<string, (bool IsSynced, long At)> Folders = new();
    private readonly LinkedList<Wish> _wishes = [];
    private readonly List<Wish> _seen = [];
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
    private DispatcherTimer? _again;
    private long _watchUntil;
    private bool _isWorking;

    public static ItemClouds Shared => t_shared ??= new ItemClouds();
    [ThreadStatic] private static ItemClouds? t_shared;

    /// <summary>Tests have a cloud of their own.</summary>
    internal static Func<string, bool> IsSynced { get; set; } = CloudFiles.IsSynced;
    internal static Func<string, bool, CloudFacts> Reader { get; set; } = CloudFiles.Look;
    internal static void Forget() => Folders.Clear();
    internal static TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(3);

    private static bool CanHave(Item item) => item.Label is null && item.Trashed is null && item.InZip is null;

    /// <summary>null: it has to be asked first.</summary>
    public static CloudFacts? Look(Item item) => item.Cloud ?? (!CanHave(item) || Folders.TryGetValue(item.Folder, out var folder) && !folder.IsSynced && Environment.TickCount64 - folder.At < 60_000 ? default(CloudFacts) : null);

    /// <param name="wanted">Whether anyone still looks at it.</param>
    /// <param name="got">Called when it is known, and again whenever it is something else.</param>
    public void Ask(Item item, Func<bool> wanted, Action got)
    {
        lock (_wishes)
        {
            _wishes.AddFirst(new Wish(item, wanted, got));
            while (_wishes.Count > Most)
                _wishes.RemoveLast();
            if (_isWorking)
                return;
            _isWorking = true;
        }

        new Thread(Work) { IsBackground = true, Name = "Clouds", Priority = ThreadPriority.BelowNormal }.Start();
    }

    private void Work()
    {
        while (true)
        {
            Wish wish;
            lock (_wishes)
            {
                if (_wishes.First is not { } first)
                {
                    _isWorking = false;
                    return;
                }

                wish = first.Value;
                _wishes.RemoveFirst();
            }

            if (!wish.IsWanted())
                continue;
            string folder = wish.Item.Folder;
            long now = Environment.TickCount64;
            if (!Folders.TryGetValue(folder, out var known) || now - known.At > 60_000)
            {
                if (Folders.Count > 5000)
                    Folders.Clear();
                Folders[folder] = known = (IsSynced(folder), now);
            }

            if (!known.IsSynced)
                continue;
            var entry = wish.Item.Entry;
            var facts = Reader(wish.Item.Path, wish.Item.IsFolder);
            _window.BeginInvoke(DispatcherPriority.Background, () => Got(wish, entry, facts));
        }
    }

    private void Got(Wish wish, Files.Entry entry, CloudFacts facts)
    {
        if (!wish.IsWanted() || wish.Item.Entry != entry)
            return;
        if (!_seen.Contains(wish))
        {
            if (_seen.Count >= Most)
                _seen.RemoveAll(one => !one.IsWanted());
            _seen.Add(wish);
        }

        bool isOther = wish.Item.Cloud != facts;
        wish.Item.Cloud = facts;
        if (isOther)
            wish.Got();
        if (facts.State == CloudState.Syncing)
            WatchOn();
    }

    /// <summary>Somebody wanted a change, and the program of the cloud does it in a moment.</summary>
    public void Expect()
    {
        _watchUntil = Environment.TickCount64 + 60_000;
        WatchOn();
    }

    /// <summary>Nobody tells when something has arrived. So as long as something is on its way, and can be seen, it is asked again.</summary>
    private void WatchOn()
    {
        if (_again is null)
        {
            _again = new DispatcherTimer(DispatcherPriority.Background, _window) { Interval = Pause };
            _again.Tick += (_, _) =>
            {
                _again.Stop();
                _seen.RemoveAll(one => !one.IsWanted());
                foreach (var wish in _seen.Where(one => one.Item.Cloud?.State == CloudState.Syncing || Environment.TickCount64 < _watchUntil).ToList())
                    AskAgain(wish);
                if (_seen.Count > 0 && Environment.TickCount64 < _watchUntil)
                    _again.Start();
            };
        }

        if (!_again.IsEnabled)
            _again.Start();
    }

    private void AskAgain(Wish wish)
    {
        _seen.Remove(wish);
        Ask(wish.Item, wish.IsWanted, wish.Got);
    }

    /// <summary>The sign beside the name. What is simply here has none, or a folder would be full of them.</summary>
    public static string? SignOf(Item item) => Look(item)?.State switch
    {
        CloudState.Online => Icons.Cloud,
        CloudState.Syncing => "\uE895",
        CloudState.Kept => Icons.Check,
        _ => item.IsOnlineOnly ? Icons.Cloud : null,
    };

    /// <summary>In words, for the tip and for who listens. Empty when there is nothing to say.</summary>
    public static string Text(Item item) => Look(item)?.State switch
    {
        CloudState.Online => Words.T("Only online"),
        CloudState.Syncing => Words.T("Not synced yet"),
        CloudState.Kept => Words.T("Always on this computer"),
        CloudState.Here => Words.T("On this computer and in the cloud"),
        _ => item.IsOnlineOnly ? Words.T("Only online") : "",
    };
}
