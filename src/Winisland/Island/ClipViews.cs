using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Winisland.Services;

namespace Winisland.Island;

// Layout from Veylit's ClipsCard.swift, ClipboardBoard.swift and ClipPreviews.swift (MIT, Veylit contributors).

internal static class ClipLook
{
    public static Color Tint(ClipItem item) => item.Kind switch
    {
        ClipKind.Text => Color.FromRgb(115, 168, 255), ClipKind.Link => Color.FromRgb(89, 219, 209), ClipKind.Image => Color.FromRgb(255, 140, 184),
        ClipKind.File => Color.FromRgb(255, 184, 92), _ => ClipSense.Color(item.Text) ?? Colors.HotPink
    };
    public static string Glyph(ClipKind kind) => kind switch { ClipKind.Text => "", ClipKind.Link => "", ClipKind.Image => "", ClipKind.File => "", _ => "" };

    public static string When(DateTimeOffset date)
    {
        var ago = DateTimeOffset.Now - date;
        return ago.TotalMinutes < 1 ? "Ahora mismo" : ago.TotalMinutes < 60 ? $"Hace {(int)ago.TotalMinutes} min" : date.LocalDateTime.Date == DateTime.Today ? date.LocalDateTime.ToString("H:mm")
            : date.LocalDateTime.Date == DateTime.Today.AddDays(-1) ? "Ayer, " + date.LocalDateTime.ToString("H:mm") : date.LocalDateTime.ToString("d MMM, H:mm");
    }
    public static string Day(ClipItem item) => item.Pinned ? "Fijado" : item.Date.LocalDateTime.Date == DateTime.Today ? "Hoy" : item.Date.LocalDateTime.Date == DateTime.Today.AddDays(-1) ? "Ayer"
        : item.Date.LocalDateTime.ToString("dddd, d 'de' MMMM");
}

/// <summary>The little picture beside a copy.</summary>
internal sealed class ClipThumb : Border
{
    private Guid _shown;
    public ClipThumb(double size) { Width = Height = size; CornerRadius = new CornerRadius(8); }

    public void Show(ClipItem item, ClipStore store)
    {
        _shown = item.Id;
        var tint = ClipLook.Tint(item);
        Background = Ink.Solid(item.Kind == ClipKind.Color ? tint : Color.FromArgb(36, tint.R, tint.G, tint.B));
        Child = item.Kind == ClipKind.Color ? null : Glyphs.Icon(ClipLook.Glyph(item.Kind), Width * 0.42, Ink.Solid(tint));
        if (item.Kind == ClipKind.Image && store.Thumb(item, thumb => { if (_shown == item.Id) Fill(thumb); }) is { } ready) Fill(ready);
        else if (item.Kind == ClipKind.File) _ = ShowIcon(item);
    }
    private void Fill(BitmapSource picture)
    {
        var brush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality); brush.Freeze();
        Background = brush; Child = null;
    }
    private async Task ShowIcon(ClipItem item)
    {
        var icon = await SourceApp.FileIconAsync(item.Files[0]);
        if (icon is null || _shown != item.Id) return;
        Background = null; var image = new Image { Source = icon, Width = Width * 0.9, Height = Width * 0.9 }; RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality); Child = image;
    }
}

