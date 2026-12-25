using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace OddExplorer.Engine;

/// <summary>What ranking knows about use: a bit per entry that was ever opened, and how much each is worth now.</summary>
internal sealed class UsageBoosts
{
    public required ulong[] Bits;
    public required Dictionary<int, int> Boost;
}

internal sealed class SearchEnvironment
{
    public int Threads = 1;
    /// <summary>Called under the index's read lock with the folded query text.</summary>
    public Func<string, UsageBoosts?>? Usage;
    /// <summary>Asks the content index: paths of files that hold the text. Called before the index is locked.</summary>
    public Func<string, (IReadOnlyList<string>? Paths, ResultNotice Notice)>? Content;
    public Func<string, SearchRow?>? Refresh;
    public DateTime? UtcNow;
}

/// <summary>
/// Finds entries for a query. There is no tree: the longest word is looked for in the whole pool of folded names
/// with the runtime's vectorized IndexOf, on several threads, and each hit offset is mapped back to its entry.
/// Everything else (other words, filters, ranking) is then checked on that one entry. Measured, this is a few
/// milliseconds for a million names; see docs-internal/ENGINE-NOTES.md.
/// </summary>
internal static class Searcher
{
    /// <summary>Up to this many hits are sorted completely at once; beyond it only the best are, the rest when asked for.</summary>
    internal const int FullSortLimit = 100_000;
    internal const int TopWhenHuge = 1000;
    private const int ExactBase = 1_000_000;
    /// <summary>More results than this are sorted by path through the index's table of path order.</summary>
    internal const int PathRankFrom = 4096;

    public static SearchResults Run(NameIndex ix, ParsedQuery query, SearchOptions options, SearchEnvironment env, CancellationToken ct)
    {
        long started = Stopwatch.GetTimestamp();
        ResultNotice notice = ResultNotice.None;
        IReadOnlyList<string>? contentPaths = null;
        bool impossible = query.Impossible;
        if (query.Content is not null)
        {
            if (env.Content is null) { notice = ResultNotice.ContentIndexOff; impossible = true; }
            else
            {
                (contentPaths, notice) = env.Content(query.Content);
                if (contentPaths is null) impossible = true;
            }
        }

        var pass = new Pass(ix, options.Sort == SortBy.Relevance);
        pass.Compile(query);
        ct.ThrowIfCancellationRequested();

        ix.Lock.EnterReadLock();
        try
        {
            ulong[] keys = [];
            int exact = 0;
            bool usedTypos = false;
            if (!impossible && !query.IsEmpty && ix.Count > 0 && pass.Prepare(query, contentPaths, env))
            {
                HitBuffer[] buffers = RunPass(pass, env.Threads, false, ct);
                HitBuffer[]? typoBuffers = null;
                try
                {
                    foreach (HitBuffer b in buffers) exact += b.Count;
                    // Typos are only a second try for a search that found nothing as it was typed. As soon as
                    // one name holds the words exactly, look-alikes stay out: next to "Invoice 2026-03" nobody
                    // wants "Invoice 2026-02", and in a list sorted by name or date they could not be told apart.
                    if (options.Typos && exact == 0 && pass.CanDoTypos)
                    {
                        typoBuffers = RunPass(pass, env.Threads, true, ct);
                        foreach (HitBuffer b in typoBuffers) usedTypos |= b.Count > 0;
                    }
                    keys = Join(buffers, typoBuffers);
                }
                finally
                {
                    Release(buffers);
                    Release(typoBuffers);
                }
            }
            IComparer<ulong>? comparer = options.Sort == SortBy.Relevance ? null : new EntryComparer(ix, options.Sort, options.Descending);
            if (options.Sort == SortBy.Path && keys.Length > PathRankFrom)
            {
                // Many results by path: each key gets its place in the order of all paths, and the keys sort as numbers.
                int[] rank = ix.PathRanks();
                for (int i = 0; i < keys.Length; i++)
                {
                    uint id = (uint)keys[i];
                    int r = rank[id];
                    keys[i] = ((ulong)(uint)(options.Descending ? int.MaxValue - r : r) << 32) | id;
                }
                comparer = null;
            }
            int sorted = SortBest(keys, comparer);
            var results = new SearchResults(ix, ix.Epoch, keys, sorted, comparer, pass.Needles, query, env.Refresh)
            {
                ExactCount = exact,
                UsedTypos = usedTypos,
                Notice = notice,
            };
            results.Rows = results.RowsLocked(options.First, options.Count);
            results.Elapsed = Stopwatch.GetElapsedTime(started);
            return results;
        }
        finally
        {
            ix.Lock.ExitReadLock();
        }
    }

