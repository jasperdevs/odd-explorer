using System.Diagnostics;

namespace OddExplorer.Engine.Tests;

/// <summary>
/// The main job, a search after every key, must not get slow unnoticed. The limits leave a lot of room for slow and
/// busy machines (the measured times are in docs-internal/SPEED.md and are many times lower), so this only
/// fails when something got really slow. It runs when no other test does: the others take every processor, and on a
/// small shared machine that alone made a key press slower than the limit.
/// </summary>
[Collection(RunsAlone.Name)]
public class SpeedTests
{
    private static readonly string[] s_words =
        ["report", "invoice", "holiday", "photo", "budget", "notes", "draft", "final", "backup", "music", "meeting", "summary", "tax", "plan", "letter", "scan"];

    private static readonly string[] s_endings = ["pdf", "docx", "jpg", "png", "txt", "xlsx", "mp3", "zip"];

    private static FakeIndex Made(int count)
    {
        var ix = new FakeIndex();
        var random = new Random(7);
        NameIndex names = ix.Index;
        var folders = new List<int> { ix.Add("top/") };
        for (int i = 0; i < count; i++)
        {
            int parent = folders[random.Next(folders.Count)];
            if (i % 13 == 0)
            {
                folders.Add(names.Add(parent, $"{s_words[random.Next(s_words.Length)]}-{i}", 0, 0, (ushort)(F.Folder | F.Listed)));
                continue;
            }
            string name = $"{s_words[random.Next(s_words.Length)]} {s_words[random.Next(s_words.Length)]} {i}.{s_endings[random.Next(s_endings.Length)]}";
            names.Add(parent, name, random.Next(1_000_000), 0, 0);
        }
        return ix;
    }

    [Fact]
    public void A_key_press_among_200_000_names_stays_fast()
    {
        const int Count = 200_000;
        FakeIndex ix = Made(Count);
        Assert.True(ix.Index.Live >= Count);
        string[] typed = ["report", "holiday photo", "budget 2", "invoice", "final draft", "meeting"];
        var options = new SearchOptions { Count = 50 };

        // Three measured passes, and the best one counts: another program that takes the processor for a moment is not our slowness.
        double bestMedian = double.MaxValue, best95 = double.MaxValue;
        for (int pass = 0; pass < 4; pass++)
        {
            var times = new List<double>();
            foreach (string text in typed)
            {
                for (int length = 1; length <= text.Length; length++)
                {
                    long start = Stopwatch.GetTimestamp();
                    SearchResults results = ix.Run(text[..length], options);
                    times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    Assert.True(results.Total > 0, text[..length]);
                }
            }
            if (pass == 0) continue; // the first pass compiles the code
            times.Sort();
            bestMedian = Math.Min(bestMedian, times[times.Count / 2]);
            best95 = Math.Min(best95, times[(int)(times.Count * 0.95)]);
        }
        Assert.True(bestMedian < 30, $"A key press took {bestMedian:0.0} ms in the middle. It should stay far under 30 ms.");
        Assert.True(best95 < 200, $"The slow key presses took {best95:0.0} ms. They should stay far under 200 ms.");
    }
}

/// <summary>For tests that measure time: they run one after the other, when the tests that run side by side are done.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RunsAlone
{
    public const string Name = "alone, because time is measured";
}
