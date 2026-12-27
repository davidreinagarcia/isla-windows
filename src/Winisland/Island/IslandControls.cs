using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Winisland.Island;

/// <summary>Segoe Fluent Icons code points standing in for Veylit's SF Symbols.</summary>
internal static class Glyphs
{
    public const string Calendar = "", Timer = "", Tray = "", Clips = "", Note = "", Pin = "", Pinned = "",
        Spark = "\u273B", Download = "", Close = "", Folder = "", Send = "", Settings = "", Music = "", Headphones = "", Speaker = "", Screen = "", Mute = "", Check = "",
        Undo = "\uE7A7", Hint = "\uE946", Pencil = "\uE70F", Bin = "\uE74D", Arrow = "\uE72A", Desktops = "\uE7C4", Volume0 = "", Volume1 = "", Volume2 = "", Volume3 = "", Hide = "";

    public static string Battery(int percent, bool charging) => ((char)((charging ? 0xEBAB : 0xEBA0) + Math.Clamp((percent + 5) / 10, 0, 10))).ToString();

    public static TextBlock Icon(string glyph, double size, Brush? brush = null) => new()
    {
        Text = glyph, FontFamily = glyph == Spark ? Fonts.Symbols : Fonts.Icons, FontSize = glyph == Spark ? size * 1.25 : size, Foreground = brush ?? Ink.Primary,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    public static TextBlock Label(string text, double size, FontWeight weight, Brush? brush = null, bool digits = false)
    {
        var label = new TextBlock
        {
            Text = text, FontFamily = Fonts.Ui, FontSize = size, FontWeight = weight, Foreground = brush ?? Ink.Primary,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        // Fixed-width digits, so a running clock does not wobble.
        if (digits) System.Windows.Documents.Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        return label;
    }

    // Filled transport symbols with softly rounded corners, like SF Symbols.
    private static readonly Geometry PlayShape = Frozen("M 3,1.5 L 3,18.5 L 17.5,10 Z");
    private static readonly Geometry PauseShape = Frozen("M 3.2,2 L 6.8,2 L 6.8,18 L 3.2,18 Z M 13.2,2 L 16.8,2 L 16.8,18 L 13.2,18 Z");
    private static readonly Geometry ForwardShape = Frozen("M 1,3 L 1,17 L 12,10 Z M 13,3 L 13,17 L 24,10 Z");
    private static readonly Geometry BackShape = Frozen("M 24,3 L 24,17 L 13,10 Z M 12,3 L 12,17 L 1,10 Z");
    private static Geometry Frozen(string data) { var shape = Geometry.Parse(data); shape.Freeze(); return shape; }
    private static Viewbox Shape(Geometry geometry, double width, double height, double boxWidth) => new()
    {
        Width = width, Height = height, IsHitTestVisible = false,
        Child = new Canvas
        {
            Width = boxWidth, Height = 20,
            Children = { new Path { Data = geometry, Fill = Ink.Primary, Stroke = Ink.Primary, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round } }
        }
    };
    public static FrameworkElement Play(double size) => Shape(PlayShape, size, size, 20);
    public static FrameworkElement Pause(double size) => Shape(PauseShape, size, size, 20);
    public static FrameworkElement Forward(double height) => Shape(ForwardShape, height * 1.25, height, 25);
    public static FrameworkElement Back(double height) => Shape(BackShape, height * 1.25, height, 25);
}

internal enum ButtonLook { Icon, Tab, Chip, Row, Bare }

/// <summary>
/// Veylit's buttons: a soft highlight on hover and a dip on mouse down, not up.
/// A real Button, so keyboard and screen readers work.
/// </summary>
internal sealed class IslandButton : Button
{
    private static readonly ControlTemplate Shared = MakeTemplate();
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly SpringValue _press;
    private readonly SolidColorBrush _fill = new(Colors.Transparent);
    private readonly double _pressed;
    private Color _rest = Ink.WhiteColor(0);
    private double _hoverScale = 1;

    public IslandButton(ButtonLook look, double width, double height, UIElement content, string name)
    {
        Template = Shared; OverridesDefaultStyle = true; Background = _fill; BorderThickness = new Thickness(0);
        Width = width; Height = height; Content = content; FocusVisualStyle = null; Cursor = Cursors.Arrow;
        Tag = new CornerRadius((double.IsNaN(height) ? 24 : height) / 2);
        HorizontalContentAlignment = HorizontalAlignment.Center; VerticalContentAlignment = VerticalAlignment.Center;
        RenderTransform = _scale; RenderTransformOrigin = new Point(0.5, 0.5);
        AutomationProperties.SetName(this, name);
        _pressed = look == ButtonLook.Icon ? 0.92 : look == ButtonLook.Bare ? 0.95 : look == ButtonLook.Row ? 0.985 : 0.96;
        if (look == ButtonLook.Row)
        {
            Tag = new CornerRadius(11);
            HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        }
        Look = look;
        _press = new SpringValue(1, value => _scale.ScaleX = _scale.ScaleY = value, 0.0005);
        MouseEnter += (_, _) => Refresh(); MouseLeave += (_, _) => Refresh();
        IsKeyboardFocusedChanged += (_, _) => Refresh();
    }
    public ButtonLook Look { get; }
    /// Whatever state its owner last drew on it.
    public bool Tag2 { get; set; }

    /// <summary>A capsule with a word in it, 26 points tall.</summary>
    public static IslandButton Chip(string text, Action click, bool prominent = false)
    {
        var chip = new IslandButton(ButtonLook.Chip, double.NaN, 26, Glyphs.Label(text, 12, FontWeights.SemiBold), text) { Padding = new Thickness(12, 0, 12, 0) };
        chip.SetRest(prominent ? 0.17 : 0.08); chip.Click += (_, _) => click();
        return chip;
    }
    public double HoverScale { get => _hoverScale; set { _hoverScale = value; Refresh(); } }

    public void SetRest(double opacity) { _rest = Ink.WhiteColor(opacity); Refresh(); }

    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs args) { base.OnIsPressedChanged(args); Refresh(); }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        if (args.Property == IsEnabledProperty) Opacity = IsEnabled ? 1 : 0.3;
    }