/// <summary>The island's clipboard tab: the latest copies, ready to paste with a click.</summary>
internal sealed class ClipsCard : Grid, IIslandCard
{
    private const double RowHeight = 44;
    public const double CardHeight = RowHeight * 3 + 8 + Gaps.S + 26;
    private readonly ClipService _clips;
    private readonly StackPanel _list = new();
    private readonly EmptyCard _empty = new(Glyphs.Clips, "Aún no has copiado nada", "Copia algo con Ctrl+C y te esperará aquí.") { VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _filled = new();
    private readonly TextBlock _hint = Glyphs.Label("", 11, FontWeights.Normal, Ink.Secondary);
    private readonly IslandButton _queue;
    private readonly TextBlock _queueLabel = Glyphs.Label("Cola", 12, FontWeights.SemiBold);
    private bool _visible, _stale = true;
    public double? PreferredHeight => _clips.Store.Items.Count == 0 ? 100 : CardHeight;
    public event Action? LayoutChanged;
    public event Action? PasteStarted;
    public event Action? BoardRequested;

    public ClipsCard(ClipService clips, Func<string> shortcut)
    {
        _clips = clips;
        _filled.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowHeight * 3 + 8) }); _filled.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26 + Gaps.S) });
        var scroller = SettingsKit.Scroller(_list); scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden; scroller.Clip = null;
        // The wheel scrolls the list here instead of closing the island.
        scroller.PreviewMouseWheel += (_, args) => { scroller.ScrollToVerticalOffset(scroller.VerticalOffset - args.Delta * 0.4); args.Handled = true; };
        _filled.Children.Add(scroller);
        var foot = new Grid { Height = 26, VerticalAlignment = VerticalAlignment.Bottom }; SetRow(foot, 1); _filled.Children.Add(foot);
        _queue = new IslandButton(ButtonLook.Chip, double.NaN, 26, _queueLabel, "Pegar en cola") { Padding = new Thickness(12, 0, 12, 0) };
        _queue.Click += (_, _) => _clips.SetQueueing(!_clips.Queueing);
        var words = new StackPanel { Orientation = Orientation.Horizontal, Children = { Glyphs.Label("Buscar todo", 12, FontWeights.SemiBold), new TextBlock { Text = Shortcut.Show(shortcut()), FontFamily = Fonts.Ui, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Ink.Secondary, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } };
        var all = new IslandButton(ButtonLook.Chip, double.NaN, 26, words, "Buscar en todo lo copiado") { Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
        all.SetRest(0.08); all.Click += (_, _) => BoardRequested?.Invoke();
        foot.Children.Add(_hint);
        foot.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _queue, all } });
        Children.Add(_filled); Children.Add(_empty);
        _clips.Store.Changed += () => { _stale = true; if (_visible) Refresh(); }; _clips.QueueChanged += RefreshQueue;
        RefreshQueue();
    }

    public void SetVisible(bool visible) { if (visible == _visible) return; _visible = visible; if (visible) { _stale = true; Refresh(); } else _list.Children.Clear(); }

    private void RefreshQueue()
    {
        var count = _clips.Queue.Count;
        _queueLabel.Text = !_clips.Queueing ? "Cola" : count == 0 ? "Cola activa" : $"Cola: {count}";
        _queueLabel.Foreground = _clips.Queueing ? Ink.Focus : Ink.Primary; _queue.SetRest(_clips.Queueing ? 0.17 : 0.08);
        _hint.Text = !_clips.Queueing ? "Clic para pegar" : count == 0 ? "Copia varias cosas seguidas" : "Cada Ctrl+V pega la siguiente";
    }

    private void Refresh()
    {
        if (!_stale) return;
        _stale = false;
        var items = _clips.Store.Items.OrderByDescending(item => item.Date).Take(24).ToArray();
        _empty.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed; _filled.Visibility = items.Length == 0 ? Visibility.Hidden : Visibility.Visible;
        Height = PreferredHeight!.Value; LayoutChanged?.Invoke();
        _list.Children.Clear();
        foreach (var item in items) _list.Children.Add(Line(item));
    }

    private IslandButton Line(ClipItem item)
    {
        var row = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var thumb = new ClipThumb(30) { HorizontalAlignment = HorizontalAlignment.Left }; thumb.Show(item, _clips.Store); row.Children.Add(thumb);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Glyphs.Label(item.Label, 12.5, FontWeights.Medium), Glyphs.Label(item.AppName.Length > 0 ? $"{item.AppName} · {ClipLook.When(item.Date)}" : ClipLook.When(item.Date), 11, FontWeights.Normal, Ink.Secondary) } };
        SetColumn(words, 1); row.Children.Add(words);
        var pin = new IslandButton(ButtonLook.Icon, 26, 26, Glyphs.Icon(item.Pinned ? Glyphs.Pinned : Glyphs.Pin, 11, item.Pinned ? Ink.Alarm : Ink.Secondary), item.Pinned ? "Soltar" : "Fijar") { Visibility = item.Pinned ? Visibility.Visible : Visibility.Hidden };
        pin.Click += (_, args) => { args.Handled = true; _clips.Store.TogglePin(item); }; SetColumn(pin, 2); row.Children.Add(pin);
        var button = new IslandButton(ButtonLook.Row, double.NaN, RowHeight, row, $"Pegar {item.Label}") { Margin = new Thickness(0, 0, 0, 4) };
        button.SetRest(0.08);
        button.MouseEnter += (_, _) => pin.Visibility = Visibility.Visible; button.MouseLeave += (_, _) => { if (!item.Pinned) pin.Visibility = Visibility.Hidden; };
        button.Click += (_, _) => { PasteStarted?.Invoke(); _clips.Paste(item); };
        DragOut.Enable(button, () => _clips.Pack(item));
        return button;
    }
}

