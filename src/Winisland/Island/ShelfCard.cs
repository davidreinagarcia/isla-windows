using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Winisland.Services;
using Path = System.IO.Path;

namespace Winisland.Island;

// Tiles and empty state from Veylit's Cards.swift (MIT, Veylit contributors).

/// <summary>Files and screenshots kept at hand. Drop them in, drag them out.</summary>
internal sealed class ShelfCard : Grid, IIslandCard
{
    private readonly FileShelf _shelf;
    private readonly ShotKeeper _shots;
    private readonly Func<bool> _moves;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
    private readonly Grid _filled = new();
    private readonly Grid _empty = new() { Height = 100 };
    private readonly Rectangle _outline = new() { RadiusX = 16, RadiusY = 16, StrokeDashArray = new DoubleCollection { 5, 4 }, StrokeThickness = 1, Stroke = Ink.White(0.18), Fill = Ink.White(0.02) };
    private readonly TextBlock _count = Glyphs.Label("", 11, FontWeights.Normal, Ink.Secondary);
    private readonly IslandButton _all;
    private bool _visible;
    public event Action? LayoutChanged;

    public ShelfCard(FileShelf shelf, ShotKeeper shots, Func<bool> moves)
    {
        _shelf = shelf; _shots = shots; _moves = moves;
        var icon = Glyphs.Icon(Glyphs.Tray, 22, Ink.Secondary);
        var title = Glyphs.Label("Suelta archivos en la isla", 14, FontWeights.SemiBold); title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 8, 0, 4);
        var detail = Glyphs.Label("Se quedan a mano. Tus capturas también llegan aquí.", 12, FontWeights.Normal, Ink.Secondary); detail.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Children.Add(_outline); _empty.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { icon, title, detail } });

        _filled.RowDefinitions.Add(new RowDefinition()); _filled.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
        var scroller = new ScrollViewer { Content = _row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        scroller.PreviewMouseWheel += (_, args) => { scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - args.Delta * 0.6); args.Handled = true; };
        _filled.Children.Add(scroller);
        _all = IslandButton.Chip("Arrastrar todo", () => { }); DragOut.Enable(_all, () => PackFiles(_shelf.Items.Select(item => item.Path)), allowed: Allowed);
        var clear = IslandButton.Chip("Vaciar", () => { foreach (var shot in _shots.Shots.ToArray()) _shots.Dismiss(shot); _shelf.Clear(); }); clear.Margin = new Thickness(8, 0, 0, 0);
        var foot = new Grid { Children = { _count, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _all, clear } } } };
        SetRow(foot, 1); _filled.Children.Add(foot);
        Children.Add(_empty); Children.Add(_filled);
        _shelf.Items.CollectionChanged += (_, _) => Refresh(); _shots.Changed += Refresh;
        Refresh();
    }

    private bool IsEmpty => _shelf.Items.Count == 0 && _shots.Shots.Count == 0;
    public double? PreferredHeight => IsEmpty ? 100 : 136;
    public void SetVisible(bool visible) { if (visible == _visible) return; _visible = visible; if (visible) Refresh(); else _row.Children.Clear(); }

    /// Lights up while something is held over the island.
    public void Aim(bool on) { _outline.Stroke = Ink.White(on ? 0.5 : 0.18); _outline.Fill = Ink.White(on ? 0.06 : 0.02); }

    private void Refresh()
    {
        _empty.Visibility = IsEmpty ? Visibility.Visible : Visibility.Collapsed; _filled.Visibility = IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        Height = PreferredHeight!.Value; LayoutChanged?.Invoke();
        if (!_visible) return;
        _row.Children.Clear();
        foreach (var shot in _shots.Shots) _row.Children.Add(ShotTile(shot));
        foreach (var item in _shelf.Items) _row.Children.Add(FileTile(item));
        var count = _shelf.Items.Count + _shots.Shots.Count;
        _count.Text = count == 1 ? "1 elemento · arrástralo a donde quieras" : $"{count} elementos · arrástralos a donde quieras";
        _all.Visibility = _shelf.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private DragDropEffects Allowed() => _moves() ? DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link : DragDropEffects.Copy | DragDropEffects.Link;
    private static IDataObject? PackFiles(IEnumerable<string> paths)
    {
        var there = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray(); if (there.Length == 0) return null;
        var list = new System.Collections.Specialized.StringCollection(); list.AddRange(there);
        var data = new DataObject(); data.SetFileDropList(list); return data;
    }

    private static Grid Tile(FrameworkElement content, double width, string name, Action remove, Action open)
    {
        var scale = new ScaleTransform(1, 1); var grow = new SpringValue(1, value => scale.ScaleX = scale.ScaleY = value, 0.0005);
        var plate = new Border { CornerRadius = new CornerRadius(14), Background = Ink.Fill, Child = content };
        var close = new IslandButton(ButtonLook.Icon, 18, 18, Glyphs.Icon(Glyphs.Close, 7.5), "Quitar " + name) { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -4, 0), Visibility = Visibility.Hidden };
        close.SetRest(0.35); close.Click += (_, _) => remove();
        var tile = new Grid { Width = width, Margin = new Thickness(0, 0, Gaps.S, 0), RenderTransform = scale, RenderTransformOrigin = new Point(0.5, 0.5), Children = { plate, close } };
        tile.MouseEnter += (_, _) => { plate.Background = Ink.FillHover; close.Visibility = Visibility.Visible; grow.To(1.04, Motion.Snappy); };
        tile.MouseLeave += (_, _) => { plate.Background = Ink.Fill; close.Visibility = Visibility.Hidden; grow.To(1, Motion.Snappy); };
        tile.MouseLeftButtonDown += (_, args) => { if (args.ClickCount == 2) open(); };
        System.Windows.Automation.AutomationProperties.SetName(tile, name);
        return tile;
    }

    private Grid FileTile(ShelfItem item)
    {
        var picture = new Image { Width = 40, Height = 40 }; RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality); _ = Load();
        async System.Threading.Tasks.Task Load() => picture.Source = await SourceApp.FileIconAsync(item.Path);
        var name = new TextBlock { Text = item.Name, FontFamily = Fonts.Ui, FontSize = 10, FontWeight = FontWeights.Medium, Foreground = Ink.Secondary, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Height = 26, Width = 70, Margin = new Thickness(0, 4, 0, 0) };
        var tile = Tile(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { picture, name } }, 82, item.Name, () => _shelf.Remove(item), () => Open(item.Path));
        DragOut.Enable(tile, () => PackFiles(new[] { item.Path }), ghost: () => picture.Source, allowed: Allowed);
        return tile;
    }

    private Grid ShotTile(HeldShot shot)
    {
        var thumb = _shots.Thumb(shot);
        var picture = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(4) };
        if (thumb is not null) { var fill = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(fill, BitmapScalingMode.HighQuality); picture.Background = fill; }
        var tile = Tile(picture, Math.Clamp(86.0 * shot.Width / Math.Max(1, shot.Height), 82, 160), "Captura", () => _shots.Dismiss(shot), () => Open(shot.Path));
        DragOut.Enable(tile, () => _shots.Pack(shot), effect => _shots.Dropped(shot, effect), ghost: () => thumb);
        return tile;
    }

    private static void Open(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Error("Open a shelf file", ex); }
    }

    // Taking things in

    public static bool Accepts(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent("FileGroupDescriptorW") && data.GetDataPresent("FileContents");

    /// <summary>Files by their path; pictures dragged from a browser are saved first.</summary>
    public static string[] Take(IDataObject data, string folder)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) return files;
        if (data.GetData("FileGroupDescriptorW") is not MemoryStream names || data.GetData("FileContents") is not MemoryStream contents) return Array.Empty<string>();
        var name = VirtualName(names.ToArray()); if (name is null) return Array.Empty<string>();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        File.WriteAllBytes(path, contents.ToArray());
        return new[] { path };
    }

    /// The first name in a FILEGROUPDESCRIPTORW, stripped of anything that could lead outside the folder.
    internal static string? VirtualName(byte[] descriptor)
    {
        if (descriptor.Length < 76 + 2) return null;
        var name = Encoding.Unicode.GetString(descriptor, 76, Math.Min(520, descriptor.Length - 76) & ~1).Split('\0')[0];
        name = name[(name.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        name = name.Trim(' ', '.');
        return name.Length == 0 ? null : name.Length > 120 ? name[^120..] : name;
    }
}
