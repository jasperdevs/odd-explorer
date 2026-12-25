using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

/// <summary>A video or sound that plays in the preview, with what Windows itself can play.</summary>
internal sealed class MediaView : Grid
{
    private readonly MediaElement _media = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, StretchDirection = StretchDirection.DownOnly };
    private readonly Slider _place = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true, Margin = new Thickness(8, 0, 8, 0) };
    private readonly TextBlock _time = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Wpf.Ui.Controls.Button _play;
    private bool _plays, _moves;

    public static bool CanPlay => true;

    /// <summary>Tests and pictures make no sound.</summary>
    public static bool StartsByItself { get; set; } = true;
    public event Action? Failed;

    public MediaView(string path, bool isSound)
    {
        _play = SearchWindow.IconButton("\uE768", "Play or pause", PlayOrPause);
        _time.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        System.Windows.Automation.AutomationProperties.SetName(_place, Words.T("Place"));
        var bar = new DockPanel { VerticalAlignment = VerticalAlignment.Bottom, Height = 48, Margin = new Thickness(12, 0, 12, 0) };
        DockPanel.SetDock(_time, Dock.Right);
        bar.Children.Add(_play);
        bar.Children.Add(_time);
        bar.Children.Add(_place);
        _media.Margin = new Thickness(0, 0, 0, 48);
        Children.Add(_media);
        Children.Add(bar);
        _media.MediaFailed += (_, _) => Failed?.Invoke();
        _media.MediaOpened += (_, _) => ShowTime();
        _media.MediaEnded += (_, _) => { _media.Position = TimeSpan.Zero; Play(false); };
        _timer.Tick += (_, _) => ShowTime();
        _place.ValueChanged += (_, e) =>
        {
            if (!_moves && _media.NaturalDuration is { HasTimeSpan: true } length)
                _media.Position = length.TimeSpan * e.NewValue;
        };
        _media.Source = new Uri(path);
        _media.Volume = 0.7;
        Play(StartsByItself);
    }

    public void PlayOrPause() => Play(!_plays);

    private void Play(bool plays)
    {
        _plays = plays;
        if (plays)
            _media.Play();
        else
            _media.Pause();
        ((TextBlock)_play.Content).Text = plays ? "\uE769" : "\uE768";
        _timer.IsEnabled = plays;
        ShowTime();
    }

    private void ShowTime()
    {
        if (_media.NaturalDuration is not { HasTimeSpan: true } length)
            return;
        _moves = true;
        _place.Value = length.TimeSpan > TimeSpan.Zero ? _media.Position / length.TimeSpan : 0;
        _moves = false;
        _time.Text = $"{Said(_media.Position)} / {Said(length.TimeSpan)}";

        static string Said(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
    }

    public void Close()
    {
        _timer.Stop();
        _media.Close(); // the file can be deleted and moved again
    }
}
