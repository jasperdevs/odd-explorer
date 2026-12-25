using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using OddExplorer.Engine;
using OddExplorer.Files;
using EntryFlags = OddExplorer.Files.EntryFlags;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

/// <summary>Looks through folders one by one, for places that are not in the list of files: a stick, or a computer in the network.</summary>
internal static class FolderSearch
{
    /// <summary>Only names, sizes and dates are looked at here.</summary>
    public static bool Can(string text, Filters filters) => !(filters.InsideFiles && text.Trim().Length > 0) && QueryParser.Parse(text).Content is null;

    /// <summary>What was typed means the same as in the list of files: words, "a phrase", *.pdf, -draft, kind:picture, size:&gt;100mb.</summary>
    private static bool Fits(ParsedQuery typed, string root, Item item)
    {
        if (typed.Kinds.Count > 0 && !typed.Kinds.Contains(item.Kind)
            || typed.Extensions.Count > 0 && !typed.Extensions.Any(one => item.Extension.Equals(one.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
            || typed.MinSize is { } least && (item.IsFolder || item.Entry.Size < least) || typed.MaxSize is { } most && (item.IsFolder || item.Entry.Size > most)
            || typed.ModifiedFromUtc is { } from && item.Modified < from || typed.ModifiedBeforeUtc is { } before && item.Modified >= before)
            return false;
        string way = Path.GetRelativePath(root, item.Path);
        string[] folders = item.Folder.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return typed.PathContains.All(part => Has(way, part))
            && typed.InFolders.All(folder => Path.IsPathFullyQualified(folder) ? Has(item.Folder + Path.DirectorySeparatorChar, Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar) : folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            && typed.Terms.All(term => term.Negated != term.Kind switch
            {
                TermKind.Wildcard => FileSystemName.MatchesSimpleExpression(term.Text, item.Name),
                TermKind.Path => Has(way, term.Text),
                _ => Has(item.Name, term.Text)
            });
    }

    /// <summary>The letters that were searched for, which are drawn bold.</summary>
    private static List<MatchRange> PlacesOf(ParsedQuery typed, string name)
    {
        var places = new List<MatchRange>();
        foreach (var term in typed.Terms.Where(term => !term.Negated && term.Kind is TermKind.Word or TermKind.Phrase))
        {
            int at = CultureInfo.InvariantCulture.CompareInfo.IndexOf(name, term.Text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace, out int length);
            if (at >= 0 && length > 0 && !places.Any(place => at < place.Start + place.Length && place.Start < at + length))
                places.Add(new MatchRange(at, length));
        }

        places.Sort((one, other) => one.Start.CompareTo(other.Start));
        return places;
    }

    private static bool Has(string text, string part) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, part, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    public static void Find(string folder, string text, Filters filters, int most, Action<Item> found, CancellationToken ct)
    {
        var typed = QueryParser.Parse(text);
        var query = filters.ToQuery("");
        int count = 0;
        var waiting = new Queue<string>([folder]);
        while (waiting.TryDequeue(out string? at) && count < most && !ct.IsCancellationRequested)
        {
            try
            {
                string here = at;
                Folder.Read(here, portion =>
                {
                    foreach (var entry in portion)
                    {
                        // Links are not followed: they can lead in circles.
                        if (entry.IsFolder && !entry.IsLink && (entry.Flags & EntryFlags.OnlineOnly) == 0)
                            waiting.Enqueue(Path.Combine(here, entry.Name));
                        if (count >= most)
                            continue;
                        var item = new Item(here, entry);
                        if (!Fits(typed, folder, item))
                            continue;
                        if (query.Kind is { } kind && item.Kind != kind || query.MinSize is { } least && entry.Size < least || query.MaxSize is { } largest && (entry.IsFolder || entry.Size > largest)
                            || query.ModifiedFrom is { } from && item.Modified < from.ToUniversalTime() || query.ModifiedBefore is { } before && item.Modified >= before.ToUniversalTime())
                            continue;
                        count++;
                        found(new Item(here, entry) { Matches = PlacesOf(typed, item.Name) });
                    }
                }, ct);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // One folder that can't be read does not end the search.
            }
        }
    }
}
