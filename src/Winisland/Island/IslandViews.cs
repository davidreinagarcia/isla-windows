using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

// Layout and sizes from Veylit's IslandViews.swift and Cards.swift (MIT, Veylit contributors).

/// <summary>Album art with its hairline, optional app badge and colour glow.</summary>
internal sealed class ArtworkView : Grid
{
    private readonly double _size, _radius;
    private readonly bool _badge;
    private readonly Image _glow = new() { IsHitTestVisible = false, Opacity = 0.55, Stretch = Stretch.Fill };
    private readonly Border _art, _placeholder;
    private readonly Image _placeholderIcon = new(), _badgeImage = new() { IsHitTestVisible = false };
    private readonly TextBlock _note;

    public ArtworkView(double size, double radius, bool badge)
    {
        _size = size; _radius = radius; _badge = badge;
        Width = Height = size; ClipToBounds = false;
        _glow.Width = _glow.Height = size * 2; _glow.Margin = new Thickness(-size / 2, -size / 2 + size * 0.08, -size / 2, -size / 2 - size * 0.08);
        _placeholderIcon.Width = _placeholderIcon.Height = size * 0.55;
        _note = Glyphs.Icon(Glyphs.Music, size * 0.4, Ink.Tertiary);
        _placeholder = new Border
        {
            CornerRadius = new CornerRadius(radius),
            Background = new LinearGradientBrush(Ink.WhiteColor(0.16), Ink.WhiteColor(0.06), 45),
            Child = new Grid { Children = { _note, _placeholderIcon } }
        };
        _art = new Border { CornerRadius = new CornerRadius(radius), SnapsToDevicePixels = false };
        var edge = new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(0.5), BorderBrush = Ink.White(0.1) };
        _badgeImage.Width = _badgeImage.Height = size * 0.36;
        _badgeImage.HorizontalAlignment = HorizontalAlignment.Right; _badgeImage.VerticalAlignment = VerticalAlignment.Bottom;
        _badgeImage.Margin = new Thickness(0, 0, -size * 0.1, -size * 0.1);
        RenderOptions.SetBitmapScalingMode(_badgeImage, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_placeholderIcon, BitmapScalingMode.HighQuality);
        Children.Add(_glow); Children.Add(_placeholder); Children.Add(_art); Children.Add(edge); Children.Add(_badgeImage);
    }

    public void Update(NowPlaying media, bool glow)
    {
        var art = media.Artwork;
        if (art is null) _art.Background = null;
        else if ((_art.Background as ImageBrush)?.ImageSource != art)
        {
            var brush = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            brush.Freeze(); _art.Background = brush;
        }
        _placeholder.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
        _placeholderIcon.Source = media.AppIcon; _note.Visibility = media.AppIcon is null ? Visibility.Visible : Visibility.Collapsed;
        _glow.Source = glow ? media.Glow : null;
        _badgeImage.Source = _badge && art is not null && !media.ArtworkIsIcon ? media.AppIcon : null;
    }
}

