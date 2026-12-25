using System.Diagnostics;

namespace OddExplorer.Files.Tests;

public class RandomTests
{
    /// <summary>1 for every day; ODDEXPLORER_ROUNDS=100 for a long night.</summary>
    internal static readonly int Rounds = Environment.GetEnvironmentVariable("ODDEXPLORER_ROUNDS") is { Length: > 0 } text ? int.Parse(text) : 1;

    /// <summary>
    /// Every file has a content of its own. After each random job, with random faults, ends of the app and answers: every content that existed
    /// must still be somewhere (in a folder or in the trash), unless somebody said yes to losing it, and there is no content that nobody wrote.
    /// </summary>
    [Fact]
    public void Nothing_is_ever_lost_whatever_happens()
    {
        int seed = Environment.GetEnvironmentVariable("ODDEXPLORER_SEED") is { Length: > 0 } text ? int.Parse(text) : Environment.TickCount & 0xFFFFFF;
        var clock = Stopwatch.StartNew();
        int jobs = 0, faults = 0, behind = 0, told = 0, cuts = 0, questions = 0;
        Parallel.For(0, 8 * Rounds, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
        {
            var world = new World(seed + n);
            try { world.Run(40); }
            catch (Exception e) { throw new Xunit.Sdk.XunitException($"ODDEXPLORER_SEED={seed + n} (first one of {8 * Rounds}): {e.Message}\n{string.Join("\n", world.Story.TakeLast(40))}\n{e.StackTrace}"); }
            finally { world.Dispose(); Interlocked.Add(ref jobs, world.Jobs); Interlocked.Add(ref faults, world.Faults); Interlocked.Add(ref behind, world.FaultsBehind); Interlocked.Add(ref told, world.Told); Interlocked.Add(ref cuts, world.Cuts); Interlocked.Add(ref questions, world.Questions); }
        });
        TestContext.Current.TestOutputHelper!.WriteLine($"{jobs} jobs, {faults} faults, {behind} behind the jobs, {told} copies told as perhaps torn, {cuts} ends of the app, {questions} questions in {clock.Elapsed.TotalSeconds:0} s, seed {seed}");
    }

    private sealed class World : IDisposable
    {
        private readonly Random _random;
        private readonly Bench _bench = new(patience: 40);
        private readonly Random _behind;
        private readonly HashSet<string> _must = [], _known = [], _told = [];
        private readonly HashSet<UInt128> _toldFiles = [];
        private int _written;
        private bool _forAll;
        public readonly List<string> Story = [];
        public int Jobs, Faults, FaultsBehind, Told, Cuts, Questions;
        private static readonly string[] Names = ["a", "b", "c.txt", "C.TXT", "d", "e.tar.gz"];
        private static readonly string[] Places = ["home", "home/d", "other", "stick", "stick/d", "home/d/e"];

        public World(int seed)
        {
            _random = new Random(seed);
            _behind = new Random(~seed);
            _bench.Disk.ForgetsTrash = true;
            _bench.Temp.Folder("home/d/e"); _bench.Temp.Folder("other");
            _bench.Drive("stick");
            _bench.Temp.Folder("stick/d");
            _bench.Jobs.Ready.Wait();
            for (int i = 0; i < 12; i++) Write();
        }

        private T Pick<T>(IReadOnlyList<T> list) => list[_random.Next(list.Count)];
        private string Short(string? path) => path?.Replace(_bench.Temp.Root, "").Replace('\\', '/') ?? "";

