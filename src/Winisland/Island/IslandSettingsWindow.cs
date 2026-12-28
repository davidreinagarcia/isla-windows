using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using Winisland.Services;
using Forms = System.Windows.Forms;

namespace Winisland.Island;

/// <summary>One place in the settings. Built the first time it is opened.</summary>
internal sealed record SettingsPage(string Id, string Name, string Glyph, Func<IEnumerable<UIElement>> Build);

/// <summary>Every setting of the island, saved the moment it changes.</summary>
internal sealed class IslandSettingsWindow : Window
{
    private readonly SettingsStore _store;
    private readonly HotkeyService _hotkeys;
    private readonly List<SettingsPage> _pages;
    private readonly StackPanel _side = new() { Margin = new Thickness(12, 0, 12, 12) };
    private readonly Grid _content = new();
    private readonly Dictionary<string, (IslandButton Button, FrameworkElement? View)> _open = new();
    private string _current = "";

    public IslandSettingsWindow(SettingsStore store, HotkeyService hotkeys, IEnumerable<SettingsPage> features)
    {
        _store = store; _hotkeys = hotkeys;
        Title = "Ajustes de la isla"; Width = 820; Height = 600; MinWidth = 720; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = SettingsKit.Page; Foreground = Ink.Primary; FontFamily = Fonts.Ui; UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false });
        _pages = new List<SettingsPage> { new("look", "Apariencia", "", Look), new("behavior", "Comportamiento", "", Behavior) };
        _pages.AddRange(features);
        _pages.Add(new("keys", "Atajos", "", Keys)); _pages.Add(new("general", "General", Glyphs.Settings, General));
        if (Installation.ShareUrl.Length > 0) _pages.Add(new("share", "Compartir", "\uE72D", Share));

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(208) }); root.ColumnDefinitions.Add(new ColumnDefinition());
        var heading = SettingsKit.Text("Ajustes", 18, FontWeights.SemiBold); heading.Margin = new Thickness(24, 20, 0, 16);
        var side = new DockPanel { Background = SettingsKit.Side }; DockPanel.SetDock(heading, Dock.Top);
        side.Children.Add(heading); side.Children.Add(SettingsKit.Scroller(_side));
        root.Children.Add(side);
        foreach (var page in _pages)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0) };
            var icon = Glyphs.Icon(page.Glyph, 14, Ink.Primary); icon.Width = 20;
            var name = Glyphs.Label(page.Name, 13, FontWeights.Medium); name.Margin = new Thickness(10, 0, 0, 0);
            row.Children.Add(icon); row.Children.Add(name);
            var button = new IslandButton(ButtonLook.Row, double.NaN, 34, row, page.Name) { Tag = new CornerRadius(9), Margin = new Thickness(0, 0, 0, 2) };
            button.Click += (_, _) => Open(page.Id);
            _open[page.Id] = (button, null); _side.Children.Add(button);
        }
        Grid.SetColumn(_content, 1); root.Children.Add(_content);
        var close = new IslandButton(ButtonLook.Icon, 28, 28, Glyphs.Icon("", 10, Ink.Secondary), "Cerrar") { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 14, 0) };
        WindowChrome.SetIsHitTestVisibleInChrome(close, true); Grid.SetColumn(close, 1); close.Click += (_, _) => Close(); root.Children.Add(close);
        Content = root;
        KeyDown += (_, args) => { if (args.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle; var on = 1; var round = 2;
            DwmSetWindowAttribute(handle, 20, ref on, 4); DwmSetWindowAttribute(handle, 33, ref round, 4);
        };
        Open("look");
    }

    private IslandSettings Now => _store.Current;
    private void Save(Func<IslandSettings, IslandSettings> change)
    {
        try { _store.Update(change(Now)); }
        catch (Exception ex) { Log.Error("Save settings", ex); }
    }

    public void Open(string id)
    {
        if (id == _current || !_open.ContainsKey(id)) return;
        var page = _pages.First(page => page.Id == id);
        if (_open[id].View is not { } view)
        {
            var stack = new StackPanel { Margin = new Thickness(32, 20, 32, 24), MaxWidth = 640 };
            var title = SettingsKit.Text(page.Name, 20, FontWeights.SemiBold); title.Margin = new Thickness(4, 0, 0, 20); stack.Children.Add(title);
            foreach (var element in page.Build()) stack.Children.Add(element);
            var scroller = SettingsKit.Scroller(stack); scroller.Margin = new Thickness(0, 0, 4, 0);
            // Rebuilt on every visit where it shows live state, kept otherwise.
            view = new Grid { Children = { scroller }, RenderTransform = new TranslateTransform() };
            _content.Children.Add(view); _open[id] = (_open[id].Button, view);
        }
        foreach (var (key, entry) in _open)
        {
            entry.Button.SetRest(key == id ? 0.12 : 0);
            if (entry.View is not null) entry.View.Visibility = key == id ? Visibility.Visible : Visibility.Collapsed;
        }
        _current = id;
        var move = (TranslateTransform)view.RenderTransform;
        new SpringValue(8, y => { move.Y = y; view.Opacity = Math.Clamp(1 - y / 8, 0, 1); }, 0.05).To(0, Motion.Smooth);
    }

    /// Forgets a page so the next visit shows fresh state.
    public void Reload(string id)
    {
        if (!_open.TryGetValue(id, out var entry) || entry.View is null) return;
        _content.Children.Remove(entry.View); _open[id] = (entry.Button, null);
        if (_current == id) { _current = ""; Open(id); }
    }

    // Appearance

    private IEnumerable<UIElement> Look()
    {
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -12, 22) };
        var plates = new Dictionary<string, Border>();
        void Mark() { foreach (var (id, plate) in plates) { plate.BorderBrush = Now.IslandStyle == id ? Ink.Primary : Ink.White(0.08); plate.BorderThickness = new Thickness(Now.IslandStyle == id ? 2 : 1); plate.Padding = new Thickness(Now.IslandStyle == id ? 0 : 1); } }
        foreach (var (id, name, detail) in new[] { ("Floating", "Floating", "Una cápsula que flota"), ("Glass", "Liquid Glass", "Pegada arriba, de cristal"), ("Notch", "Notch", "Negra, como un MacBook") })
        {
            var plate = new Border { CornerRadius = new CornerRadius(14), Child = new StylePreview(id) { Height = 104 } };
            plates[id] = plate;
            var words = new StackPanel { Margin = new Thickness(2, 8, 0, 0), Children = { Glyphs.Label(name, 13, FontWeights.SemiBold), Glyphs.Label(detail, 11.5, FontWeights.Normal, Ink.Secondary) } };
            var button = new IslandButton(ButtonLook.Bare, double.NaN, double.NaN, new StackPanel { Children = { plate, words } }, "Estilo " + name) { Margin = new Thickness(0, 0, 12, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => { Save(s => s with { IslandStyle = id }); Mark(); };
            cards.Children.Add(button);
        }
        Mark();
        yield return cards;
        yield return SettingsKit.Group("Cristal",
            SettingsKit.Slider("Oscuridad del cristal", "Más claro deja ver el color de lo que hay detrás. El estilo Notch siempre es negro.", 0.35, 1, Now.GlassTint, v => $"{v * 100:0} %", v => Save(s => s with { GlassTint = v })));
        var screens = Forms.Screen.AllScreens.OrderByDescending(screen => screen.Primary).ToArray();
        var options = new List<(string, string)> { ("", "Principal") };
        options.AddRange(screens.Where(screen => !screen.Primary).Select((screen, i) => (screen.DeviceName, "Pantalla " + (i + 2))));
        yield return SettingsKit.Group("Pantalla",
            SettingsKit.Choice("Dónde aparece", screens.Length == 1 ? "Ahora mismo solo hay una pantalla conectada." : "", options, options.Any(o => o.Item1 == Now.MonitorDevice) ? Now.MonitorDevice : "", v => Save(s => s with { MonitorDevice = v })),
            SettingsKit.Toggle("Reducir animaciones", "También se respeta la opción de Windows.", Now.ReducedMotion, v => Save(s => s with { ReducedMotion = v })));
    }

    private IEnumerable<UIElement> Behavior()
    {
        yield return SettingsKit.Group("Abrir y cerrar",
            SettingsKit.Toggle("Abrir al pasar el ratón", "Si lo desactivas, se abre con un clic.", Now.ExpandOnHover, v => Save(s => s with { ExpandOnHover = v })),
            SettingsKit.Choice("Al abrirla", "Con «Lo que suena», abre la música si hay algo sonando. Si no, abre Inicio.", new[] { (false, "Lo que suena"), (true, "Inicio") }, Now.OpenAtHome, v => Save(s => s with { OpenAtHome = v })),
            SettingsKit.Toggle("Ocultar a pantalla completa", "En juegos, películas y presentaciones.", Now.HideInFullscreen, v => Save(s => s with { HideInFullscreen = v })));
        yield return SettingsKit.Group("Pestañas de la isla", new[] { IslandTab.Today, IslandTab.Weather, IslandTab.Focus, IslandTab.Clips, IslandTab.Shelf, IslandTab.Undo, IslandTab.Notices, IslandTab.Claude, IslandTab.Devices, IslandTab.Desktops }.Select(tab => (tab, Place.NameOf(tab)))
            .Select(tab => (UIElement)SettingsKit.Toggle(tab.Item2, "", !Now.HiddenTabs.Split(',').Contains(tab.Item1.ToString()), on => Save(s =>
            {
                var hidden = s.HiddenTabs.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(name => name != tab.Item1.ToString()); if (!on) hidden = hidden.Append(tab.Item1.ToString());
                return s with { HiddenTabs = string.Join(',', hidden) };
            }))).ToArray());
        yield return SettingsKit.Group("Avisos en la isla",
            SettingsKit.Toggle("Canción nueva", "La isla crece un momento al cambiar de canción.", Now.TrackPeek, v => Save(s => s with { TrackPeek = v })));
    }

    private IEnumerable<UIElement> Keys()
    {
        Grid Line(string title, string detail, Func<IslandSettings, string> get, Func<IslandSettings, string, IslandSettings> set) =>
            SettingsKit.Row(title, detail, new ShortcutBox(title, get(Now), value =>
            {
                var before = Now;
                Save(s => set(s, value));
                if (value.Length == 0 || !_hotkeys.Failed.Contains(value)) return true;
                Save(_ => before); return false;
            }));
        yield return SettingsKit.Group("Desde cualquier app",
            Line("Portapapeles", "Todo lo copiado, con búsqueda", s => s.HotkeyClipboard, (s, v) => s with { HotkeyClipboard = v }),
            Line("Copiar en cola", "Copia varias cosas y pégalas en orden", s => s.HotkeyQueue, (s, v) => s with { HotkeyQueue = v }),
            Line("Copiar texto de la pantalla", "Marca una zona y su texto queda copiado", s => s.HotkeyText, (s, v) => s with { HotkeyText = v }),
            Line("Grabar la pantalla", "Empieza con una zona, o termina la grabación", s => s.HotkeyRecord, (s, v) => s with { HotkeyRecord = v }),
            Line("Silenciar el micro", "Para todas las apps a la vez", s => s.HotkeyMic, (s, v) => s with { HotkeyMic = v }),
            Line("Nota flotante", "Se queda encima de todo hasta que pulses Esc", s => s.HotkeyNote, (s, v) => s with { HotkeyNote = v }),
            Line("Modo privado", "Oculta títulos, notas y copias", s => s.HotkeyPrivacy, (s, v) => s with { HotkeyPrivacy = v }),
            Line("Fijar ventana", "La deja delante de las demás, o la suelta", s => s.HotkeyPin, (s, v) => s with { HotkeyPin = v }),
            Line("Deshacer", "Recupera lo último que cerraste, moviste o borraste", s => s.HotkeyUndo, (s, v) => s with { HotkeyUndo = v }),
            Line("Abrir la isla", "", s => s.HotkeyIsland, (s, v) => s with { HotkeyIsland = v }));
        var note = SettingsKit.Text("Haz clic en un atajo y pulsa las teclas. Retroceso lo desactiva. Ctrl+Alt no se admite porque en el teclado español es AltGr.", 11.5, FontWeights.Normal, Ink.Secondary);
        note.Margin = new Thickness(4, -10, 0, 20); yield return note;
    }

    private IEnumerable<UIElement> General()
    {
        yield return SettingsKit.Group("Windows",
            SettingsKit.Toggle("Abrir al iniciar sesión", "", Now.StartWithWindows, v => Save(s => s with { StartWithWindows = v })));
        yield return SettingsKit.Group("Datos",
            SettingsKit.Actions("Carpeta de datos", SettingsStore.DirectoryPath, IslandButton.Chip("Abrir", () => { try { System.Diagnostics.Process.Start("explorer.exe", $"\"{SettingsStore.DirectoryPath}\"")?.Dispose(); } catch (Exception ex) { Log.Error("Open data folder", ex); } })),
            SettingsKit.Actions("Cerrar la isla", "Vuelve a abrirla desde el menú Inicio.", IslandButton.Chip("Salir", () => Application.Current.Shutdown())));
        yield return SettingsKit.Group("Desinstalar", Leave());
        var credits = SettingsKit.Text("Hecha sobre Winisland y con el diseño de Veylit, ambos con licencia MIT.", 11.5, FontWeights.Normal, Ink.Tertiary);
        credits.Margin = new Thickness(4, -8, 0, 0); yield return credits;
    }

    /// Uninstalling, in the open: one button, then what happens to the saved things.
    private static UIElement Leave()
    {
        if (Installation.Uninstaller is null)
            return SettingsKit.Row("Quitar la isla", "Esta copia no se instaló con el instalador. Cierra la isla y borra su carpeta.", null);
        var forget = false; var host = new Grid();
        var sure = new StackPanel { Visibility = Visibility.Collapsed };
        var ask = SettingsKit.Actions("Quitar la isla de este equipo", "Tarda unos segundos. Podrás volver a instalarla cuando quieras.", IslandButton.Chip("Desinstalar", () => { host.Children[0].Visibility = Visibility.Collapsed; sure.Visibility = Visibility.Visible; }));
        host.Children.Add(ask); host.Children.Add(sure);
        sure.Children.Add(SettingsKit.Toggle("Borrar también lo guardado", "Copias, notas, ajustes y lo que quede en la bandeja. No se puede recuperar.", false, value => forget = value));
        sure.Children.Add(new Border { Height = 1, Background = Ink.White(0.06), Margin = new Thickness(16, 0, 0, 0) });
        sure.Children.Add(SettingsKit.Actions("¿Quitar la isla?", "Se cerrará ahora mismo.",
            IslandButton.Chip("Cancelar", () => { sure.Visibility = Visibility.Collapsed; ask.Visibility = Visibility.Visible; }),
            IslandButton.Chip("Sí, desinstalar", () =>
            {
                try { Installation.Uninstall(forget); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Error("Start the uninstaller", ex); OpenLink("ms-settings:appsfeatures"); }
            }, true)));
        return host;
    }

    private static IEnumerable<UIElement> Share()
    {
        var url = Installation.ShareUrl; var message = Installation.Invitation(url);
        IslandButton Copy(string name, string text, bool prominent = false)
        {
            IslandButton chip = null!;
            chip = IslandButton.Chip(name, () =>
            {
                var label = (TextBlock)chip.Content;
                try { Clipboard.SetDataObject(text, true); label.Text = "Copiado"; }
                catch (COMException ex) { Log.Error("Copy the invitation", ex); label.Text = "Prueba otra vez"; }
                var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                back.Tick += (_, _) => { back.Stop(); label.Text = name; }; back.Start();
            }, prominent);
            return chip;
        }
        var words = SettingsKit.Text(message, 13, FontWeights.Normal); words.LineHeight = 20; words.Margin = new Thickness(16, 14, 16, 14);
        yield return SettingsKit.Group("Este es el mensaje", words,
            SettingsKit.Actions("Enviar", "Elige a quién en la ventana que se abre.",
                IslandButton.Chip("WhatsApp", () => OpenLink(Installation.WhatsAppLink(message)), true), IslandButton.Chip("Correo", () => OpenLink(Installation.MailLink(message))), Copy("Copiar mensaje", message)));
        yield return SettingsKit.Group("Solo el enlace", SettingsKit.Actions(url.Replace("https://", "").TrimEnd('/'), "Abre una página con el botón de descarga y los pasos.", IslandButton.Chip("Abrir", () => OpenLink(url)), Copy("Copiar enlace", url)));
    }

    private static void OpenLink(string link)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Error("Open a link", ex); }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