/// <summary>The resting island: two wings either side of an empty middle.</summary>
internal sealed class CompactView : Grid
{
    private readonly ArtworkView _art = new(18, 4.5, false);
    private readonly Image _icon = new() { Width = 17, Height = 17 };
    private readonly Grid _leading;
    private readonly ScaleTransform _pop = new(1, 1);
    private readonly TranslateTransform _shift = new();
    /// Where the island starts inside the fixed canvas.
    public double Left { set { _shift.X = value; _endShift.X = -value; } }
    private readonly TranslateTransform _endShift = new();
    private readonly Border _badge = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(4.5) };
    private readonly Grid _end;
    private readonly TextBlock _endText = Glyphs.Label("", 11.5, FontWeights.SemiBold, digits: true);
    private readonly ProgressRing _endRing = new(16), _leadRing = new(15) { Thickness = 2.4 };
    private readonly Bar _level = new(0) { Width = 34, Height = 4, Tint = Ink.Primary, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly SpringValue _levelAt;
    private readonly TextBlock _center = Glyphs.Label("", 12, FontWeights.Medium);
    private readonly SpringValue _endShown;
    private Activity? _activity;
    private readonly SpringValue _shown;

    public CompactView()
    {
        RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
        _leading = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            RenderTransform = new TransformGroup { Children = { _pop, _shift } }, RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0, Children = { _art, _icon, _badge }
        };
        Children.Add(_leading);
        _end = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 11, 0), RenderTransform = _endShift, Opacity = 0, IsHitTestVisible = false, Children = { _endText, _endRing, _level } };
        _center.HorizontalAlignment = HorizontalAlignment.Center; _center.MaxWidth = 150; _center.Opacity = 0; Children.Add(_center);
        _levelAt = new SpringValue(0, value => _level.Set(Math.Clamp(value, 0, 1)), 0.002);
        Children.Add(_end);
        _dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, RenderTransform = _endShift, IsHitTestVisible = false, Children = { _camera, _mic } };
        Children.Add(_dots);
        _dotsShown = new SpringValue(0, value => _dots.Opacity = Math.Clamp(value, 0, 1));
        _endShown = new SpringValue(0, value => _center.Opacity = _end.Opacity = Math.Clamp(value, 0, 1));
        DragOut.Enable(_leading, () => _activity?.Drag?.Invoke(), effect => _activity?.Dropped?.Invoke(effect), ghost: () => _activity?.Picture);
        _shown = new SpringValue(0, value =>
        {
            _leading.Opacity = Math.Clamp(value, 0, 1); _pop.ScaleX = _pop.ScaleY = 0.4 + 0.6 * value;
        });
    }

    private readonly StackPanel _dots;
    private readonly SpringValue _dotsShown;
    private readonly Border _camera = Dot(Ink.FocusColor), _mic = Dot(Ink.AlarmColor);
    private static Border Dot(Color color) => new() { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Ink.Solid(color), Margin = new Thickness(2, 0, 2, 0), Visibility = Visibility.Collapsed };
    /// <summary>Phone style: green while something uses the camera, orange for the microphone.</summary>
    public void SetSensors(bool camera, bool mic)
    {
        if (camera || mic) { _camera.Visibility = camera ? Visibility.Visible : Visibility.Collapsed; _mic.Visibility = mic ? Visibility.Visible : Visibility.Collapsed; }
        _dotsShown.To(camera || mic ? 1 : 0, Motion.Morph);
    }

    public void Update(IslandModel model, NowPlaying media, Activity? activity)
    {
        _dots.Margin = new Thickness(0, 0, model.Kind == CompactKind.Idle ? 9 : 40, 0);
        _activity = model.Kind == CompactKind.Activity ? activity : null;
        _shown.To(model.Kind == CompactKind.Idle ? 0 : 1, Motion.Morph);
        _endShown.To(_activity is { Busy: false } ? 1 : 0, Motion.Morph);
        _leading.Background = _activity?.Drag is null ? null : Brushes.Transparent;
        if (_activity is { } now)
        {
            _art.Visibility = _icon.Visibility = Visibility.Collapsed; _badge.Visibility = Visibility.Visible;
            if (now.Picture is { } picture)
            {
                var fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(fill, BitmapScalingMode.HighQuality);
                _badge.Background = fill; _badge.Child = null;
            }
            else if (now.Ring is { } ring) { _badge.Background = null; if (_badge.Child != _leadRing) _badge.Child = _leadRing; _leadRing.Tint = Ink.Solid(now.Tint); _leadRing.Set(ring); _leadRing.InvalidateVisual(); }
            else { _badge.Background = null; _badge.Child = Glyphs.Icon(now.Glyph, 13, Ink.Solid(now.Tint)); }
            _center.Text = now.Center;
            _level.Visibility = now.Level is null ? Visibility.Collapsed : Visibility.Visible;
            if (now.Level is { } level) { if (_end.Opacity < 0.05) _levelAt.Snap(level); else _levelAt.To(level, Motion.Snappy); }
            _endText.Text = now.Progress is null ? now.Text : ""; _endText.Foreground = _endRing.Tint = Ink.Solid(now.Tint);
            _endRing.Visibility = now.Progress is null ? Visibility.Collapsed : Visibility.Visible;
            if (now.Progress is { } progress) _endRing.Set(progress);
            return;
        }
        if (model.Kind != CompactKind.Media) return;
        _badge.Visibility = Visibility.Collapsed;
        // The cover says what's playing; the app icon stands in when there's no real artwork.
        var cover = media.Artwork is not null && !media.ArtworkIsIcon || media.AppIcon is null;
        _art.Visibility = cover ? Visibility.Visible : Visibility.Collapsed;
        _icon.Visibility = cover ? Visibility.Collapsed : Visibility.Visible;
        _icon.Source = media.AppIcon;
        _art.Update(media, false);
    }
}

