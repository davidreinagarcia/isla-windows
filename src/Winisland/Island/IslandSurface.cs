using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using CColor = Windows.UI.Color;

namespace Winisland.Island;

internal readonly record struct SurfaceTarget(double Width, double Height, double Radius, double Top, double ShadowOpacity,
    double ShadowBlur, double ShadowOffset, double Rim, double TopBlack, double Density);

/// <summary>
/// The island's body, rim, shadow and waveform, drawn by the Windows compositor
/// in a click-through window under the WPF content. Springs run inside DWM at the
/// display's own rate, so nothing here costs our process a frame.
/// </summary>
internal sealed class IslandSurface : IDisposable
{
    public const int Columns = 8, Rows = 2;
    private const int Blobs = 4, Bars = 4;
    private static object? _dispatcherQueue;
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _root, _island;
    private readonly CompositionPropertySet _state, _geometry;
    private double _scale = 1;
    private readonly CompositionColorGradientStop[] _bodyStops = new CompositionColorGradientStop[Columns];
    private readonly CompositionColorGradientStop[][] _blobStops = new CompositionColorGradientStop[Blobs][];
    private readonly CompositionColorGradientStop[] _rimStops = new CompositionColorGradientStop[3];
    private readonly DropShadow _shadow;
    private readonly ShapeVisual _sheen, _topBlack, _flares;
    private readonly ContainerVisual _wave;
    private readonly CompositionSpriteShape[] _bars = new CompositionSpriteShape[Bars];
    private readonly CompositionColorBrush _barBrush;
    private readonly SpringTrack _width, _height, _radius, _top, _nudge, _hover, _waveRight, _waveY, _waveScale;
    private bool _waving, _waveVisible, _playing, _covered, _disposed;
    private Color _barColor = Colors.White;

    public IntPtr Handle { get; }

    /// Our own copy of each spring, so a new target can inherit the velocity on screen.
    private sealed class SpringTrack
    {
        public readonly string Name; public readonly Spring Spring;
        public SpringTrack(string name, double value) { Name = name; Spring = new Spring(value); }
    }