        private void Write()
        {
            string folder = _bench.Temp[Pick(Places)], path = Path.Combine(folder, Pick(Names));
            if (!Directory.Exists(folder)) { try { Directory.CreateDirectory(folder); } catch (IOException) { return; } }   // a file has that name now
            string content = "content " + ++_written + new string('.', _random.Next(3) == 0 ? 3000 : 0);
            if (Directory.Exists(path)) return;
            if (File.Exists(path))
            {
                // The person changes a file: that the old content is gone then is what they wanted.
                string old = Again(() => File.Exists(path) ? File.ReadAllText(path) : "");
                Again(() => { File.WriteAllText(path, content); return 0; });
                _bench.Disk.Forget(path);
                Story.Add($"write {Short(path)}: {content.TrimEnd('.')} instead of {old.TrimEnd('.')}");
                // Nobody can make another program wait until the copy of what it overwrites is on the disk.
                if (!Everything(true).Contains(old)) _must.Remove(old);
            }
            else { Again(() => { File.WriteAllText(path, content); return 0; }); _bench.Disk.Forget(path); Story.Add($"write {Short(path)}: {content.TrimEnd('.')}"); }
            // Many have one date and often one size too, so that nothing but the content tells them apart.
            if (_random.Next(2) == 0) Again(() => { File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)); return 0; });
            _known.Add(content); _must.Add(content);
        }

        private List<string> Everything(bool safe = false) => [.. Tree().Where(f => (!safe || _bench.Disk.IsSafe(_bench.Temp[f.Key])) && !f.Key.StartsWith("_journal") && !f.Key.EndsWith(".trashinfo") && !f.Key.EndsWith('/') && !f.Key.EndsWith("oddexplorer-part")).Select(f => f.Value)];

        /// <summary>A copy that went wrong is made again behind the job, in a hidden part. When that gets its name between the list and the reading, the list is old.</summary>
        private static T Again<T>(Func<T> what)
        {
            for (int i = 0; ; i++)
                try { return what(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 200) { Thread.Sleep(2); }
        }
        private IDictionary<string, string> Tree(string name = "") => Again(() => _bench.Temp.Tree(name));

        private static bool IsOurs(string path) => path.Contains(".oddexplorer-");

        private List<string> All()
        {
            var list = new List<string>();
            foreach (string top in new[] { "home", "other", "stick" })
                foreach (string key in Tree(top).Keys.Where(k => !IsOurs(k))) list.Add(_bench.Temp[top + "/" + key.TrimEnd('/')]);
            return list;
        }

        /// <summary>Somebody said yes to losing this.</summary>
        private void MayGo(string path)
        {
            if (Seen(path) is not { } info) return;
            if (!info.Entry.IsRealFolder) { _must.Remove(Again(() => File.Exists(path) ? File.ReadAllText(Paths.Raw(path)) : "")); return; }
            foreach (var (key, content) in Tree(Path.GetRelativePath(_bench.Temp.Root, path))) if (!key.EndsWith('/')) _must.Remove(content);
        }

        private Choice Answer(Question q)
        {
            Questions++;
            var choice = q.Kind switch
            {
                QuestionKind.Exists => Pick([Choice.Replace, Choice.KeepBoth, Choice.Skip, Choice.ReplaceOlder, Choice.Replace, Choice.Cancel]),
                QuestionKind.FolderExists => Pick([Choice.Merge, Choice.Merge, Choice.KeepBoth, Choice.Skip, Choice.Replace]),
                QuestionKind.CannotTrash or QuestionKind.DeleteForever => Pick([Choice.Continue, Choice.Continue, Choice.Skip]),
                _ => Pick([Choice.Continue, Choice.Skip]),
            };
            if (choice == Choice.Continue && q.Kind is QuestionKind.CannotTrash or QuestionKind.DeleteForever) MayGo(q.SourcePath);
            // On a drive without a trash "replace" is final, and the question says so.
            if (choice is (Choice.Replace or Choice.ReplaceOlder) && q.TargetPath != null && Short(q.TargetPath).StartsWith("/stick")) MayGo(q.TargetPath);
            // "For all" says yes for everything that this job still meets there.
            if (_forAll && choice is (Choice.Replace or Choice.ReplaceOlder or Choice.Continue)) MayGo(_bench.Temp["stick"]);
            Story.Add($"  {q.Kind} {Short(q.SourcePath)} → {Short(q.TargetPath)}: {choice}{(_forAll ? " for all" : "")}");
            return choice;
        }

        public void Run(int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                if (_random.Next(3) == 0) Write();
                var all = All();
                if (all.Count == 0) { Write(); continue; }
                int kind = _random.Next(5);
                int at = kind < 2 ? 1 + _random.Next(_random.Next(2) == 0 ? 25 : 90) : 0;
                // Often the next thing is done in the same seconds, and the copies of the last job are not on the disk yet.
                if (_random.Next(2) == 0) { _bench.Quiet(); _bench.Disk.TimePasses(); }
                _bench.Disk.StepCount = 0;
                if (kind == 0)
                {
                    var why = Pick([ProblemKind.NoAccess, ProblemKind.Locked, ProblemKind.WriteError, ProblemKind.ReadError, ProblemKind.NoSpace, ProblemKind.DriveGone, ProblemKind.Gone]);
                    int once = 0;
                    _bench.Disk.Fault = (name, path) =>
                    {
                        if (_bench.Disk.StepCount < at || Interlocked.Exchange(ref once, 1) == 1) return null;
                        Faults++;
                        lock (Story) Story.Add($"  fault {why} at {name} {Short(path)}");
                        return new DiskException(why, 5, path);
                    };
                }
                if (kind == 1) { _bench.Disk.CutAfter = _random.Next(2) == 0; _bench.Disk.CutAt = at; }
                // The disk also fails behind the jobs, or somebody has a copy for themselves.
                _bench.Disk.FaultBehind = null;
                if (_random.Next(2) == 0)
                {
                    var locked = new HashSet<string>();
                    _bench.Disk.FaultBehind = (name, path) =>
                    {
                        if (name is not ("flush content" or "settle all" or "read back")) return null;
                        lock (_behind)
                        {
                            if (!locked.Contains(path) && _behind.Next(name == "settle all" ? 6 : 2) != 0) return null;
                            var why = name == "read back" ? ProblemKind.ReadError : name == "settle all" ? ProblemKind.WriteError
                                : locked.Contains(path) || _behind.Next(2) == 0 ? ProblemKind.Locked : _behind.Next(2) == 0 ? ProblemKind.WriteError : ProblemKind.NoSpace;
                            if (why != ProblemKind.Locked || locked.Add(path)) { FaultsBehind++; lock (Story) Story.Add($"  behind: {why} at {name} {Short(path)}"); }
                            return new DiskException(why, 5, path);
                        }
                    };
                }
                var job = Start(all);
                bool closes = kind == 2 && job != null && _random.Next(2) == 0;
                if (closes)
                {
                    // The app is closed in good order in the middle of it, or while a question is open.
                    Jobs++;
                    Thread.Sleep(_random.Next(8));
                    Story.Add("  the app is closed");
                    _bench.Restart();
                    Check();
                }
                else if (job != null)
                {
                    Jobs++;
                    _forAll = _random.Next(3) == 0;
                    _bench.Run(job, Answer, _forAll, waits: _random.Next(2) == 0);
                    _forAll = false;
                    lock (Story) Story.Add($"  {job.State} {string.Join("; ", job.Problems.Select(p => $"{p.Kind} {Short(p.Path)}"))}");
                }
                _bench.Disk.Fault = null;
                Check();
                bool ended = _bench.Disk.IsCut || closes;
                if (ended)
                {
                    Cuts++;
                    if (!closes)
                    {
                        bool power = _random.Next(2) == 0;
                        if (power) _bench.Disk.LosePower();
                        Story.Add($"  {(power ? "the power goes away" : "the app ends")} here, and it starts again");
                        _bench.Restart();
                        Check();
                    }
                    foreach (var cut in _bench.Jobs.Interrupted.ToList())
                    {
                        int what = _random.Next(3);
                        Story.Add($"  {cut.Kind} was cut off: {(what == 0 ? "continue" : what == 1 ? "undo" : "forget")}");
                        var next = what == 0 ? cut.Continue() : what == 1 ? cut.Undo() : null;
                        if (what == 2) cut.Forget();
                        if (next == null) continue;
                        _bench.Run(next, Answer);
                        Story.Add($"  {next.State} {string.Join("; ", next.Problems.Select(p => $"{p.Kind} {Short(p.Path)}"))}");
                        Check();
                    }
                }
                _bench.Disk.CutAt = 0;
                if (!ended && job is { State: JobState.DoneWithProblems } && _random.Next(2) == 0)
                {
                    Story.Add("  again");
                    var again = job.Retry();
                    if (again != job) _bench.Run(again, Answer);
                    Check();
                }
                // What is left on a drive that was pulled out goes at the next start.
                if (job?.Problems.Any(p => p.Kind == ProblemKind.DriveGone) == true || _random.Next(12) == 0) { Story.Add("restart"); _bench.Restart(); }
                if (Tree().Keys.Any(IsOurs)) { _bench.Quiet(); _bench.Temp.NoLeftovers(); }
            }
        }

        private Job? Start(List<string> all)
        {
            var some = Enumerable.Range(0, 1 + _random.Next(3)).Select(_ => Pick(all)).Distinct().ToList();
            string to = _bench.Temp[Pick(Places)];
            string what = string.Join(", ", some.Select(Short));
            JobOptions? options = _random.Next(4) == 0 ? new JobOptions(Choice.KeepBoth) : null;
            var jobs = _bench.Jobs;
            switch (_random.Next(13))
            {
                case 0 or 1: Story.Add($"copy {what} to {Short(to)}"); return jobs.Copy(some, to, options);
                case 2 or 3 or 4: Story.Add($"move {what} to {Short(to)}"); return jobs.Move(some, to, options);
                case 5: Story.Add($"delete {what}"); return jobs.Delete(some);
                case 6: Story.Add($"delete for good {what}"); return jobs.Delete([some[0]], true);
                case 7: string name = Pick(Names); Story.Add($"rename {Short(some[0])} to {name}"); return jobs.Rename(some[0], name);
                case 8:
                    var mix = Names.OrderBy(_ => _random.Next()).ToList();
                    var many = all.Take(20).Select((p, i) => (p, mix[(i + 1) % mix.Count])).Where(_ => _random.Next(2) == 0).ToList();
                    if (many.Count == 0) return null;
                    Story.Add($"rename {string.Join(", ", many.Select(m => Short(m.p) + " to " + m.Item2))}");
                    return jobs.RenameMany(many);
                case 9 or 10: Story.Add($"undo {jobs.NextUndo}"); return jobs.Undo();
                case 11:
                    var items = new FreedesktopTrash(Disk.Real, _bench.Temp["_trash"], true).List().Where(_ => _random.Next(3) == 0).Take(3).ToList();
                    if (items.Count == 0) return null;
                    Story.Add($"put back {string.Join(", ", items.Select(t => Short(t.From)))}");
                    return jobs.Restore(items);
                default: Story.Add($"redo {jobs.NextRedo}"); return jobs.Redo();
            }
        }

        /// <summary>It may be made again in this moment.</summary>
        private static Info? Seen(string path)
        {
            for (int look = 1; ; look++) try { return Disk.Real.Look(path); } catch (DiskException) when (look < 100) { Thread.Sleep(5); }
        }

        private void Listen()
        {
            foreach (var problem in _bench.Jobs.All.SelectMany(j => j.Problems).Where(p => p.Kind == ProblemKind.MayBeTorn))
                if (Seen(problem.Path) is { } told && _toldFiles.Add(told.Id)) Told++;
        }

        private void Check()
        {
            var now = Everything().ToHashSet();
            foreach (string content in _must) if (!now.Contains(content)) throw new Exception($"\"{content.TrimEnd('.')}\" is lost");
            // What the person was told about is no surprise, also when it has another name since, and is torn only later.
            Listen();
            foreach (var (name, content) in Tree()) if (Seen(_bench.Temp[name]) is { } file && _toldFiles.Contains(file.Id)) _told.Add(content);
            now.ExceptWith(_told);
            foreach (string content in now) if (!_known.Contains(content)) throw new Exception($"Nobody wrote \"{content[..Math.Min(40, content.Length)].Replace('\0', '0')}\" ({content.Length}) in {string.Join(", ", Tree().Where(f => f.Value == content).Select(f => f.Key))}");
        }

        public void Dispose() => _bench.Dispose();
    }
}