/// <summary>What the island grows to say when a new song starts.</summary>
internal sealed class PeekView : Grid
{
    private readonly ArtworkView _art = new(38, 9, false);
    private readonly TextBlock _title = Glyphs.Label("", 13, FontWeights.SemiBold);
    private readonly TextBlock _artist = Glyphs.Label("", 12, FontWeights.Normal, Ink.Secondary);

    public PeekView()
    {
        Height = 60;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) }); // the waveform
        Children.Add(_art);
        _artist.Margin = new Thickness(0, 1, 0, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.M, 0, 0, 0), Children = { _title, _artist } };
        SetColumn(words, 1); Children.Add(words);
    }

    public void Update(NowPlaying media)
    {
        _art.Update(media, true); _title.Text = media.Track.Title; _artist.Text = media.Artist;
    }
}

/// <summary>The spaces on the left; battery and settings on the right.</summary>
internal sealed class HeaderView : Grid
{
    private sealed record Pill(Place Place, IslandButton Button, TextBlock Label, FrameworkElement Icon, Border Dot, SpringValue Width, double Natural);
    private readonly List<Pill> _pills = new();
    private readonly Border _selection = new() { Background = Ink.Selected, CornerRadius = new CornerRadius(12), Height = 24, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TranslateTransform _selectionAt = new();
    private readonly SpringValue _selectionX, _selectionWidth;
    private readonly TextBlock _battery = Glyphs.Label("", 11, FontWeights.SemiBold, Ink.Secondary, digits: true);
    private readonly TextBlock _batteryIcon = Glyphs.Icon("", 14, Ink.Secondary);
    private readonly Border _status;
    private readonly HashSet<IslandTab> _hidden = new(), _badges = new();
    private readonly Dictionary<Place, IslandTab> _last = new();
    private IslandTab _selected = IslandTab.Media;
    public SubTabs Sub { get; } = new();
    public event Action<IslandTab>? TabChosen;
    public event Action? SettingsRequested;

    public HeaderView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); ColumnDefinitions.Add(new ColumnDefinition());
        _selection.RenderTransform = _selectionAt;
        _selectionX = new SpringValue(0, value => _selectionAt.X = value, 0.05);
        _selectionWidth = new SpringValue(30, value => _selection.Width = Math.Max(24, value), 0.05);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var space in Place.All) row.Children.Add(MakePill(space).Button);
        Children.Add(new Border
        {
            Background = Ink.Well, CornerRadius = new CornerRadius(15), Padding = new Thickness(3), Height = 30,
            VerticalAlignment = VerticalAlignment.Center, Child = new Grid { Children = { _selection, row } }
        });
        Sub.Chosen += tab => TabChosen?.Invoke(tab);

        _status = new Border
        {
            Background = Ink.Well, CornerRadius = new CornerRadius(15), Height = 30, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 2, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _battery, _batteryIcon } }
        };
        _batteryIcon.Margin = new Thickness(6, 0, 0, 0);

        var settings = new IslandButton(ButtonLook.Icon, 26, 26, Glyphs.Icon(Glyphs.Settings, 13, Ink.Secondary), "Ajustes");
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { _status, settings } };
        SetColumn(right, 1); Children.Add(right);
    }

    private const double Closed = 32;
    private Pill MakePill(Place space)
    {
        FrameworkElement icon = space.Glyph.Length == 0 ? Glyphs.Play(10) : Glyphs.Icon(space.Glyph, 13, Ink.Primary);
        var label = Glyphs.Label(space.Name, 12, FontWeights.SemiBold);
        label.TextTrimming = TextTrimming.None; label.Margin = new Thickness(5, 0, 0, 0);
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); icon.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Icon, gap, name and 11 points either side.
        var natural = Math.Ceiling(icon.DesiredSize.Width + label.DesiredSize.Width + 22);
        var dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ink.Alarm, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, -4, 0), Visibility = Visibility.Collapsed };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { icon, dot } }, label } };
        var button = new IslandButton(ButtonLook.Tab, Closed, 24, content, space.Name) { Margin = new Thickness(_pills.Count == 0 ? 0 : 2, 0, 0, 0) };
        button.Click += (_, _) => { if (Default(space) is { } tab) TabChosen?.Invoke(tab); };
        button.MouseEnter += (_, _) => Shade(); button.MouseLeave += (_, _) => Shade();
        var pill = new Pill(space, button, label, icon, dot, new SpringValue(Closed, value => button.Width = value, 0.05), natural);
        _pills.Add(pill);
        return pill;
    }

    /// The tab a space opens on: what needs attention, then where it was left.
    private IslandTab? Default(Place space)
    {
        var shown = space.Tabs.Where(Shows).ToArray(); if (shown.Length == 0) return null;
        return space.Tabs.Contains(_selected) ? _selected : shown.Any(_badges.Contains) ? shown.First(_badges.Contains) : _last.TryGetValue(space, out var last) && Shows(last) ? last : shown[0];
    }

    private void Shade() { foreach (var pill in _pills) pill.Icon.Opacity = pill.Place.Tabs.Contains(_selected) || pill.Button.IsMouseOver ? 1 : 0.68; }

    public void SetHidden(IEnumerable<IslandTab> tabs) { _hidden.Clear(); _hidden.UnionWith(tabs); Select(_selected, false); }
    public bool Shows(IslandTab tab) => !_hidden.Contains(tab);
    /// <summary>A small dot on whatever has something new.</summary>
    public void SetBadge(IslandTab tab, bool on) { if (on ? _badges.Add(tab) : _badges.Remove(tab)) Select(_selected, false); }

    public void Select(IslandTab tab, bool animate)
    {
        _selected = tab; _last[Place.Of(tab)] = tab;
        double x = 0;
        foreach (var pill in _pills)
        {
            var shown = pill.Place.Tabs.Any(Shows); var here = pill.Place.Tabs.Contains(tab);
            pill.Button.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            pill.Dot.Visibility = !here && pill.Place.Tabs.Any(one => Shows(one) && _badges.Contains(one)) ? Visibility.Visible : Visibility.Collapsed;
            if (!shown) continue;
            var width = here ? pill.Natural : Closed;
            pill.Label.Visibility = here ? Visibility.Visible : Visibility.Collapsed;
            if (animate) pill.Width.To(width, Motion.Morph); else pill.Width.Snap(width);
            if (here)
            {
                if (animate) { _selectionX.To(x, Motion.Morph); _selectionWidth.To(width, Motion.Morph); }
                else { _selectionX.Snap(x); _selectionWidth.Snap(width); }
            }
            x += width + 2;
        }
        Shade(); Sub.Show(tab, Shows, _badges.Contains, animate);
    }

    public void SetBattery(BatterySnapshot battery)
    {
        _status.Visibility = battery.HasBattery && battery.Percent is not null ? Visibility.Visible : Visibility.Collapsed;
        if (battery.Percent is not { } percent) return;
        _battery.Text = percent + "%";
        _batteryIcon.Text = Glyphs.Battery(percent, battery.PluggedIn);
        _batteryIcon.Foreground = battery.PluggedIn ? Ink.Focus : percent <= 20 ? Ink.Red : Ink.Secondary;
    }
}

