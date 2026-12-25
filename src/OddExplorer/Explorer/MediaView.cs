using System.Windows;
using Size = System.Windows.Size;
using System.Windows.Controls;
using System.Windows.Threading;
using OddExplorer.Services;
using OddExplorer.UI;

namespace OddExplorer.Explorer;

/// <summary>What plays a video or a sound on this system. Everything is called on the thread of the window, and every event comes there.</summary>
internal interface IPlayer
{
    UIElement View { get; }
    TimeSpan Length { get; }
    TimeSpan Position { get; set; }
    double Volume { set; }
    void Play();
    void Pause();
    void Close();

    /// <summary>The first picture is there. Its size, or nothing for a sound.</summary>
    event Action<Size>? Opened;
    event Action? Ended;
    event Action? Failed;
}

/// <summary>A video or sound that plays in the preview. A click on it, or K, stops it and goes on.</summary>
internal sealed partial class MediaView : Grid
{
    private readonly IPlayer _player;
    private readonly Slider _place = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true, Margin = new Thickness(8, 0, 8, 0), Focusable = false };
    private readonly TextBlock _time = new() { FontSize = Sizes.SmallText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Wpf.Ui.Controls.Button _play, _sound;
    private bool _plays, _moves;
    private static bool s_isQuiet;

    /// <summary>The height of the line with the buttons, which stands below the picture.</summary>
    public const double BarHeight = 48;

    /// <summary>Tests and pictures make no sound.</summary>
    public static bool StartsByItself { get; set; } = true;
    public event Action<Size>? Opened;
    public event Action? Failed;

    public MediaView(string path, bool isSound)
    {
        _player = Make(path, isSound);
        _play = SearchWindow.IconButton("\uE768", "Play or pause", PlayOrPause, "K");
        _sound = SearchWindow.IconButton("\uE767", "Sound", Mute, "M");
        _play.Focusable = _sound.Focusable = false;
        _time.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        System.Windows.Automation.AutomationProperties.SetName(_place, Words.T("Place"));
        LocalizationService.SetSkipContentLocalization(_time, true);
        var bar = new DockPanel { VerticalAlignment = VerticalAlignment.Bottom, Height = BarHeight, Margin = new Thickness(12, 0, 12, 0) };
        DockPanel.SetDock(_time, Dock.Right);
        DockPanel.SetDock(_sound, Dock.Right);
        foreach (UIElement part in (UIElement[])[_play, _sound, _time, _place])
            bar.Children.Add(part);
        var picture = new Border { Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 0, 0, BarHeight), Child = _player.View };
        picture.MouseLeftButtonUp += (_, _) => PlayOrPause();
        Children.Add(picture);
        Children.Add(bar);
        _player.Opened += size => { ShowTime(); Opened?.Invoke(size); };
        _player.Failed += () => Failed?.Invoke();
        _player.Ended += () => { _player.Position = TimeSpan.Zero; Play(false); };
        _timer.Tick += (_, _) => ShowTime();
        _place.ValueChanged += (_, e) =>
        {
            if (!_moves && _player.Length > TimeSpan.Zero)
                _player.Position = _player.Length * e.NewValue;
        };
        ShowSound();
        Play(StartsByItself);
    }

    internal TimeSpan Length => _player.Length;
    internal TimeSpan Position => _player.Position;

    public void PlayOrPause() => Play(!_plays);

    /// <summary>Five seconds on or back.</summary>
    public void Jump(int seconds)
    {
        if (_player.Length <= TimeSpan.Zero)
            return;
        _player.Position = TimeSpan.FromTicks(Math.Clamp((_player.Position + TimeSpan.FromSeconds(seconds)).Ticks, 0, _player.Length.Ticks));
        ShowTime();
    }

    /// <summary>Stays off for the next one too.</summary>
    public void Mute()
    {
        s_isQuiet = !s_isQuiet;
        ShowSound();
    }

    private void ShowSound()
    {
        _player.Volume = s_isQuiet || !StartsByItself ? 0 : 0.7;
        ((TextBlock)_sound.Content).Text = s_isQuiet ? "\uE74F" : "\uE767";
        string name = Words.T(s_isQuiet ? "Sound on" : "Sound off");
        _sound.ToolTip = name + "  (M)";
        System.Windows.Automation.AutomationProperties.SetName(_sound, name);
    }

    private void Play(bool plays)
    {
        _plays = plays;
        if (plays)
            _player.Play();
        else
            _player.Pause();
        ((TextBlock)_play.Content).Text = plays ? "\uE769" : "\uE768";
        _timer.IsEnabled = plays;
        ShowTime();
    }

    private void ShowTime()
    {
        var length = _player.Length;
        if (length <= TimeSpan.Zero)
            return;
        _moves = true;
        _place.Value = Math.Clamp(_player.Position / length, 0, 1);
        _moves = false;
        _time.Text = $"{Said(_player.Position)} / {Said(length)}";

        static string Said(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
    }

    public void Close()
    {
        _timer.Stop();
        _player.Close(); // the file can be deleted and moved again
    }
}