    public IslandSurface()
    {
        EnsureDispatcherQueue();
        const int noRedirection = 0x00200000, layered = 0x80000, transparent = 0x20, tool = 0x80, topmost = 8, noActivate = 0x08000000;
        Handle = CreateWindowExW(noRedirection | layered | transparent | tool | topmost | noActivate, "Static", "Isla",
            unchecked((int)0x80000000), 0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (Handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        SetLayeredWindowAttributes(Handle, 0, 255, 2);
        _compositor = new Compositor();
        var interop = (ICompositorDesktopInterop)Marshal.GetObjectForIUnknown(((IWinRTObject)_compositor).NativeObject.ThisPtr);
        interop.CreateDesktopWindowTarget(Handle, true, out var pointer);
        _target = DesktopWindowTarget.FromAbi(pointer);
        Marshal.Release(pointer);

        // The springs run in WPF units and one set of expressions turns them into pixels.
        // Scaling a parent visual instead would blur the edges at 125 and 150 percent.
        const float w = (float)IslandModel.CanvasWidth, h = (float)IslandModel.CanvasHeight;
        _root = _compositor.CreateContainerVisual();
        _target.Root = _root;
        _island = _compositor.CreateContainerVisual();
        _root.Children.InsertAtTop(_island);

        _state = _compositor.CreatePropertySet();
        SpringTrack Track(string name, double value) { _state.InsertScalar(name, (float)value); return new SpringTrack(name, value); }
        _width = Track("Width", 180); _height = Track("Height", 26); _radius = Track("Radius", 13); _top = Track("Top", 3);
        _nudge = Track("Nudge", 0); _hover = Track("Hover", 1);
        _waveRight = Track("WaveRight", 10); _waveY = Track("WaveY", 13); _waveScale = Track("WaveScale", 0.8);
        _state.InsertScalar("Scale", 1);
        // How far the body continues above the screen edge, to square off its top.
        _state.InsertScalar("Above", 0);

        _geometry = _compositor.CreatePropertySet();
        void Derive(string name, string expression) { _geometry.InsertScalar(name, 1); Bind(_geometry, name, expression); }
        // Hover grows everything from the top centre.
        Derive("K", "s.Hover * s.Scale");
        Derive("W", "s.Width * s.Hover * s.Scale");
        Derive("H", "(s.Height + s.Above) * s.Hover * s.Scale");
        Derive("X", FormattableString.Invariant($"({w / 2} + s.Nudge - s.Width * s.Hover / 2) * s.Scale"));
        Derive("Y", "(s.Top - s.Above * s.Hover) * s.Scale");
        Derive("R", "Min(s.Radius, Min(s.Width, s.Height + s.Above) / 2) * s.Hover * s.Scale");
        var canvas = FormattableString.Invariant($"Vector2({w}, {h}) * s.Scale");
        Bind(_island, "Size", canvas);

        var body = _compositor.CreateRoundedRectangleGeometry();
        Bind(body, "Size", "Vector2(g.W, g.H)");
        Bind(body, "Offset", "Vector2(g.X, g.Y)");
        Bind(body, "CornerRadius", "Vector2(g.R, g.R)");
        ShapeVisual Shapes(params CompositionShape[] shapes)
        {
            var visual = _compositor.CreateShapeVisual(); Bind(visual, "Size", canvas);
            foreach (var shape in shapes) visual.Shapes.Add(shape);
            return visual;
        }
        CompositionSpriteShape Filled(CompositionBrush brush) { var shape = _compositor.CreateSpriteShape(body); shape.FillBrush = brush; return shape; }
        CompositionColorGradientStop Stop(double offset, byte alpha) => _compositor.CreateColorGradientStop((float)offset, CColor.FromArgb(alpha, 5, 5, 5));

        // Body: a field of colour sampled around the island, darkened to smoky glass.
        var fill = _compositor.CreateLinearGradientBrush();
        fill.StartPoint = Vector2.Zero; fill.EndPoint = new Vector2(1, 0);
        for (var i = 0; i < Columns; i++) fill.ColorStops.Add(_bodyStops[i] = Stop((i + 0.5) / Columns, 255));
        var bodyShapes = new CompositionShape[Blobs + 1];
        bodyShapes[0] = Filled(fill);
        for (var i = 0; i < Blobs; i++)
        {
            var blob = _compositor.CreateRadialGradientBrush();
            blob.EllipseCenter = new Vector2((i + 0.5f) / Blobs, 1.05f); blob.EllipseRadius = new Vector2(0.26f, 1.05f);
            _blobStops[i] = new[] { Stop(0, 255), Stop(0.5, 128), Stop(1, 0) };
            foreach (var stop in _blobStops[i]) blob.ColorStops.Add(stop);
            bodyShapes[i + 1] = Filled(blob);
        }
        // The shadow is cast by a plain copy of the outline. A LayerVisual would do it
        // in one step, but it stretches moving shapes.
        var outline = Shapes(Filled(_compositor.CreateColorBrush(CColor.FromArgb(255, 0, 0, 0))));
        var stencil = _compositor.CreateVisualSurface(); stencil.SourceVisual = outline; Bind(stencil, "SourceSize", canvas);
        var mask = _compositor.CreateSurfaceBrush(stencil); mask.Stretch = CompositionStretch.None;
        mask.HorizontalAlignmentRatio = mask.VerticalAlignmentRatio = 0;
        _shadow = _compositor.CreateDropShadow();
        _shadow.Color = CColor.FromArgb(255, 0, 0, 0); _shadow.Opacity = 0; _shadow.BlurRadius = 8; _shadow.Mask = mask;
        var caster = _compositor.CreateSpriteVisual(); Bind(caster, "Size", canvas); caster.Shadow = _shadow;
        _island.Children.InsertAtTop(caster);
        var filled = Shapes(bodyShapes);
        _island.Children.InsertAtTop(filled);
        var flares = new CompositionShape[2];
        for (var i = 0; i < 2; i++)
        {
            // A thick ring clipped to a square leaves only its concave corner.
            var circle = _compositor.CreateEllipseGeometry(); Bind(circle, "Radius", "Vector2(12, 12) * g.K");
            Bind(circle, "Center", i == 0 ? "Vector2(g.X - 7 * g.K, 7 * g.K)" : "Vector2(g.X + g.W + 7 * g.K, 7 * g.K)");
            var ring = _compositor.CreateSpriteShape(circle);
            Bind(ring, "StrokeThickness", "10 * g.K"); ring.StrokeBrush = _compositor.CreateColorBrush(CColor.FromArgb(255, 0, 0, 0));
            flares[i] = ring;
        }
        _flares = Shapes(flares);
        var flareClip = _compositor.CreateInsetClip();
        Bind(flareClip, "LeftInset", "g.X - 7 * g.K");
        Bind(flareClip, "RightInset", FormattableString.Invariant($"{w} * s.Scale - g.X - g.W - 7 * g.K"));
        Bind(flareClip, "BottomInset", FormattableString.Invariant($"{h} * s.Scale - 7 * g.K")); _flares.Clip = flareClip;
        _flares.Opacity = 0;
        _island.Children.InsertBelow(_flares, filled);

        // Sheen: light grazing the top left, with a softer echo bottom right.
        var graze = _compositor.CreateLinearGradientBrush();
        graze.StartPoint = Vector2.Zero; graze.EndPoint = Vector2.One;
        foreach (var (offset, alpha) in new[] { (0f, 0.10), (0.32f, 0.02), (0.6f, 0), (1f, 0.035) })
            graze.ColorStops.Add(_compositor.CreateColorGradientStop(offset, White(alpha)));
        var spot = _compositor.CreateRadialGradientBrush();
        spot.EllipseCenter = new Vector2(0.22f, 0); spot.EllipseRadius = new Vector2(0.42f, 0.98f);
        spot.ColorStops.Add(_compositor.CreateColorGradientStop(0, White(0.07)));
        spot.ColorStops.Add(_compositor.CreateColorGradientStop(1, White(0)));
        _sheen = Shapes(Filled(graze), Filled(spot)); _sheen.Opacity = 0;
        _island.Children.InsertAtTop(_sheen);

        // In the glass style the top stays black, so it melts into the screen edge.
        var topBlack = _compositor.CreateLinearGradientBrush();
        topBlack.MappingMode = CompositionMappingMode.Absolute; topBlack.StartPoint = Vector2.Zero;
        Bind(topBlack, "EndPoint", FormattableString.Invariant($"Vector2(0, {IslandModel.BarHeight + 18} * s.Scale)"));
        topBlack.ColorStops.Add(_compositor.CreateColorGradientStop(0, CColor.FromArgb(255, 0, 0, 0)));
        topBlack.ColorStops.Add(_compositor.CreateColorGradientStop(1, CColor.FromArgb(0, 0, 0, 0)));
        _topBlack = Shapes(Filled(topBlack)); _topBlack.Opacity = 0;
        _island.Children.InsertAtTop(_topBlack);

        var rim = _compositor.CreateLinearGradientBrush();
        rim.StartPoint = Vector2.Zero; rim.EndPoint = new Vector2(0, 1);
        for (var i = 0; i < 3; i++) rim.ColorStops.Add(_rimStops[i] = _compositor.CreateColorGradientStop(i / 2f, White(0)));
        var rimShape = _compositor.CreateSpriteShape(body);
        rimShape.StrokeBrush = rim; Bind(rimShape, "StrokeThickness", "0.8 * s.Scale");
        _island.Children.InsertAtTop(Shapes(rimShape));

        // Waveform, drawn at the card's 20 by 16 and scaled for the compact island.
        _barBrush = _compositor.CreateColorBrush(CColor.FromArgb(255, 255, 255, 255));
        var bars = _compositor.CreateShapeVisual(); bars.Size = new Vector2(20, 16);
        for (var i = 0; i < Bars; i++)
        {
            const float bar = 2.5f;
            var geometry = _compositor.CreateRoundedRectangleGeometry();
            geometry.Size = new Vector2(bar, 16); geometry.CornerRadius = new Vector2(bar / 2);
            geometry.Offset = new Vector2(i * (20 - bar) / (Bars - 1), 0);
            var shape = _compositor.CreateSpriteShape(geometry);
            shape.FillBrush = _barBrush; shape.CenterPoint = new Vector2(0, 8); shape.Scale = new Vector2(1, 0.3f);
            bars.Shapes.Add(_bars[i] = shape);
        }
        _wave = _compositor.CreateContainerVisual(); _wave.Size = new Vector2(20, 16); _wave.Opacity = 0;
        _wave.Children.InsertAtTop(bars);
        Bind(_wave, "Offset", "Vector3(g.X + g.W - (s.WaveRight + 20 * s.WaveScale) * g.K, s.Top * s.Scale + (s.WaveY - 8 * s.WaveScale) * g.K, 0)");
        Bind(_wave, "Scale", "Vector3(s.WaveScale * g.K, s.WaveScale * g.K, 1)");
        _island.Children.InsertAtTop(_wave);
    }

    private void Bind(CompositionObject owner, string property, string expression)
    {
        var animation = _compositor.CreateExpressionAnimation(expression);
        animation.SetReferenceParameter("s", _state);
        if (expression.Contains("g.")) animation.SetReferenceParameter("g", _geometry);
        owner.StartAnimation(property, animation);
    }

    public void SetBounds(int x, int y, int width, int height, double scale)
    {
        _scale = scale; _state.InsertScalar("Scale", (float)scale);
        SetWindowPos(Handle, new IntPtr(-1), x, y, width, height, 0x0010);
    }

    public void SetVisible(bool visible) => ShowWindow(Handle, visible ? 4 : 0);

    /// Fades the surface when a full-screen app takes over.
    public void FadeTo(double opacity) => Ramp(_root, "Opacity", opacity, Motion.Reduced ? 0.001 : 0.18);

    private void Move(SpringTrack track, double target, SpringSpec spec, bool snap)
    {
        if (snap)
        {
            track.Spring.Snap(target); _state.StopAnimation(track.Name); _state.InsertScalar(track.Name, (float)target);
            return;
        }
        if (track.Spring.Target == target) return;
        var now = FrameClock.Now;
        var reduced = Motion.Reduced;
        track.Spring.To(target, spec, now, reduced);
        if (reduced) { Ramp(_state, track.Name, target, Motion.ReducedSeconds); return; }
        // No initial value: the compositor carries on from what is on screen.
        var spring = _compositor.CreateSpringScalarAnimation();
        spring.FinalValue = (float)target;
        spring.DampingRatio = (float)spec.Damping;
        // Measured: the compositor takes Period as the time for one radian, not a whole cycle.
        spring.Period = TimeSpan.FromSeconds(spec.Response / (2 * Math.PI));
        spring.InitialVelocity = (float)track.Spring.Velocity(now);
        _state.StartAnimation(track.Name, spring);
    }

    private void Ramp(CompositionObject owner, string property, double target, double seconds)
    {
        var ramp = _compositor.CreateScalarKeyFrameAnimation();
        ramp.InsertKeyFrame(1, (float)target, _compositor.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0), new Vector2(0.58f, 1)));
        ramp.Duration = TimeSpan.FromSeconds(Math.Max(0.001, seconds));
        owner.StartAnimation(property, ramp);
    }

