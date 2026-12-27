using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Winisland.Island;

/// <summary>A card that knows its height and sleeps while nobody can see it.</summary>
internal interface IIslandCard
{
    /// Null for the usual height of its tab.
    double? PreferredHeight { get; }
    event Action? LayoutChanged;
    void SetVisible(bool visible);
}

/// <summary>Something going on that the resting island shows at its two ends.</summary>
internal sealed record Activity(string Id, int Priority, IslandTab Tab, string Glyph, Color Tint)
{
    /// Music counts as 50: anything above it takes its place while closed.
    public const int Music = 50;
    public string Text { get; init; } = "";
    public double? Progress { get; init; }
    /// A short line that fills, for volume and brightness.
    public double? Level { get; init; }
    /// Draws the glyph's place as a ring this full.
    public double? Ring { get; init; }
    /// Words between the two ends.
    public string Center { get; init; } = "";
    /// Shows the moving bars, tinted.
    public bool Busy { get; init; }
    public ImageSource? Picture { get; init; }
    public Func<IDataObject?>? Drag { get; init; }
    public Action<DragDropEffects>? Dropped { get; init; }
}

/// <summary>A passing message: the island grows, says it, and settles.</summary>
internal sealed record Notice(string Glyph, Color Tint, string Title, string Detail, IslandTab? Tab = null, double Seconds = 3.2)
{
    /// Tells one notice from the next, so it can be updated in place.
    public string Id { get; init; } = "";
    /// Runs when it is clicked, once the island is open.
    public System.Action? Opened { get; init; }
    public ImageSource? Picture { get; init; }
    public double? Progress { get; init; }
    public string? Action { get; init; }
    public System.Action? Run { get; init; }
    public Func<IDataObject?>? Drag { get; init; }
    public Action<DragDropEffects>? Dropped { get; init; }
}

/// <summary>A thin ring that fills clockwise.</summary>
internal sealed class ProgressRing : FrameworkElement
{
    private readonly SpringValue _shown;
    private double _at;
    public Brush Tint { get; set; } = Ink.Focus;
    public double Thickness { get; set; } = 2.5;
    public ProgressRing(double size) { Width = Height = size; IsHitTestVisible = false; _shown = new SpringValue(0, at => { _at = at; InvalidateVisual(); }, 0.002); }
    public void Set(double value, bool animate = true)
    {
        value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        if (animate && IsVisible) _shown.To(value, Motion.Smooth); else _shown.Snap(value);
    }
    protected override void OnRender(DrawingContext context)
    {
        var radius = (Width - Thickness) / 2; var centre = new Point(Width / 2, Width / 2);
        context.DrawEllipse(null, new Pen(Ink.Rail, Thickness), centre, radius, radius);
        var at = Math.Clamp(_at, 0, 1); if (at <= 0.001) return;
        var pen = new Pen(Tint, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (at >= 0.999) { context.DrawEllipse(null, pen, centre, radius, radius); return; }
        var angle = at * Math.PI * 2; var end = new Point(centre.X + radius * Math.Sin(angle), centre.Y - radius * Math.Cos(angle));
        context.DrawGeometry(null, pen, new PathGeometry(new[] { new PathFigure(new Point(centre.X, centre.Y - radius), new[] { new ArcSegment(end, new Size(radius, radius), 0, at > 0.5, SweepDirection.Clockwise, true) }, false) }));
    }
}

/// <summary>What a notice looks like: a tinted disc or a picture, two lines, and maybe a button or a ring.</summary>
internal sealed class NoticeView : Grid
{
    private readonly Border _disc = new() { Width = 38, Height = 38, HorizontalAlignment = HorizontalAlignment.Left };

    private readonly TextBlock _title = Glyphs.Label("", 13, FontWeights.SemiBold), _detail = Glyphs.Label("", 12, FontWeights.Normal, Ink.Secondary);
    private readonly ContentControl _end = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.S, 0, 0, 0), Focusable = false };
    private Notice? _notice;
    public event Action? Acted;

    public NoticeView()
    {
        Height = 60; Background = Brushes.Transparent; Visibility = Visibility.Collapsed;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); ColumnDefinitions.Add(new ColumnDefinition()); ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _detail.Margin = new Thickness(0, 1, 0, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.M, 0, 0, 0), Children = { _title, _detail } };
        SetColumn(words, 1); SetColumn(_end, 2); Children.Add(_disc); Children.Add(words); Children.Add(_end);
        DragOut.Enable(this, () => _notice?.Drag?.Invoke(), effect => { Acted?.Invoke(); _notice?.Dropped?.Invoke(effect); }, ghost: () => _notice?.Picture);
    }

    public void Show(Notice notice)
    {
        _notice = notice; _title.Text = notice.Title; _detail.Text = notice.Detail; _detail.Visibility = notice.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (notice.Picture is { } picture)
        {
            var fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(fill, BitmapScalingMode.HighQuality);
            _disc.Background = fill; _disc.CornerRadius = new CornerRadius(9); _disc.Child = null;
            _disc.Width = Math.Clamp(38 * picture.Width / Math.Max(1, picture.Height), 38, 66);
        }
        else
        {
            _disc.Width = 38;
            _disc.Background = Ink.Solid(Color.FromArgb(46, notice.Tint.R, notice.Tint.G, notice.Tint.B)); _disc.CornerRadius = new CornerRadius(19);
            _disc.Child = Glyphs.Icon(notice.Glyph, 15, Ink.Solid(notice.Tint));
        }
        _end.Content = null;
        if (notice.Action is { } name) _end.Content = IslandButton.Chip(name, () => { notice.Run?.Invoke(); Acted?.Invoke(); }, true);
        else if (notice.Progress is { } progress) { var ring = new ProgressRing(24) { Tint = Ink.Solid(notice.Tint), Thickness = 3 }; ring.Set(progress, false); _end.Content = ring; }
    }
}