internal sealed class EmptyCard : Grid
{
    public EmptyCard(string glyph, string title, string detail)
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); ColumnDefinitions.Add(new ColumnDefinition());
        Children.Add(new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(15), Background = Ink.Fill, Child = Glyphs.Icon(glyph, 22, Ink.Secondary) });
        var second = Glyphs.Label(detail, 12, FontWeights.Normal, Ink.Secondary); second.TextWrapping = TextWrapping.Wrap; second.Margin = new Thickness(0, 3, 0, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.L, 0, 0, 0), Children = { Glyphs.Label(title, 14, FontWeights.SemiBold), second } };
        SetColumn(words, 1); Children.Add(words);
    }
}

/// <summary>Artwork and titles, the scrubber, then volume, transport and output.</summary>
internal sealed class MediaCard : Grid, IIslandCard
{
    private readonly NowPlaying _media;
    private readonly SystemAudio _audio;
    private SpotifyRemote? _spotify;
    private readonly TextBlock _place = Glyphs.Label("", 11, FontWeights.Medium, Ink.Tertiary);
    private readonly ArtworkView _art = new(60, 13, true);
    private readonly TextBlock _title = Glyphs.Label("", 15, FontWeights.SemiBold), _artist = Glyphs.Label("", 13, FontWeights.Normal, Ink.Secondary);
    private readonly TextBlock _elapsed = Glyphs.Label("", 11, FontWeights.Medium, Ink.Tertiary, true), _left = Glyphs.Label("", 11, FontWeights.Medium, Ink.Tertiary, true);
    private readonly CapsuleSlider _scrubber = new("Posición"), _volume = new("Volumen") { Tint = Ink.White(0.9), Width = 78 };
    private readonly TextBlock _speaker = Glyphs.Icon(Glyphs.Volume3, 14, Ink.Secondary), _outputIcon = Glyphs.Icon(Glyphs.Speaker, 14, Ink.Secondary);
    private readonly IslandButton _play, _next, _previous, _mute, _output;
    private readonly FrameworkElement _playIcon = Glyphs.Play(20), _pauseIcon = Glyphs.Pause(20);
    private readonly Grid _player = new(), _progress = new();
    private readonly FrameworkElement _live, _empty;
    private readonly DispatcherTimer _ticker;
    private double? _seeking;
    private readonly StackPanel _outputs = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly TranslateTransform _playerAt = new(), _outputsAt = new();
    private readonly SpringValue _page;
    /// Raised when the card wants a different height or its waveform hidden.
    public event Action? LayoutChanged;
    public bool ChoosingOutput { get; private set; }
    public double? PreferredHeight => ChoosingOutput ? 34 + _outputs.Children.Count * OutputRow - OutputRow : null;
    private const double OutputRow = 46;

