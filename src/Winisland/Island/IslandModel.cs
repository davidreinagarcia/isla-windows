using System;

namespace Winisland.Island;

// State and sizes from Veylit's Models.swift (MIT, Veylit contributors).
internal enum IslandStyle { Notch, Glass, Floating }
internal enum IslandMode { Compact, Peek, Expanded }
internal enum IslandTab { Media, Clips, Shelf, Claude, Today, Focus, Devices, Undo, Desktops, Home, Weather, Notices, Tools }
internal enum CompactKind { Idle, Media, Activity }

internal readonly record struct IslandSize(double Width, double Height);

/// <summary>What the island is showing and how big that makes it. No drawing here.</summary>
internal sealed class IslandModel
{
    public const double BarHeight = 32;
    public const double CanvasWidth = 760, CanvasHeight = 480;
    public const double CardInset = 20;

    public IslandStyle Style { get; set; } = IslandStyle.Floating;
    public bool Expanded { get; set; }
    public bool Peeking { get; set; }
    public bool Pinned { get; set; }
    public bool Hovering { get; set; }
    public bool UserChoseTab { get; set; }
    public IslandTab Tab { get; set; } = IslandTab.Media;
    public bool MediaActive { get; set; }
    public bool MediaPlaying { get; set; }

    public IslandMode Mode => Expanded ? IslandMode.Expanded : Peeking ? IslandMode.Peek : IslandMode.Compact;
    /// Set when something outranks the music at rest.
    public bool ActivityShown { get; set; }
    public CompactKind Kind => ActivityShown ? CompactKind.Activity : MediaActive && MediaPlaying ? CompactKind.Media : CompactKind.Idle;
    public bool Floating => Style == IslandStyle.Floating;
    /// The two concave curves that join the island to the top edge.
    public double Flare => Floating ? 0 : 7;

    public static double Wing(CompactKind kind) => kind == CompactKind.Idle ? 0 : 36;
    public double RestHeight => Floating ? BarHeight - 6 : BarHeight;
    /// Room opened below the resting island for a pet to walk through.
    public double PetFloor { get; set; }
    public double ExpandedTop => Floating ? 44 : Math.Max(BarHeight, 36);
    /// Set by the open card when it needs something other than its usual height.
    public double? CardHeight { get; set; }
    public double ContentHeight => CardHeight ?? (Tab == IslandTab.Media ? MediaActive ? 138 : 72 : 100);

    /// The second row of tabs, in the spaces that have one.
    public double SubRow { get; set; }

    /// Straight-sided body, without the flares.
    public IslandSize Size => Mode switch
    {
        IslandMode.Compact => new(180 + Wing(Kind) * 2, RestHeight + PetFloor),
        IslandMode.Peek => new(372, (Floating ? 0 : BarHeight) + 60),
        _ => new(528, ExpandedTop + SubRow + Gaps.CardTop + ContentHeight + Gaps.L + 2)
    };

    public double CornerRadius => Mode switch
    {
        IslandMode.Compact => Floating ? RestHeight / 2 : Math.Min(12, BarHeight / 2),
        IslandMode.Peek => Floating ? 26 : 24,
        _ => 32
    };

    /// From the top of the screen to the top of the island.
    public double TopInset => !Floating ? 0 : Mode == IslandMode.Compact ? 3 : BarHeight + 6;
}

/// <summary>
/// Works out whether a pointer over the closed island means to open it. The very
/// top edge is somewhere you throw the pointer, so it opens fast; lower down,
/// where tabs and menus sit just behind, it has to stop first.
/// </summary>
internal struct HoverIntent
{
    private bool _tracking;
    private double _x, _y, _since;

    public bool Wants(double x, double y, double left, double right, double screenTop, bool peeking, double now)
    {
        if (x < left || x > right) { _tracking = false; return false; }
        if (!_tracking) { _tracking = true; _x = x; _y = y; _since = now; return false; }
        var thrown = y <= screenTop + 2;
        if (Math.Sqrt((x - _x) * (x - _x) + (y - _y) * (y - _y)) > (thrown ? 24 : 3)) { _x = x; _y = y; _since = now; return false; }
        return now - _since >= (thrown ? 0.1 : peeking ? 0.12 : 0.26);
    }
}