/// <summary>A small drawing of the island in one of its styles, over a dusk sky.</summary>
internal sealed class StylePreview : FrameworkElement
{
    private readonly string _style;
    public StylePreview(string style) { _style = style; ClipToBounds = false; }
    protected override void OnRender(DrawingContext context)
    {
        var area = new Rect(0, 0, ActualWidth, ActualHeight); var middle = ActualWidth / 2;
        context.PushClip(new RectangleGeometry(area, 12, 12));
        context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(242, 163, 128), Color.FromRgb(70, 78, 190), 78), null, area);
        Geometry Hill(double y, double lift) => new PathGeometry(new[] { new PathFigure(new Point(0, y), new PathSegment[] { new BezierSegment(new Point(middle * 0.6, y - lift), new Point(middle * 1.2, y + lift), new Point(ActualWidth, y - lift * 0.6), false), new LineSegment(new Point(ActualWidth, ActualHeight), false), new LineSegment(new Point(0, ActualHeight), false) }, true) });
        context.DrawGeometry(Ink.Solid(Color.FromArgb(120, 92, 70, 170)), null, Hill(62, 16)); context.DrawGeometry(Ink.Solid(Color.FromArgb(200, 44, 52, 140)), null, Hill(82, 10));
        const double width = 104; double height = 46, top = _style == "Floating" ? 9 : -14; if (top < 0) height -= top;
        var body = new Rect(middle - width / 2, top, width, height);
        Brush fill = _style == "Notch" ? Brushes.Black : _style == "Glass"
            ? new LinearGradientBrush(new GradientStopCollection { new(Colors.Black, 0.35), new(Color.FromArgb(215, 38, 30, 62), 1) }, 90) : Ink.Solid(Color.FromArgb(215, 40, 32, 58));
        context.DrawRoundedRectangle(Ink.Solid(Color.FromArgb(40, 0, 0, 0)), null, new Rect(body.X - 2, body.Y + 2, body.Width + 4, body.Height + 3), 15, 15);
        context.DrawRoundedRectangle(fill, new Pen(Ink.White(_style == "Notch" ? 0.05 : 0.22), 0.8), body, 13, 13);
        var y = body.Bottom - 36;
        context.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(255, 170, 90), Color.FromRgb(230, 90, 110), 45), null, new Rect(body.X + 9, y, 17, 17), 4.5, 4.5);
        context.DrawRoundedRectangle(Ink.White(0.9), null, new Rect(body.X + 32, y + 3, 34, 4), 2, 2); context.DrawRoundedRectangle(Ink.White(0.45), null, new Rect(body.X + 32, y + 10, 24, 3.5), 1.7, 1.7);
        for (var i = 0; i < 4; i++) { var bar = new[] { 7.0, 12, 5, 9 }[i]; context.DrawRoundedRectangle(Ink.Solid(Color.FromRgb(255, 180, 110)), null, new Rect(body.Right - 24 + i * 4, y + 8.5 - bar / 2, 2, bar), 1, 1); }
        context.DrawRoundedRectangle(Ink.White(0.2), null, new Rect(body.X + 9, body.Bottom - 11, width - 18, 3), 1.5, 1.5); context.DrawRoundedRectangle(Ink.White(0.95), null, new Rect(body.X + 9, body.Bottom - 11, 36, 3), 1.5, 1.5);
        context.Pop();
    }
}
