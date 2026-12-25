using System.IO.Compression;

namespace OddExplorer.Files;

/// <summary>What is in a ZIP file, to look through like folders. It is read once, and no file stays open for it.</summary>
public sealed class ZipFolder
{
    private readonly Dictionary<string, Dictionary<string, Entry>> _folders = new(StringComparer.Ordinal) { [""] = new(StringComparer.Ordinal) };
    private readonly Dictionary<string, long> _sizes = new(StringComparer.Ordinal);

    private ZipFolder(string path) => Path = path;

    public string Path { get; }

    /// <summary>How many files are in it, in all its folders.</summary>
    public int Files { get; private set; }

    public static bool IsZip(string name) => Zip.IsZip(name);

    /// <summary>Reads the disk. Throws IOException, see <see cref="WhyNot"/>.</summary>
    public static ZipFolder Read(string path, CancellationToken ct = default)
    {
        var found = new ZipFolder(path);
        using var archive = OpenArchive(path);
        try
        {
            foreach (var packed in Zip.List(archive))
            {
                ct.ThrowIfCancellationRequested();
                found.Add(packed);
            }
        }
        catch (InvalidDataException e) { throw new DiskException(ProblemKind.Damaged, 0, path, e.Message); }
        return found;
    }

    /// <summary>What is directly in one of its folders. null: there is no such folder.</summary>
    /// <param name="folder">With "/" between the names. "" is the file itself.</param>
    public IReadOnlyCollection<Entry>? In(string folder) => _folders.GetValueOrDefault(folder)?.Values;

    /// <summary>All files in a folder together, or one file.</summary>
    public long SizeOf(string inside) => _sizes.GetValueOrDefault(inside);

    public static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    /// <summary>
    /// Writes files and whole folders out of it, for a moment and for another program: into a folder that is there and empty. What people keep goes
    /// through <see cref="FileJobs.Extract(string, IReadOnlyList{string}, string, JobOptions?)"/>. What comes from the internet still says so.
    /// </summary>
    /// <returns>Where they are, in the same order. null for what is not in it.</returns>
    public static IReadOnlyList<string?> Unpack(string path, IReadOnlyList<string> inside, string toFolder, CancellationToken ct = default)
    {
        var disk = Disk.Real;
        toFolder = Paths.Full(toFolder);
        var rules = Names.Rules.For(toFolder);
        byte[]? origin = disk.Origin(path);
        byte[] block = new byte[1 << 17];
        string?[] made = new string?[inside.Count];
        var wanted = inside.Select(one => one.Split('/')).ToList();
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        using var archive = OpenArchive(path);
        try
        {
            foreach (var one in Zip.List(archive))
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < wanted.Count; i++)
                {
                    string[] start = wanted[i];
                    if (one.Parts.Length < start.Length || !one.Parts.AsSpan(0, start.Length).SequenceEqual(start)) continue;
                    if (one.IsLink) continue;   // it could lead anywhere
                    string at = toFolder, key = i.ToString();   // two folders of one name from different places stay two
                    var names = one.Parts.AsSpan(start.Length - 1);
                    for (int k = 0; k < (one.IsFolder ? names.Length : names.Length - 1); k++)
                    {
                        key += "/" + (rules.CapitalsCount ? names[k] : Paths.Fold(names[k]));
                        if (!folders.TryGetValue(key, out string? known))
                        {
                            known = Paths.Join(at, FreeIn(at, names[k], true));
                            if (!disk.MakeFolder(known)) throw new DiskException(ProblemKind.Exists, 0, known);
                            folders[key] = known;
                            if (k == 0) made[i] = known;
                        }
                        at = known;
                    }
                    if (one.IsFolder) continue;
                    string file = Paths.Join(at, FreeIn(at, names[^1], false));
                    WriteOut(one, file);
                    if (names.Length == 1) made[i] = file;
                }
            }
        }
        catch (InvalidDataException e) { throw new DiskException(ProblemKind.Damaged, 0, path, e.Message); }
        return made;

        string FreeIn(string folder, string name, bool isFolder) => Names.Free(disk, folder, Zip.Fitting(rules, folder, name), isFolder, null);

        void WriteOut(Zip.Packed one, string file)
        {
            if (one.Source.IsEncrypted) throw new DiskException(ProblemKind.NeedsPassword, 0, path);
            var crc = new Crc32();
            using (var from = one.Source.Open())
            using (var part = disk.Create(file, null, plain: true))
            {
                long done = 0;
                for (int count; (count = from.Read(block)) > 0; done += count)
                {
                    ct.ThrowIfCancellationRequested();
                    // A small archive can claim little and hold endlessly much.
                    if (done + count > one.Source.Length) throw new DiskException(ProblemKind.Damaged, 0, path);
                    crc.Add(block.AsSpan(0, count));
                    part.Write(done, block.AsSpan(0, count));
                }
                if (done != one.Source.Length || crc.Value != one.Source.Crc32) throw new DiskException(ProblemKind.Damaged, 0, path);
                part.Keep();
            }
            if (origin != null) disk.MarkOrigin(file, origin);
            try { File.SetLastWriteTimeUtc(Paths.Raw(file), one.ModifiedUtc); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    /// <summary>What went wrong, in the words of the jobs.</summary>
    public static Problem WhyNot(Exception e, string path) => e is DiskException known ? new Problem(path, known.Kind, null, known.Detail) : new Problem(path, ProblemKind.Other, null, e.Message);

    private static ZipArchive OpenArchive(string path) => Zip.Open(Disk.Real.Open(Paths.Full(path)));

    private void Add(Zip.Packed packed)
    {
        string at = "";
        for (int i = 0; i < packed.Parts.Length; i++)
        {
            string name = packed.Parts[i], inside = Join(at, name);
            bool isFolder = i < packed.Parts.Length - 1 || packed.IsFolder;
            var here = _folders[at];
            if (isFolder)
            {
                // A folder can be there without a line of its own. Then it has no date.
                if (!_folders.ContainsKey(inside)) { _folders[inside] = new(StringComparer.Ordinal); here[name] = new Entry(name, -1, 0, 0, EntryFlags.Folder); }
                if (i == packed.Parts.Length - 1) here[name] = new Entry(name, -1, packed.ModifiedUtc.Ticks, 0, EntryFlags.Folder);
                else _sizes[inside] = _sizes.GetValueOrDefault(inside) + packed.Source.Length;
            }
            else if (!_folders.ContainsKey(inside))
            {
                here[name] = new Entry(name, packed.Source.Length, packed.ModifiedUtc.Ticks, 0, name.StartsWith('.') ? EntryFlags.Hidden : EntryFlags.None);
                _sizes[inside] = packed.Source.Length;
                Files++;
            }
            at = inside;
        }
    }
}