    private void Recolor(CompositionObject owner, CColor color, double seconds)
    {
        var ramp = _compositor.CreateColorKeyFrameAnimation();
        ramp.InsertKeyFrame(1, color); ramp.Duration = TimeSpan.FromSeconds(Math.Max(0.001, seconds));
        owner.StartAnimation("Color", ramp);
    }

    public void Apply(SurfaceTarget target, IslandStyle style, SpringSpec spec, bool snap)
    {
        var floating = style == IslandStyle.Floating;
        _state.InsertScalar("Above", floating ? 0 : 40);
        Move(_width, target.Width, spec, snap); Move(_height, target.Height, spec, snap);
        Move(_radius, target.Radius, spec, snap); Move(_top, target.Top, spec, snap);
        var seconds = snap ? 0.001 : spec.Response;
        Ramp(_shadow, "Opacity", target.ShadowOpacity, seconds);
        Ramp(_shadow, "BlurRadius", target.ShadowBlur * _scale, seconds);
        var offset = _compositor.CreateVector3KeyFrameAnimation();
        offset.InsertKeyFrame(1, new Vector3(0, (float)(target.ShadowOffset * _scale), 0)); offset.Duration = TimeSpan.FromSeconds(seconds);
        _shadow.StartAnimation("Offset", offset);
        Ramp(_flares, "Opacity", floating ? 0 : 1, 0.001);
        Ramp(_topBlack, "Opacity", target.TopBlack, seconds);
        Ramp(_sheen, "Opacity", target.Density < 1 ? 1 : 0, seconds);
        var rim = style switch
        {
            IslandStyle.Notch => new[] { 0.07, 0.07, 0.07 },
            IslandStyle.Glass => new[] { 0.04, 0.1, 0.03 },
            _ => new[] { 0.28, 0.1, 0.03 }
        };
        for (var i = 0; i < 3; i++) Recolor(_rimStops[i], White(rim[i] * target.Rim), seconds);
    }

