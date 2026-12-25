using System.Runtime.InteropServices;
using Odd.Core;
using Border = Odd.Core.Engine;
using Question = Odd.Core.Ask;

namespace OddExplorer.Engine;

/// <summary>
/// An index that lives in Rust (core/engine/src/index.rs). Here is only its number, and every function of
/// core/engine/src/kept.rs has its caller here. Nothing in C# points into Rust's memory: what C# wants to see comes
/// back as a copy.
/// </summary>
internal sealed class CoreIndex : IDisposable
{
    private readonly Kept _kept;

    private CoreIndex(long number) => _kept = new Kept(number, "index_close");

    public static CoreIndex New(bool caseSensitive) =>
        new(Border.Run("index_new", new Question().Yes(caseSensitive), static (ref Answer answer) => answer.Number()));

    public void Dispose() => _kept.Dispose();

    private static ReadOnlySpan<byte> Units(string text) => MemoryMarshal.AsBytes(text.AsSpan());

    private static void Text(Question ask, string text) => ask.Bytes(Units(text));

    private static Question Named(Question ask, string text) => ask.Bytes(Units(text));

    /// <summary>How big the index is right now.</summary>
    public readonly record struct Facts(int Count, int Live, int Folders, long MemoryBytes, long Version, long Epoch);

    public Facts Now() => Border.Run("index_facts", new Question().Kept(_kept), static (ref Answer answer) =>
        new Facts((int)answer.Number(), (int)answer.Number(), (int)answer.Number(), answer.Number(), answer.Number(), answer.Number()));

    /// <summary>One entry as the index holds it. The names are bytes: as written (UTF-8 that also holds half pairs) and as searched.</summary>
    public readonly record struct Row(int Parent, byte[] Raw, byte[] Fold, long Size, long Mtime, ushort Flags, string Ext, int Loc, int Depth);

    /// <summary>Entries by their numbers, the removed ones too.</summary>
    public Row[] Rows(int from, int many) =>
        Border.Run("index_rows", new Question().Kept(_kept).Number(from).Number(many), static (ref Answer answer) =>
            answer.List(static (ref Answer one) => new Row((int)one.Number(), one.Bytes().ToArray(), one.Bytes().ToArray(), one.Number(),
                one.Number(), (ushort)one.Count(), one.Text(), (int)one.Number(), (int)one.Number())));

    /// <summary>
    /// Changes to do one after the other, with nobody in between. The numbers are those of `index_change` in kept.rs.
    /// </summary>
    public sealed class Changes
    {
        private readonly record struct One(int What, long A, long B, long C, int Flags, bool On, string? Text);

        private readonly List<One> _all = [];

        public int Count => _all.Count;

        public Changes AddRoot(string path) => With(new One(1, 0, 0, 0, 0, false, path));
        public Changes Add(int parent, string name, long size, long mtime, ushort flags) => With(new One(2, parent, size, mtime, flags, false, name));
        public Changes Find(int parent, string name) => With(new One(3, parent, 0, 0, 0, false, name));
        public Changes SetInfo(int id, long size, long mtime, ushort diskFlags) => With(new One(4, id, size, mtime, diskFlags, false, null));
        public Changes SetFlag(int id, ushort flag, bool on) => With(new One(5, id, 0, 0, flag, on, null));
        public Changes Remove(int id) => With(new One(6, id, 0, 0, 0, false, null));
        public Changes RemoveChildren(int id) => With(new One(7, id, 0, 0, 0, false, null));
        public Changes Rename(int id, string name) => With(new One(8, id, 0, 0, 0, false, name));
        public Changes Move(int id, int newParent) => With(new One(9, id, newParent, 0, 0, false, null));
        public Changes Compact() => With(new One(10, 0, 0, 0, 0, false, null));
        public Changes Clear() => With(new One(11, 0, 0, 0, 0, false, null));
        public Changes FindPath(string path) => With(new One(12, 0, 0, 0, 0, false, path));
        public Changes TrimExcess() => With(new One(13, 0, 0, 0, 0, false, null));

        private Changes With(One one)
        {
            _all.Add(one);
            return this;
        }

