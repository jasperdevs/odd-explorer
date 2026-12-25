using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OddExplorer.Files;
using OddExplorer.Services;
using OddExplorer.Shell;
using OddExplorer.UI;
using OddSnap.UI;
using Button = Wpf.Ui.Controls.Button;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace OddExplorer.Explorer;

/// <summary>
/// What is being copied, moved and deleted: how far it is, how long it takes, and what did not work. It comes when
/// something takes longer than a moment, or when there is something to answer.
/// </summary>
internal sealed class JobsPanel : Border
{
    private readonly FileJobs _jobs;
    private readonly Arrivals? _arrivals;
    private readonly StackPanel _lines = new(), _coming = new();
    private readonly Dictionary<Guid, ArrivalLine> _comingShown = [];
    private readonly Dictionary<Guid, Line> _shown = [];
    private static readonly HashSet<Guid> _dismissed = []; // in every window
    private readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<Guid, long> _firstSeen = [];
    private readonly Dictionary<Guid, long> _shownAt = [];
    private readonly Dictionary<Guid, long> _failedAt = [];

    public JobsPanel(FileJobs jobs, Arrivals? arrivals = null)
    {
        (_jobs, _arrivals) = (jobs, arrivals);
        _lines.Children.Add(_coming);
        Width = 380;
        MaxHeight = 420;
        HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, 16, 12);
        Visibility = Visibility.Collapsed;
        // The shadow belongs to an empty box behind the text, which would get blurred with it otherwise.
        var back = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = Theme.IsDark ? 0.4 : 0.18 } };
        back.SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorQuarternaryBrush");
        back.SetResourceReference(BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Child = new Grid { Children = { back, new ScrollViewer { Content = _lines, Margin = new Thickness(16, 8, 16, 12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false } } };
        AutomationProperties.SetName(this, Words.T("What is being done"));
        // What went wrong before this window was opened, somebody has seen in the one before.
        _dismissed.UnionWith(jobs.All.Where(job => job.IsFinished && !job.IsReport).Select(job => job.Id));
        jobs.Changed += JobsChanged;
        if (arrivals is not null)
            arrivals.Changed += JobsChanged;
        _timer.Tick += (_, _) => Update();
        Update();
        jobs.Ready.ContinueWith(_ => Dispatcher.BeginInvoke(ShowInterrupted), TaskScheduler.Default);
    }

    private readonly StackPanel _interrupted = new();
    private int _interruptedShown;

    /// <summary>The computer went off in the middle of something. Nothing is lost, and someone decides what happens now.</summary>
    private void ShowInterrupted()
    {
        _interrupted.Children.Clear();
        var interrupted = _jobs.Interrupted;
        _interruptedShown = interrupted.Count;
        _interrupted.IsEnabled = !_isAnswering;
        foreach (var job in interrupted)
        {
            string to = job.ToFolder is { Length: > 0 } folder ? Location.Folder(folder).Title : "";
            var title = new TextBlock { Text = Words.T(job.Kind switch
            {
                JobKind.Move => "Moving to {0} was cut off",
                JobKind.Copy => "Copying to {0} was cut off",
                JobKind.Delete => "Deleting was cut off",
                JobKind.DeleteForever => "Deleting forever was cut off",
                JobKind.Rename => "Renaming was cut off",
                JobKind.Restore => "Putting files back was cut off",
                _ => "Something was cut off"
            }, to), FontSize = Sizes.Text, TextWrapping = TextWrapping.Wrap };
            var about = new TextBlock { Text = Words.T(job.HasFinal || job.Kind == JobKind.DeleteForever ? "OddExplorer was closed in the middle, {0}. Some of it may be gone for good, the rest is still there." : "OddExplorer was closed in the middle, {0}. All files are still there.", Words.FullDate(job.StartedUtc)), FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            about.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _interrupted.Children.Add(title);
            _interrupted.Children.Add(about);
            // What was deleted forever does not come back.
            var undo = WindowParts.Answer("Undo it", () => Answer(() => job.Undo()));
            undo.Visibility = job.Kind == JobKind.DeleteForever ? Visibility.Collapsed : Visibility.Visible;
            _interrupted.Children.Add(WindowParts.Row(8, WindowParts.Answer(job.Kind == JobKind.DeleteForever ? "Delete the rest" : "Go on", () => Answer(() => job.Continue()), does: true), undo, WindowParts.Answer("Leave it", () => Answer(job.Forget))));
        }

        if (_interrupted.Parent is null)
            _lines.Children.Insert(0, _interrupted);
        Update();
    }

    private bool _isAnswering;

    /// <summary>Beside the window: it is written to the disk before anything happens.</summary>
    private async void Answer(Action answer)
    {
        if (_isAnswering)
            return;
        _isAnswering = true;
        _interrupted.IsEnabled = false;
        try
        {
            await Task.Run(answer);
        }
        catch (InvalidOperationException)
        {
            // another window or a command was first, and it is not in the list any more
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // it stays in the list and can be answered again
        }

        _isAnswering = false;
        ShowInterrupted();
    }

    /// <summary>A question was asked. The window shows it, one after the other.</summary>
    public event Action<Job, Question>? Asked;
    public bool IsBusy => _jobs.All.Any(IsRunning) || _arrivals?.All.Any(arrival => !arrival.IsFinished) == true;

    public void Close()
    {
        _jobs.Changed -= JobsChanged;
        if (_arrivals is not null)
            _arrivals.Changed -= JobsChanged;
        _timer.Stop();
    }

    private void JobsChanged() => Dispatcher.BeginInvoke(() =>
    {
        // It can have been answered in another window.
        if (_interrupted.Parent is not null && _interruptedShown != _jobs.Interrupted.Count)
            ShowInterrupted();
        else
            Update();
    });
    private static bool IsRunning(Job job) => !job.IsFinished;

    internal void Update()
    {
        long now = Environment.TickCount64;
        var visible = new List<Job>();
        bool any = false;
        foreach (var job in _jobs.All)
        {
            _firstSeen.TryAdd(job.Id, now);
            bool isRunning = IsRunning(job);
            any |= isRunning;
            // What is done in a moment needs no window that flashes up.
            bool isLong = isRunning && now - _firstSeen[job.Id] > 500 || _shown.ContainsKey(job.Id) && isRunning;
            // And what is shown stays long enough to be read.
            bool stays = job.State == JobState.Done && _shownAt.TryGetValue(job.Id, out long since) && now - since < 1200;
            any |= stays;
            bool hasProblems = job.State == JobState.DoneWithProblems && job.Problems.Any(problem => !problem.IsNote);
            // One thing is read quickly, and the line below the files has said it too.
            if (hasProblems && job.Items <= 1 && !job.IsReport)
            {
                if (!_failedAt.TryGetValue(job.Id, out long failed))
                    _failedAt[job.Id] = failed = now;
                hasProblems = now - failed < 15_000;
                any |= hasProblems;
            }

            if (!_dismissed.Contains(job.Id) && (isLong || stays || hasProblems || job.State == JobState.NeedsAnswer))
                visible.Add(job);
            if (job is { State: JobState.NeedsAnswer, Question: { } question })
                Asked?.Invoke(job, question);
        }

        foreach (var gone in _shown.Keys.Where(id => visible.All(job => job.Id != id)).ToList())
        {
            _lines.Children.Remove(_shown[gone]);
            _shown.Remove(gone);
        }

        foreach (var job in visible)
        {
            if (!_shown.TryGetValue(job.Id, out var line))
            {
                _shown[job.Id] = line = new Line(job, () => Dismiss(job));
                _lines.Children.Add(line);
                _shownAt[job.Id] = now;
            }

            line.Update();
        }

        any |= UpdateComing(now);
        Visibility = visible.Count > 0 || _comingShown.Count > 0 || _interrupted.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (any && !_timer.IsEnabled)
            _timer.Start();
        else if (!any)
            _timer.Stop();
    }

    private void Dismiss(Job job)
    {
        _dismissed.Add(job.Id);
        if (job.IsFinished)
            _arrivals?.Release(job);
        // What was found at the start would be said again at the next one.
        if (job.IsReport)
            job.Forget();
        Update();
    }

    /// <summary>What another program still gives. When it is there, its copy to the right place is a job like the others.</summary>
    /// <returns>Whether some of it is still coming.</returns>
    private bool UpdateComing(long now)
    {
        bool any = false;
        var visible = new List<Arrival>();
        foreach (var arrival in _arrivals?.All ?? [])
        {
            _firstSeen.TryAdd(arrival.Id, now);
            bool isRunning = arrival is { IsFinished: false, IsCanceled: false };
            any |= isRunning;
            if (!_dismissed.Contains(arrival.Id) && (isRunning && now - _firstSeen[arrival.Id] > 500 || arrival is { IsFinished: true, IsCanceled: false } && (arrival.Trouble is not null || arrival.Folder.Problems.Count > 0)))
                visible.Add(arrival);
        }

        foreach (var gone in _comingShown.Keys.Where(id => visible.All(arrival => arrival.Id != id)).ToList())
        {
            _coming.Children.Remove(_comingShown[gone]);
            _comingShown.Remove(gone);
        }

        foreach (var arrival in visible)
        {
            if (!_comingShown.TryGetValue(arrival.Id, out var line))
            {
                _comingShown[arrival.Id] = line = new ArrivalLine(arrival, () => { _dismissed.Add(arrival.Id); _arrivals!.Forget(arrival); Update(); });
                _coming.Children.Add(line);
            }

            line.Update();
        }

        return any;
    }

    /// <summary>Why something that another program gave did not arrive, and what helps.</summary>
    internal static string Why(LooseTrouble trouble) => Words.T(trouble switch
    {
        LooseTrouble.NoRoom => "There is no room left",
        LooseTrouble.NotWritten => "It could not be written there",
        LooseTrouble.Loses => "This picture can't be turned without losing something of it. It is as it was.",
        LooseTrouble.Locked => "The phone is locked. Unlock it and allow access, then copy it again.",
        LooseTrouble.Away => "The phone was pulled out. Connect it and copy it again.",
        LooseTrouble.NoAnswer => "The phone did not answer. Unlock it, or pull the cable out and put it in again.",
        LooseTrouble.Shorter => "It is here, but smaller than it was said to be. Open it to see whether something is missing.",
        _ => "It stopped in the middle. Nothing of it was kept. Try it again there."
    });

    public static string Doing(Job job)
    {
        long count = Math.Max(1, job.Items);
        string to = job.ToFolder is { Length: > 0 } folder ? Location.Folder(folder).Title : "";
        return job.Kind switch
        {
            JobKind.Copy => Words.T(count == 1 ? "Copying to {1}" : "Copying {0} files to {1}", Words.Number(count), to),
            JobKind.Move => Words.T(count == 1 ? "Moving to {1}" : "Moving {0} files to {1}", Words.Number(count), to),
            JobKind.Delete or JobKind.DeleteForever => Words.T(count == 1 ? "Deleting" : "Deleting {0} files", Words.Number(count)),
            JobKind.Rename => Words.T(count == 1 ? "Renaming" : "Renaming {0} files", Words.Number(count)),
            JobKind.Undo => Words.T("Undoing"),
            JobKind.Redo => Words.T("Doing it again"),
            JobKind.Restore => Words.T(count == 1 ? "Putting it back" : "Putting {0} files back", Words.Number(count)),
            JobKind.Compress => Words.T("Making a ZIP file"),
            JobKind.AddToZip => Words.T("Adding to a ZIP file"),
            JobKind.Extract => Words.T("Extracting"),
            _ => Words.T("Making it")
        };
    }

    /// <summary>What a step was, in the words for "Undo ..." and "Undone: ...".</summary>
    public static string About(UndoStep step)
    {
        string things = step.Count == 1 ? step.FirstName : Words.Things(step.Count, step.Folders);
        string what = step.Kind switch
        {
            JobKind.Copy => Words.T("copying {0}", things),
            JobKind.Move => Words.T("moving {0}", things),
            JobKind.Delete or JobKind.DeleteForever => Words.T("deleting {0}", things),
            JobKind.Rename => Words.T("renaming {0}", things),
            JobKind.Restore => Words.T("putting {0} back", things),
            JobKind.Extract => Words.T("extracting {0}", step.FirstName),
            JobKind.Compress => Words.T("making a ZIP file"),
            JobKind.AddToZip => Words.T("adding to a ZIP file"),
            _ => Words.T("making {0}", step.FirstName)
        };
        return step is { Kind: JobKind.Copy or JobKind.Move, Folder: { } folder } ? Words.T("{0} to {1}", what, Location.Folder(folder).Title) : what;
    }

    public static string Done(Job job)
    {
        if (!job.HasChanged && job is { IsFinished: true, Kind: not (JobKind.Undo or JobKind.Redo), Results.Count: 0 })
            return Words.T("Nothing was changed");
        // The job counts as its step for Undo does: what was chosen and is really done.
        long count = Math.Max(1, job.DoneCount > 0 ? job.DoneCount : job.Results.Count > 0 ? job.Results.Count : job.ItemsDone);
        string things = Words.Things(count, job.DoneFolders);
        string to = job.ToFolder is { Length: > 0 } folder ? Location.Folder(folder).Title : "";
        string one = job.Results.Count > 0 ? Path.GetFileName(job.Results[0]) : "";
        return job.Kind switch
        {
            JobKind.Copy => count == 1 ? Words.T("Copied {0} to {1}", one, to) : Words.T("Copied {0} to {1}", things, to),
            JobKind.Move => count == 1 ? Words.T("Moved {0} to {1}", one, to) : Words.T("Moved {0} to {1}", things, to),
            JobKind.Delete => count == 1 ? Words.T("Deleted") : Words.T("Deleted {0}", things),
            JobKind.DeleteForever => Words.T("Deleted forever"),
            JobKind.Rename => count == 1 ? Words.T("Renamed to {0}", one) : Words.T("Renamed {0}", things),
            JobKind.Undo => Words.T(IsWhole(job) ? "Undone: {0}" : "Undone in part: {0}", job.TakenBack is { } undone ? About(undone) : "").TrimEnd(':', ' '),
            JobKind.Redo => Words.T(IsWhole(job) ? "Done again: {0}" : "Done again in part: {0}", job.TakenBack is { } again ? About(again) : "").TrimEnd(':', ' '),
            JobKind.Restore => count == 1 ? Words.T("Put {0} back", one) : Words.T("Put {0} back", things),
            JobKind.Compress => Words.T("Made {0}", one),
            JobKind.AddToZip => Words.T("Added to {0}", one),
            JobKind.Extract => count == 1 ? Words.T("Extracted {0}", one) : Words.T("Extracted {0} files", Words.Number(count)),
            _ => ""
        };
    }

    private static bool IsWhole(Job job) => job.Problems.All(problem => problem.IsNote);

    /// <summary>Why something did not work, and what helps.</summary>
    public static string Why(Problem problem) => problem.Kind switch
    {
        ProblemKind.Locked => problem.LockedBy is { Length: > 0 } app ? Words.T("{0} has it open", app) : Words.T("Another app has it open"),
        ProblemKind.NoAccess => Words.T("You may not change it"),
        ProblemKind.NoSpace => Words.T("There is no room left"),
        ProblemKind.TooLong => Words.T("The name and its folders are too long there"),
        ProblemKind.Gone => Words.T("It is not there anymore"),
        ProblemKind.Exists => Words.T("The name is taken there"),
        ProblemKind.ReadError => Words.T("It could not be read. The drive may be damaged."),
        ProblemKind.WriteError => Words.T("It could not be written. The drive may be damaged or write-protected."),
        ProblemKind.CheckFailed => Words.T("The copy was not the same as the original, so it was removed. The original is still there."),
        ProblemKind.MayBeTorn => Words.T("This copy may not be complete, or may have errors. It was left as it is, so please look at it."),
        ProblemKind.CopyNotSafe => Words.T("Not deleted: its copy isn't safely on the disk yet. Try again in a moment."),
        ProblemKind.DriveGone => Words.T("The drive or the network went away. The originals are still there."),
        ProblemKind.NameNotAllowed => Words.T("That drive does not take this name"),
        ProblemKind.TooLargeForDrive => Words.T("That drive takes no files over 4 GB"),
        ProblemKind.Changed => Words.T("It was changed meanwhile"),
        ProblemKind.IntoItself => Words.T("A folder can't go into itself"),
        ProblemKind.KindDiffers => Words.T("There is a folder where a file should go, or the other way round"),
        ProblemKind.CannotTrash => Words.T(Words.OnWindows ? "This drive has no Recycle Bin" : "This drive has no Trash"),
        ProblemKind.NeedsRights => Words.T("The system wants more rights for this"),
        ProblemKind.LostParts => Words.T("It was copied, but that drive can't keep everything that belongs to it"),
        ProblemKind.Special => Words.T("It is not a normal file"),
        ProblemKind.NotInTrash => Words.T(Words.OnWindows ? "It is not in the Recycle Bin anymore" : "It is not in the Trash anymore"),
        ProblemKind.PlaceUnknown => Words.T("Nobody knows where it was"),
        ProblemKind.OnlineOnly => Words.T("It is only online"),
        ProblemKind.Damaged => Words.T("The ZIP file is damaged"),
        ProblemKind.NeedsPassword => Words.T("It needs a password, and OddExplorer can't open those"),
        _ => problem.Detail is { Length: > 0 } detail ? detail : Words.T("It did not work")
    };

    private sealed class ArrivalLine : StackPanel
    {
        private readonly Arrival _arrival;
        private readonly TextBlock _title = new() { FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _facts = new() { FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
        private readonly ProgressBar _bar = new() { Height = 4, Maximum = 1, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _cancel;
        private bool _isDone;

        public ArrivalLine(Arrival arrival, Action dismiss)
        {
            _arrival = arrival;
            Margin = new Thickness(0, 6, 0, 6);
            _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _facts.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            LocalizationService.SetSkipContentLocalization(this, true);
            _cancel = SearchWindow.IconButton(Icons.Close, "Cancel", () => { if (arrival.IsFinished) dismiss(); else arrival.Cancel(); });
            DockPanel.SetDock(_cancel, Dock.Right);
            Children.Add(new DockPanel { Children = { _cancel, _title } });
            Children.Add(_bar);
            Children.Add(_facts);
            AutomationProperties.SetName(_bar, Words.T("Progress"));
        }

        public void Update()
        {
            if (_isDone)
                return;
            var folder = _arrival.Folder;
            if (_arrival.IsFinished)
            {
                _isDone = true;
                _bar.Visibility = _facts.Visibility = Visibility.Collapsed;
                AutomationProperties.SetName(_cancel, Words.T("Close"));
                ShowProblems();
                return;
            }

            string to = Location.Folder(_arrival.ToFolder).Title;
            _title.Text = _arrival.Doing ?? Words.T(folder.Items <= 1 ? "Getting it for {1}" : "Getting {0} files for {1}", Words.Number(folder.Items), to);
            _bar.IsIndeterminate = folder.Bytes <= 0 && folder.Items <= 1;
            _bar.Value = folder.Bytes > 0 ? Math.Min(1, (double)folder.BytesDone / folder.Bytes) : folder.Items > 0 ? (double)folder.ItemsDone / folder.Items : 0;
            _facts.Text = folder.Bytes > 0 ? Words.T("{0} of {1}", Words.Size(folder.BytesDone), Words.Size(folder.Bytes)) : folder.BytesDone > 0 ? Words.Size(folder.BytesDone) : _arrival.Doing is null ? Words.T("Waiting for the other app") : "";
        }

        private void ShowProblems()
        {
            var problems = _arrival.Folder.Problems;
            int lost = problems.Count(problem => problem.Why != LooseTrouble.Shorter);
            _title.Text = _arrival.Trouble is not null ? Words.T("It did not work") : lost > 0 ? Words.Count(lost, "One file did not work", "{0} files did not work") : Words.Count(problems.Count, "Look at this file", "Look at these {0} files");
            if (_arrival.Trouble is { } trouble)
                Say("", trouble);
            foreach (var problem in problems.Take(20))
                Say(problem.Name, Why(problem.Why));
            if (problems.Count > 20)
                Say("", Words.T("and {0} more", Words.Number(problems.Count - 20)));

            void Say(string name, string why)
            {
                if (name.Length > 0)
                    Add(new TextBlock { Text = name, FontSize = Sizes.SmallText, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 0) }, "TextFillColorPrimaryBrush");
                Add(new TextBlock { Text = why, FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap }, "TextFillColorSecondaryBrush");
            }

            void Add(TextBlock text, string color)
            {
                text.SetResourceReference(TextBlock.ForegroundProperty, color);
                Children.Add(text);
            }
        }
    }

    private sealed class Line : StackPanel
    {
        private readonly Job _job;
        private readonly TextBlock _title = new() { FontSize = Sizes.Text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _facts = new() { FontSize = Sizes.SmallText, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0), MinHeight = 34 };
        private readonly ProgressBar _bar = new() { Height = 4, Maximum = 1, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _pause, _cancel;
        private readonly StackPanel _problems = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        private int _problemsShown = -1;

        public Line(Job job, Action dismiss)
        {
            _job = job;
            Margin = new Thickness(0, 6, 0, 6);
            _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _facts.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            LocalizationService.SetSkipContentLocalization(this, true);
            _pause = SearchWindow.IconButton("\uE769", "Pause", () => { if (job.State == JobState.Paused) job.Resume(); else job.Pause(); Update(); });
            _cancel = SearchWindow.IconButton(Icons.Close, "Cancel", () => { if (IsRunning(job)) job.Cancel(); else dismiss(); Update(); });
            var buttons = WindowParts.Row(0, _pause, _cancel);
            DockPanel.SetDock(buttons, Dock.Right);
            Children.Add(new DockPanel { Children = { buttons, _title } });
            Children.Add(_bar);
            Children.Add(_facts);
            Children.Add(_problems);
            AutomationProperties.SetName(_bar, Words.T("Progress"));
        }

        public void Update()
        {
            bool isRunning = IsRunning(_job);
            _cancel.IsEnabled = !_job.IsStopping;
            int wrong = _job.Problems.Count(problem => !problem.IsNote);
            if (!isRunning && wrong == 0)
            {
                _title.Text = Done(_job) is { Length: > 0 } done ? done : Words.T("Done");
                (_bar.IsIndeterminate, _bar.Value) = (false, 1);
                _facts.Text = "";
                _pause.Visibility = Visibility.Collapsed;
                return;
            }

            _title.Text = isRunning ? Doing(_job) : _job.IsReport ? Words.T("The power went away while files were copied") : Words.Count(wrong, "This did not work", "{0} did not work");
            _bar.Visibility = _facts.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
            _pause.Visibility = _job is { IsStopping: false, State: JobState.Running or JobState.Paused or JobState.Finishing } ? Visibility.Visible : Visibility.Collapsed;
            string pause = Words.T(_job.State == JobState.Paused ? "Go on" : "Pause");
            ((TextBlock)_pause.Content).Text = _job.State == JobState.Paused ? "\uE768" : "\uE769";
            _pause.ToolTip = pause;
            AutomationProperties.SetName(_pause, pause);
            AutomationProperties.SetName(_cancel, Words.T(isRunning ? "Cancel" : "Close"));
            _bar.IsIndeterminate = _job.IsStopping || _job.State is JobState.Counting or JobState.Waiting or JobState.Securing;
            _bar.Value = _job.Bytes > 0 ? (double)_job.BytesDone / _job.Bytes : _job.Items > 0 ? (double)_job.ItemsDone / _job.Items : 0;
            _facts.Text = _job.State switch
            {
                // What is in hand is brought to an end or taken back first.
                _ when _job.IsStopping => Words.T("Stopping"),
                JobState.Waiting => Words.T("Waiting for the others"),
                JobState.Counting => Words.T("Counting"),
                JobState.Paused => Words.T("Paused"),
                JobState.NeedsAnswer => Words.T("Waiting for your answer"),
                JobState.Finishing => Words.T("Finishing"),
                JobState.Securing => Words.T("Making sure the copy is safe"),
                JobState.Checking => Words.T("Checking that the copy is right"),
                // Two lines from the beginning, so that nothing is cut off and nothing jumps when the time is known.
                _ => (_job.Bytes > 0 ? Words.T("{0} of {1}", Words.Size(_job.BytesDone), Words.Size(_job.Bytes)) : Words.T("{0} of {1}", Words.Number(_job.ItemsDone), Words.Number(_job.Items))) + "\n" + string.Join("   ", new[]
                {
                    _job.BytesPerSecond > 1 ? Words.T("{0} per second", Words.Size((long)_job.BytesPerSecond)) : "",
                    _job.Left is { } left ? Words.HowLong(left) : ""
                }.Where(part => part.Length > 0))
            };
            if (!isRunning)
                ShowProblems();
        }

        private void ShowProblems()
        {
            if (_problemsShown == _job.Problems.Count)
                return;
            _problemsShown = _job.Problems.Count;
            _problems.Children.Clear();
            _problems.Visibility = Visibility.Visible;
            foreach (var problem in _job.Problems.Where(problem => !problem.IsNote).Take(20))
            {
                var name = new TextBlock { Text = Path.GetFileName(problem.Path), FontSize = Sizes.SmallText, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = problem.Path };
                var why = new TextBlock { Text = Why(problem), FontSize = Sizes.SmallText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
                name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
                why.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                _problems.Children.Add(name);
                _problems.Children.Add(why);
            }

            int more = _job.Problems.Count(problem => !problem.IsNote) - 20;
            if (more > 0)
            {
                var rest = new TextBlock { Text = Words.T("and {0} more", Words.Number(more)), FontSize = Sizes.SmallText, Margin = new Thickness(0, 0, 0, 8) };
                rest.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                _problems.Children.Add(rest);
            }

            if (_job.IsReport || _job.Problems.All(problem => problem.IsNote || problem.Kind is ProblemKind.IntoItself or ProblemKind.NameNotAllowed or ProblemKind.TooLargeForDrive or ProblemKind.PlaceUnknown or ProblemKind.NotInTrash or ProblemKind.Damaged or ProblemKind.NeedsPassword))
                return; // it would only fail again
            var again = WindowParts.Answer("Try these again", () => { _job.Retry(); _cancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); });
            again.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            _problems.Children.Add(again);
        }
    }
}
