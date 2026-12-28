using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>
/// The island. A fixed transparent canvas pinned to the top centre of a display:
/// the window never resizes, the island animates inside it. The compositor draws
/// the body (IslandSurface); this window draws what is written on it.
/// Behaviour follows Veylit's Island.swift (MIT, Veylit contributors).
/// </summary>
internal sealed class IslandWindow : Window
{
    private readonly SettingsStore _settings;
    private readonly IslandModel _model = new();
    private readonly NowPlaying _media;
    private readonly SystemAudio _audio;
    private readonly IslandSurface _surface = new();
    private readonly Canvas _canvas = new();
    // One part in 255 of black: invisible, but Windows sends it the pointer.
    private readonly Rectangle _touch = new() { Fill = Ink.Solid(Color.FromArgb(1, 0, 0, 0)) };
    // As big as the canvas and never resized: only its clip and transforms move,
    // so an animation costs no layout.
    private readonly Canvas _host = new() { Width = IslandModel.CanvasWidth, Height = IslandModel.CanvasHeight };
    private readonly ScaleTransform _hostScale = new(1, 1);
    private readonly TranslateTransform _hostNudge = new();
    private readonly TranslateTransform _hostTop = new();
    private readonly CompactView _compact = new();
    private readonly PeekView _track = new();
    private readonly NoticeView _notice = new();
    private readonly Grid _peek = new() { Height = 60 };
    private Notice? _noticeShown;
    private readonly Dictionary<string, Activity> _activities = new();
    private Activity? _activity;
    private readonly PetView _pet = new();
    internal PetView Pet => _pet;
    private readonly HeaderView _header = new();
    private readonly Grid _expanded = new() { Width = 528 - IslandModel.CardInset * 2, VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid _cards = new() { ClipToBounds = false };
    private readonly MediaCard _mediaCard;
    private readonly Dictionary<IslandTab, FrameworkElement> _tabs = new();
    private readonly Layer _compactLayer, _peekLayer, _expandedLayer;
    private readonly Spring _width = new(180), _height = new(26), _radius = new(13), _top = new(3), _hover = new(1), _nudge = new(0);
    private readonly RectangleGeometry _clip = new();
    private readonly DispatcherTimer _inside = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _collapse = new() { Interval = TimeSpan.FromMilliseconds(320) };
    private readonly DispatcherTimer _peekTimer = new();
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly Func<double, bool> _frame;
    private HoverIntent _intent;
    private double _suppressHoverUntil, _scale = 1, _wheelX;
    private bool _pointerInside, _hidden, _closed;
    private Rect _screen;
    private HwndSource? _source;
    private FullscreenWatcher? _fullscreen;
    private Color[]? _backdrop;
    private IntPtr _handle;
    public event Action? SettingsRequested;
    public event Action? Opened;

    /// Content that materialises: fade, a touch of scale and blur together.
    private sealed class Layer
    {
        private readonly FrameworkElement _view;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly BlurEffect _blur = new() { RenderingBias = RenderingBias.Performance, KernelType = KernelType.Box };
        private readonly Spring _amount = new(0);
        private double _leftAt = -1, _from;
        public bool Shown { get; private set; }
        public Layer(FrameworkElement view)
        {
            _view = view; view.RenderTransform = _scale; view.RenderTransformOrigin = new Point(0.5, 0); view.Visibility = Visibility.Hidden;
        }
        public void Show(bool shown, bool snap)
        {
            if (shown == Shown && !snap) return;
            Shown = shown;
            var now = FrameClock.Now;
            _view.IsHitTestVisible = shown;
            if (snap) { _leftAt = -1; _amount.Snap(shown ? 1 : 0); Draw(shown ? 1 : 0, 0); return; }
            if (shown)
            {
                if (_leftAt >= 0) { _amount.Snap(Leaving(now)); _leftAt = -1; }
                _amount.To(1, Motion.Materialize, now, Motion.Reduced);
            }
            else { _from = Math.Clamp(_amount.Value(now), 0, 1); _leftAt = now; _amount.Snap(0); }
        }
        private double Leaving(double now)
        {
            var p = Math.Min(1, (now - _leftAt) / Motion.DissolveSeconds);
            return _from * (1 - (1 - (1 - p) * (1 - p)));
        }
        public bool Tick(double now)
        {
            if (_leftAt >= 0)
            {
                var left = Leaving(now);
                if (now - _leftAt >= Motion.DissolveSeconds) { _leftAt = -1; Draw(0, 0); return false; }
                Draw(left, Motion.Reduced ? 0 : 4 * (1 - left)); return true;
            }
            if (_amount.Settled(now, 0.004)) { _amount.Snap(_amount.Target); Draw(_amount.Target, 0); return false; }
            var value = _amount.Value(now);
            Draw(value, Motion.Reduced ? 0 : 5 * (1 - value)); return true;
        }
        private void Draw(double amount, double blur)
        {
            amount = Math.Clamp(amount, 0, 1.02);
            _view.Visibility = amount <= 0.001 ? Visibility.Hidden : Visibility.Visible;
            _view.Opacity = Math.Min(1, amount);
            _scale.ScaleX = _scale.ScaleY = Motion.Reduced ? 1 : 0.96 + 0.04 * amount;
            // A blur under half a point cannot be seen, and leaving one attached costs every redraw.
            if (blur < 0.5) { if (_view.Effect is not null) _view.Effect = null; }
            else { _blur.Radius = blur * 2; if (_view.Effect is null) _view.Effect = _blur; }
        }
    }

    public IslandWindow(SettingsStore settings, MediaService media)
    {
        _settings = settings;
        _media = new NowPlaying(media, Dispatcher);
        _audio = new SystemAudio(Dispatcher);
        _frame = OnFrame;
        Title = "Isla"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; Topmost = true;
        Width = IslandModel.CanvasWidth; Height = IslandModel.CanvasHeight; UseLayoutRounding = false;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale); TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        _mediaCard = new MediaCard(_media, _audio);
        _mediaCard.LayoutChanged += OnCardLayout;
        _tabs[IslandTab.Media] = _mediaCard;
        _peek.Children.Add(_track); _peek.Children.Add(_notice);
        _notice.Acted += EndPeek;
        for (var i = 0; i < 3; i++) _expanded.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_header.Sub, 1); Grid.SetRow(_cards, 2); _cards.Margin = new Thickness(0, Gaps.CardTop, 0, 0); _cards.Children.Add(_mediaCard);
        _expanded.Children.Add(_header); _expanded.Children.Add(_header.Sub); _expanded.Children.Add(_cards);
        _header.TabChosen += tab => Select(tab);