        internal void Write(Question ask) => ask.List(_all, static (ask, one) =>
        {
            ask.Count(one.What);
            switch (one.What)
            {
                case 1 or 12: Text(ask, one.Text!); break;
                case 2: Named(ask.Number(one.A), one.Text!).Number(one.B).Number(one.C).Count(one.Flags); break;
                case 3 or 8: Named(ask.Number(one.A), one.Text!); break;
                case 4: ask.Number(one.A).Number(one.B).Number(one.C).Count(one.Flags); break;
                case 5: ask.Number(one.A).Count(one.Flags).Yes(one.On); break;
                case 6 or 7: ask.Number(one.A); break;
                case 9: ask.Number(one.A).Number(one.B); break;
            }
        });
    }

    /// <summary>
    /// Does the changes and gives one number for each: the entry it made or found (-1 for none), or 1 when it
    /// changed something.
    /// </summary>
    public long[] Do(Changes changes)
    {
        var ask = new Question().Kept(_kept);
        changes.Write(ask);
        return Border.Run("index_change", ask, static (ref Answer answer) => answer.List(static (ref Answer one) => one.Number()));
    }

    /// <summary>What a scan read: entries, folders that may not be read, folders that are only in a cloud.</summary>
    public readonly record struct Scanned(long Entries, long Unreadable, long CloudFolders);

    /// <summary>
    /// Brings the index in line with the disk below the seeds (entry, path, list it or only look at its time). With
    /// one thread it is the thread that asks, so its priority counts.
    /// </summary>
    public Scanned Scan(IReadOnlyCollection<(int Id, string Path, bool List)> seeds, ScanMode mode, int threads, IReadOnlyCollection<string> excluded,
        IReadOnlyCollection<string> mounts, IProgress<Progress>? progress = null, CancellationToken cancel = default)
    {
        Question ask = new Question().Kept(_kept)
            .List(seeds, static (ask, seed) => Named(ask.Number(seed.Id), seed.Path).Yes(seed.List))
            .Count((int)mode).Number(threads).List(excluded, Text).List(mounts, Text);
        return Border.Run("index_scan", ask, static (ref Answer answer) => new Scanned(answer.Number(), answer.Number(), answer.Number()),
            null, progress, cancel);
    }

    /// <summary>
    /// What was opened before, for ranking: every path with its points, or without points when it was only chosen
    /// for some typed text. The whole list, given anew whenever it changes, with a number that a search names.
    /// </summary>
    public void Usage(long version, IReadOnlyCollection<(string Path, int? Points)> paths) =>
        Border.Run("index_usage", new Question().Kept(_kept).Number(version)
            .List(paths, static (ask, one) => Named(ask, one.Path).Yes(one.Points.HasValue).Number(one.Points ?? 0)));

    /// <summary>What a search found: how many, the numbers of the best, and rows for the part that was asked for.</summary>
    public sealed record Found(int Total, int Exact, bool UsedTypos, long Epoch, int[] Best, SearchRow[] Rows);

    /// <summary>The words of a query that are looked for in names, as bytes: what is marked in a row.</summary>
    internal static byte[][] Needles(ParsedQuery query)
    {
        var needles = new List<byte[]>();
        foreach (QueryTerm term in query.TermList)
        {
            if (term.Negated || term.Kind is TermKind.Path or TermKind.Wildcard) continue;
            byte[] folded = Folding.FoldToBytes(term.Text);
            if (folded.Length > 0) needles.Add(folded);
        }
        return [.. needles];
    }