    private static HitBuffer[] RunPass(Pass pass, int threads, bool typos, CancellationToken ct)
    {
        int count = pass.Index.Count;
        int workers = count < 20_000 ? 1 : Math.Max(1, threads);
        int chunkSize = Math.Max(4096, count / (workers * 8) + 1);
        int chunks = (count + chunkSize - 1) / chunkSize;
        var buffers = new HitBuffer[workers];
        for (int i = 0; i < workers; i++) buffers[i] = new HitBuffer();
        int next = -1;
        void Work(int worker)
        {
            HitBuffer buffer = buffers[worker];
            while (true)
            {
                int chunk = Interlocked.Increment(ref next);
                if (chunk >= chunks) break;
                ct.ThrowIfCancellationRequested();
                int from = chunk * chunkSize, to = Math.Min(count, from + chunkSize);
                if (typos) pass.TypoChunk(from, to, buffer);
                else pass.ExactChunk(from, to, buffer);
            }
        }
        try
        {
            if (workers == 1) Work(0);
            else
            {
                try
                {
                    Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, Work);
                }
                catch (AggregateException e) when (e.InnerExceptions.All(x => x is OperationCanceledException))
                {
                    throw new OperationCanceledException(ct);
                }
            }
        }
        catch
        {
            Release(buffers);
            throw;
        }
        return buffers;
    }

    private static ulong[] Join(HitBuffer[] a, HitBuffer[]? b)
    {
        int total = 0;
        foreach (HitBuffer x in a) total += x.Count;
        if (b is not null) foreach (HitBuffer x in b) total += x.Count;
        if (total == 0) return [];
        ulong[] keys = GC.AllocateUninitializedArray<ulong>(total);
        int at = 0;
        foreach (HitBuffer x in a) { x.Items.AsSpan(0, x.Count).CopyTo(keys.AsSpan(at)); at += x.Count; }
        if (b is not null) foreach (HitBuffer x in b) { x.Items.AsSpan(0, x.Count).CopyTo(keys.AsSpan(at)); at += x.Count; }
        return keys;
    }

    /// <summary>Sorts everything, or for a huge result only puts the best in front, sorted. Returns how many are in final order.</summary>
    internal static int SortBest(ulong[] keys, IComparer<ulong>? comparer)
    {
        if (keys.Length <= FullSortLimit)
        {
            if (comparer is null) Array.Sort(keys);
            else Array.Sort(keys, comparer);
            return keys.Length;
        }
        int k = TopWhenHuge;
        // A heap of the k best so far; almost every key fails the one comparison with its worst.
        ulong[] heap = new ulong[k];
        Array.Copy(keys, heap, k);
        if (comparer is null) Array.Sort(heap); else Array.Sort(heap, comparer);
        Array.Reverse(heap); // descending order is a valid max-heap
        if (comparer is null)
        {
            for (int i = k; i < keys.Length; i++)
            {
                ulong key = keys[i];
                if (key >= heap[0]) continue;
                heap[0] = key;
                SiftDown(heap, null);
            }
        }
        else
        {
            for (int i = k; i < keys.Length; i++)
            {
                ulong key = keys[i];
                if (comparer.Compare(key, heap[0]) >= 0) continue;
                heap[0] = key;
                SiftDown(heap, comparer);
            }
        }
        ulong worst = heap[0];
        // Move the k best to the front (keys are all different, so exactly k are not worse than the worst kept).
        int front = 0;
        for (int i = 0; i < keys.Length && front < k; i++)
        {
            bool best = comparer is null ? keys[i] <= worst : comparer.Compare(keys[i], worst) <= 0;
            if (!best) continue;
            (keys[front], keys[i]) = (keys[i], keys[front]);
            front++;
        }
        if (comparer is null) Array.Sort(keys, 0, front); else Array.Sort(keys, 0, front, comparer);
        return front;
    }

    private static void SiftDown(ulong[] heap, IComparer<ulong>? comparer)
    {
        int i = 0, n = heap.Length;
        ulong value = heap[0];
        while (true)
        {
            int child = 2 * i + 1;
            if (child >= n) break;
            if (child + 1 < n && (comparer is null ? heap[child + 1] > heap[child] : comparer.Compare(heap[child + 1], heap[child]) > 0)) child++;
            if (comparer is null ? heap[child] <= value : comparer.Compare(heap[child], value) <= 0) break;
            heap[i] = heap[child];
            i = child;
        }
        heap[i] = value;
    }

    /// <summary>
    /// What one worker found. The arrays are borrowed from the shared pool and given back after the search: a
    /// one-letter query has hundreds of thousands of hits, and new arrays for each key would keep the garbage
    /// collector busy while someone types.
    /// </summary>
    internal sealed class HitBuffer
    {
        public ulong[] Items = ArrayPool<ulong>.Shared.Rent(4096);
        public int Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(ulong key)
        {
            if (Count == Items.Length) Grow();
            Items[Count++] = key;
        }

        private void Grow()
        {
            ulong[] bigger = ArrayPool<ulong>.Shared.Rent(Count * 2);
            Items.AsSpan(0, Count).CopyTo(bigger);
            ArrayPool<ulong>.Shared.Return(Items);
            Items = bigger;
        }

        public void Release()
        {
            ulong[] items = Items;
            Items = [];
            Count = 0;
            if (items.Length > 0) ArrayPool<ulong>.Shared.Return(items);
        }
    }

    private static void Release(HitBuffer[]? buffers)
    {
        if (buffers is null) return;
        foreach (HitBuffer buffer in buffers) buffer.Release();
    }

    /// <summary>One query made ready: needles as bytes, filters as tables and bit sets, then run over ranges of entries.</summary>
    internal sealed class Pass(NameIndex ix, bool rank)
    {
        public readonly NameIndex Index = ix;
        public byte[][] Needles = [];
        private FuzzyPattern?[] _fuzzy = [];
        private byte[][] _negatives = [];
        private byte[][] _globs = [];
        private byte[][] _negativeGlobs = [];
        private readonly List<(string Text, bool Negated)> _pathTerms = [];
        private byte[]? _anchor;
        private int _anchorNeedle = -1;
        private ulong[]? _allow;
        private bool[]? _extFile, _extFolder;
        private bool _hasSize, _hasDate;
        private long _minSize, _maxSize, _minTicks, _maxTicks;
        private long _dayAgo, _weekAgo, _monthAgo, _yearAgo;
        private ulong[]? _usedBits;
        private Dictionary<int, int>? _boost;
        private byte[] _appExt = [];

        public bool CanDoTypos { get; private set; }

        /// <summary>The part that needs no lock: text to bytes.</summary>
        public void Compile(ParsedQuery query)
        {
            var needles = new List<byte[]>();
            var fuzzy = new List<FuzzyPattern?>();
            var negatives = new List<byte[]>();
            var globs = new List<byte[]>();
            var negativeGlobs = new List<byte[]>();
            foreach (QueryTerm term in query.TermList)
            {
                if (term.Kind == TermKind.Path)
                {
                    _pathTerms.Add((term.Text, term.Negated));
                    continue;
                }
                byte[] folded = Folding.FoldToBytes(term.Text);
                if (folded.Length == 0) continue;
                if (term.Kind == TermKind.Wildcard)
                {
                    (term.Negated ? negativeGlobs : globs).Add(folded);
                    continue;
                }
                if (term.Negated) { negatives.Add(folded); continue; }
                needles.Add(folded);
                FuzzyPattern? pattern = term.Kind == TermKind.Word ? FuzzyPattern.For(folded) : null;
                fuzzy.Add(pattern);
                CanDoTypos |= pattern is not null;
            }
            Needles = needles.ToArray();
            _fuzzy = fuzzy.ToArray();
            _negatives = negatives.ToArray();
            _globs = globs.ToArray();
            _negativeGlobs = negativeGlobs.ToArray();

            // The longest word is the rarest: look for that one in the pool, check the others per hit.
            for (int i = 0; i < Needles.Length; i++)
                if (_anchor is null || Needles[i].Length > _anchor.Length) { _anchor = Needles[i]; _anchorNeedle = i; }
            if (_anchor is null)
            {
                foreach (byte[] glob in _globs)
                {
                    byte[] literal = LongestLiteral(glob);
                    if (literal.Length >= 2 && (_anchor is null || literal.Length > _anchor.Length)) _anchor = literal;
                }
            }
        }

        private static byte[] LongestLiteral(byte[] glob)
        {
            int bestStart = 0, bestLength = 0, start = 0;
            for (int i = 0; i <= glob.Length; i++)
            {
                if (i < glob.Length && glob[i] != '*' && glob[i] != '?') continue;
                if (i - start > bestLength) { bestStart = start; bestLength = i - start; }
                start = i + 1;
            }
            return glob.AsSpan(bestStart, bestLength).ToArray();
        }

        /// <summary>The part under the read lock: filters to tables and bit sets. False when nothing can match.</summary>
        public bool Prepare(ParsedQuery query, IReadOnlyList<string>? contentPaths, SearchEnvironment env)
        {
            NameIndex ix = Index;
            if (query.KindList.Count > 0 || query.ExtensionList.Count > 0)
            {
                int n = ix.Ext.Count;
                _extFile = new bool[n];
                _extFolder = new bool[n];
                bool any = false;
                for (int id = 0; id < n; id++)
                {
                    string name = ix.Ext.Name(id);
                    bool extOk = query.ExtensionList.Count == 0 || query.ExtensionList.Contains(name);
                    if (!extOk) continue;
                    FileKind folderKind = name == "app" ? FileKind.App : FileKind.Folder;
                    _extFile[id] = query.KindList.Count == 0 || query.KindList.Contains(ix.Ext.KindOf(id));
                    _extFolder[id] = query.KindList.Count == 0 || query.KindList.Contains(folderKind);
                    any |= _extFile[id] | _extFolder[id];
                }
                if (!any) return false;
            }
            if (query.MinSize.HasValue || query.MaxSize.HasValue)
            {
                _hasSize = true;
                _minSize = query.MinSize ?? 0;
                _maxSize = query.MaxSize ?? long.MaxValue;
            }
            if (query.ModifiedFromUtc.HasValue || query.ModifiedBeforeUtc.HasValue)
            {
                _hasDate = true;
                _minTicks = query.ModifiedFromUtc?.Ticks ?? long.MinValue;
                _maxTicks = query.ModifiedBeforeUtc?.Ticks ?? long.MaxValue;
            }

            foreach (string folder in query.InList)
                if (!Narrow(PathBits.ForInFolder(ix, folder), false)) return false;
            foreach (string text in query.PathList)
                if (!Narrow(PathBits.ForPathText(ix, text), false)) return false;
            foreach ((string text, bool negated) in _pathTerms)
                if (!Narrow(PathBits.ForPathText(ix, text), negated)) return false;
            if (contentPaths is not null)
            {
                ulong[] bits = ix.NewBits();
                bool any = false;
                foreach (string path in contentPaths)
                {
                    int id = ix.FindPath(path);
                    if (id < 0) continue;
                    bits[id >> 6] |= 1UL << id;
                    any = true;
                }
                if (!any || !Narrow(bits, false)) return false;
            }

            if (rank)
            {
                long now = (env.UtcNow ?? DateTime.UtcNow).Ticks;
                _dayAgo = now - TimeSpan.TicksPerDay;
                _weekAgo = now - 7 * TimeSpan.TicksPerDay;
                _monthAgo = now - 31 * TimeSpan.TicksPerDay;
                _yearAgo = now - 365 * TimeSpan.TicksPerDay;
                UsageBoosts? usage = env.Usage?.Invoke(Folding.FoldToString(query.Text.Trim()));
                _usedBits = usage?.Bits;
                _boost = usage?.Boost;
                _appExt = new byte[ix.Ext.Count];
                // The entries of the menus with programs. Not every .exe: an installer in Downloads must not be what Enter starts.
                for (int id = 0; id < _appExt.Length; id++) _appExt[id] = ix.Ext.Name(id) is "lnk" or "desktop" or "app" ? (byte)1 : (byte)0;
            }
            return true;
        }

        // bits == null means "this filter lets everything through".
        private bool Narrow(ulong[]? bits, bool negated)
        {
            if (bits is null) return !negated;
            if (negated)
                for (int i = 0; i < bits.Length; i++) bits[i] = ~bits[i];
            if (_allow is null) { _allow = bits; return true; }
            for (int i = 0; i < bits.Length && i < _allow.Length; i++) _allow[i] &= bits[i];
            return true;
        }

        public void ExactChunk(int from, int to, HitBuffer buffer)
        {
            byte[]? anchor = _anchor;
            if (anchor is null)
            {
                for (int e = from; e < to; e++) Consider(e, -1, false, buffer);
                return;
            }
            ReadOnlySpan<int> off = Index.FoldOff;
            ReadOnlySpan<byte> pool = Index.Fold;
            int entry = from;
            int end = off[to];
            int pos = off[from];
            while (pos < end)
            {
                int hit = pool.Slice(pos, end - pos).IndexOf(anchor);
                if (hit < 0) break;
                int p = pos + hit;
                if (off[entry + 1] <= p) entry = Locate(off, entry + 1, to, p);
                Consider(entry, p - off[entry], false, buffer);
                if (++entry >= to) break;
                pos = off[entry];
            }
        }

        public void TypoChunk(int from, int to, HitBuffer buffer)
        {
            for (int e = from; e < to; e++) Consider(e, -1, true, buffer);
        }

        // Does entry e match, and how well? anchorAt is where the anchor word was found in its name, when known.
        private void Consider(int e, int anchorAt, bool typos, HitBuffer buffer)
        {
            NameIndex ix = Index;
            ushort flags = ix.Flags[e];
            if ((flags & F.Deleted) != 0) return;
            ulong[]? allow = _allow;
            if (allow is not null && (allow[e >> 6] & (1UL << e)) == 0) return;
            bool folder = (flags & F.Folder) != 0;
            if (_extFile is not null && !(folder ? _extFolder! : _extFile)[ix.ExtId[e]]) return;
            if (_hasSize)
            {
                long size = ix.Size[e];
                if (folder || size < _minSize || size > _maxSize) return;
            }
            if (_hasDate)
            {
                long time = ix.Mtime[e];
                if (time < _minTicks || time >= _maxTicks) return;
            }

            int start = ix.FoldOff[e];
            ReadOnlySpan<byte> name = ix.Fold.AsSpan(start, ix.FoldOff[e + 1] - start - 1);
            byte[][] needles = Needles;
            int tiers = 0, errors = 0;
            bool anyTypo = false;
            for (int t = 0; t < needles.Length; t++)
            {
                byte[] needle = needles[t];
                int at = !typos && t == _anchorNeedle && anchorAt >= 0 ? anchorAt : name.IndexOf(needle);
                if (at >= 0)
                {
                    if (rank) tiers += Tier(e, name, needle, at);
                    continue;
                }
                if (!typos) return;
                FuzzyPattern? pattern = _fuzzy[t];
                if (pattern is null) return;
                int found = pattern.Errors(name);
                if (found < 0) return;
                errors += found;
                anyTypo = true;
            }
            if (typos && !anyTypo) return; // the exact pass has this one already

            foreach (byte[] negative in _negatives)
                if (name.IndexOf(negative) >= 0) return;
            foreach (byte[] glob in _globs)
                if (!Glob.Matches(glob, name)) return;
            foreach (byte[] glob in _negativeGlobs)
                if (Glob.Matches(glob, name)) return;

            if (!rank)
            {
                buffer.Add((uint)e);
                return;
            }
            int score = needles.Length > 0 ? tiers * 1000 / needles.Length : 0;
            score += typos ? -300 * errors : ExactBase;
            score += ix.Loc[e] * 50 - ix.Depth[e] * 8 - Math.Min(name.Length, 120) * 2;
            long modified = ix.Mtime[e];
            if (modified > _yearAgo)
                score += modified > _dayAgo ? 120 : modified > _weekAgo ? 80 : modified > _monthAgo ? 50 : 20;
            if (!folder && _appExt[ix.ExtId[e]] != 0) score += 100;
            ulong[]? used = _usedBits;
            if (used is not null && (uint)(e >> 6) < (uint)used.Length && (used[e >> 6] & (1UL << e)) != 0 && _boost!.TryGetValue(e, out int boost))
                score += boost;
            // Ascending order of the key is best first; the id makes every key different and the order stable.
            buffer.Add(((ulong)(uint)(int.MaxValue - score) << 32) | (uint)e);
        }

        // 4 = the whole name (without extension) is the word, 3 = the name starts with it, 2 = a word in the name
        // starts with it, 1 = it is somewhere in the name.
        private int Tier(int e, ReadOnlySpan<byte> name, byte[] needle, int at)
        {
            NameIndex ix = Index;
            if (at == 0)
            {
                int stem = name.Length;
                int extension = ix.Ext.LengthOf(ix.ExtId[e]);
                if (extension > 0) stem -= extension + 1;
                return needle.Length == stem || needle.Length == name.Length ? 4 : 3;
            }
            // camelCase needs the real letters. They line up with the folded ones when both have the same length.
            int rawStart = ix.RawOff[e];
            ReadOnlySpan<byte> raw = ix.RawOff[e + 1] - rawStart == name.Length ? ix.Raw.AsSpan(rawStart, name.Length) : default;
            for (int tries = 0; ; tries++)
            {
                if (IsWordStart(name, raw, at)) return 2;
                if (tries == 3) return 1;
                int next = name[(at + 1)..].IndexOf(needle);
                if (next < 0) return 1;
                at += 1 + next;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsWordStart(ReadOnlySpan<byte> name, ReadOnlySpan<byte> raw, int at)
        {
            if (at == 0) return true;
            byte before = name[at - 1], here = name[at];
            bool beforeDigit = (uint)(before - '0') <= 9, hereDigit = (uint)(here - '0') <= 9;
            if (before < 0x80 && !beforeDigit && (uint)(before - 'a') > 25) return true; // space - _ . ( and so on
            if (beforeDigit != hereDigit) return true;
            return !raw.IsEmpty && (uint)(raw[at] - 'A') <= 25 && (uint)(raw[at - 1] - 'a') <= 25;
        }

        // The entry whose name holds pool offset p: the last one in [low, high) that starts at or before p.
        // Hits are usually close together, so step out from the last entry before searching in between.
        private static int Locate(ReadOnlySpan<int> off, int low, int high, int p)
        {
            int step = 1;
            while (low + step < high && off[low + step] <= p)
            {
                low += step;
                step <<= 1;
            }
            int top = Math.Min(low + step, high);
            while (top - low > 1)
            {
                int middle = (low + top) >>> 1;
                if (off[middle] <= p) low = middle; else top = middle;
            }
            return low;
        }
    }
}

/// <summary>* and ? against a whole folded name. ? is one character, also when that is several bytes.</summary>
internal static class Glob
{
    public static bool Matches(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '?')
            {
                t++;
                while (t < text.Length && (text[t] & 0xC0) == 0x80) t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (p < pattern.Length && pattern[p] == text[t])
            {
                p++;
                t++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}

/// <summary>
/// A word that may be found with typos: one wrong, missing, extra or swapped letter for 4 to 7 letters, two from 8.
/// Counted in letters, not bytes. Only words in Latin, Greek or Cyrillic get typos: in Chinese or Japanese one
/// different character is a different word.
/// Only letters can be typos. A digit is never one: "2026-03" is not "2026-02" and "IMG_2041" is not "IMG_2014".
/// So digits and signs of the typed word must be in the name as typed, no digit of the name may be skipped or
/// taken for a letter, and how many typos are allowed follows from the number of letters alone.
/// </summary>
internal sealed class FuzzyPattern
{
    private readonly ulong[] _ascii = new ulong[128];
    private readonly uint[] _others;      // the word's characters beyond ASCII
    private readonly ulong[] _otherMasks;
    private readonly ulong _last;
    private readonly ulong _free;         // one bit per character of the word: it is a letter, so it may be a typo
    private readonly ulong _swap;         // this character and the next are both letters: they may be swapped
    public readonly int MaxErrors;

    private FuzzyPattern(List<uint> characters, ulong free, int maxErrors)
    {
        var others = new List<uint>();
        var masks = new List<ulong>();
        for (int i = 0; i < characters.Count; i++)
        {
            uint c = characters[i];
            if (c < 128) { _ascii[c] |= 1UL << i; continue; }
            int at = others.IndexOf(c);
            if (at < 0) { at = others.Count; others.Add(c); masks.Add(0); }
            masks[at] |= 1UL << i;
        }
        _others = others.ToArray();
        _otherMasks = masks.ToArray();
        _last = 1UL << (characters.Count - 1);
        _free = free;
        _swap = free & (free >> 1);
        MaxErrors = maxErrors;
    }

    public static FuzzyPattern? For(byte[] folded)
    {
        var characters = new List<uint>();
        ulong free = 0;
        int letters = 0;
        foreach (System.Text.Rune rune in System.Text.Encoding.UTF8.GetString(folded).EnumerateRunes())
        {
            uint c = (uint)rune.Value;
            bool alphabet = c < 0x530 || (c >= 0x1E00 && c <= 0x1FFF);
            if (!alphabet || c == 0xFFFD) return null;
            if (characters.Count == 64) return null;
            if (System.Text.Rune.IsLetter(rune))
            {
                free |= 1UL << characters.Count;
                letters++;
            }
            characters.Add(c);
        }
        int errors = letters >= 8 ? 2 : letters >= 4 ? 1 : 0;
        return errors == 0 ? null : new FuzzyPattern(characters, free, errors);
    }

    private static bool IsNumber(uint c) => System.Text.Rune.TryCreate(c, out System.Text.Rune rune) && System.Text.Rune.IsNumber(rune);

    /// <summary>
    /// With how many errors the word is found somewhere in the text (folded UTF-8), or -1. Stops at the first
    /// place that needs only one, so 1 can also mean "it is in there exactly, further on".
    /// </summary>
    public int Errors(ReadOnlySpan<byte> text)
    {
        ulong[] ascii = _ascii;
        ulong last = _last, free = _free, swap = _swap;
        // What is reached before any text: the word's first letters left out (when they are letters).
        ulong r0 = 0, r1 = 1 & free, r2 = r1 | ((r1 << 1) & free), t1 = 0, t2 = 0;
        bool two = MaxErrors == 2;
        int best = -1;
        int i = 0;
        while (i < text.Length)
        {
            uint b = text[i++];
            ulong m;
            ulong letter; // all ones when this character of the name may be a typo, zero for a digit
            if (b < 0x80)
            {
                m = ascii[b];
                letter = b - '0' <= 9 ? 0 : ulong.MaxValue;
            }
            else
            {
                // The pool only holds UTF-8 the engine wrote itself, so the bytes that follow are there.
                uint c;
                if (b < 0xE0 && i < text.Length) c = ((b & 0x1F) << 6) | (text[i++] & 0x3Fu);
                else if (b < 0xF0 && i + 1 < text.Length) { c = ((b & 0x0F) << 12) | ((text[i] & 0x3Fu) << 6) | (text[i + 1] & 0x3Fu); i += 2; }
                else if (i + 2 < text.Length) { c = ((b & 0x07) << 18) | ((text[i] & 0x3Fu) << 12) | ((text[i + 1] & 0x3Fu) << 6) | (text[i + 2] & 0x3Fu); i += 3; }
                else c = 0xFFFD;
                m = 0;
                uint[] others = _others;
                for (int k = 0; k < others.Length; k++)
                    if (others[k] == c) { m = _otherMasks[k]; break; }
                letter = IsNumber(c) ? 0 : ulong.MaxValue;
            }
            ulong s0 = (r0 << 1) | 1;           // one more character may match after what matched so far
            ulong n0 = s0 & m;
            ulong s1 = (r1 << 1) | 1;
            // match | extra character in the name | wrong letter | missing letter | swapped pair
            ulong n1 = (s1 & m) | (r0 & letter) | (s0 & free & letter) | (((n0 << 1) | 1) & free) | ((t1 & m) << 1);
            if (two)
            {
                ulong n2 = (((r2 << 1) | 1) & m) | (r1 & letter) | (s1 & free & letter) | (((n1 << 1) | 1) & free) | ((t2 & m) << 1);
                t2 = s1 & (m >> 1) & swap;
                r2 = n2;
            }
            t1 = s0 & (m >> 1) & swap;
            r0 = n0;
            r1 = n1;
            if ((r0 & last) != 0) return 0;
            if ((r1 & last) != 0) return 1;
            if (two && (r2 & last) != 0) best = 2;
        }
        return best;
    }
}

/// <summary>Bit sets (one bit per entry) for the filters that are about where something is.</summary>
internal static class PathBits
{
    private enum Mode { Contains, StartsWith, EndsWith, Equals }

    /// <summary>in:value — everything below a folder with that path or name. Null = no restriction.</summary>
    public static ulong[]? ForInFolder(NameIndex ix, string value)
    {
        value = value.Trim();
        int exact = ix.FindPath(value.TrimEnd('/', '\\') is { Length: > 0 } trimmed ? trimmed : value);
        if (exact < 0) exact = ix.FindPath(value);
        ulong[] seeds = ix.NewBits();
        if (exact >= 0 && ix.IsFolder(exact)) seeds[exact >> 6] |= 1UL << exact;
        else
        {
            List<byte[]> segments = Split(value);
            while (segments.Count > 0 && segments[^1].Length == 0) segments.RemoveAt(segments.Count - 1);
            if (segments.Count == 0) return null;
            Seed(ix, segments, Mode.Equals, true, seeds);
        }
        return Below(ix, seeds);
    }

    /// <summary>path:text or a typed word with a slash: the text is somewhere in the full path. Null = no restriction.</summary>
    public static ulong[]? ForPathText(NameIndex ix, string text)
    {
        List<byte[]> segments = Split(text.Trim());
        if (segments.TrueForAll(s => s.Length == 0)) return null;
        ulong[] seeds = ix.NewBits();
        if (segments.Count == 1)
        {
            Seed(ix, segments, Mode.Contains, false, seeds);
            // A root's name in the index is only the last part of its path; the text may be further up.
            for (int r = 0; r < ix.Roots.Count; r++)
                if (RootFolded(ix.RootPaths[r]).AsSpan().IndexOf(segments[0]) >= 0) seeds[ix.Roots[r] >> 6] |= 1UL << ix.Roots[r];
            ix.MarkDescendants(seeds);
            return seeds;
        }
        if (segments[^1].Length == 0)
        {
            // "docs/": what is in a folder whose name ends like that, not the folder.
            while (segments.Count > 0 && segments[^1].Length == 0) segments.RemoveAt(segments.Count - 1);
            Seed(ix, segments, segments.Count == 1 ? Mode.EndsWith : Mode.Equals, true, seeds);
            return Below(ix, seeds);
        }
        Seed(ix, segments, Mode.StartsWith, false, seeds);
        ix.MarkDescendants(seeds);
        return seeds;
    }

    private static List<byte[]> Split(string text)
    {
        var list = new List<byte[]>();
        foreach (string part in text.Split('/', '\\')) list.Add(Folding.FoldToBytes(part));
        return list;
    }

    private static byte[] RootFolded(string rootPath) => Folding.FoldToBytes(rootPath.Replace('\\', '/').TrimEnd('/'));

    // Everything below the seed folders, without the seeds themselves (unless one is inside another).
    private static ulong[] Below(NameIndex ix, ulong[] seeds)
    {
        ix.MarkDescendants(seeds);
        ulong[] result = ix.NewBits();
        int[] parent = ix.Parent;
        for (int i = 0; i < ix.Count; i++)
        {
            int p = parent[i];
            if (p >= 0 && (seeds[p >> 6] & (1UL << p)) != 0 && (ix.Flags[p] & F.Folder) != 0) result[i >> 6] |= 1UL << i;
        }
        return result;
    }

    // Marks the entries whose name fits the last segment and whose folders above fit the segments before it:
    // equal for the ones in the middle, "ends with" for the first, because the text may start inside a name.
    private static void Seed(NameIndex ix, List<byte[]> segments, Mode lastMode, bool foldersOnly, ulong[] seeds)
    {
        byte[] last = segments[^1];
        if (last.Length == 0) return;
        ReadOnlySpan<int> off = ix.FoldOff;
        ReadOnlySpan<byte> pool = ix.Fold.AsSpan(0, ix.FoldLen);
        int entry = 0, pos = 0, count = ix.Count;
        while (pos < pool.Length && entry < count)
        {
            int hit = pool[pos..].IndexOf(last);
            if (hit < 0) break;
            int p = pos + hit;
            int low = entry, high = count;
            while (high - low > 1)
            {
                int middle = (low + high) >>> 1;
                if (off[middle] <= p) low = middle; else high = middle;
            }
            entry = low;
            ushort flags = ix.Flags[entry];
            if ((flags & F.Deleted) == 0 && (!foldersOnly || (flags & F.Folder) != 0))
            {
                ReadOnlySpan<byte> name = ix.FoldSpan(entry);
                bool fits = lastMode switch
                {
                    Mode.Contains => true,
                    Mode.StartsWith => name.StartsWith(last),
                    Mode.EndsWith => name.EndsWith(last),
                    _ => name.SequenceEqual(last),
                };
                if (fits && ChainFits(ix, entry, segments, lastMode)) seeds[entry >> 6] |= 1UL << entry;
            }
            entry++;
            pos = off[entry];
        }
    }

    private static bool ChainFits(NameIndex ix, int entry, List<byte[]> segments, Mode lastMode)
    {
        int k = segments.Count - 1;
        if (k == 0) return true;
        if ((ix.Flags[entry] & F.Root) != 0)
        {
            // The folders above a root are only in its path text.
            byte[] full = RootFolded(ix.RootPathOf(entry) ?? "");
            byte[] wanted = Join(segments, segments.Count);
            return lastMode == Mode.Equals ? full.AsSpan().EndsWith(wanted) : full.AsSpan().IndexOf(wanted) >= 0;
        }
        int at = ix.Parent[entry];
        for (k--; k >= 0; k--)
        {
            if (at < 0) return false;
            byte[] segment = segments[k];
            if ((ix.Flags[at] & F.Root) != 0)
            {
                return ix.RootPathOf(at) is string rootPath && RootFolded(rootPath).AsSpan().EndsWith(Join(segments, k + 1));
            }
            ReadOnlySpan<byte> name = ix.FoldSpan(at);
            if (k == 0 ? !name.EndsWith(segment) : !name.SequenceEqual(segment)) return false;
            at = ix.Parent[at];
        }
        return true;
    }

    private static byte[] Join(List<byte[]> segments, int count)
    {
        using var stream = new MemoryStream();
        for (int i = 0; i < count; i++)
        {
            if (i > 0) stream.WriteByte((byte)'/');
            stream.Write(segments[i]);
        }
        return stream.ToArray();
    }
}

/// <summary>Order for the sorts that are not relevance. Keys carry the entry id in their low half.</summary>
internal sealed class EntryComparer(NameIndex ix, SortBy sort, bool descending) : IComparer<ulong>
{
    public int Compare(ulong x, ulong y)
    {
        int a = (int)(uint)x, b = (int)(uint)y;
        if (a == b) return 0;
        int c = sort switch
        {
            SortBy.Name => CompareNames(a, b),
            SortBy.Path => ComparePaths(a, b),
            SortBy.Size => FileSize(a).CompareTo(FileSize(b)),
            SortBy.Modified => ix.Mtime[a].CompareTo(ix.Mtime[b]),
            _ => 0,
        };
        if (c == 0) c = a.CompareTo(b);
        return descending ? -c : c;
    }

    private long FileSize(int id) => (ix.Flags[id] & F.Folder) != 0 ? -1 : ix.Size[id];

    private int CompareNames(int a, int b)
    {
        int c = ix.FoldSpan(a).SequenceCompareTo(ix.FoldSpan(b));
        return c != 0 ? c : ix.RawSpan(a).SequenceCompareTo(ix.RawSpan(b));
    }

    private int ComparePaths(int a, int b)
    {
        Span<int> chainA = stackalloc int[48], chainB = stackalloc int[48];
        int na = Chain(a, chainA), nb = Chain(b, chainB);
        if (na < 0 || nb < 0) return string.CompareOrdinal(ix.GetPath(a), ix.GetPath(b));
        int i = na - 1, j = nb - 1;
        for (; i >= 0 && j >= 0; i--, j--)
        {
            if (chainA[i] == chainB[j]) continue;
            int c = CompareNames(chainA[i], chainB[j]);
            if (c != 0) return c;
        }
        return na.CompareTo(nb); // a folder comes before what is in it
    }

    private int Chain(int id, Span<int> chain)
    {
        int n = 0;
        for (int cur = id; cur >= 0; cur = ix.Parent[cur])
        {
            if (n == chain.Length) return -1;
            chain[n++] = cur;
        }
        return n;
    }
}
