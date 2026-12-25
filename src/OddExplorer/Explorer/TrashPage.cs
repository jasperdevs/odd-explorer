using System.IO;
using OddExplorer.Files;

namespace OddExplorer.Explorer;

/// <summary>What was deleted, with where it was. The newest is first until someone wants another order.</summary>
internal static class TrashPage
{
    public static Arranged Build(FileJobs jobs, ViewSettings view, DateTime now)
    {
        var items = new List<Arranger.Copy>();
        foreach (var one in jobs.InTrash())
        {
            // The date is when it was deleted: that is how people look for it.
            string from = one.From ?? one.Path;
            var entry = one.Entry with { Name = Path.GetFileName(from), ModifiedTicksUtc = one.DeletedUtc.Ticks, CreatedTicksUtc = one.DeletedUtc.Ticks };
            var item = new Item(Path.GetDirectoryName(from) ?? "", entry) { Trashed = one };
            items.Add(new Arranger.Copy(item, entry, item.Size));
        }

        if (ItemFacts.Has(view.Sort))
            return Arranger.ByFacts([.. items.Select(one => one.Item)], view, CancellationToken.None).GetAwaiter().GetResult()!;
        return Arranger.Arrange(items, view, showHidden: true, foldersFirst: false, now);
    }
}
