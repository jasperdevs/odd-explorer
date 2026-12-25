namespace OddSnap.Models;

/// <summary>Where the small windows that tell something appear. The shared code that places them asks for it.</summary>
public enum ToastPosition
{
    Right,
    Left,
    TopLeft,
    TopRight
}

/// <summary>
/// What someone chose in OddExplorer. It has the name and the place that OddSnap's settings have, because the shared
/// windows read their part of it (scale, language, news) from there.
/// </summary>
public sealed partial class AppSettings
{
    public const double DefaultUiScale = 1.0;
    public const double MinUiScale = 0.8;
    public const double MaxUiScale = 1.4;

    public static double NormalizeUiScale(double scale)
        => Math.Clamp(double.IsFinite(scale) ? scale : DefaultUiScale, MinUiScale, MaxUiScale);

    public double UiScale { get; set; } = DefaultUiScale;
    public string InterfaceLanguage { get; set; } = "auto";
    public bool DisableAnimations { get; set; }
    public bool ShowNewsAfterUpdate { get; set; } = true;
    public string? LastNewsSeen { get; set; }
    public bool WriteDiagnosticLogs { get; set; }
}