    private void Refresh()
    {
        if (_press is null) return;
        var hot = IsEnabled && IsMouseOver;
        var focused = IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        _press.To(IsPressed ? _pressed : hot ? _hoverScale : 1, Motion.Snappy);
        if (Look == ButtonLook.Bare) return;
        var target = IsPressed ? 0.2 : hot || focused ? 0.13 : -1;
        var color = target < 0 ? _rest : Ink.WhiteColor(Math.Max(target, _rest.A / 255.0));
        _fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, TimeSpan.FromSeconds(0.14)) { EasingFunction = new QuadraticEase() });
    }

    private static ControlTemplate MakeTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.CornerRadiusProperty, new System.Windows.Data.Binding("Tag") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(HorizontalContentAlignmentProperty));
        content.SetValue(VerticalAlignmentProperty, new TemplateBindingExtension(VerticalContentAlignmentProperty));
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }
}

/// <summary>A capsule slider that thickens while hovered or dragged and tracks the pointer one to one.</summary>
internal sealed class CapsuleSlider : FrameworkElement
{
    private readonly SpringValue _thickness;
    private readonly string _name;
    private double _height = 4, _value;
    private double? _drag;
    public Brush Tint { get; set; } = Ink.Primary;
    public event Action<double>? Dragging;
    public event Action<double>? Committed;
    public bool IsDragging => _drag is not null;

    public CapsuleSlider(string name)
    {
        _name = name; Height = 14; Focusable = true; FocusVisualStyle = null;
        _thickness = new SpringValue(4, value => { _height = value; InvalidateVisual(); }, 0.02);
        MouseEnter += (_, _) => Refresh(); MouseLeave += (_, _) => Refresh();
        IsKeyboardFocusedChanged += (_, _) => Refresh();
    }

    public double Value
    {
        get => _value;
        set
        {
            value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            // Skip changes too small to see.
            if (Math.Abs(value - _value) * Math.Max(1, ActualWidth) < 0.2 && value is not (0 or 1)) return;
            if (value == _value) return;
            _value = value;
            if (_drag is null) InvalidateVisual();
        }
    }

    private void Refresh() => _thickness.To(IsEnabled && (IsMouseOver || IsDragging || IsKeyboardFocused) ? 7 : 4, Motion.Snappy);

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var top = (ActualHeight - _height) / 2; var radius = _height / 2;
        context.DrawRoundedRectangle(Ink.Rail, null, new Rect(0, top, ActualWidth, _height), radius, radius);
        context.DrawRoundedRectangle(Tint, null, new Rect(0, top, Math.Min(ActualWidth, Math.Max(_height, ActualWidth * (_drag ?? _value))), _height), radius, radius);
    }

    private double At(MouseEventArgs args) => Math.Clamp(args.GetPosition(this).X / Math.Max(1, ActualWidth), 0, 1);
    private void Show(double value) { _drag = value; InvalidateVisual(); Dragging?.Invoke(value); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs args)
    {
        if (!CaptureMouse()) return;
        args.Handled = true; Show(At(args)); Refresh();
    }
    protected override void OnMouseMove(MouseEventArgs args) { if (_drag is not null && IsMouseCaptured) Show(At(args)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs args)
    {
        if (_drag is null) return;
        args.Handled = true; Commit(At(args)); ReleaseMouseCapture();
    }
    protected override void OnLostMouseCapture(MouseEventArgs args) { _drag = null; InvalidateVisual(); Refresh(); }
    private void Commit(double value) { _drag = null; _value = value; InvalidateVisual(); Committed?.Invoke(value); Refresh(); }
    protected override void OnKeyDown(KeyEventArgs args)
    {
        var step = args.Key is Key.Right or Key.Up ? 0.05 : args.Key is Key.Left or Key.Down ? -0.05 : 0;
        if (step == 0) return;
        args.Handled = true; Step(step);
    }
    internal void Step(double step) { var value = Math.Clamp(_value + step, 0, 1); Dragging?.Invoke(value); Commit(value); }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    private sealed class Peer : FrameworkElementAutomationPeer, IRangeValueProvider
    {
        private readonly CapsuleSlider _slider;
        public Peer(CapsuleSlider slider) : base(slider) => _slider = slider;
        protected override string GetNameCore() => _slider._name;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.RangeValue ? this : base.GetPattern(pattern);
        public void SetValue(double value) => _slider.Step(value / 100 - _slider.Value);
        public double Value => _slider.Value * 100;
        public bool IsReadOnly => !_slider.IsEnabled;
        public double Maximum => 100;
        public double Minimum => 0;
        public double LargeChange => 5;
        public double SmallChange => 5;
    }
}