    /// <summary>Tints the glass with colours read around the island.</summary>
    public void SetBackdrop(Color[] colors, double density, double seconds)
    {
        for (var i = 0; i < Columns; i++) Recolor(_bodyStops[i], Glass(colors[i], density, 255), seconds);
        for (var i = 0; i < Blobs; i++)
        {
            var a = colors[Columns + i * 2]; var b = colors[Columns + i * 2 + 1];
            var mean = Color.FromRgb((byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));
            Recolor(_blobStops[i][0], Glass(mean, density, 255), seconds);
            Recolor(_blobStops[i][1], Glass(mean, density, 128), seconds);
            Recolor(_blobStops[i][2], Glass(mean, density, 0), seconds);
        }
    }

    // Veylit's neutral black layer (density x 0.72 of near-black). Full density is solid black.
    internal static CColor Glass(Color color, double density, byte alpha)
    {
        if (density >= 1) return CColor.FromArgb(alpha, 0, 0, 0);
        var black = density * 0.72;
        byte Mix(byte value) => (byte)Math.Clamp(Math.Round(value * (1 - black) + 5 * black), 0, 255);
        return CColor.FromArgb(alpha, Mix(color.R), Mix(color.G), Mix(color.B));
    }

    public void Hover(bool hovering) => Move(_hover, hovering && !Motion.Reduced ? 1.06 : 1, Motion.Snappy, false);
    public void Nudge(double x, bool spring) => Move(_nudge, x, Motion.Morph, !spring);