    public MediaCard(NowPlaying media, SystemAudio audio)
    {
        _media = media; _audio = audio;
        _player.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60) });
        _player.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) }); // 12 + 14 + 12
        _player.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) }); // the waveform
        var cover = new IslandButton(ButtonLook.Bare, 60, 60, _art, "Abrir la app") { HoverScale = 1.035, Tag = new CornerRadius(13) };
        cover.Click += (_, _) => _media.OpenApp();
        top.Children.Add(cover);
        _artist.Margin = new Thickness(0, 2, 0, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { _title, _artist } };
        SetColumn(words, 1); top.Children.Add(words);
        _player.Children.Add(top);

        _progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) }); _progress.ColumnDefinitions.Add(new ColumnDefinition());
        _progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        SetColumn(_scrubber, 1); SetColumn(_left, 2); _left.HorizontalAlignment = HorizontalAlignment.Right;
        _progress.Children.Add(_elapsed); _progress.Children.Add(_scrubber); _progress.Children.Add(_left);
        _live = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Ink.Red, Margin = new Thickness(0, 0, 6, 0) }, Glyphs.Label("EN DIRECTO", 11, FontWeights.Bold, Ink.Secondary) }
        };
        SetRow(_progress, 1); SetRow(_live, 1); _player.Children.Add(_progress); _player.Children.Add(_live);
        _scrubber.Dragging += value => { _seeking = value * _media.Track.Duration.TotalSeconds; ShowTime(); };
        _scrubber.Committed += value => { _media.Seek(value * _media.Track.Duration.TotalSeconds); _seekUntil = Environment.TickCount64 + 900; _seeking = value * _media.Track.Duration.TotalSeconds; ShowTime(); };

        var controls = new Grid(); SetRow(controls, 2); _player.Children.Add(controls);
        _mute = new IslandButton(ButtonLook.Icon, 28, 28, _speaker, "Silenciar"); _mute.Click += (_, _) => { if (Far is null) _audio.ToggleMute(); else _spotify!.ToggleMute(); };
        _volume.Margin = new Thickness(6, 0, 0, 0); _volume.Dragging += value => { if (Far is null) _audio.SetVolume(value); else _spotify!.SetVolume(value); };
        controls.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Children = { _mute, _volume } });
        _previous = new IslandButton(ButtonLook.Icon, 34, 34, Glyphs.Back(14), "Anterior"); _previous.Click += (_, _) => _media.Previous();
        _next = new IslandButton(ButtonLook.Icon, 34, 34, Glyphs.Forward(14), "Siguiente"); _next.Click += (_, _) => _media.Next();
        _play = new IslandButton(ButtonLook.Icon, 38, 38, new Grid { Children = { _playIcon, _pauseIcon } }, "Reproducir") { Margin = new Thickness(14, 0, 14, 0) };
        _play.Click += (_, _) => _media.Toggle();
        controls.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _previous, _play, _next } });
        _output = new IslandButton(ButtonLook.Icon, 28, 28, _outputIcon, "Salida de audio") { HorizontalAlignment = HorizontalAlignment.Right };
        _output.Click += (_, _) => OpenOutputs();
        controls.Children.Add(_output);
        // Which speaker the volume belongs to, when it is not this computer's.
        _place.HorizontalAlignment = HorizontalAlignment.Right; _place.Margin = new Thickness(0, 0, 34, 0); _place.MaxWidth = 116; _place.IsHitTestVisible = false; controls.Children.Add(_place);

        _empty = new EmptyCard(Glyphs.Music, "No suena nada", "Pon algo en Spotify, el navegador o cualquier reproductor.");
        Children.Add(_player); Children.Add(_empty); Children.Add(_outputs);
        _player.RenderTransform = _playerAt; _outputs.RenderTransform = _outputsAt;
        // The list of outputs takes the player's place, like another page of the same card.
        _page = new SpringValue(0, page =>
        {
            const double distance = 488;
            _playerAt.X = -distance * 0.35 * page; _outputsAt.X = distance * (1 - page);
            _player.Opacity = Math.Clamp(1 - page * 1.4, 0, 1); _outputs.Opacity = Math.Clamp(page * 1.4 - 0.4, 0, 1);
            _outputs.Visibility = page > 0.001 ? Visibility.Visible : Visibility.Collapsed;
            _player.IsHitTestVisible = page < 0.5; _outputs.IsHitTestVisible = page >= 0.5;
        });
        // Moving the bar by less than a third of a pixel at a time reads as continuous.
        _ticker = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(200) };
        _ticker.Tick += (_, _) => ShowTime();
    }

    private long _seekUntil;

    public void Use(SpotifyRemote spotify) { _spotify = spotify; spotify.Changed += OutputsChanged; }
    /// Spotify sounding on another device, or null when the Windows volume is the right one.
    private SpotifyDevice? Far => _media.FromSpotify && _spotify is { Elsewhere: true } ? _spotify.Device : null;

    /// The clock only runs while the card can be seen and time is passing.
    public void SetVisible(bool visible)
    {
        _visible = visible; _spotify?.Watch(visible && _media.FromSpotify);
        if (visible && _media.Track.IsPlaying) { ShowTime(); _ticker.Start(); } else _ticker.Stop();
    }
    private bool _visible;

    public void Update()
    {
        var track = _media.Track;
        _empty.Visibility = _media.Active ? Visibility.Collapsed : Visibility.Visible;
        _player.Visibility = _media.Active ? Visibility.Visible : Visibility.Collapsed;
        _art.Update(_media, true);
        _title.Text = track.Title;
        _artist.Inlines.Clear();
        _artist.Inlines.Add(_media.Artist);
        if (track.Album.Length > 0 && track.Album != track.Title)
        {
            _artist.Inlines.Add(new System.Windows.Documents.Run("  ·  ") { Foreground = Ink.Quaternary });
            _artist.Inlines.Add(new System.Windows.Documents.Run(track.Album) { Foreground = Ink.Tertiary });
        }
        _playIcon.Visibility = track.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
        _pauseIcon.Visibility = track.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(_play, track.IsPlaying ? "Pausar" : "Reproducir");
        _play.IsEnabled = track.CanToggle; _next.IsEnabled = track.CanNext; _previous.IsEnabled = track.CanPrevious; _scrubber.IsEnabled = track.CanSeek;
        var timed = track.Duration > TimeSpan.Zero;
        _progress.Visibility = timed ? Visibility.Visible : Visibility.Hidden; _live.Visibility = timed ? Visibility.Hidden : Visibility.Visible;
        ShowTime(); SetVisible(_visible); UpdateAudio();
    }

    public void UpdateAudio()
    {
        var far = Far; var level = far?.Volume ?? _audio.Volume; var silent = far is null && _audio.Muted || level < 0.001;
        if (!_volume.IsDragging) _volume.Value = silent ? 0 : level;
        _volume.IsEnabled = _mute.IsEnabled = far?.CanSet ?? _audio.Available;
        _place.Text = far?.Name ?? ""; _place.Visibility = far is null ? Visibility.Collapsed : Visibility.Visible;
        _speaker.Text = silent ? Glyphs.Mute : level < 0.34 ? Glyphs.Volume1 : level < 0.67 ? Glyphs.Volume2 : Glyphs.Volume3;
        _speaker.Foreground = silent ? Ink.Tertiary : Ink.Secondary;
        _outputIcon.Text = far is null ? _audio.CurrentGlyph : Glyphs.Speaker;
    }

    private void ShowTime()
    {
        var total = _media.Track.Duration.TotalSeconds;
        if (total <= 0) return;
        // After a seek, hold the chosen place until the player reports it.
        if (!_scrubber.IsDragging && Environment.TickCount64 > _seekUntil) _seeking = null;
        var now = _seeking ?? _media.Elapsed;
        _elapsed.Text = Clock(now); _left.Text = "−" + Clock(total - now);
        if (!_scrubber.IsDragging) _scrubber.Value = now / total;
    }

    internal static string Clock(double seconds)
    {
        var n = (int)Math.Max(0, double.IsFinite(seconds) ? seconds : 0);
        return n >= 3600 ? $"{n / 3600}:{n / 60 % 60:00}:{n % 60:00}" : $"{n / 60}:{n % 60:00}";
    }

    internal void OpenOutputs()
    {
        FillOutputs(); ChoosingOutput = true;
        _page.To(1, Motion.Morph); LayoutChanged?.Invoke();
    }

    public void CloseOutputs(bool animate = true)
    {
        if (!ChoosingOutput) return;
        ChoosingOutput = false;
        if (animate) _page.To(0, Motion.Morph); else _page.Snap(0);
        LayoutChanged?.Invoke();
    }

    /// The device changed under us, or an output was plugged in.
    public void OutputsChanged()
    {
        UpdateAudio();
        if (!ChoosingOutput) return;
        FillOutputs(); LayoutChanged?.Invoke();
    }

    private void FillOutputs()
    {
        _outputs.Children.Clear();
        var back = new IslandButton(ButtonLook.Icon, 26, 26, Glyphs.Icon("", 11, Ink.Secondary), "Volver al reproductor") { HorizontalAlignment = HorizontalAlignment.Left };
        back.Click += (_, _) => CloseOutputs();
        var title = Glyphs.Label("Salida de audio", 13, FontWeights.SemiBold); title.Margin = new Thickness(34, 0, 0, 0);
        _outputs.Children.Add(new Grid { Height = 26, Margin = new Thickness(0, 0, 0, 8), Children = { back, title } });
        var far = Far; if (far is not null) _outputs.Children.Add(OutputButton(new AudioOutput("", far.Name, Glyphs.Speaker, true)));
        foreach (var output in _audio.Outputs().Take(far is null ? 6 : 5)) _outputs.Children.Add(OutputButton(far is null ? output : output with { Current = false }));
    }

    private IslandButton OutputButton(AudioOutput output)
    {
        var (name, kind) = output.Id.Length == 0 ? (output.Name, "Suena aquí. Se cambia desde Spotify") : SystemAudio.Split(output.Name);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        row.Children.Add(Glyphs.Icon(output.Glyph, 16, output.Current ? Ink.Primary : Ink.Secondary));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Glyphs.Label(name, 13, FontWeights.Medium) } };
        if (kind.Length > 0) words.Children.Add(Glyphs.Label(kind, 11, FontWeights.Normal, Ink.Secondary));
        SetColumn(words, 1); row.Children.Add(words);
        if (output.Current) { var check = Glyphs.Icon(Glyphs.Check, 12, Ink.Focus); SetColumn(check, 2); row.Children.Add(check); }
        var button = new IslandButton(ButtonLook.Row, double.NaN, OutputRow - 4, row, output.Name) { Margin = new Thickness(0, 0, 0, 4) };
        button.SetRest(output.Current ? 0.13 : 0.05);
        button.Click += (_, _) => { if (!output.Current) _audio.SetDefault(output.Id); CloseOutputs(); };
        return button;
    }
}
