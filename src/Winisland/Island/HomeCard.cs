using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Winisland.Island;

/// <summary>One thing worth a glance. Click it and the island goes to its tab.</summary>
internal sealed record Tile(IslandTab Tab, string Glyph, Color Tint, string Caption, string Title, string Detail)
{
    public FrameworkElement? Art { get; init; }
    public double? Progress { get; init; }
    /// Needs attention today: the tile takes some of its colour.
    public bool Hot { get; init; }
}

/// <summary>A round switch or action, like the ones in a phone's control centre.</summary>
internal sealed record Quick(string Name, string Glyph, Color Tint, Func<bool> On, Action Run);

/// <summary>The first page: what is playing, a tile for each thing going on, and the actions within reach.</summary>
internal sealed class HomeCard : StackPanel, IIslandCard
{
    private const double TileHeight = 56, Gap = 8, QuickHeight = 58, MediaHeight = 56;
    private readonly NowPlaying _media;
    private readonly Func<IEnumerable<Tile>> _tiles;
    private readonly IReadOnlyList<Quick> _quick;
    private bool _visible, _queued;
    public double? PreferredHeight { get; private set; } = 200;
    public event Action? LayoutChanged;
    public event Action<IslandTab>? Opened;

    public HomeCard(NowPlaying media, Func<IEnumerable<Tile>> tiles, IReadOnlyList<Quick> quick)
    {
        _media = media; _tiles = tiles; _quick = quick; _media.Changed += Poke; Measure();
    }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) Refresh(); }

    /// <summary>Something a tile shows has changed. Many changes at once are one redraw.</summary>
    public void Poke()
    {
        if (_queued) return;
        _queued = true; Dispatcher.BeginInvoke(() => { _queued = false; if (_visible) Refresh(); else Measure(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private double Measure()
    {
        var rows = (_tiles().Count() + 1) / 2; var height = (_media.Active ? MediaHeight + Gap : 0) + rows * (TileHeight + Gap) + QuickHeight;
        if (height != PreferredHeight) { PreferredHeight = height; LayoutChanged?.Invoke(); }
        return Height = height;
    }

    private void Refresh()
    {
        Measure(); Children.Clear();
        if (_media.Active) Children.Add(Playing());
        var tiles = _tiles().ToArray();
        for (var i = 0; i < tiles.Length; i += 2)
        {
            var row = new Grid { Height = TileHeight, Margin = new Thickness(0, 0, 0, Gap) };
            row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) }); row.ColumnDefinitions.Add(new ColumnDefinition());
            var first = Draw(tiles[i]); row.Children.Add(first);
            if (i + 1 < tiles.Length) { var second = Draw(tiles[i + 1]); Grid.SetColumn(second, 2); row.Children.Add(second); } else Grid.SetColumnSpan(first, 3);
            Children.Add(row);
        }
        var actions = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Height = QuickHeight };
        foreach (var quick in _quick) actions.Children.Add(Draw(quick));
        Children.Add(actions);
    }

    private IslandButton Playing()
    {
        var art = new ArtworkView(38, 9, false); art.Update(_media, false); art.Margin = new Thickness(9, 0, 0, 0);
        var row = new Grid(); foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), Children = { Glyphs.Label(_media.Track.Title, 13, FontWeights.SemiBold), Glyphs.Label(_media.Artist, 12, FontWeights.Normal, Ink.Secondary) } };
        var toggle = new IslandButton(ButtonLook.Icon, 34, 34, _media.Track.IsPlaying ? Glyphs.Pause(13) : Glyphs.Play(13), _media.Track.IsPlaying ? "Pausar" : "Reproducir"); toggle.Click += (_, args) => { args.Handled = true; _media.Toggle(); };
        var next = new IslandButton(ButtonLook.Icon, 34, 34, Glyphs.Forward(11), "Siguiente") { IsEnabled = _media.Track.CanNext }; next.Click += (_, args) => { args.Handled = true; _media.Next(); };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Children = { toggle, next } };
        Grid.SetColumn(words, 1); Grid.SetColumn(controls, 2); row.Children.Add(art); row.Children.Add(words); row.Children.Add(controls);
        var plate = Plate(row, "Sonando", IslandTab.Media, false, default); plate.Height = MediaHeight; plate.Margin = new Thickness(0, 0, 0, Gap); return plate;
    }

    private IslandButton Draw(Tile tile)
    {
        var tint = Ink.Solid(tile.Tint); var row = new Grid();
        foreach (var width in new[] { new GridLength(48), new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        FrameworkElement art = tile.Art ?? new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Ink.Solid(Color.FromArgb(40, tile.Tint.R, tile.Tint.G, tile.Tint.B)), Child = Glyphs.Icon(tile.Glyph, 14, tint) };
        art.HorizontalAlignment = HorizontalAlignment.Center; art.VerticalAlignment = VerticalAlignment.Center; art.Margin = new Thickness(5, 0, 0, 0); row.Children.Add(art);
        var title = Glyphs.Label(tile.Title, 12.5, FontWeights.SemiBold); title.Margin = new Thickness(0, 1, 0, 0);
        var caption = Glyphs.Label(tile.Detail.Length > 0 ? $"{tile.Caption} · {tile.Detail}" : tile.Caption, 11, FontWeights.Medium, tile.Hot ? tint : Ink.Tertiary);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0), Children = { caption, title } }; Grid.SetColumn(words, 1); row.Children.Add(words);
        if (tile.Progress is { } progress) { var ring = new ProgressRing(20) { Tint = tint, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }; ring.Set(progress, false); Grid.SetColumn(ring, 2); row.Children.Add(ring); }
        return Plate(row, $"{tile.Caption}: {tile.Title}", tile.Tab, tile.Hot, tile.Tint);
    }

    private IslandButton Plate(UIElement content, string name, IslandTab tab, bool hot, Color tint)
    {
        var inside = new Grid { Children = { new Border { CornerRadius = new CornerRadius(16), IsHitTestVisible = false, Background = hot ? Ink.Solid(Color.FromArgb(34, tint.R, tint.G, tint.B)) : null }, content } };
        var button = new IslandButton(ButtonLook.Row, double.NaN, double.NaN, inside, name) { Tag = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        button.SetRest(0.08); button.Click += (_, _) => Opened?.Invoke(tab); return button;
    }

    private UIElement Draw(Quick quick)
    {
        var on = quick.On(); var icon = Glyphs.Icon(quick.Glyph, 15, on ? Ink.Solid(Colors.Black) : Ink.Primary);
        var disc = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = on ? Ink.Solid(quick.Tint) : Ink.White(0.12), Child = icon };
        var name = Glyphs.Label(quick.Name, 10.5, FontWeights.Medium, on ? Ink.Primary : Ink.Secondary); name.HorizontalAlignment = HorizontalAlignment.Center; name.Margin = new Thickness(0, 4, 0, 0);
        var button = new IslandButton(ButtonLook.Bare, 74, QuickHeight, new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Children = { disc, name } }, quick.Name) { HoverScale = 1.06, HorizontalAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => { quick.Run(); Poke(); }; return button;
    }
}