    /// <summary>Places the waveform from the island's right edge and top, in points.</summary>
    public void PlaceWave(double right, double centerY, double scale, double opacity, SpringSpec spec, bool snap)
    {
        // Fading in from nothing starts in place rather than flying across.
        snap |= !_waveVisible;
        if (opacity > 0) { Move(_waveRight, right, spec, snap); Move(_waveY, centerY, spec, snap); Move(_waveScale, scale, spec, snap); }
        _waveVisible = opacity > 0;
        Ramp(_wave, "Opacity", opacity, opacity > 0 ? 0.2 : Motion.DissolveSeconds);
        UpdateBars();
    }

    public void SetWave(bool playing, Color color)
    {
        _playing = playing;
        if (color != _barColor) { _barColor = color; Recolor(_barBrush, CColor.FromArgb(255, color.R, color.G, color.B), 0.4); }
        UpdateBars();
    }

    /// Nobody can see the island: stop the only animation that loops.
    public void SetCovered(bool covered) { _covered = covered; UpdateBars(); }

    private static readonly float[][] Patterns =
    {
        new[] { 0.35f, 1, 0.5f, 0.85f, 0.35f }, new[] { 0.6f, 0.3f, 0.95f, 0.45f, 0.6f },
        new[] { 0.3f, 0.75f, 0.4f, 1, 0.3f }, new[] { 0.8f, 0.45f, 0.7f, 0.3f, 0.8f }
    };

    // The loop is handed to DWM once. It stops whenever the bars cannot be seen.
    private void UpdateBars()
    {
        var wave = _playing && _waveVisible && !_covered && !Motion.Reduced;
        if (wave == _waving) return;
        _waving = wave;
        var ease = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.37f, 0), new Vector2(0.63f, 1));
        for (var i = 0; i < Bars; i++)
        {
            var animation = _compositor.CreateScalarKeyFrameAnimation();
            if (wave)
            {
                for (var k = 0; k < 5; k++) animation.InsertKeyFrame(k / 4f, Patterns[i][k], ease);
                animation.Duration = TimeSpan.FromSeconds(0.95 + i * 0.18);
                animation.IterationBehavior = AnimationIterationBehavior.Forever;
            }
            else
            {
                // Settle from wherever the bar is right now.
                animation.InsertKeyFrame(1, 0.3f, ease); animation.Duration = TimeSpan.FromSeconds(0.3);
            }
            _bars[i].StartAnimation("Scale.Y", animation);
        }
    }

    private static CColor White(double opacity) => CColor.FromArgb((byte)Math.Round(opacity * 255), 255, 255, 255);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _target.Root = null;
        _target.Dispose(); _compositor.Dispose();
        DestroyWindow(Handle);
    }

    private static void EnsureDispatcherQueue()
    {
        if (_dispatcherQueue is not null || Windows.System.DispatcherQueue.GetForCurrentThread() is not null) return;
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new QueueOptions { Size = 12, ThreadType = 2 }, out var controller));
        _dispatcherQueue = Windows.System.DispatcherQueueController.FromAbi(controller);
        Marshal.Release(controller);
    }

    [StructLayout(LayoutKind.Sequential)] private struct QueueOptions { public int Size, ThreadType, ApartmentType; }
    [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController(QueueOptions options, out IntPtr controller);
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop { void CreateDesktopWindowTarget(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IntPtr target); }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string name, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