        _header.SettingsRequested += () => SettingsRequested?.Invoke();

        _peek.Width = 372 - Gaps.XL * 2; _peek.Margin = new Thickness(0);
        Canvas.SetLeft(_peek, (IslandModel.CanvasWidth - _peek.Width) / 2);
        Canvas.SetLeft(_expanded, (IslandModel.CanvasWidth - _expanded.Width) / 2);
        _compact.Width = IslandModel.CanvasWidth;
        _pet.FloorChanged += () => { _model.PetFloor = _pet.Floor; if (_handle != IntPtr.Zero && !_closed) Refresh(_pet.Floor > 0 ? Motion.Grow : Motion.Shrink); };
        _compactLayer = new Layer(_compact); _peekLayer = new Layer(_peek); _expandedLayer = new Layer(_expanded);
        _host.Children.Add(_compact); _host.Children.Add(_pet); _host.Children.Add(_peek); _host.Children.Add(_expanded);
        _host.Clip = _clip; _hostScale.CenterX = IslandModel.CanvasWidth / 2;
        _host.RenderTransform = new TransformGroup { Children = { _hostScale, _hostNudge, _hostTop } };
        _canvas.Children.Add(_touch); _canvas.Children.Add(_host);
        Content = _canvas;

        _media.Changed += OnMediaChanged;
        _media.TrackChanged += () => ShowPeek(3.2);
        _audio.Changed += level => { if (level) _mediaCard.UpdateAudio(); else _mediaCard.OutputsChanged(); };
        _inside.Tick += (_, _) => CheckPointer();
        _collapse.Tick += (_, _) => { _collapse.Stop(); if (!_pointerInside && !_model.Pinned) Collapse(); };
        // Something to be dragged stays while the pointer is on it.
        _peekTimer.Tick += (_, _) => { if (!DragOut.Active && !(_pointerInside && _noticeShown?.Drag is not null)) EndPeek(); };
        AllowDrop = true;
        DragEnter += OnDragOver; DragOver += OnDragOver; DragLeave += (_, _) => { if (!OverIsland(out _)) EndAim(); }; Drop += OnDropped;
        // The glass takes its colours once the screen behind it has stopped moving.
        _settle.Tick += (_, _) => { _settle.Stop(); SampleBackdrop(0.35); };
        _touch.MouseEnter += (_, _) => CheckPointer();
        _host.MouseEnter += (_, _) => CheckPointer();
        PreviewMouseLeftButtonUp += OnClick;
        MouseWheel += OnWheel;
        _settings.Changed += OnSettingsChanged;
        ReadSettings();
        SystemEvents.PowerModeChanged += OnPower;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameter;
        new WindowInteropHelper(this).Owner = _surface.Handle;
    }

    internal IslandModel Model => _model;
    internal NowPlaying Media => _media;
    internal SystemAudio Audio => _audio;
    internal void UseSpotify(SpotifyRemote spotify) => _mediaCard.Use(spotify);
    internal void DebugStyle(string style) => _settings.Update(_settings.Current with { IslandStyle = style });
    internal void DebugHover(bool hovering) { _model.Hovering = hovering; SetHover(); }

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        _handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_handle);
        _source.AddHook(OnMessage);
        NativeMethods.ConfigureOverlay(_handle);
        _fullscreen = new FullscreenWatcher(Dispatcher, _handle, OnForegroundChanged);
        Place();
        _surface.SetVisible(true);
        if (_uncaptured) SetHiddenFromCapture(true);
        UpdateBattery();
        _header.Select(_model.Tab, false);
        Refresh(Motion.Morph, snap: true);
        _settle.Start();
        // Opening for the first time loads fonts and lays out every control. Get that done unseen.
        Dispatcher.BeginInvoke(WarmUp, DispatcherPriority.ApplicationIdle);
    }

    private void WarmUp()
    {
        if (_model.Expanded) return;
        _mediaCard.Update(); _track.Update(_media);
        _expanded.Measure(new Size(_expanded.Width, 400)); _expanded.Arrange(new Rect(0, 0, _expanded.Width, 400));
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(528, 300, 96, 96, PixelFormats.Pbgra32);
        _expanded.Visibility = Visibility.Visible; picture.Render(_expanded); _expanded.Visibility = Visibility.Hidden;
        InvalidateMeasure();
    }

    // Where it sits

    private void Place()
    {
        var screen = NativeMethods.ResolveScreen(_settings.Current.MonitorDevice);
        NativeMethods.PositionOverlay(this, _settings.Current.MonitorDevice);
        _scale = NativeMethods.GetDpiForWindow(_handle) / 96.0;
        _screen = new Rect(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height);
        if (!GetWindowRect(_handle, out var rect)) return;
        _surface.SetBounds(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, _scale);
        // Keep the content directly above its surface.
        SetWindowPos(_handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    private void OnDisplayChanged(object? sender, EventArgs args) => Dispatcher.BeginInvoke(() => { if (!_closed) { Place(); _settle.Start(); } }, DispatcherPriority.Background);

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.WmDpiChanged) Dispatcher.BeginInvoke(Place, DispatcherPriority.Background);
        else if (message == NativeMethods.WmMouseActivate) { handled = true; return new IntPtr(3); } // MA_NOACTIVATE

        else if (message == 0x020E) OnHorizontalWheel((short)((long)wParam >> 16)); // WM_MOUSEHWHEEL
        return IntPtr.Zero;
    }

    // What it shows

    private readonly HashSet<IslandTab> _unavailable = new();
    /// <summary>A tab that only exists while it has something to show.</summary>
    public void SetAvailable(IslandTab tab, bool available)
    {
        if (available ? !_unavailable.Remove(tab) : !_unavailable.Add(tab)) return;
        ReadSettings(); if (!available && _model.Tab == tab) { if (_model.Expanded) Select(IslandTab.Media); else _model.Tab = IslandTab.Media; }
    }

    public void SetBadge(IslandTab tab, bool on) { _header.SetBadge(tab, on); }
    public void SetSensors(bool camera, bool mic) => _compact.SetSensors(camera, mic);
    public bool CanAnnounce => !_private && !_closed && !_hidden && !_model.Expanded && !DragOut.Active;
    public bool Showing(Func<Notice, bool> which) => _model.Peeking && _noticeShown is { } notice && which(notice);
    /// <summary>A notice still on screen can say more without growing again.</summary>
    public bool Amend(Func<Notice, bool> same, Notice notice)
    {
        if (!_model.Peeking || _noticeShown is null || !same(_noticeShown)) return false;
        _noticeShown = notice; _notice.Show(notice); _peekTimer.Stop(); _peekTimer.Interval = TimeSpan.FromSeconds(notice.Seconds); _peekTimer.Start(); return true;
    }

    /// <summary>Covers everything personal: titles, covers, copies, files, meetings and messages.</summary>
    public void SetPrivate(bool on)
    {
        if (_private == on) return;
        _private = on; _media.Concealed = on; EndPeek(); if (_model.Expanded) Collapse();
        if (on && _veil is null) { _veil = new EmptyCard(Glyphs.Hide, "Oculto", "El modo privado está activado.") { Height = 72, Visibility = Visibility.Collapsed }; _cards.Children.Add(_veil); }
        foreach (var card in _tabs.Values) if (card != _mediaCard) { if (_slides.TryGetValue(card, out var slide)) slide.Snap(_expanded.Width); card.Visibility = Visibility.Collapsed; }
        OnMediaChanged(); Refresh(Motion.Morph, force: true);
    }
    private bool _private;
    private FrameworkElement? _veil;

    /// <summary>Asks Windows to leave the island out of screenshots, recordings and shared screens.</summary>
    public void SetHiddenFromCapture(bool hidden)
    {
        _uncaptured = hidden; if (_handle == IntPtr.Zero) return;
        var mode = hidden ? 0x11u : 0; SetWindowDisplayAffinity(_handle, mode); SetWindowDisplayAffinity(_surface.Handle, mode);
    }
    private bool _uncaptured;
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    private void ReadSettings()
    {
        _model.Style = Enum.TryParse<IslandStyle>(_settings.Current.IslandStyle, true, out var style) ? style : IslandStyle.Floating;
        Motion.ForceReduced = _settings.Current.ReducedMotion;
        var hidden = new List<IslandTab>();
        foreach (var name in _settings.Current.HiddenTabs.Split(',')) if (Enum.TryParse<IslandTab>(name, out var tab) && tab is not (IslandTab.Media or IslandTab.Home or IslandTab.Tools)) hidden.Add(tab);
        hidden.AddRange(_unavailable);
        _header.SetHidden(hidden); _model.SubRow = _header.Sub.Taken;
    }
    private void OnSettingsChanged(object? sender, EventArgs args)
    {
        ReadSettings();
        if (_handle == IntPtr.Zero) return;
        Place(); Refresh(Motion.Morph, force: true); OnForegroundChanged();
    }

    private void OnMediaChanged()
    {
        _model.MediaActive = _media.Active; _model.MediaPlaying = _media.Active && _media.Track.IsPlaying;
        ChooseActivity();
        if (_model.Expanded) _mediaCard.Update();
        if (_model.Peeking) _track.Update(_media);
        if (_handle != IntPtr.Zero) Refresh(Motion.Morph);
    }

    /// <summary>Shows, changes or (with null) ends something at the two ends of the resting island.</summary>
    public void SetActivity(string id, Activity? activity)
    {
        if (activity is null ? !_activities.Remove(id) : _activities.TryGetValue(id, out var old) && old == activity) return;
        if (activity is not null) _activities[id] = activity;
        ChooseActivity();
        if (_handle != IntPtr.Zero && !_closed) Refresh(Motion.Morph);
    }

    private void ChooseActivity()
    {
        Activity? best = null;
        foreach (var activity in _activities.Values) if (best is null || activity.Priority > best.Priority) best = activity;
        if (best is not null && best.Priority < Activity.Music && _model.MediaActive && _model.MediaPlaying) best = null;
        if (_private && best?.Id != "signal") best = new Activity("private", 100, IslandTab.Media, Glyphs.Hide, Ink.WhiteColor(0.6)) { Center = "Privado" };
        _activity = best; _model.ActivityShown = best is not null;
        _compact.Update(_model, _media, best);
    }

    /// <summary>Grows for a moment to say something, unless the island is already in use.</summary>
    public void Announce(Notice notice, bool always = false)
    {
        if (_private && !always) return;
        if (_closed || _hidden || _model.Expanded || DragOut.Active) return;
        _noticeShown = notice; _notice.Show(notice);
        _notice.Visibility = Visibility.Visible; _track.Visibility = Visibility.Collapsed;
        Peek(notice.Seconds);
    }

    private void Peek(double seconds)
    {
        _model.Peeking = true; Refresh(Motion.Grow);
        _peekTimer.Stop(); _peekTimer.Interval = TimeSpan.FromSeconds(seconds); _peekTimer.Start();
    }
    public void EndPeek() { _peekTimer.Stop(); if (!_model.Peeking) return; _model.Peeking = false; Refresh(Motion.Shrink); }

    private void OnPower(object sender, PowerModeChangedEventArgs args) => Dispatcher.BeginInvoke(UpdateBattery);
    private void UpdateBattery() { if (!_closed) _header.SetBattery(NativeMethods.GetBattery()); }
    private void OnSystemParameter(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) _surface.SetCovered(_hidden);
    }

    private (IslandSize Size, double Top, IslandStyle Style)? _drawn;

    /// <summary>Sends everything towards what the model says, from wherever it is now.</summary>
    private void Refresh(SpringSpec spec, bool snap = false, bool force = false)
    {
        var mode = _model.Mode; var size = _model.Size; var top = _model.TopInset;
        var wanted = (size, top, _model.Style);
        PlaceWave(spec, snap);
        if (!force && !snap && _drawn == wanted && _compactLayer.Shown == (mode == IslandMode.Compact)) return;
        var opening = _drawn is { } before && before.Top != top && mode != IslandMode.Compact;
        _drawn = wanted;
        var floating = _model.Floating; var compact = mode == IslandMode.Compact;
        _surface.Apply(new SurfaceTarget(size.Width, size.Height, _model.CornerRadius, top,
            compact ? floating ? 0.28 : 0 : 0.42, compact ? 16 : 52, compact ? 3 : 12, _model.Style != IslandStyle.Floating && compact ? 0 : 1,
            _model.Style == IslandStyle.Glass && !compact ? 1 : 0, Density), _model.Style, spec, snap);
        if (_backdrop is not null) _surface.SetBackdrop(_backdrop, Density, snap ? 0 : spec.Response);
        var now = FrameClock.Now; var reduced = Motion.Reduced;
        foreach (var (spring, target) in new[] { (_width, size.Width), (_height, size.Height), (_radius, _model.CornerRadius), (_top, top) })
            if (snap) spring.Snap(target); else if (spring.Target != target) spring.To(target, spec, now, reduced);
        _compactLayer.Show(compact, snap); _peekLayer.Show(mode == IslandMode.Peek, snap); _expandedLayer.Show(mode == IslandMode.Expanded, snap);
        _header.Height = _model.ExpandedTop;
        Canvas.SetTop(_peek, floating ? 0 : IslandModel.BarHeight); _compact.Height = _model.RestHeight;
        // The strip a pet walks on never takes clicks from what is behind it.
        SetHover(); PlaceTouch(compact ? size with { Height = _model.RestHeight } : size, top);
        ShowPet();
        if (snap) OnFrame(now); else FrameClock.Run(_frame);
        if (opening) SampleBackdrop(spec.Response); else { _settle.Stop(); _settle.Start(); }
    }

    private void ShowPet()
    {
        var resting = _model.Mode == IslandMode.Compact && !_hidden && !_closed;
        _pet.Show(resting && _model.Kind == CompactKind.Idle, resting && _model.Kind != CompactKind.Idle && _activity?.Id is not ("signal" or "private"), _model.Kind == CompactKind.Media);
    }

    // Solid black for the notch style, and for the glass style at rest.
    private double Density => _model.Style == IslandStyle.Notch || (_model.Style == IslandStyle.Glass && _model.Mode == IslandMode.Compact) || !Transparency ? 1
        : _model.Mode == IslandMode.Compact ? Math.Min(1, _settings.Current.GlassTint + 0.12) : _settings.Current.GlassTint;
    private static bool Transparency => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is not 0;

    private void PlaceWave(SpringSpec spec, bool snap)
    {
        var busy = _model.Mode == IslandMode.Compact && _model.Kind == CompactKind.Activity && _activity is { Busy: true };
        if (busy) _surface.SetWave(true, _activity!.Tint); else _surface.SetWave(_model.MediaPlaying, _media.Accent);
        switch (_model.Mode)
        {
            case IslandMode.Compact:
                _surface.PlaceWave(10, _model.RestHeight / 2, 0.8, busy || _model.Kind == CompactKind.Media ? 1 : 0, spec, snap); break;
            case IslandMode.Peek:
                _surface.PlaceWave(Gaps.XL, (_model.Floating ? 0 : IslandModel.BarHeight) + 30, 1, _noticeShown is null ? 1 : 0, spec, snap); break;
            default:
                _surface.PlaceWave(IslandModel.CardInset, _model.ExpandedTop + Gaps.CardTop + 30, 1,
                    _model.Tab == IslandTab.Media && _model.MediaActive && !_mediaCard.ChoosingOutput ? _model.MediaPlaying ? 1 : 0.45 : 0, spec, snap); break;
        }
    }

    // The part that answers the pointer uses the target size, so it responds at once.
    // It reaches the top of the screen, so the gap above a floating island counts too.
    private void PlaceTouch(IslandSize size, double top)
    {
        _touch.Width = size.Width + 8; _touch.Height = top + size.Height + 4;
        Canvas.SetLeft(_touch, (IslandModel.CanvasWidth - _touch.Width) / 2); Canvas.SetTop(_touch, 0);
    }

    // This window reaches the screen about two frames after the compositor finishes its own
    // animation (measured from 60 fps recordings), so it draws where the body will be.
    private const double Lead = 0.032;

    private bool OnFrame(double now)
    {
        var soon = now + Lead;
        var width = Math.Max(1, _width.Value(soon)); var height = Math.Max(1, _height.Value(soon)); var top = _top.Value(soon);
        var radius = Math.Max(0, Math.Min(_radius.Value(soon), Math.Min(width, height) / 2));
        _hostScale.ScaleX = _hostScale.ScaleY = _hover.Value(soon); _hostNudge.X = _nudge.Value(soon);
        Position(width, height, top, radius);
        var moving = _compactLayer.Tick(now) | _peekLayer.Tick(now) | _expandedLayer.Tick(now);
        moving |= !(_width.Settled(now) && _height.Settled(now) && _top.Settled(now) && _radius.Settled(now) && _hover.Settled(now, 0.0005) && _nudge.Settled(now));
        if (moving) return true;
        foreach (var spring in new[] { _width, _height, _radius, _top, _hover, _nudge }) spring.Snap(spring.Target);
        Position(_width.Target, _height.Target, _top.Target, _radius.Target);
        _hostScale.ScaleX = _hostScale.ScaleY = _hover.Target; _hostNudge.X = _nudge.Target;
        if (!_model.Expanded) Wake(null);
        return false;
    }

    private void Position(double width, double height, double top, double radius)
    {
        var left = (IslandModel.CanvasWidth - width) / 2;
        // Flush styles have square top corners: the clip continues above the island.
        var above = _model.Floating ? 0 : radius;
        _clip.Rect = new Rect(left, -above, width, height + above); _clip.RadiusX = _clip.RadiusY = radius;
        _compact.Left = left; _hostTop.Y = top; _pet.Follow(left, height);
    }

    private async void SampleBackdrop(double seconds)
    {
        if (_closed || _hidden || _handle == IntPtr.Zero || Density >= 1 && _model.Style == IslandStyle.Notch) return;
        // Measured around the island as it is now, which is still small when it starts to open.
        var now = FrameClock.Now;
        var width = _width.Value(now); var height = _height.Value(now); var top = _top.Value(now);
        int left = (int)(_screen.X + _screen.Width / 2 - width * _scale / 2 - 8 * _scale), y = (int)(_screen.Y + top * _scale),
            across = (int)((width + 16) * _scale), down = (int)((height + 14) * _scale), margin = (int)(40 * _scale);
        // Reading the screen waits for the compositor. Doing it here would hold back the first frames.
        var colors = await System.Threading.Tasks.Task.Run(() => BackdropSampler.Read(left, y, across, down, margin));
        if (colors is null || _closed) return;
        _backdrop = colors; _surface.SetBackdrop(colors, Density, seconds);
    }

    // The pointer

    private bool OverIsland(out Point pointer)
    {
        GetCursorPos(out var p); pointer = new Point(p.X, p.Y);
        var half = _touch.Width / 2 * _scale; var centre = _screen.X + _screen.Width / 2;
        return pointer.X >= centre - half && pointer.X <= centre + half && pointer.Y >= _screen.Y && pointer.Y <= _screen.Y + _touch.Height * _scale;
    }

    // Windows says when the pointer arrives; a light check runs only while it is
    // here, to notice it resting and leaving.
    private void CheckPointer()
    {
        if (_closed || _hidden) { _inside.Stop(); return; }
        var inside = OverIsland(out var pointer);
        if (inside != _pointerInside)
        {
            _pointerInside = inside;
            if (inside) { _collapse.Stop(); _intent = default; _inside.Start(); }
            else
            {
                _inside.Stop();
                if (_model.Expanded && !_model.Pinned) _collapse.Start();
            }
            _model.Hovering = inside;
            SetHover();
        }
        if (inside) ConsiderOpening(pointer); else _inside.Stop();
    }

    private void SetHover()
    {
        var hovering = _model.Hovering && _model.Mode == IslandMode.Compact;
        _surface.Hover(hovering);
        var target = hovering && !Motion.Reduced ? 1.06 : 1;
        if (_hover.Target == target) return;
        _hover.To(target, Motion.Snappy, FrameClock.Now, Motion.Reduced); FrameClock.Run(_frame);
    }

    private void ConsiderOpening(Point pointer)
    {
        if (_model.Mode == IslandMode.Peek && _noticeShown?.Drag is not null) return; // leave it there to be picked up
        if (!_settings.Current.ExpandOnHover || _model.Expanded || FrameClock.Now < _suppressHoverUntil || (GetAsyncKeyState(1) & 0x8000) != 0) return;
        var half = _model.Size.Width / 2 * _scale; var centre = _screen.X + _screen.Width / 2;
        if (_intent.Wants(pointer.X, pointer.Y, centre - half, centre + half, _screen.Y, _model.Mode == IslandMode.Peek, FrameClock.Now)) Expand(false);
    }

    // Files dragged in from other apps

    /// Given to whoever keeps the files, along with whether something is held over the island.
    public event Action<IDataObject>? Received;
    public event Action<bool>? Aimed;
    private bool _aiming;
    private void OnDragOver(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.Effects = !DragOut.Active && ShelfCard.Accepts(args.Data) && _header.Shows(IslandTab.Shelf) ? args.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.Link & args.AllowedEffects : DragDropEffects.None;
        if (args.Effects == DragDropEffects.None || _aiming) return;
        _aiming = true; _collapse.Stop(); Expand(false, IslandTab.Shelf); Aimed?.Invoke(true);
    }
    private void EndAim()
    {
        if (!_aiming) return;
        _aiming = false; Aimed?.Invoke(false);
        if (_model.Expanded && !_model.Pinned) _collapse.Start();
    }
    private void OnDropped(object sender, DragEventArgs args)
    {
        args.Handled = true;
        if (!_aiming) return;
        Received?.Invoke(args.Data); EndAim();
    }

    private void OnClick(object sender, MouseButtonEventArgs args)
    {
        if (_model.Expanded) { _model.Pinned = true; return; }
        // A button on a notice does its own thing.
        if (_model.Mode == IslandMode.Peek && IsInButton(args.OriginalSource as DependencyObject)) return;
        var opened = _model.Mode == IslandMode.Peek ? _noticeShown?.Opened : null;
        Expand(true); opened?.Invoke(); args.Handled = true;
    }
    private static bool IsInButton(DependencyObject? at)
    {
        for (; at is Visual; at = VisualTreeHelper.GetParent(at)) if (at is IslandButton) return true;
        return false;
    }

    private void OnWheel(object sender, MouseWheelEventArgs args)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) OnHorizontalWheel(-args.Delta);
        else if (args.Delta < 0 && !_model.Expanded) Expand(true);
        else if (args.Delta > 0 && _model.Expanded) Collapse();
    }

    private readonly DispatcherTimer _swipeEnd = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private bool _swiped;
    // Rubber-bands the island toward a sideways swipe. Past the threshold it changes song, or tab when open.
    private void OnHorizontalWheel(int delta)
    {
        if (!_model.Expanded && !_media.Active) return;
        if (_swipeEnd.Tag is null) { _swipeEnd.Tag = this; _swipeEnd.Tick += (_, _) => { _swipeEnd.Stop(); _wheelX = 0; _swiped = false; NudgeTo(0, true); }; }
        _swipeEnd.Stop(); _swipeEnd.Start();
        if (_swiped) return;
        _wheelX -= delta * 0.4;
        if (Math.Abs(_wheelX) > 70)
        {
            _swiped = true;
            if (_model.Expanded) { _model.Pinned = true; if (Winisland.Island.Place.Beside(_model.Tab, _wheelX < 0 ? 1 : -1, _header.Shows) is { } beside) Select(beside); }
            else if (_wheelX < 0) _media.Next(); else _media.Previous();
            NudgeTo(0, true); return;
        }
        NudgeTo(_wheelX * 18 / (18 + Math.Abs(_wheelX) * 0.35), true);
    }
    private void NudgeTo(double x, bool spring)
    {
        _surface.Nudge(x, spring);
        if (_nudge.Target == x) return;
        _nudge.To(x, Motion.Morph, FrameClock.Now, Motion.Reduced); FrameClock.Run(_frame);
    }

    // Opening and closing

    public void Expand(bool pinned, IslandTab? tab = null)
    {
        _collapse.Stop();
        if (pinned) _model.Pinned = true;
        if (_model.Expanded) { if (tab is { } other) Select(other); return; }
        SetHidden(false);
        // Open on what it was showing: the notice, the activity, or the music.
        var start = tab ?? (_model.Mode == IslandMode.Peek ? _noticeShown?.Tab : _model.ActivityShown ? _activity?.Tab : null) ?? (_model.MediaActive && _model.MediaPlaying && !_settings.Current.OpenAtHome ? IslandTab.Media : IslandTab.Home);
        _model.Tab = _header.Shows(start) ? start : IslandTab.Home;
        _model.Expanded = true; _model.Peeking = false; _peekTimer.Stop(); Opened?.Invoke();
        _mediaCard.CloseOutputs(animate: false);
        ShowTab(_model.Tab, 0); _header.Select(_model.Tab, false);
        _mediaCard.Update(); Wake(_model.Tab); UpdateCardHeight();
        Refresh(Motion.Grow);
        ListenOutside(true);
        CheckPointer();
    }

    public void Collapse()
    {
        _collapse.Stop();
        if (!_model.Expanded) return;
        _model.Expanded = false; _model.Pinned = false; _model.UserChoseTab = false;
        _suppressHoverUntil = FrameClock.Now + 0.5;
        ListenOutside(false); ReturnKeyboard();
        Refresh(Motion.Shrink);
    }

    // The island never takes the keyboard on its own. A text box borrows it, and it goes back on closing.
    private IntPtr _borrowedFrom;
    public void TakeKeyboard(TextBox box)
    {
        _model.Pinned = true;
        var front = ClipService.GetForegroundWindow();
        if (front != _handle) { _borrowedFrom = front; SetForegroundWindow(_handle); }
        Activate(); box.Focus(); Keyboard.Focus(box);
    }
    private void ReturnKeyboard()
    {
        if (_borrowedFrom == IntPtr.Zero) return;
        if (ClipService.GetForegroundWindow() == _handle) SetForegroundWindow(_borrowedFrom);
        _borrowedFrom = IntPtr.Zero; Keyboard.ClearFocus();
    }

    public void Toggle() { if (_model.Expanded) Collapse(); else Expand(true); }

    public void ShowPeek(double seconds)
    {
        if (_model.Expanded || _model.Hovering || _hidden || _private || !_settings.Current.TrackPeek) return;
        // A song must not push away a notice, least of all a screenshot waiting to be dragged.
        if (_model.Peeking && _noticeShown is not null) return;
        _noticeShown = null; _notice.Visibility = Visibility.Collapsed; _track.Visibility = Visibility.Visible;
        _track.Update(_media); Peek(seconds);
    }

    // Tabs

    internal void Select(IslandTab tab)
    {
        if (tab == _model.Tab) return;
        var forward = Array.IndexOf(Winisland.Island.Place.Order, tab) > Array.IndexOf(Winisland.Island.Place.Order, _model.Tab);
        _model.Tab = tab; _model.UserChoseTab = true;
        _header.Select(tab, true);
        ShowTab(tab, forward ? 1 : -1);
        Wake(tab);
        UpdateCardHeight(); Refresh(Motion.Morph);
    }

    private void UpdateCardHeight() { _model.SubRow = _header.Sub.Taken; _model.CardHeight = Card(_model.Tab) is var card && card == _veil ? 72 : (card as IIslandCard)?.PreferredHeight; }
    private void OnCardLayout() { UpdateCardHeight(); if (_model.Expanded) Refresh(Motion.Morph); }
    private void Wake(IslandTab? tab) { foreach (var (id, view) in _tabs) (view as IIslandCard)?.SetVisible(id == tab); }

    /// <summary>Gives a tab its card.</summary>
    public void AddCard(IslandTab tab, FrameworkElement card)
    {
        card.Visibility = Visibility.Collapsed; _tabs[tab] = card; _cards.Children.Add(card);
        if (card is IIslandCard live) live.LayoutChanged += OnCardLayout;
    }
    internal void DebugOutputs(bool open) { if (open) _mediaCard.OpenOutputs(); else _mediaCard.CloseOutputs(); }

    private FrameworkElement Card(IslandTab tab)
    {
        if (_private && _veil is not null && tab is not (IslandTab.Media or IslandTab.Focus or IslandTab.Devices or IslandTab.Weather or IslandTab.Tools)) return _veil;
        if (_tabs.TryGetValue(tab, out var card)) return card;
        card = new EmptyCard(Glyphs.Timer, "En camino", "Esta parte aún no está lista.") { Height = 100, Visibility = Visibility.Collapsed };
        _tabs[tab] = card; _cards.Children.Add(card);
        return card;
    }

    private readonly Dictionary<FrameworkElement, SpringValue> _slides = new();
    // The new card slides in from the side it lives on while the old one leaves by the other.
    private void ShowTab(IslandTab tab, int direction)
    {
        var next = Card(tab);
        next.VerticalAlignment = VerticalAlignment.Top;
        var distance = _expanded.Width;
        foreach (var card in _veil is null ? _tabs.Values.AsEnumerable() : _tabs.Values.Append(_veil))
        {
            var arriving = card == next;
            if (!arriving && card.Visibility != Visibility.Visible) continue;
            if (!_slides.TryGetValue(card, out var slide))
            {
                var move = new TranslateTransform(); card.RenderTransform = move;
                _slides[card] = slide = new SpringValue(0, x =>
                {
                    move.X = x; card.Opacity = Math.Clamp(1 - Math.Abs(x) / distance, 0, 1);
                    if (Math.Abs(x) >= distance - 0.5) card.Visibility = Visibility.Collapsed;
                }, 0.1);
            }
            if (direction == 0) { slide.Snap(arriving ? 0 : distance); if (arriving) card.Visibility = Visibility.Visible; continue; }
            // A card that is still leaving turns around from where it is.
            if (arriving)
            {
                if (card.Visibility != Visibility.Visible) { slide.Snap(direction * (distance - 1)); card.Visibility = Visibility.Visible; }
                slide.To(0, Motion.Morph);
            }
            else slide.To(-direction * distance, Motion.Morph);
        }
    }

    // Full screen

    /// While other windows are pinned in front, the island goes back above them.
    public bool KeepAbove { get => _keepAbove; set { _keepAbove = value; if (value) Raise(); } }
    private bool _keepAbove;
    private void Raise()
    {
        if (_closed || _handle == IntPtr.Zero) return;
        SetWindowPos(_surface.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); SetWindowPos(_handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    private void OnForegroundChanged()
    {
        if (_closed) return;
        if (_keepAbove) Raise();
        var hide = _settings.Current.HideInFullscreen && !_model.Expanded && NativeMethods.IsFullscreenOn(_settings.Current.MonitorDevice, _handle);
        SetHidden(hide);
        if (!hide && !_model.Expanded) { _settle.Stop(); _settle.Start(); }
    }

    private void SetHidden(bool hide)
    {
        if (hide == _hidden) return;
        _hidden = hide;
        _surface.FadeTo(hide ? 0 : 1); _surface.SetCovered(hide);
        _canvas.IsHitTestVisible = !hide;
        BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(hide ? 0 : 1, TimeSpan.FromSeconds(Motion.Reduced ? 0 : 0.18)));
        if (hide) { _model.Peeking = false; _model.Hovering = _pointerInside = false; _inside.Stop(); Refresh(Motion.Shrink); }
    }

    // Clicks outside and Esc. Only listened to while the island is open, and never taken from other apps.

    private bool _listening;
    private void ListenOutside(bool listen)
    {
        if (listen == _listening || _handle == IntPtr.Zero) return;
        _listening = listen;
        if (listen) { RawInputHub.Click += OnAnyClick; RawInputHub.Key += OnAnyKey; }
        else { RawInputHub.Click -= OnAnyClick; RawInputHub.Key -= OnAnyKey; }
    }
    private void OnAnyClick() { if (!OverIsland(out _)) Dispatcher.BeginInvoke(Collapse); }
    private void OnAnyKey(int key, bool up) { if (key == 0x1B && !up) Dispatcher.BeginInvoke(Collapse); }

    protected override void OnClosed(EventArgs args)
    {
        _closed = true;
        ListenOutside(false);
        foreach (var timer in new[] { _inside, _collapse, _peekTimer, _settle, _swipeEnd }) timer.Stop();
        _settings.Changed -= OnSettingsChanged;
        SystemEvents.PowerModeChanged -= OnPower; SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParameter;
        _fullscreen?.Dispose(); _media.Dispose(); _audio.Dispose(); _source?.RemoveHook(OnMessage);
        base.OnClosed(args);
        _surface.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

}