    /// <summary>
    /// Searches. `keep` is how many of the best are kept and given by number; rows come for `options.First` and
    /// `options.Count` of them. `contentPaths` are the files that hold the text asked for inside files, null when
    /// none was asked for. `usage` names the list given to Usage (-1: none), `chosen` says which paths of that list
    /// were picked for this text, and for how many points.
    /// </summary>
    public Found Search(ParsedQuery query, SearchOptions options, int threads, DateTime utcNow, IReadOnlyList<string>? contentPaths = null,
        bool impossible = false, int keep = 1000, long usage = -1, IReadOnlyCollection<(int At, int Points)>? chosen = null,
        CancellationToken cancel = default)
    {
        static void Maybe(Question ask, long? number) => ask.Yes(number.HasValue).Number(number ?? 0);
        // The search asks which kind an extension is only when kinds are asked for.
        IReadOnlyCollection<KeyValuePair<string, FileKind>> kinds = query.KindList.Count > 0 ? Kinds.All : [];
        List<string> pathTexts = [.. query.PathList.Select(static text => text.Trim())];
        Question ask = new Question().Kept(_kept)
            .List(query.TermList, static (ask, term) =>
                Named(ask, term.Kind == TermKind.Path ? term.Text.Trim() : term.Text).Count((int)term.Kind).Yes(term.Negated))
            .List(query.KindList, static (ask, kind) => ask.Count((int)kind))
            .List(kinds, static (ask, one) => ask.Text(one.Key).Count((int)one.Value))
            .List(query.ExtensionList, static (ask, extension) => ask.Text(extension));
        Maybe(ask, query.MinSize);
        Maybe(ask, query.MaxSize);
        Maybe(ask, query.ModifiedFromUtc?.Ticks);
        Maybe(ask, query.ModifiedBeforeUtc?.Ticks);
        ask.List([.. query.InList.Select(static folder => folder.Trim())], Text).List(pathTexts, Text)
            .Yes(contentPaths is not null).List(contentPaths ?? [], Text)
            .Yes(impossible || query.Impossible).Yes(query.IsEmpty)
            .Count((int)options.Sort).Yes(options.Descending).Yes(options.Typos).Number(threads).Number(utcNow.Ticks)
            .Number(keep).Number(Math.Max(0, options.First)).Number(Math.Max(0, options.Count))
            .Number(usage).List(chosen ?? [], static (ask, one) => ask.Number(one.At).Number(one.Points));
        byte[][] needles = Needles(query);
        return Border.Run("index_search", ask, (ref Answer answer) =>
        {
            int total = (int)answer.Number(), exact = (int)answer.Number();
            bool typos = answer.Yes();
            long epoch = answer.Number();
            int[] best = MemoryMarshal.Cast<byte, int>(answer.Bytes()).ToArray();
            return new Found(total, exact, typos, epoch, best, Read(ref answer, needles));
        }, null, null, cancel);
    }

    /// <summary>
    /// Rows for entries by their numbers, as they are now. An entry that is gone, and every number after the entries
    /// got new ones (another epoch), gives the row that says "gone".
    /// </summary>
    public SearchRow[] Show(long epoch, ReadOnlySpan<int> ids, byte[][]? needles = null) =>
        Border.Run("index_show", new Question().Kept(_kept).Number(epoch).Bytes(MemoryMarshal.AsBytes(ids)),
            (ref Answer answer) => Read(ref answer, needles ?? []));

    private static SearchRow[] Read(ref Answer answer, byte[][] needles) => answer.List((ref Answer one) =>
    {
        if (!one.Yes()) return SearchRow.GoneRow;
        string folder = new(MemoryMarshal.Cast<byte, char>(one.Bytes()));
        string name = new(MemoryMarshal.Cast<byte, char>(one.Bytes()));
        long size = one.Number(), ticks = one.Number();
        var flags = (EntryFlags)one.Count();
        if (one.Yes()) flags |= EntryFlags.Offline;
        string extension = one.Text();
        return new SearchRow
        {
            Name = name,
            Folder = folder,
            Size = size,
            ModifiedUtc = ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : default,
            Kind = (flags & EntryFlags.Folder) != 0 ? (extension == "app" ? FileKind.App : FileKind.Folder) : Kinds.OfExtension(extension),
            Flags = flags,
            NameMatches = needles.Length > 0 ? RowBuilder.Highlights(name, needles) : [],
        };
    });

    /// <summary>Writes the index into a file, with what the app wants back when it loads it. Gives the bytes written.</summary>
    public long Save(string path, ReadOnlySpan<byte> meta) =>
        Border.Run("index_save", new Question().Kept(_kept).Path(path).Bytes(meta).Number(DateTime.UtcNow.Ticks), static (ref Answer answer) => answer.Number());

    /// <summary>The index out of a file, or null and why not. A file that can't be used is no error: the disk is read again.</summary>
    public static CoreIndex? Load(string path, out byte[] meta, out string why)
    {
        (long number, byte[] given, string reason) = Border.Run("index_load", new Question().Path(path), static (ref Answer answer) =>
            answer.Yes() ? (answer.Number(), answer.Bytes().ToArray(), "") : (0L, Array.Empty<byte>(), answer.Text()));
        meta = given;
        why = reason;
        return number == 0 ? null : new CoreIndex(number);
    }
}
