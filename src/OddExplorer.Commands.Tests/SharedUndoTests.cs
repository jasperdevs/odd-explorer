using OddExplorer.Files;

namespace OddExplorer.Commands.Tests;

/// <summary>The window is open and has its own queue, and a command does something in the same diary.</summary>
public sealed class SharedUndoTests
{
    [Fact]
    public async Task What_a_command_did_can_be_undone_in_the_open_window()
    {
        using var room = new Room();
        room.File("a.txt");
        await using var window = room.Home.Jobs();
        await window.Ready;
        await room.Do("rename", room["a.txt"], "b.txt");

        window.LookNow();
        Assert.Equal("a.txt", window.NextUndo?.FirstName);
        await window.Undo()!.Completion;
        Assert.Equal(["a.txt"], room.Names());
    }

    [Fact]
    public async Task What_a_command_undid_is_not_offered_in_the_window_again()
    {
        using var room = new Room();
        room.File("a.txt");
        await using var window = room.Home.Jobs();
        await window.Rename(room["a.txt"], "b.txt").Completion;
        await room.Do("undo");
        Assert.Equal(["a.txt"], room.Names());

        window.LookNow();
        Assert.Null(window.NextUndo);
        Assert.NotNull(window.NextRedo);
    }

    [Fact]
    public async Task Undo_in_both_at_once_takes_each_step_only_once()
    {
        using var room = new Room();
        room.File("a.txt");
        await using var window = room.Home.Jobs();
        await window.Rename(room["a.txt"], "b.txt").Completion;
        await window.Rename(room["b.txt"], "c.txt").Completion;
        await using var command = room.Home.Jobs();
        await command.Ready;

        // Each means the step that it showed. Both showed the last one, so one of them has it. The other does nothing and says so, and never takes the one below unasked,
        // or it has seen in time what is the last one now.
        var jobs = new[] { window.Undo()!, command.Undo()! };
        foreach (var job in jobs)
            await job.Completion;
        Assert.All(jobs, job => Assert.Empty(job.Problems));
        int done = jobs.Count(job => !job.FoundNothing);
        Assert.InRange(done, 1, 2);
        Assert.Equal(done, jobs.Where(job => job.TakenBack is not null).Select(job => job.TakenBack!.FirstName).Distinct().Count());
        Assert.Equal([done == 2 ? "a.txt" : "b.txt"], room.Names());

        // What is left can be undone in either, once.
        window.LookNow();
        if (done == 1)
            await window.Undo()!.Completion;
        Assert.Equal(["a.txt"], room.Names());
        command.LookNow();
        Assert.Null(command.NextUndo);
        Assert.Null(window.NextUndo);
    }

    /// <summary>A command is asked for one step, whatever is the last one by then: when the window is faster it takes the next one.</summary>
    [Fact]
    public async Task A_command_that_comes_second_takes_the_step_that_is_the_last_one_then()
    {
        using var room = new Room();
        room.File("a.txt");
        await using var window = room.Home.Jobs();
        await window.Rename(room["a.txt"], "b.txt").Completion;
        await window.Rename(room["b.txt"], "c.txt").Completion;

        var undo = window.Undo()!;
        await room.Do("undo");
        await undo.Completion;
        Assert.Empty(undo.Problems);
        Assert.Equal([undo.FoundNothing ? "b.txt" : "a.txt"], room.Names());
    }

    [Fact]
    public async Task Something_new_in_the_window_ends_what_the_command_could_do_again()
    {
        using var room = new Room();
        room.File("a.txt");
        await using var window = room.Home.Jobs();
        await window.Ready;
        await room.Do("rename", room["a.txt"], "b.txt");
        await room.Do("undo");
        await window.NewFile(room.Files, "new.txt").Completion;

        Assert.Equal(1, (await room.Run("redo")).Code);
        Assert.Equal(["a.txt", "new.txt"], room.Names());
    }

    [Fact]
    public async Task A_running_job_of_the_window_is_not_taken_for_one_that_was_cut_off()
    {
        using var room = new Room();
        room.File("a.txt");
        room.File("Out/a.txt", "there already");
        await using var window = room.Home.Jobs();
        var job = window.Copy([room["a.txt"]], room["Out"]); // it waits for an answer now
        while (job.Question is null)
            await Task.Delay(5);

        Assert.Contains("Nothing was cut off", (await room.Do("unfinished")).Error);
        job.Question.Answer(Choice.Skip);
        await job.Completion;
    }
}