/// <summary>One line of the clipboard window. Reused while the list scrolls.</summary>
internal sealed class ClipRow : Border
{
    internal static ClipStore? Store;
    private readonly ClipThumb _thumb = new(32);
    private readonly TextBlock _day = Glyphs.Label("", 11, FontWeights.SemiBold, Ink.Secondary), _title = Glyphs.Label("", 13.5, FontWeights.Normal), _detail = Glyphs.Label("", 11, FontWeights.Normal, Ink.Secondary);
    private readonly TextBlock _pin = Glyphs.Icon(Glyphs.Pinned, 10, Ink.Alarm);
    private readonly Border _plate = new() { CornerRadius = new CornerRadius(11), Height = 48, Padding = new Thickness(10, 0, 10, 0) };

    public ClipRow()
    {
        Background = Brushes.Transparent; Padding = new Thickness(8, 1, 8, 1);
        var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _thumb.HorizontalAlignment = HorizontalAlignment.Left; row.Children.Add(_thumb);
        _detail.Margin = new Thickness(0, 1, 0, 0); var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _detail } }; Grid.SetColumn(words, 1); row.Children.Add(words);
        Grid.SetColumn(_pin, 2); row.Children.Add(_pin); _plate.Child = row; _day.Margin = new Thickness(10, 10, 0, 4);
        Child = new StackPanel { Children = { _day, _plate } };
        DataContextChanged += (_, _) => Show(); MouseEnter += (_, _) => Shade(); MouseLeave += (_, _) => Shade();
    }
    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register("Selected", typeof(bool), typeof(ClipRow), new PropertyMetadata(false, (row, _) => ((ClipRow)row).Shade()));
    private void Shade() => _plate.Background = (bool)GetValue(SelectedProperty) ? Ink.White(0.15) : IsMouseOver ? Ink.White(0.06) : Brushes.Transparent;
    private void Show()
    {
        if (DataContext is not ClipLine line || Store is null) return;
        var item = line.Item;
        _day.Text = line.Heading ?? ""; _day.Visibility = line.Heading is null ? Visibility.Collapsed : Visibility.Visible;
        _title.Text = item.Label; _detail.Text = item.AppName.Length > 0 ? $"{ClipLook.When(item.Date)} · {item.AppName}" : ClipLook.When(item.Date);
        _pin.Visibility = item.Pinned ? Visibility.Visible : Visibility.Collapsed; _thumb.Show(item, Store); Shade();
        System.Windows.Automation.AutomationProperties.SetName(this, item.Label);
    }
}
internal sealed record ClipLine(ClipItem Item, string? Heading);

