namespace OddExplorer.Shell;

/// <summary>Files and folders of a phone on their way to a folder here. The phone keeps them.</summary>
/// <param name="inside">The folder of the phone that they are in.</param>
public sealed class PhoneSource(string phone, string inside, IReadOnlyList<PhoneItem> items, Phones? phones = null) : LooseSource
{
    private readonly Phones _phones = phones ?? Phones.Current;

    public override IReadOnlyList<LooseKind> Kinds => [LooseKind.Files];
    public override bool Begin(LooseFolder folder) => true;

    private protected override void Read(LooseFolder folder)
    {
        var files = new List<(string Path, PhoneItem Item)>();
        var folders = new List<(string Path, PhoneItem Item)>();
        PhoneItem? at = null;
        try
        {
            foreach (var item in items)
            {
                at = item;
                try { Walk(item.Name, _phones.Now(phone, Phones.Join(inside, item.Name), item, folder.Cancel)); }
                catch (PhoneException ex) when (!ex.IsForAll) { folder.Add(new(item.Name, Of(ex.Why))); }
            }
        }
        catch (PhoneException ex)
        {
            // Nothing is copied when it is not known what all of it is.
            folder.Add(new(at!.Name, Of(ex.Why)));
            return;
        }

        folder.Expect(files.Count, files.All(file => file.Item.Size >= 0) ? files.Sum(file => file.Item.Size) : -1);
        foreach (var (path, item) in folders)
            folder.Folder(path, item.Modified);
        for (int i = 0; i < files.Count; i++)
        {
            var (path, item) = files[i];
            PhoneException? problem = null;
            folder.FileAt(path, item.Size, item.Modified, item.Created, to =>
            {
                try
                {
                    using var output = folder.Create(to);
                    _phones.Copy(phone, item, output, folder.Cancel);
                }
                catch (PhoneException ex)
                {
                    problem = ex;
                    throw new LooseException(Of(ex.Why));
                }
            });
            if (problem is { IsForAll: true })
            {
                // Not once more for each of them: that would be the patience for one, a thousand times.
                foreach (var (_, rest) in files.Skip(i + 1))
                    folder.Add(new(rest.Name, Of(problem.Why)));
                return;
            }
        }

        void Walk(string path, PhoneItem item)
        {
            if (!item.IsFolder)
            {
                files.Add((path, item));
                return;
            }

            folders.Add((path, item));
            foreach (var child in _phones.In(phone, item, folder.Cancel).ToList())
                Walk(Phones.Join(path, child.Name), child);
        }
    }

    private static LooseTrouble Of(PhoneTrouble why) => why switch
    {
        PhoneTrouble.Locked => LooseTrouble.Locked,
        PhoneTrouble.Gone => LooseTrouble.Away,
        PhoneTrouble.NoAnswer => LooseTrouble.NoAnswer,
        _ => LooseTrouble.BrokeOff
    };
}
