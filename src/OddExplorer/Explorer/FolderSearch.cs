using System.Globalization;
using System.IO;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

/// <summary>Looks through folders one by one, for places that are not in the list of files: a stick, or a computer in the network.</summary>
internal static class FolderSearch
{
    public static void Find(string folder, string text, Filters filters, int most, Action<Item> found, CancellationToken ct)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var query = filters.ToQuery("");
        var letters = CultureInfo.InvariantCulture.CompareInfo;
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
                        if (count >= most || !words.All(word => letters.IndexOf(entry.Name, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
                            continue;
                        var item = new Item(here, entry);
                        if (query.Kind is { } kind && item.Kind != kind || query.MinSize is { } least && entry.Size < least || query.MaxSize is { } largest && (entry.IsFolder || entry.Size > largest)
                            || query.ModifiedFrom is { } from && item.Modified < from.ToUniversalTime() || query.ModifiedBefore is { } before && item.Modified >= before.ToUniversalTime())
                            continue;
                        count++;
                        found(item);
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