/// <summary>The clipboard window: copies on the left, the chosen one in full on the right. All of it works from the keyboard.</summary>
internal sealed class ClipBoard : Window
{
    private readonly ClipService _clips;
    private readonly TextBox _search;
    private readonly ListBox _list;
    private readonly Border _preview = new() { ClipToBounds = true };
    private readonly TextBlock _foot = Glyphs.Label("", 12, FontWeights.Normal, Ink.Secondary), _pasteLabel = Glyphs.Label("Pegar", 12.5, FontWeights.SemiBold, Brushes.Black), _pinLabel = Glyphs.Label("Fijar", 12.5, FontWeights.Medium), _note = Glyphs.Label("", 12, FontWeights.SemiBold, Ink.Focus);
    private readonly StackPanel _empty;
    private readonly TextBlock _emptyTitle = Glyphs.Label("", 15, FontWeights.SemiBold), _emptyDetail = Glyphs.Label("", 13, FontWeights.Normal, Ink.Secondary);
    private readonly List<(ClipFilter Filter, IslandButton Button, TextBlock Label)> _filters = new();
    private ClipFilter _filter;
    private IntPtr _into;
    private bool _closing;
    public event Action? SettingsRequested;

    public ClipBoard(ClipService clips)
    {
        _clips = clips; ClipRow.Store = clips.Store;
        Title = "Portapapeles"; Width = 780; Height = 520; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Ink.Solid(Color.FromRgb(22, 22, 25)); Foreground = Ink.Primary; FontFamily = Fonts.Ui; UseLayoutRounding = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false });
        SourceInitialized += (_, _) => { var handle = new WindowInteropHelper(this).Handle; int dark = 1, round = 2; DwmSetWindowAttribute(handle, 20, ref dark, 4); DwmSetWindowAttribute(handle, 33, ref round, 4); };

        var root = new Grid();
        foreach (var height in new[] { 56.0, 38, 1, 0, 1, 48 }) root.RowDefinitions.Add(new RowDefinition { Height = height == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(height) });
        void Put(UIElement element, int row) { Grid.SetRow(element, row); root.Children.Add(element); }

        _search = new TextBox { FontSize = 18, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ink.Primary, CaretBrush = Ink.Primary, SelectionBrush = Ink.White(0.35), VerticalContentAlignment = VerticalAlignment.Center, FontFamily = Fonts.Ui };
        System.Windows.Automation.AutomationProperties.SetName(_search, "Buscar en todo lo copiado");
        var placeholder = Glyphs.Label("Busca en todo lo que has copiado", 18, FontWeights.Normal, Ink.Quaternary); placeholder.Margin = new Thickness(3, 0, 0, 0);
        _search.TextChanged += (_, _) => { placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; Refresh(0); };
        var top = new Grid { Margin = new Thickness(20, 0, 14, 0), Background = Brushes.Transparent }; top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) }); top.ColumnDefinitions.Add(new ColumnDefinition()); top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var glass = Glyphs.Icon("", 16, Ink.Secondary); glass.HorizontalAlignment = HorizontalAlignment.Left; top.Children.Add(glass);
        Grid.SetColumn(placeholder, 1); Grid.SetColumn(_search, 1); top.Children.Add(placeholder); top.Children.Add(_search);
        var gear = new IslandButton(ButtonLook.Icon, 28, 28, Glyphs.Icon(Glyphs.Settings, 13, Ink.Secondary), "Ajustes del portapapeles"); gear.Click += (_, _) => { Hide(false); SettingsRequested?.Invoke(); }; Grid.SetColumn(gear, 2); top.Children.Add(gear);
        top.MouseLeftButtonDown += (_, args) => { if (args.ButtonState == MouseButtonState.Pressed) DragMove(); }; Put(top, 0);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 12) };
        foreach (var (filter, name) in new[] { (ClipFilter.All, "Todo"), (ClipFilter.Text, "Texto"), (ClipFilter.Links, "Enlaces"), (ClipFilter.Images, "Imágenes"), (ClipFilter.Files, "Archivos"), (ClipFilter.Colors, "Colores"), (ClipFilter.Pinned, "Fijado") })
        {
            var label = Glyphs.Label(name, 12.5, FontWeights.Medium); var button = new IslandButton(ButtonLook.Chip, double.NaN, 26, label, name) { Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(0, 0, 4, 0), Focusable = false };
            button.Click += (_, _) => Choose(filter); _filters.Add((filter, button, label)); bar.Children.Add(button);
        }
        Put(bar, 1); Put(new Border { Background = Ink.Hairline }, 2); Put(new Border { Background = Ink.Hairline }, 4);

        var body = new Grid(); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) }); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) }); body.ColumnDefinitions.Add(new ColumnDefinition());
        _list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 4, 0, 6), Focusable = false, FocusVisualStyle = null, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled); VirtualizingPanel.SetIsVirtualizing(_list, true); VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling); VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        foreach (var key in SettingsKit.Scroller(new Border()).Resources.Keys) _list.Resources.Add(key, SettingsKit.Scroller(new Border()).Resources[key]);
        var item = new FrameworkElementFactory(typeof(ClipRow)); item.SetBinding(ClipRow.SelectedProperty, new Binding("IsSelected") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1) });
        _list.ItemTemplate = new DataTemplate { VisualTree = item };
        var holder = new FrameworkElementFactory(typeof(ContentPresenter)); var style = new Style(typeof(ListBoxItem)); style.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = holder })); style.Setters.Add(new Setter(FocusableProperty, false)); _list.ItemContainerStyle = style;
        _list.SelectionChanged += (_, _) => ShowChosen(); _list.MouseDoubleClick += (_, args) => { if ((args.OriginalSource as FrameworkElement)?.DataContext is ClipLine) Paste(); };
        // The rows never take the keyboard, so the search box keeps it; choosing one is done here.
        _list.PreviewMouseLeftButtonDown += (_, args) => { if ((args.OriginalSource as FrameworkElement)?.DataContext is ClipLine line) _list.SelectedItem = line; };
        DragOut.Enable(_list, () => Chosen is { } chosen ? _clips.Pack(chosen) : null, from: source => (source as FrameworkElement)?.DataContext is ClipLine);
        body.Children.Add(_list); var line = new Border { Background = Ink.Hairline }; Grid.SetColumn(line, 1); body.Children.Add(line); Grid.SetColumn(_preview, 2); body.Children.Add(_preview);
        _empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }; var face = Glyphs.Icon(Glyphs.Clips, 30, Ink.Secondary); face.Margin = new Thickness(0, 0, 0, 12); _emptyTitle.HorizontalAlignment = _emptyDetail.HorizontalAlignment = HorizontalAlignment.Center; _emptyDetail.Margin = new Thickness(0, 6, 0, 0);
        _empty.Children.Add(face); _empty.Children.Add(_emptyTitle); _empty.Children.Add(_emptyDetail); Grid.SetColumnSpan(_empty, 3); var cover = new Border { Background = Background, Child = _empty }; Grid.SetColumnSpan(cover, 3); body.Children.Add(cover); _empty.Tag = cover;
        Put(body, 3);

        IslandButton Action(TextBlock label, string keys, Action run, bool main = false)
        {
            var hint = Glyphs.Label(keys, 11, FontWeights.SemiBold, main ? Ink.Solid(Color.FromArgb(140, 0, 0, 0)) : Ink.Secondary); hint.Margin = new Thickness(7, 0, 0, 0);
            var button = new IslandButton(ButtonLook.Chip, double.NaN, 30, new StackPanel { Orientation = Orientation.Horizontal, Children = { label, hint } }, label.Text) { Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(4, 0, 0, 0), Tag = new CornerRadius(9), Focusable = false };
            button.SetRest(main ? 0.92 : 0); button.Click += (_, _) => run(); return button;
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        actions.Children.Add(Action(Glyphs.Label("Borrar", 12.5, FontWeights.Medium), "Ctrl ⌫", Delete)); actions.Children.Add(Action(_pinLabel, "Ctrl P", Pin)); actions.Children.Add(Action(Glyphs.Label("Copiar", 12.5, FontWeights.Medium), "Ctrl ↵", CopyOnly)); actions.Children.Add(Action(_pasteLabel, "↵", Paste, main: true));
        _note.Margin = new Thickness(18, 0, 0, 0); Put(new Grid { Children = { _note, actions } }, 5);
        Content = root;
        PreviewKeyDown += OnKey; Deactivated += (_, _) => { if (!DragOut.Active) Hide(false); };
        Closing += (_, args) => { if (!_closing) { args.Cancel = true; Hide(false); } };
        _clips.Store.Changed += OnStore;
        ShowFilters();
    }

    private void OnStore() { if (IsVisible) Refresh(Math.Max(0, _list.SelectedIndex)); }
    private ClipItem? Chosen => (_list.SelectedItem as ClipLine)?.Item;

    public void Open(IntPtr into)
    {
        _into = into; _note.Text = ""; _search.Text = ""; _filter = ClipFilter.All; ShowFilters(); Refresh(0);
        // On the display the person is looking at.
        GetCursorPos(out var point); var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(point.X, point.Y)); var handle = new WindowInteropHelper(this).EnsureHandle();
        SetWindowPos(handle, IntPtr.Zero, screen.WorkingArea.X, screen.WorkingArea.Y, 0, 0, 0x0001 | 0x0004 | 0x0010); // take on that display's scale first
        var scale = NativeMethods.GetDpiForWindow(handle) / 96.0; int width = (int)(Width * scale), height = (int)(Height * scale);
        SetWindowPos(handle, new IntPtr(-1), screen.WorkingArea.X + (screen.WorkingArea.Width - width) / 2, screen.WorkingArea.Y + (int)((screen.WorkingArea.Height - height) * 0.42), width, height, 0x0010);
        Show(); Activate(); SetForegroundWindow(handle); _search.Focus();
        var root = (FrameworkElement)Content; root.RenderTransformOrigin = new Point(0.5, 0); var grow = new ScaleTransform(); root.RenderTransform = grow;
        new SpringValue(0, at => { root.Opacity = Math.Clamp(at, 0, 1); grow.ScaleX = grow.ScaleY = 0.97 + 0.03 * at; }).To(1, Motion.Materialize);
        _pasteLabel.Text = TargetName(into) is { Length: > 0 } name ? $"Pegar en {name}" : "Pegar";
    }

    private static string TargetName(IntPtr window)
    {
        if (window == IntPtr.Zero) return "";
        GetWindowThreadProcessId(window, out var id);
        try { using var process = System.Diagnostics.Process.GetProcessById(id); var name = process.ProcessName; return name.Length > 22 || name is "explorer" ? "" : char.ToUpper(name[0]) + name[1..]; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ""; }
    }

    public void Hide(bool returnFocus)
    {
        if (!IsVisible) return;
        _clips.Store.ForgetDeleted(); Hide(); _preview.Child = null; _list.ItemsSource = null;
        if (returnFocus && _into != IntPtr.Zero) SetForegroundWindow(_into);
    }
    public void Shut() { _closing = true; _clips.Store.Changed -= OnStore; Close(); }

    private void Choose(ClipFilter filter) { _filter = filter; ShowFilters(); Refresh(0); _search.Focus(); }
    private void ShowFilters() { foreach (var (filter, button, label) in _filters) { button.SetRest(filter == _filter ? 0.92 : 0); label.Foreground = filter == _filter ? Brushes.Black : Ink.Secondary; } }

    private void Refresh(int select)
    {
        var found = _clips.Store.Find(_search.Text, _filter); var lines = new List<ClipLine>(found.Count); string? day = null;
        foreach (var item in found) { var heading = ClipLook.Day(item); lines.Add(new ClipLine(item, heading == day ? null : heading)); day = heading; }
        _list.ItemsSource = lines;
        ((UIElement)_empty.Tag).Visibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _emptyTitle.Text = _search.Text.Length > 0 ? $"Nada coincide con «{_search.Text}»" : _filter != ClipFilter.All ? "Nada por aquí" : "Aún no has copiado nada";
        _emptyDetail.Text = _search.Text.Length > 0 ? "Prueba con menos letras." : "Copia algo con Ctrl+C y te esperará aquí.";
        if (lines.Count > 0) { _list.SelectedIndex = Math.Clamp(select, 0, lines.Count - 1); _list.ScrollIntoView(_list.SelectedItem); }
        ShowChosen();
    }

    private void Move(int by) { if (_list.Items.Count == 0) return; _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + by, 0, _list.Items.Count - 1); _list.ScrollIntoView(_list.SelectedItem); }

    private void OnKey(object sender, KeyEventArgs args)
    {
        var control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control); args.Handled = true;
        switch (args.Key)
        {
            case Key.Escape: if (_search.Text.Length > 0) _search.Text = ""; else Hide(true); break;
            case Key.Down: Move(1); break;
            case Key.Up: Move(-1); break;
            case Key.PageDown: Move(7); break;
            case Key.PageUp: Move(-7); break;
            case Key.Enter when control: CopyOnly(); break;
            case Key.Enter: Paste(); break;
            case Key.Tab: var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 6 : 1; Choose((ClipFilter)(((int)_filter + step) % 7)); break;
            case Key.Back when control: case Key.Delete when _search.CaretIndex == _search.Text.Length: Delete(); break;
            case Key.P when control: Pin(); break;
            case Key.Z when control && _clips.Store.CanUndo: _clips.Store.UndoDelete(); _note.Text = ""; break;
            case >= Key.D1 and <= Key.D9 when control: var index = args.Key - Key.D1; if (index < _list.Items.Count) { _list.SelectedIndex = index; Paste(); } break;
            default: args.Handled = false; break;
        }
    }

    private void Paste() { if (Chosen is not { } item) return; var into = _into; Hide(true); _clips.Paste(item, into); }
    private void CopyOnly() { if (Chosen is { } item) _note.Text = _clips.Put(item) ? "Copiado" : "No se ha podido copiar"; }
    private void Pin() { if (Chosen is { } item) _clips.Store.TogglePin(item); }
    private void Delete() { if (Chosen is not { } item) return; _clips.Store.Delete(item); _note.Text = "Borrado. Ctrl+Z lo recupera"; }

    // The chosen copy, in full

    private Guid _previewed;
    private void ShowChosen()
    {
        if (Chosen is not { } item) { _preview.Child = null; return; }
        _pinLabel.Text = item.Pinned ? "Soltar" : "Fijar"; _previewed = item.Id;
        var grid = new Grid(); grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        grid.Children.Add(Full(item));
        var detail = item.Kind == ClipKind.Text ? Words(item.Text) : item.Kind == ClipKind.Image ? $"{item.Width}×{item.Height} · {Size(item.Bytes)}" : "";
        var left = Glyphs.Label(item.AppName, 12, FontWeights.Normal); var right = Glyphs.Label(detail.Length > 0 ? $"{detail} · {ClipLook.When(item.Date)}" : ClipLook.When(item.Date), 12, FontWeights.Normal, Ink.Secondary); right.HorizontalAlignment = HorizontalAlignment.Right;
        var foot = new Grid { Margin = new Thickness(16, 0, 16, 0), Children = { left, right } }; Grid.SetRow(foot, 1); grid.Children.Add(foot);
        _preview.Child = grid;
    }
    private static string Words(string text) { var count = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length; return count == 1 ? "1 palabra" : $"{count:N0} palabras"; }
    internal static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.0} GB" : bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    private FrameworkElement Full(ClipItem item)
    {
        switch (item.Kind)
        {
            case ClipKind.Image:
                var picture = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(16) }; RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                _ = LoadPicture(item, picture); return picture;
            case ClipKind.Color:
                var color = ClipSense.Color(item.Text) ?? Colors.Gray; var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                var swatch = new Border { Height = 150, CornerRadius = new CornerRadius(16), Background = Ink.Solid(color), BorderBrush = Ink.White(0.12), BorderThickness = new Thickness(1) };
                var codes = new StackPanel { Margin = new Thickness(0, 16, 0, 0) }; foreach (var code in new[] { hex, $"rgb({color.R}, {color.G}, {color.B})" }) { var chip = IslandButton.Chip(code, () => { try { Clipboard.SetText(code); _note.Text = "Copiado"; } catch (ExternalException ex) { Log.Error("Copy colour", ex); } }); chip.HorizontalAlignment = HorizontalAlignment.Left; chip.Margin = new Thickness(0, 0, 0, 8); codes.Children.Add(chip); }
                return new StackPanel { Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center, Children = { swatch, codes } };
            case ClipKind.File:
                var files = new StackPanel { Margin = new Thickness(16) };
                foreach (var path in item.Files.Take(40))
                {
                    var exists = File.Exists(path) || Directory.Exists(path); var icon = new Image { Width = 30, Height = 30, HorizontalAlignment = HorizontalAlignment.Left }; _ = LoadIcon(path, icon);
                    var name = Glyphs.Label(Path.GetFileName(path.TrimEnd('\\')), 13, FontWeights.Medium, exists ? Ink.Primary : Ink.Tertiary); var place = Glyphs.Label(exists ? Path.GetDirectoryName(path) ?? "" : "Ya no está en su sitio", 11, FontWeights.Normal, Ink.Secondary);
                    var row = new Grid { Height = 46 }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) }); row.ColumnDefinitions.Add(new ColumnDefinition()); var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, place } }; Grid.SetColumn(words, 1); row.Children.Add(icon); row.Children.Add(words); files.Children.Add(row);
                }
                return SettingsKit.Scroller(files);
            default:
                var code2 = item.Kind == ClipKind.Text && ClipSense.LooksLikeCode(item.Text); var shown = item.Text.Length > 20000 ? item.Text[..20000] + "\n…" : item.Text;
                var text = new TextBox { Text = shown, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ink.Primary, SelectionBrush = Ink.White(0.35), FontFamily = code2 ? new FontFamily("Cascadia Mono, Consolas") : Fonts.Ui, FontSize = code2 ? 12.5 : 14, Padding = new Thickness(14), IsTabStop = false, Focusable = true };
                TextBlock.SetLineHeight(text, code2 ? 18 : 21);
                if (item.Kind != ClipKind.Link) return SettingsKit.Scroller(text);
                var open = IslandButton.Chip("Abrir enlace", () => { Hide(false); try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Text) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Error("Open copied link", ex); } }); open.HorizontalAlignment = HorizontalAlignment.Left; open.Margin = new Thickness(16, 6, 0, 0);
                return new StackPanel { Children = { text, open } };
        }
    }
    private async Task LoadPicture(ClipItem item, Image into)
    {
        var picture = await Task.Run(() => _clips.Store.ReadImage(item) is { } png ? ClipStore.Decode(png, Math.Min(900, Math.Max(1, item.Width))) : null);
        if (_previewed == item.Id) into.Source = picture;
    }
    private static async Task LoadIcon(string path, Image into) => into.Source = await SourceApp.FileIconAsync(path);

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
}
