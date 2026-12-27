using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Winisland.Island;

/// <summary>The few controls the settings are built from, drawn like the island itself.</summary>
internal static class SettingsKit
{
    public static readonly Brush Page = Ink.Solid(Color.FromRgb(18, 18, 20)), Side = Ink.Solid(Color.FromRgb(24, 24, 27)), Accent = Ink.Focus;

    public static TextBlock Text(string text, double size, FontWeight weight, Brush? brush = null)
    {
        var block = Glyphs.Label(text, size, weight, brush); block.TextWrapping = TextWrapping.Wrap; block.TextTrimming = TextTrimming.None;
        return block;
    }

    /// <summary>A titled group: rows on one rounded plate, separated by hairlines.</summary>
    public static FrameworkElement Group(string title, params UIElement[] rows)
    {
        var plate = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) plate.Children.Add(new Border { Height = 1, Background = Ink.White(0.06), Margin = new Thickness(16, 0, 0, 0) });
            plate.Children.Add(rows[i]);
        }
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };
        if (title.Length > 0) { var label = Text(title, 12, FontWeights.SemiBold, Ink.Secondary); label.Margin = new Thickness(4, 0, 0, 8); group.Children.Add(label); }
        group.Children.Add(new Border { Background = Ink.White(0.05), BorderBrush = Ink.White(0.06), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = plate });
        return group;
    }

    public static Grid Row(string title, string detail, UIElement? control)
    {
        var row = new Grid { MinHeight = 52 };
        row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 10, 20, 10), Children = { Text(title, 13, FontWeights.Medium) } };
        if (detail.Length > 0) { var second = Text(detail, 11.5, FontWeights.Normal, Ink.Secondary); second.Margin = new Thickness(0, 3, 0, 0); second.LineHeight = 16; words.Children.Add(second); }
        row.Children.Add(words);
        if (control is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center; element.Margin = new Thickness(0, 0, 16, 0);
            Grid.SetColumn(element, 1); row.Children.Add(element);
        }
        return row;
    }

    public static Grid Toggle(string title, string detail, bool value, Action<bool> changed) => Row(title, detail, new Switch(title, value, changed));

    public static Grid Choice<T>(string title, string detail, IReadOnlyList<(T Value, string Name)> options, T value, Action<T> changed) where T : notnull =>
        Row(title, detail, new Segments(title, options.Select(option => option.Name).ToArray(), Math.Max(0, options.ToList().FindIndex(option => option.Value.Equals(value))), index => changed(options[index].Value)));

    public static Grid Slider(string title, string detail, double minimum, double maximum, double value, Func<double, string> show, Action<double> changed)
    {
        var label = Glyphs.Label(show(value), 12, FontWeights.Medium, Ink.Secondary, true); label.Width = 58; label.TextAlignment = TextAlignment.Right;
        var slider = new CapsuleSlider(title) { Width = 170, Value = (value - minimum) / (maximum - minimum) };
        slider.Dragging += v => label.Text = show(minimum + v * (maximum - minimum));
        slider.Committed += v => changed(minimum + v * (maximum - minimum));
        return Row(title, detail, new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, label } });
    }

    public static Grid Actions(string title, string detail, params IslandButton[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var button in buttons) { if (panel.Children.Count > 0) button.Margin = new Thickness(8, 0, 0, 0); panel.Children.Add(button); }
        return Row(title, detail, panel);
    }

    /// <summary>A single-line text field. Reports when the person leaves it or presses Enter.</summary>
    public static TextBox Field(string name, string value, double width, Action<string> changed)
    {
        var box = new TextBox
        {
            Text = value, Width = width, Height = 30, FontFamily = Fonts.Ui, FontSize = 12.5, Foreground = Ink.Primary, CaretBrush = Ink.Primary,
            SelectionBrush = Ink.White(0.35), VerticalContentAlignment = VerticalAlignment.Center, Template = FieldTemplate()
        };
        AutomationProperties.SetName(box, name);
        var last = value;
        void Commit() { if (box.Text == last) return; last = box.Text; changed(box.Text); }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, args) => { if (args.Key == Key.Enter) Commit(); };
        return box;
    }

    internal static ControlTemplate FieldTemplate(double radius = 9)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Ink.White(0.08)); border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BorderBrushProperty, Ink.White(0.08)); border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        host.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 8, 0)); host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(host);
        return new ControlTemplate(typeof(TextBox)) { VisualTree = border };
    }

    /// <summary>A scroller whose bar is a thin capsule that stays out of the way.</summary>
    public static ScrollViewer Scroller(UIElement content)
    {
        var viewer = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        viewer.Resources.Add(typeof(ScrollBar), ScrollStyle());
        return viewer;
    }

    private static Style ScrollStyle()
    {
        const string xaml = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ScrollBar">
              <Setter Property="Width" Value="8"/><Setter Property="MinWidth" Value="8"/><Setter Property="Background" Value="Transparent"/>
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
                <Track x:Name="PART_Track" IsDirectionReversed="True"><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb">
                  <Border Background="#40FFFFFF" CornerRadius="2" Width="4" HorizontalAlignment="Center"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
            """;
        return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
    }
}

/// <summary>An on/off switch with a springy knob.</summary>
internal sealed class Switch : ToggleButton
{
    private readonly SpringValue _knob;
    private double _at;
    public Switch(string name, bool value, Action<bool> changed)
    {
        Width = 38; Height = 22; IsChecked = value; Template = new ControlTemplate(typeof(ToggleButton)); FocusVisualStyle = null; _at = value ? 1 : 0;
        AutomationProperties.SetName(this, name);
        _knob = new SpringValue(_at, at => { _at = at; InvalidateVisual(); });
        Click += (_, _) => { _knob.To(IsChecked == true ? 1 : 0, Motion.Snappy); changed(IsChecked == true); };
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }
    protected override void OnRender(DrawingContext context)
    {
        var on = Math.Clamp(_at, 0, 1);
        context.DrawRoundedRectangle(Ink.White(0.16), IsKeyboardFocused ? new Pen(Ink.White(0.6), 1.5) : null, new Rect(0, 0, 38, 22), 11, 11);
        context.PushOpacity(on); context.DrawRoundedRectangle(SettingsKit.Accent, null, new Rect(0, 0, 38, 22), 11, 11); context.Pop();
        context.DrawEllipse(Brushes.White, null, new Point(11 + 16 * _at, 11), 8.5, 8.5);
    }
}

/// <summary>A row of options with a pill that slides to the chosen one.</summary>
internal sealed class Segments : Border
{
    private readonly List<IslandButton> _buttons = new();
    private readonly SpringValue _x, _width;
    public Segments(string name, string[] options, int selected, Action<int> changed)
    {
        Background = Ink.Well; CornerRadius = new CornerRadius(10); Padding = new Thickness(3); Height = 32;
        AutomationProperties.SetName(this, name);
        var pill = new Border { Background = Ink.White(0.19), CornerRadius = new CornerRadius(7.5), HorizontalAlignment = HorizontalAlignment.Left };
        var move = new TranslateTransform(); pill.RenderTransform = move;
        _x = new SpringValue(0, x => move.X = x, 0.05); _width = new SpringValue(20, width => pill.Width = Math.Max(1, width), 0.05);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < options.Length; i++)
        {
            var index = i;
            var button = new IslandButton(ButtonLook.Tab, double.NaN, 26, Glyphs.Label(options[i], 12, FontWeights.Medium), options[i]) { Padding = new Thickness(11, 0, 11, 0), Tag = new CornerRadius(7.5) };
            button.Click += (_, _) => { Show(index, true); changed(index); };
            _buttons.Add(button); row.Children.Add(button);
        }
        Child = new Grid { Children = { pill, row } };
        Loaded += (_, _) => Show(selected, false);
    }
    private void Show(int index, bool animate)
    {
        double x = 0; for (var i = 0; i < index; i++) x += _buttons[i].ActualWidth;
        if (animate) { _x.To(x, Motion.Snappy); _width.To(_buttons[index].ActualWidth, Motion.Snappy); } else { _x.Snap(x); _width.Snap(_buttons[index].ActualWidth); }
        for (var i = 0; i < _buttons.Count; i++) ((UIElement)_buttons[i].Content).Opacity = i == index ? 1 : 0.6;
    }
}

/// <summary>Click it and press the keys you want. Esc leaves it as it was; Backspace turns it off.</summary>
internal sealed class ShortcutBox : Button
{
    private string _value; private bool _listening;
    private readonly TextBlock _label = Glyphs.Label("", 12, FontWeights.SemiBold);
    private readonly Func<string, bool> _changed;
    private readonly Border _plate;
    public ShortcutBox(string name, string value, Func<string, bool> changed)
    {
        _value = value; _changed = changed; Height = 30; MinWidth = 120; FocusVisualStyle = null;
        _plate = new Border { Background = Ink.White(0.08), BorderBrush = Ink.White(0.1), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 0, 12, 0), Child = _label };
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        var template = new FrameworkElementFactory(typeof(ContentPresenter)); Template = new ControlTemplate(typeof(Button)) { VisualTree = template };
        Content = _plate; AutomationProperties.SetName(this, name);
        Click += (_, _) => { _listening = true; Focus(); Refresh(); };
        LostKeyboardFocus += (_, _) => { _listening = false; Refresh(); };
        Refresh();
    }
    private void Refresh(string? message = null)
    {
        _label.Text = message ?? (_listening ? "Pulsa las teclas" : _value.Length == 0 ? "Sin atajo" : Shortcut.Show(_value));
        _label.Foreground = _listening || message is not null ? Ink.Secondary : Ink.Primary; _plate.BorderBrush = _listening ? Ink.White(0.5) : Ink.White(0.1);
    }
    protected override void OnPreviewKeyDown(KeyEventArgs args)
    {
        if (!_listening) { base.OnPreviewKeyDown(args); return; }
        args.Handled = true;
        var key = args.Key == Key.System ? args.SystemKey : args.Key;
        if (key == Key.Escape) { _listening = false; Refresh(); return; }
        if (key == Key.Back) { Finish(""); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var modifiers = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) modifiers |= ModifierKeys.Windows;
        var chosen = new Shortcut(modifiers, key);
        if (chosen.Problem is { } problem) { Refresh(problem); return; }
        Finish(chosen.ToString());
    }
    private void Finish(string value)
    {
        _listening = false;
        if (_changed(value)) { _value = value; Refresh(); } else Refresh("Ya la usa otra app");
    }
}

/// <summary>A key combination, stored as "Win+Alt+V".</summary>
internal readonly record struct Shortcut(ModifierKeys Modifiers, Key Key)
{
    public static Shortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var modifiers = ModifierKeys.None; Key? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("Win", StringComparison.OrdinalIgnoreCase)) modifiers |= ModifierKeys.Windows;
            else if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) modifiers |= ModifierKeys.Control;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= ModifierKeys.Alt;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= ModifierKeys.Shift;
            else if (key is null && Enum.TryParse<Key>(part.Length == 1 && char.IsDigit(part[0]) ? "D" + part : part, true, out var found) && found != Key.None) key = found;
            else return null;
        }
        return key is { } value ? new Shortcut(modifiers, value) : null;
    }

    /// Why a combination is a bad idea on Windows, or null if it is fine.
    public string? Problem
    {
        get
        {
            if (Modifiers is ModifierKeys.None or ModifierKeys.Shift && Key is < Key.F1 or > Key.F24) return "Añade Win, Ctrl o Alt";
            // Ctrl+Alt is AltGr: @, #, €, [ and ] on a Spanish keyboard.
            if (Modifiers.HasFlag(ModifierKeys.Control) && Modifiers.HasFlag(ModifierKeys.Alt) && !Modifiers.HasFlag(ModifierKeys.Windows)) return "Ctrl+Alt es AltGr";
            return null;
        }
    }
    public uint Native => (uint)((Modifiers.HasFlag(ModifierKeys.Alt) ? 1 : 0) | (Modifiers.HasFlag(ModifierKeys.Control) ? 2 : 0) | (Modifiers.HasFlag(ModifierKeys.Shift) ? 4 : 0) | (Modifiers.HasFlag(ModifierKeys.Windows) ? 8 : 0));
    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);
    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(Key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (Key - Key.D0))).ToString() : Key.ToString());
        return string.Join('+', parts);
    }
    public static string Show(string text) => text.Replace("+", "  ").Replace("Win", "⊞").Replace("Shift", "⇧");
}
