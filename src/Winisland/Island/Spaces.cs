using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Winisland.Island;

/// <summary>A place in the island. Related tabs share one, so the top row stays short however much the island learns to do.</summary>
internal sealed record Place(string Name, string Glyph, IslandTab[] Tabs)
{
    public static readonly Place[] All =
    {
        new("Inicio", "", new[] { IslandTab.Home }),
        new("Sonando", "", new[] { IslandTab.Media }),
        new("Día", Glyphs.Calendar, new[] { IslandTab.Today, IslandTab.Weather, IslandTab.Focus }),
        new("Guardado", Glyphs.Clips, new[] { IslandTab.Clips, IslandTab.Shelf, IslandTab.Undo }),
        new("Avisos", "", new[] { IslandTab.Notices }),
        new("Claude", Glyphs.Spark, new[] { IslandTab.Claude }),
        new("Herramientas", "", new[] { IslandTab.Tools, IslandTab.Devices, IslandTab.Desktops })
    };
    /// Every tab, left to right, the way the cards slide.
    public static readonly IslandTab[] Order = All.SelectMany(place => place.Tabs).ToArray();
    public static Place Of(IslandTab tab) => All.First(place => place.Tabs.Contains(tab));
    public static string NameOf(IslandTab tab) => tab switch
    {
        IslandTab.Home => "Inicio", IslandTab.Media => "Sonando", IslandTab.Today => "Agenda", IslandTab.Weather => "Tiempo", IslandTab.Focus => "Enfoque",
        IslandTab.Clips => "Copias", IslandTab.Shelf => "Bandeja", IslandTab.Undo => "Deshacer", IslandTab.Notices => "Avisos", IslandTab.Claude => "Claude",
        IslandTab.Tools => "Acciones", IslandTab.Devices => "Dispositivos", _ => "Escritorios"
    };
    /// <summary>The next tab that exists on that side, or null at the end.</summary>
    public static IslandTab? Beside(IslandTab tab, int step, Func<IslandTab, bool> shows)
    {
        for (var at = Array.IndexOf(Order, tab) + step; at >= 0 && at < Order.Length; at += step) if (shows(Order[at])) return Order[at];
        return null;
    }
}

/// <summary>The second level: the names of the tabs in one place. Not there when the place has only one.</summary>
internal sealed class SubTabs : Grid
{
    public const double Row = 26, Gap = 8;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly Border _pill = new() { Height = Row, CornerRadius = new CornerRadius(Row / 2), Background = Ink.White(0.12), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TranslateTransform _at = new();
    private readonly SpringValue _x, _width, _open;
    private readonly List<(IslandTab Tab, IslandButton Button, TextBlock Name, double Width)> _names = new();
    private string _signature = "";
    public event Action<IslandTab>? Chosen;
    /// What it takes from the card: its row and the gap above it, or nothing.
    public double Taken { get; private set; }

    public SubTabs()
    {
        Height = 0; ClipToBounds = true; _pill.RenderTransform = _at;
        _x = new SpringValue(0, x => _at.X = x, 0.05); _width = new SpringValue(20, width => _pill.Width = Math.Max(1, width), 0.05);
        _open = new SpringValue(0, value => { Height = Math.Max(0, value); Opacity = Math.Clamp(value / (Row + Gap), 0, 1); }, 0.05);
        Children.Add(new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = Row, Children = { _pill, _row } });
    }

    public void Show(IslandTab tab, Func<IslandTab, bool> shows, Func<IslandTab, bool> badge, bool animate)
    {
        var tabs = Place.Of(tab).Tabs.Where(shows).ToArray(); var needed = tabs.Length > 1;
        Taken = needed ? Row + Gap : 0;
        if (animate) _open.To(Taken, Motion.Morph); else _open.Snap(Taken);
        if (!needed) return;
        var signature = string.Join('|', tabs.Select(one => one + (badge(one) ? "!" : ""))); var same = signature == _signature;
        if (!same)
        {
            _signature = signature; _row.Children.Clear(); _names.Clear();
            foreach (var one in tabs)
            {
                var name = Glyphs.Label(Place.NameOf(one), 12, FontWeights.SemiBold); name.TextTrimming = TextTrimming.None;
                var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { name } };
                if (badge(one)) content.Children.Add(new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ink.Alarm, Margin = new Thickness(5, 0, 0, 0) });
                content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); var width = Math.Ceiling(content.DesiredSize.Width) + 24;
                var button = new IslandButton(ButtonLook.Tab, width, Row, content, name.Text) { ToolTip = null };
                button.Click += (_, _) => Chosen?.Invoke(one); _names.Add((one, button, name, width)); _row.Children.Add(button);
            }
        }
        double x = 0;
        foreach (var entry in _names)
        {
            entry.Name.Opacity = entry.Tab == tab ? 1 : 0.6;
            if (entry.Tab == tab) { if (animate && same) { _x.To(x, Motion.Morph); _width.To(entry.Width, Motion.Morph); } else { _x.Snap(x); _width.Snap(entry.Width); } }
            x += entry.Width;
        }
    }
}
