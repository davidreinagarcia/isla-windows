using System;
using System.Windows;
using System.Windows.Media;

namespace Winisland.Island;

// Values from Veylit's Design.swift and Models.swift (MIT, Veylit contributors).
internal static class Motion
{
    /// The island growing into a card, with a slight overshoot.
    public static readonly SpringSpec Grow = new(0.36, 0.8);
    /// Settling back, without overshoot.
    public static readonly SpringSpec Shrink = new(0.3, 0.94);
    /// Size changes while compact.
    public static readonly SpringSpec Morph = new(0.32, 0.86);
    /// Tabs, toggles and hover.
    public static readonly SpringSpec Snappy = new(0.22, 0.86);
    public static readonly SpringSpec Smooth = new(0.28, 1);
    public static readonly SpringSpec Materialize = new(0.28, 0.92);
    public const double DissolveSeconds = 0.09;
    public const double ReducedSeconds = 0.18;
    internal static bool ForceReduced { get; set; }
    public static bool Reduced => ForceReduced || !SystemParameters.ClientAreaAnimation;
}

internal static class Ink
{
    public static readonly Color FocusColor = Color.FromRgb(92, 219, 158);
    public static readonly Color AlarmColor = Color.FromRgb(255, 158, 61);
    public static readonly Brush Primary = White(1), Secondary = White(0.68), Tertiary = White(0.5), Quaternary = White(0.3);
    public static readonly Brush Fill = White(0.08), FillHover = White(0.13), FillPressed = White(0.2);
    public static readonly Brush Hairline = White(0.08), Well = White(0.07), Selected = White(0.17), Rail = White(0.18);
    public static readonly Brush Focus = Solid(FocusColor), Alarm = Solid(AlarmColor), Red = Solid(Color.FromRgb(255, 69, 58));
    public static Color WhiteColor(double opacity) => Color.FromArgb((byte)Math.Round(opacity * 255), 255, 255, 255);
    public static SolidColorBrush White(double opacity) => Solid(WhiteColor(opacity));
    public static SolidColorBrush Solid(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
}

internal static class Gaps
{
    public const double XS = 4, S = 8, M = 12, L = 16, XL = 20, CardTop = 10;
}

internal static class Fonts
{
    public static readonly FontFamily Ui = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Inter");
    public static readonly FontFamily Symbols = new("Segoe UI Symbol");
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
}
