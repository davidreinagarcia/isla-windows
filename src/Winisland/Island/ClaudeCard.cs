using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Winisland.Island;

/// <summary>What is left to use, what Claude is doing, and a line to ask it something.</summary>
internal sealed class ClaudeCard : Grid, IIslandCard
{
    public static readonly Color Clay = Color.FromRgb(232, 137, 104);
    private static readonly Brush ClayBrush = Ink.Solid(Clay);
    private const double Usage = 38, Composer = 34, RowHeight = 40;
    private readonly ClaudeService _claude;
    private readonly Func<string> _folder;
    private readonly Grid _usage = new() { Height = Usage };
    private readonly Border _middle = new() { Margin = new Thickness(0, Gaps.S, 0, Gaps.S) };
    private readonly TextBox _box;
    private bool _visible;
    private double _middleHeight = RowHeight;
    public double? PreferredHeight => Usage + _middleHeight + Gaps.S * 2 + Composer;
    public event Action? LayoutChanged;
    public event Action? ConnectRequested;
    public event Action<TextBox>? Typing;


    public ClaudeCard(ClaudeService claude, Func<string> folder)
    {
        _claude = claude; _folder = folder;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _box = new TextBox { Height = Composer, FontFamily = Fonts.Ui, FontSize = 13, Foreground = Ink.Primary, CaretBrush = Ink.Primary, SelectionBrush = Ink.White(0.35), Template = SettingsKit.FieldTemplate(17), VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 34, 0), MaxLength = 20000 };
        System.Windows.Automation.AutomationProperties.SetName(_box, "Pídele algo a Claude");
        var hint = Glyphs.Label("Pídele algo a Claude", 13, FontWeights.Normal, Ink.Tertiary); hint.Margin = new Thickness(17, 0, 0, 0);
        var send = new IslandButton(ButtonLook.Icon, 26, 26, Glyphs.Icon("", 11, Brushes.Black), "Enviar") { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 0), Visibility = Visibility.Hidden };
        send.SetRest(0.92); send.Click += (_, _) => Send();
        _box.TextChanged += (_, _) => { hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; send.Visibility = _box.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Hidden; };
        _box.PreviewMouseLeftButtonDown += (_, _) => Typing?.Invoke(_box);
        _box.PreviewKeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; Send(); } };
        var composer = new Grid { Children = { _box, hint, send } };
        SetRow(_middle, 1); SetRow(composer, 2); Children.Add(_usage); Children.Add(_middle); Children.Add(composer);
        _claude.Changed += Refresh; Refresh();
    }

    public void SetVisible(bool visible) { if (visible == _visible) return; _visible = visible; if (visible) Refresh(); }

    private void Send()
    {
        var text = _box.Text.Trim(); if (text.Length == 0 || _claude.Task is { Running: true }) return;
        _claude.Send(text, _folder()); _box.Text = "";
    }

    private void Refresh()
    {
        var before = _middleHeight;
        _middleHeight = _claude.Ask is not null ? 104 : _claude.Task is { } task ? task.Running ? RowHeight + 16 : 104 : Math.Clamp(_claude.Sessions.Count, 1, 2) * (RowHeight + 4) - 4;
        Height = PreferredHeight!.Value; if (before != _middleHeight) LayoutChanged?.Invoke();
        if (!_visible) return;
        ShowUsage();
        _middle.Height = _middleHeight;
        _middle.Child = _claude.Ask is { } ask ? AskView(ask) : _claude.Task is { } now ? TaskView(now) : SessionsView();
    }

    private void ShowUsage()
    {
        _usage.Children.Clear(); _usage.ColumnDefinitions.Clear();
        _usage.ColumnDefinitions.Add(new ColumnDefinition()); _usage.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (_claude.FiveHours is null && _claude.Week is null)
        {
            var connected = ClaudeService.Connected;
            _usage.Children.Add(Glyphs.Label(connected ? "Tu uso aparecerá con la próxima respuesta de Claude" : "Conecta Claude Code para ver cuánto llevas gastado", 12.5, FontWeights.Medium, Ink.Secondary));
            if (!connected) { var chip = IslandButton.Chip("Conectar", () => ConnectRequested?.Invoke(), true); SetColumn(chip, 1); _usage.Children.Add(chip); }
            return;
        }
        _usage.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        var now = DateTimeOffset.Now;
        void Gauge(int column, string name, ClaudeLimit? limit)
        {
            if (limit is null) return;
            var left = limit.Left(now); var tint = left < 0.1 ? Ink.Red : left < 0.25 ? Ink.Alarm : ClayBrush;
            var line = new Grid { Margin = new Thickness(0, 0, 0, 6), Children = { Glyphs.Label(name, 12, FontWeights.Medium, Ink.Secondary) } };
            var value = Glyphs.Label($"Llevas {(1 - left) * 100:0} %", 12, FontWeights.SemiBold, digits: true); value.HorizontalAlignment = HorizontalAlignment.Right; line.Children.Add(value);
            var gauge = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(column == 0 ? 2 : 12, 0, column == 0 ? 12 : 2, 0), Children = { line, new Bar(1 - left) { Tint = tint, Height = 4 } } };
            SetColumn(gauge, column); _usage.Children.Add(gauge);
        }
        Gauge(0, "Sesión · " + Until(_claude.FiveHours, now), _claude.FiveHours); Gauge(1, "Semana · " + Until(_claude.Week, now), _claude.Week);
    }

    internal static string Until(ClaudeLimit? limit, DateTimeOffset now)
    {
        if (limit is null) return "";
        var wait = limit.Resets - now;
        return wait <= TimeSpan.Zero ? "renovada" : wait.TotalHours < 20 ? "hasta las " + limit.Resets.LocalDateTime.ToString("H:mm") : "hasta el " + limit.Resets.LocalDateTime.ToString("ddd H:mm");
    }

    private FrameworkElement SessionsView()
    {
        var list = new StackPanel();
        foreach (var session in _claude.Sessions.Take(2))
        {
            var row = new Grid { Margin = new Thickness(12, 0, 12, 0) }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Glyphs.Icon(Glyphs.Spark, 14, session.Working ? ClayBrush : Ink.Tertiary); icon.HorizontalAlignment = HorizontalAlignment.Left; row.Children.Add(icon);
            var name = Glyphs.Label(session.Name, 13, FontWeights.Medium); SetColumn(name, 1); row.Children.Add(name);
            var state = Glyphs.Label(session.Working ? "Trabajando" : session.Status == "idle" ? "En espera" : session.Status == "waiting" ? "Te espera" : session.Status, 12, FontWeights.Medium, session.Working ? ClayBrush : Ink.Secondary); state.Margin = new Thickness(12, 0, 0, 0); SetColumn(state, 2); row.Children.Add(state);
            var button = new IslandButton(ButtonLook.Row, double.NaN, RowHeight, row, "Ir a " + session.Name) { Margin = new Thickness(0, 0, 0, 4) }; button.SetRest(0.08); button.Click += (_, _) => ClaudeService.BringToFront(session); list.Children.Add(button);
        }
        if (list.Children.Count > 0) return list;
        return new Border { Height = RowHeight, CornerRadius = new CornerRadius(11), Background = Ink.Fill, Padding = new Thickness(12, 0, 12, 0), Child = Glyphs.Label("Claude no está trabajando ahora", 13, FontWeights.Medium, Ink.Secondary) };
    }

    private FrameworkElement AskView(ClaudeAsk ask)
    {
        var name = _claude.Sessions.FirstOrDefault(session => session.Id == ask.SessionId)?.Name;
        var title = Glyphs.Label(ask.Tool is "Bash" or "PowerShell" ? "¿Puede ejecutar esto?" : ask.Tool is "Edit" or "Write" ? "¿Puede cambiar este archivo?" : $"¿Puede usar {ask.Tool}?", 13, FontWeights.SemiBold);
        var who = Glyphs.Label(name ?? "", 11.5, FontWeights.Normal, Ink.Secondary); who.HorizontalAlignment = HorizontalAlignment.Right; who.MaxWidth = 200;
        var detail = new TextBlock { Text = ask.Detail, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Ink.Primary, TextWrapping = TextWrapping.Wrap };
        var scroll = SettingsKit.Scroller(detail); scroll.Height = 32; scroll.Margin = new Thickness(0, 5, 0, 7); scroll.PreviewMouseWheel += (_, args) => { scroll.ScrollToVerticalOffset(scroll.VerticalOffset - args.Delta * 0.3); args.Handled = true; };
        var deny = IslandButton.Chip("Denegar", () => _claude.Answer(ask, false)); var allow = new IslandButton(ButtonLook.Chip, double.NaN, 26, Glyphs.Label("Permitir", 12, FontWeights.SemiBold, Brushes.Black), "Permitir") { Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
        allow.SetRest(0.92); allow.Click += (_, _) => _claude.Answer(ask, true);
        return new Border { CornerRadius = new CornerRadius(14), Background = Ink.Fill, Padding = new Thickness(14, 9, 10, 9), Child = new StackPanel { Children = { new Grid { Children = { title, who } }, scroll, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { deny, allow } } } } };
    }

    private FrameworkElement TaskView(ClaudeTask task)
    {
        var top = new Grid(); top.ColumnDefinitions.Add(new ColumnDefinition()); top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var prompt = Glyphs.Label(task.Prompt.ReplaceLineEndings(" "), task.Running ? 13 : 12, FontWeights.Medium, task.Running ? Ink.Primary : Ink.Secondary); top.Children.Add(prompt);
        if (task.Running)
        {
            var doing = Glyphs.Label(task.Doing.ReplaceLineEndings(" "), 12, FontWeights.Normal, ClayBrush); doing.Margin = new Thickness(0, 2, 12, 0);
            top.Children.Clear(); top.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { prompt, doing } });
            var stop = IslandButton.Chip("Detener", _claude.Stop); SetColumn(stop, 1); top.Children.Add(stop);
            return new Border { CornerRadius = new CornerRadius(14), Background = Ink.Fill, Padding = new Thickness(14, 0, 12, 0), Child = top };
        }
        var copy = new IslandButton(ButtonLook.Icon, 22, 22, Glyphs.Icon("", 11, Ink.Secondary), "Copiar la respuesta"); copy.Click += (_, _) => { try { Clipboard.SetText(task.Answer ?? ""); } catch (System.Runtime.InteropServices.ExternalException ex) { Winisland.Services.Log.Error("Copy the answer", ex); } };
        var close = new IslandButton(ButtonLook.Icon, 22, 22, Glyphs.Icon(Glyphs.Close, 9, Ink.Secondary), "Cerrar"); close.Click += (_, _) => _claude.ClearTask();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { copy, close } }; SetColumn(buttons, 1); top.Children.Add(buttons);
        var answer = new TextBlock { Text = Plain(task.Answer ?? ""), FontFamily = Fonts.Ui, FontSize = 13, LineHeight = 18, Foreground = task.Failed ? Ink.Alarm : Ink.Primary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 6, 0) };
        var scroll = SettingsKit.Scroller(answer); scroll.Height = 60; scroll.Margin = new Thickness(0, 4, 0, 0); scroll.PreviewMouseWheel += (_, args) => { scroll.ScrollToVerticalOffset(scroll.VerticalOffset - args.Delta * 0.3); args.Handled = true; };
        return new Border { CornerRadius = new CornerRadius(14), Background = Ink.Fill, Padding = new Thickness(14, 7, 8, 8), Child = new StackPanel { Children = { top, scroll } } };
    }

    /// The card has no room for formatting, so its marks go.
    internal static string Plain(string markdown) => System.Text.RegularExpressions.Regex.Replace(markdown.Trim(), @"\*\*(.+?)\*\*|`([^`\n]+)`|^#+\s+", match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, System.Text.RegularExpressions.RegexOptions.Multiline);
}

/// <summary>A still capsule showing a fraction.</summary>
internal sealed class Bar : FrameworkElement
{
    private double _value;
    public Brush Tint { get; set; } = Ink.Primary;
    public Bar(double value) { _value = value; IsHitTestVisible = false; }
    public void Set(double value) { if (value == _value) return; _value = value; InvalidateVisual(); }
    protected override void OnRender(DrawingContext context)
    {
        var radius = ActualHeight / 2;
        context.DrawRoundedRectangle(Ink.Rail, null, new Rect(0, 0, ActualWidth, ActualHeight), radius, radius);
        if (_value > 0.002) context.DrawRoundedRectangle(Tint, null, new Rect(0, 0, Math.Max(ActualHeight, ActualWidth * Math.Min(1, _value)), ActualHeight), radius, radius);
    }
}
