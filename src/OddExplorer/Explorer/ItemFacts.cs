using System.Collections.Concurrent;
using System.Windows.Threading;
using OddExplorer.Engine;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddSnap.Services;

namespace OddExplorer.Explorer;

/// <summary>
/// What is inside of files and can stand in a column: the day a picture was taken, the length of a song. Read beside everything
/// else and only for what can be seen, the last wish first. Whoever sorts by it has to wait for all of them.
/// </summary>
internal sealed class ItemFacts
{
    private const int Most = 20_000, Workers = 2, MostWorkers = 8, Readers = 4;
    private static readonly ConcurrentDictionary<(string Path, long Modified, long Size), ColumnFacts> Known = new();
    private readonly LinkedList<(Item Item, Func<bool> IsWanted, Action Got)> _wishes = [];
    private readonly List<long> _working = [];
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;

    public static ItemFacts Shared => t_shared ??= new ItemFacts();
    [ThreadStatic] private static ItemFacts? t_shared;

    /// <summary>Tests have files that take long.</summary>
    internal static Func<string, bool, CancellationToken, ColumnFacts> Reader { get; set; } = FileFacts.ForColumns;
    internal static void Forget() => Known.Clear();

    public static bool Has(SortKey key) => key is SortKey.Taken or SortKey.Length or SortKey.Pixels or SortKey.Artist or SortKey.Title;

    /// <summary>What is known without the disk. null: it has to be read first.</summary>
    public static ColumnFacts? Look(Item item) => item.Facts ??= CanHave(item) ? Known.GetValueOrDefault(KeyOf(item)) : ColumnFacts.None;

    /// <param name="wanted">Whether anyone still looks at it when its turn comes.</param>
    public void Ask(Item item, Func<bool> wanted, Action got)
    {
        long now = Environment.TickCount64;
        lock (_wishes)
        {
            _wishes.AddFirst((item, wanted, got));
            while (_wishes.Count > 600)
                _wishes.RemoveLast();
            // A server that does not answer keeps the ones that ask it, and must not keep everybody else waiting.
            if (_working.Count >= MostWorkers || _working.Count(since => now - since < 3000) >= Workers)
                return;
            _working.Add(now);
        }

        new Thread(() => Work(now)) { IsBackground = true, Name = "Facts", Priority = ThreadPriority.BelowNormal }.Start();
    }

    private void Work(long since)
    {
        while (true)
        {
            (Item Item, Func<bool> IsWanted, Action Got) wish;
            lock (_wishes)
            {
                _working.Remove(since);
                if (_wishes.First is not { } first)
                    return;
                wish = first.Value;
                _wishes.RemoveFirst();
                _working.Add(since = Environment.TickCount64);
            }

            if (!wish.IsWanted())
                continue;
            var key = KeyOf(wish.Item);
            var facts = Read(wish.Item, key, CancellationToken.None);
            _window.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (KeyOf(wish.Item) != key)
                    return;
                wish.Item.Facts = facts;
                if (wish.IsWanted())
                    wish.Got();
            });
        }
    }

    private static bool CanHave(Item item) => !item.IsFolder && item.Entry.Size > 0 && !item.IsOnlineOnly
        && (item.Kind is FileKind.Picture or FileKind.Video or FileKind.Audio || item.Kind == FileKind.Document && item.Extension.ToLowerInvariant() is "docx" or "docm" or "xlsx" or "xlsm" or "pptx" or "pptm" or "odt" or "ods" or "odp");

    private static (string, long, long) KeyOf(Item item) => (item.ContentPath, item.Entry.ModifiedTicksUtc, item.Entry.Size);

    private static ColumnFacts Read(Item item, (string Path, long, long) key, CancellationToken ct)
    {
        if (Known.TryGetValue(key, out var known))
            return known;
        ColumnFacts facts;
        try
        {
            facts = Reader(key.Path, item.Kind != FileKind.Document, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppDiagnostics.LogWarning("facts.read", ex.GetType().Name);
            facts = ColumnFacts.None;
        }

        if (ct.IsCancellationRequested)
            return ColumnFacts.None;
        if (Known.Count >= Most)
            Known.Clear();
        return Known[key] = facts;
    }

    /// <summary>Reads all of them, a few at a time. null when nobody wants it any more.</summary>
    /// <param name="read">How many are done. Called on any thread.</param>
    public static async Task<ColumnFacts?[]?> ReadAll(IReadOnlyList<Item> items, CancellationToken ct, Action<int>? read = null)
    {
        var facts = new ColumnFacts?[items.Count];
        int next = -1, done = 0;
        // Threads of their own: on a slow server they would hold up what else is waiting for a thread. The window goes first.
        var readers = Enumerable.Range(0, Math.Min(Readers, items.Count)).Select(_ => Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            while (!ct.IsCancellationRequested && Interlocked.Increment(ref next) is var at && at < facts.Length)
            {
                facts[at] = Look(items[at]) ?? Read(items[at], KeyOf(items[at]), ct);
                read?.Invoke(Interlocked.Increment(ref done));
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        await Task.WhenAll(readers).ConfigureAwait(false);
        return ct.IsCancellationRequested ? null : facts;
    }

    /// <summary>"3:05" and "1:02:09", as every player writes it.</summary>
    public static string Time(int seconds) => seconds < 3600 ? $"{seconds / 60}:{seconds % 60:00}" : $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";

    public static string Text(ColumnFacts facts, SortKey key) => key switch
    {
        SortKey.Taken => facts.Taken is { } taken ? Words.DateAndTime(taken.ToUniversalTime()) : "",
        SortKey.Length => facts.Seconds > 0 ? Time(facts.Seconds) : "",
        SortKey.Pixels => facts.Width > 0 ? $"{facts.Width} × {facts.Height}" : "",
        SortKey.Artist => facts.Artist ?? "",
        SortKey.Title => facts.Title ?? "",
        _ => ""
    };
}
