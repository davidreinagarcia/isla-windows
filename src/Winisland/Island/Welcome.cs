using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Winisland.Island;

/// <summary>
/// The first minute, once. It asks for the only gesture there is to learn, waits
/// for the person to do it, and then tells the three things worth knowing.
/// </summary>
internal sealed class Welcome : Window
{
    private readonly Grid _pages = new();
    private readonly TranslateTransform _arrowAt = new();
    private readonly SpringValue _bounce;
    private readonly DispatcherTimer _beat = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private bool _up, _learnt;
    public event Action<string>? SettingsRequested;

    public Welcome(string name, string clipboardKeys)
    {
        Title = name; Width = 520; Height = 400; ResizeMode = ResizeMode.NoResize; Topmost = true;
        Background = SettingsKit.Page; Foreground = Ink.Primary; FontFamily = Fonts.Ui; UseLayoutRounding = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false });
        _bounce = new SpringValue(0, y => _arrowAt.Y = y, 0.05);
        _beat.Tick += (_, _) => { _up = !_up; _bounce.To(_up ? -10 : 0, Motion.Morph); };
        _pages.Children.Add(First(name));
        var close = new IslandButton(ButtonLook.Icon, 28, 28, Glyphs.Icon("", 10, Ink.Secondary), "Cerrar") { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 14, 0) };
        WindowChrome.SetIsHitTestVisibleInChrome(close, true); close.Click += (_, _) => Close();
        Content = new Grid { Children = { _pages, close } };
        KeyDown += (_, args) => { if (args.Key == Key.Escape) Close(); };
        Loaded += (_, _) => _beat.Start(); Closed += (_, _) => _beat.Stop();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle; var on = 1; var round = 2;
            DwmSetWindowAttribute(handle, 20, ref on, 4); DwmSetWindowAttribute(handle, 33, ref round, 4);
        };
        _keys = clipboardKeys;
        // Low enough to leave the open island in sight, on a small screen too.
        var room = SystemParameters.WorkArea; WindowStartupLocation = WindowStartupLocation.Manual;
        Left = room.Left + (room.Width - Width) / 2; Top = Math.Max(room.Top, Math.Min(room.Bottom - Height - 12, Math.Max(room.Top + 340, room.Top + (room.Height - Height) / 2)));
    }
    private readonly string _keys;

    private static TextBlock Middle(string text, double size, FontWeight weight, Brush brush, double top)
    {
        var block = SettingsKit.Text(text, size, weight, brush); block.TextAlignment = TextAlignment.Center; block.LineHeight = size * 1.4; block.Margin = new Thickness(0, top, 0, 0); return block;
    }

    private StackPanel First(string name)
    {
        var arrow = Glyphs.Icon("", 40, Ink.Primary); arrow.HorizontalAlignment = HorizontalAlignment.Center; arrow.RenderTransform = _arrowAt;
        var skip = IslandButton.Chip("Saltar", Learnt); skip.HorizontalAlignment = HorizontalAlignment.Center; skip.Margin = new Thickness(0, 34, 0, 0);
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(48, 20, 48, 0),
            Children = { arrow, Middle($"{name} ya está instalada", 25, FontWeights.SemiBold, Ink.Primary, 24), Middle("Está arriba del todo, en el centro de la pantalla. Lleva el ratón hasta ella y verás cómo se abre.", 15, FontWeights.Normal, Ink.Secondary, 10), skip }
        };
    }

    /// <summary>The island has opened: that was the lesson.</summary>
    public void Learnt()
    {
        if (_learnt) return; _learnt = true; _beat.Stop();
        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40, 26, 40, 0) };
        rows.Children.Add(Middle("¡Eso es!", 25, FontWeights.SemiBold, Ink.Primary, 0));
        void Tell(string glyph, string title, string detail)
        {
            var icon = Glyphs.Icon(glyph, 17, Ink.Primary); icon.HorizontalAlignment = HorizontalAlignment.Center;
            var plate = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = Ink.White(0.08), Child = icon, VerticalAlignment = VerticalAlignment.Top };
            var second = SettingsKit.Text(detail, 12.5, FontWeights.Normal, Ink.Secondary); second.Margin = new Thickness(0, 2, 0, 0);
            var words = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { SettingsKit.Text(title, 14, FontWeights.SemiBold), second } };
            var row = new Grid { Margin = new Thickness(0, 16, 0, 0) }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(words, 1); row.Children.Add(plate); row.Children.Add(words); rows.Children.Add(row);
        }
        Tell(Glyphs.Music, "Pon música", "Verás la canción en la isla, con pausa, siguiente y volumen.");
        Tell(Glyphs.Clips, "Copia algo", _keys.Length > 0 ? $"Todo lo que copias se queda guardado en la isla. También sale con {_keys}." : "Todo lo que copias se queda guardado en la isla.");
        Tell(Glyphs.Settings, "Cámbiala a tu gusto", "Pulsa la rueda de la isla. Ahí también se conecta tu calendario y se desinstala.");
        var start = IslandButton.Chip("Empezar", Close, true); var more = IslandButton.Chip("Ver los ajustes", () => { Close(); SettingsRequested?.Invoke("look"); }); more.Margin = new Thickness(0, 0, 10, 0);
        rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 26, 0, 0), Children = { more, start } });
        var before = _pages.Children[0]; _pages.Children.Clear(); _pages.Children.Add(rows);
        var move = new TranslateTransform(); rows.RenderTransform = move; rows.Opacity = 0;
        new SpringValue(14, y => { move.Y = y; rows.Opacity = Math.Clamp(1 - y / 14, 0, 1); }, 0.05).To(0, Motion.Smooth);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
