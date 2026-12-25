using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OddExplorer.Shell;
using OddSnap.Services;

namespace OddExplorer.Explorer;

/// <summary>
/// The icons and small pictures of files, made beside everything else. What was asked for last comes first, because that is
/// what someone looks at now; what scrolled away before its turn is never made.
/// </summary>
internal sealed class ItemPictures
{
    private const int MostThumbnails = 700, Workers = 3;
    private static readonly ConcurrentDictionary<(string Key, int Size), ImageSource?> Icons = new();
    private readonly LinkedList<(string Key, ImageSource? Picture)> _order = [];
    private readonly Dictionary<string, LinkedListNode<(string Key, ImageSource? Picture)>> _thumbnails = [];
    private readonly LinkedList<Wish> _wishes = [];
    private readonly Dispatcher _window = Dispatcher.CurrentDispatcher;
    private readonly object _gate = new();
    private int _working;

    public static ItemPictures Shared => t_shared ??= new ItemPictures();
    [ThreadStatic] private static ItemPictures? t_shared;

    /// <summary>For tests: whether everything that was asked for has come.</summary>
    internal bool IsIdle { get { lock (_gate) return _working == 0; } }

    private sealed record Wish(Item Item, int Size, bool Thumbnail, Func<bool> IsWanted, Action<ImageSource, bool> Got);

    /// <summary>What is there already. The second value says whether something better can still come.</summary>
    public (ImageSource? Picture, bool IsThumbnail, bool IsFinal) Look(Item item, int size, bool thumbnail)
    {
        if (thumbnail && CanHaveThumbnail(item) && _thumbnails.TryGetValue(KeyOf(item, size), out var known))
        {
            _order.Remove(known);
            _order.AddFirst(known);
            if (known.Value.Picture is { } picture)
                return (picture, true, true);
            thumbnail = false; // it has none
        }

        bool found = Icons.TryGetValue((FilePictures.IconKey(item.Path, item.IsFolder), size), out var icon);
        return (icon, false, found && !(thumbnail && CanHaveThumbnail(item)));
    }

    /// <param name="wanted">Whether anyone still looks at it when its turn comes.</param>
    /// <param name="got">Called up to twice: with the icon, then with the picture of what is inside.</param>
    public void Ask(Item item, int size, bool thumbnail, Func<bool> wanted, Action<ImageSource, bool> got)
    {
        lock (_gate)
        {
            _wishes.AddFirst(new Wish(item, size, thumbnail && CanHaveThumbnail(item), wanted, got));
            while (_wishes.Count > 600)
                _wishes.RemoveLast();
            if (_working >= Workers)
                return;
            _working++;
        }

        // Threads of their own: some systems ask other programs for pictures, and those want to be asked in a certain way.
        var worker = new Thread(Work) { IsBackground = true, Name = "Pictures", Priority = ThreadPriority.BelowNormal };
        if (OperatingSystem.IsWindows())
            worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private static bool CanHaveThumbnail(Item item) => item.IsFolder ? item is { Opens: true, IsLink: false, IsHidden: false, IsOnlineOnly: false, Label: null, Trashed: null, InZip: null } : item.InZip is null && item.Entry.Size > 0 && item.Kind is Engine.FileKind.Picture or Engine.FileKind.Video or Engine.FileKind.Document or Engine.FileKind.Audio;
    private static string KeyOf(Item item, int size) => $"{item.Path}|{item.Entry.ModifiedTicksUtc}|{item.Entry.Size}|{size}";

    private void Work()
    {
        while (true)
        {
            Wish wish;
            lock (_gate)
            {
                if (_wishes.First is not { } first)
                {
                    _working--;
                    return;
                }

                wish = first.Value;
                _wishes.RemoveFirst();
            }

            try
            {
                if (!wish.IsWanted())
                    continue;
                string path = wish.Item.ContentPath;
                var iconKey = (FilePictures.IconKey(path, wish.Item.IsFolder), wish.Size);
                if (!Icons.TryGetValue(iconKey, out var icon))
                {
                    if (Icons.Count > 4000)
                        Icons.Clear();
                    Icons[iconKey] = icon = ToPicture(FilePictures.Icon(path, wish.Item.IsFolder, wish.Size));
                }

                if (icon is not null)
                    _window.BeginInvoke(DispatcherPriority.Background, () => wish.Got(icon, false));
                if (!wish.Thumbnail)
                    continue;
                string key = KeyOf(wish.Item, wish.Size);
                var picture = ToPicture(wish.Item.IsFolder ? FolderPictures.Of(path, wish.Size, CancellationToken.None) : FilePictures.Thumbnail(path, wish.Size, wish.Item.IsOnlineOnly, CancellationToken.None));
                _window.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    Remember(key, picture);
                    if (picture is not null)
                        wish.Got(picture, true);
                });
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogWarning("pictures.make", ex.GetType().Name);
            }
        }
    }

    private void Remember(string key, ImageSource? picture)
    {
        if (_thumbnails.Remove(key, out var old))
            _order.Remove(old);
        _thumbnails[key] = _order.AddFirst((key, picture));
        while (_order.Count > MostThumbnails && _order.Last is { } last)
        {
            _thumbnails.Remove(last.Value.Key);
            _order.RemoveLast();
        }
    }

    public static ImageSource? ToPicture(Pixels? pixels)
    {
        if (pixels is null)
            return null;
        var picture = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Pbgra32, null, pixels.Bgra, pixels.Width * 4);
        picture.Freeze();
        return picture;
    }
}
