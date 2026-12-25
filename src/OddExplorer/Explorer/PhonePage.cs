using System.Collections;
using System.IO;
using System.Windows.Media;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

/// <summary>Where something is on a phone. Its path leads to nothing on the disk.</summary>
/// <param name="Inside">The names from the storage on, with "/" between them. "": the phone itself.</param>
/// <param name="File">null: the phone itself.</param>
internal sealed record PhonePlace(string Phone, string Inside, PhoneItem? File)
{
    public string Doing => Words.T("Copying from {0}", Location.NameOfPhone(Phone));

    /// <summary>With a sign in it that no system allows there, so that it is never taken for a file.</summary>
    private const string Start = "phone:";

    /// <summary>For the list, which wants a path for everything.</summary>
    public static string PathOf(string phone, string inside) => Path.Combine(Start, ShownPath(phone, inside));

    /// <summary>"Pixel 7\Internal storage\DCIM", for people.</summary>
    public static string ShownPath(string phone, string inside) => Path.Combine(Location.NameOfPhone(phone).Replace(Path.DirectorySeparatorChar, '_'), inside.Replace('/', Path.DirectorySeparatorChar));
}

/// <summary>What is in one folder of a phone or a camera.</summary>
internal static class PhonePage
{
    public const string Glyph = "\uE8EA", Camera = "\uE722";
    public static string SymbolOf(Phone phone) => phone.Kind == PhoneKind.Camera ? Camera : Glyph;
    public static Location PlaceOf(Phone phone) => phone.Folder is { } folder ? Location.Folder(folder) : Location.Phone(phone.Id);

    public static Arranged Build(string phone, string inside, IReadOnlyList<PhoneItem> found, ViewSettings view, ExplorerSettings settings, DateTime now)
    {
        string folder = PhonePlace.PathOf(phone, inside);
        var items = new List<Arranger.Copy>(found.Count);
        foreach (var file in found)
        {
            var entry = new Entry(file.Name, file.Size, file.Modified?.Ticks ?? 0, file.Created?.Ticks ?? 0,
                (file.IsFolder ? EntryFlags.Folder : 0) | (file.IsHidden || file.Name.StartsWith('.') ? EntryFlags.Hidden : 0));
            var item = new Item(folder, entry) { OnPhone = new PhonePlace(phone, Phones.Join(inside, file.Name), file) };
            items.Add(new Arranger.Copy(item, entry, item.Size));
        }

        return Arranger.Arrange(items, ItemFacts.Has(view.Sort) ? view with { Sort = SortKey.Name, Descending = false } : view, settings.ShowHidden, settings.FoldersFirst, now);
    }

    public static string Why(PhoneTrouble trouble) => Words.T(trouble switch
    {
        PhoneTrouble.Locked => "Unlock the phone and allow access",
        PhoneTrouble.Gone => "It is not connected",
        PhoneTrouble.Missing => "This folder is not there anymore",
        PhoneTrouble.NoAnswer => "It does not answer",
        _ => "It stopped in the middle"
    });

    public static string WhatHelps(PhoneTrouble trouble) => Words.T(trouble switch
    {
        PhoneTrouble.Locked => "It may ask you on its screen. On some phones you also have to choose File transfer there.",
        PhoneTrouble.Gone => "Connect it with a cable, and unlock it.",
        PhoneTrouble.Missing => "",
        _ => "Unlock it, or pull the cable out and put it in again."
    });

    /// <summary>The small picture that the phone keeps. Not for the thread of the window.</summary>
    public static ImageSource? Picture(PhonePlace place, int size) => place.File is { } file && Phones.Current.Picture(place.Phone, file) is { } data ? PreviewPane.LoadPicture(new MemoryStream(data), size) : null;
}

/// <summary>Files on a phone that were copied or are being dragged. The phone gives them to a hidden folder first, and a job brings them to their place.</summary>
internal sealed class OnPhone(string phone, string inside, IReadOnlyList<PhoneItem> items) : IReadOnlyList<string>
{
    public static OnPhone Of(IReadOnlyList<Item> chosen)
    {
        var first = chosen[0].OnPhone!;
        int cut = first.Inside.LastIndexOf('/');
        return new(first.Phone, cut < 0 ? "" : first.Inside[..cut], [.. chosen.Select(item => item.OnPhone!.File!)]);
    }

    public LooseSource Open() => new PhoneSource(phone, inside, items);
    public string Doing => Words.T("Copying from {0}", Location.NameOfPhone(phone));

    public int Count => items.Count;
    public string this[int index] => PhonePlace.PathOf(phone, Phones.Join(inside, items[index].Name));
    public IEnumerator<string> GetEnumerator() => Enumerable.Range(0, Count).Select(index => this[index]).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public IEnumerable<string> ShownPaths => items.Select(item => PhonePlace.ShownPath(phone, Phones.Join(inside, item.Name)));

    // What was copied. Other programs get real files, a moment later, when it is not much.

    private static (OnPhone Files, IReadOnlyList<string> Real)? s_copied;

    /// <summary>When the list of copied files is what was copied on a phone.</summary>
    public static OnPhone? Copied(IReadOnlyList<string> paths) => s_copied is { } copied && (paths.SequenceEqual(copied.Files) || copied.Real.Count > 0 && paths.SequenceEqual(copied.Real)) ? copied.Files : null;

    private bool IsLittle => items.All(item => !item.IsFolder && item.Size >= 0) && items.Sum(item => item.Size) <= Unpacked.MostInPassing;

    public Task Copy()
    {
        s_copied = (this, []);
        var put = FileClipboard.Current.Put([.. this], cut: false);
        if (!IsLittle)
            return put;
        var window = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Task.Factory.StartNew(All, TaskCreationOptions.LongRunning).ContinueWith(made => window.BeginInvoke(() =>
        {
            if (!made.IsCompletedSuccessfully || s_copied is not { } copied || copied.Files != this || FileClipboard.Current.Get() is not { } now || !now.Paths.SequenceEqual(this))
                return; // something else was copied meanwhile. When the phone gave nothing, pasting says why
            s_copied = (this, made.Result);
            FileClipboard.Current.Put(made.Result, cut: false);
        }), TaskScheduler.Default);
        return put;
    }

    /// <summary>As real files for another program. Folders do not come with them.</summary>
    public string[] All() => [.. items.Where(item => !item.IsFolder).Select(item => One(new PhonePlace(phone, Phones.Join(inside, item.Name), item)))];

    internal static bool IsInUse => s_copied is { Real.Count: > 0 } copied && FileClipboard.Current.Get() is { } now && now.Paths.SequenceEqual(copied.Real);

    /// <summary>One file, to be opened or shown here. Asked again it is the same one. Not for the thread of the window.</summary>
    public static string One(PhonePlace place, CancellationToken ct = default)
    {
        var file = place.File!;
        return Unpacked.Keep($"{place.Phone}|{place.Inside}|{file.Size}|{file.Modified?.Ticks}", folder =>
        {
            string path = Path.Combine(folder, LooseNames.Clean(file.Name));
            using (var output = File.Create(path))
                Phones.Current.Copy(place.Phone, Phones.Current.Now(place.Phone, place.Inside, file, ct), output, ct);
            return path;
        });
    }
}
