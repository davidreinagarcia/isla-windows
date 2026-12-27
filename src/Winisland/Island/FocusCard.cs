using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>Start a session, watch it run, or see that it ended. After Veylit's FocusCard (MIT).</summary>
internal sealed class FocusCard : Grid, IIslandCard
{
    private readonly FocusTimer _timer;
    private readonly Grid _start = new() { Height = 88 }, _running = new() { Height = 104 }, _done = new() { Height = 72 };
    private readonly ProgressRing _ring = new(92) { Thickness = 6 };
    private readonly TextBlock _clock = Glyphs.Label("", 18, FontWeights.SemiBold, digits: true), _state = Glyphs.Label("", 16, FontWeights.SemiBold), _ends = Glyphs.Label("", 12, FontWeights.Normal, Ink.Secondary, true), _custom = Glyphs.Label("30", 13, FontWeights.SemiBold, digits: true);
    private readonly IslandButton _pause;
    private int _minutes = 30;
    private bool _visible;
    public bool Completed { get; private set; }
    public event Action? LayoutChanged;
    public double? PreferredHeight => Completed ? 72 : _timer.IsStarted ? 104 : 88;

    public FocusCard(FocusTimer timer)
    {
        _timer = timer; Children.Add(_start); Children.Add(_running); Children.Add(_done);

        _start.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) }); _start.RowDefinitions.Add(new RowDefinition());
        var disc = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Ink.Solid(System.Windows.Media.Color.FromArgb(38, 92, 219, 158)), Child = Glyphs.Icon(Glyphs.Timer, 16, Ink.Focus), Margin = new Thickness(0, 0, 12, 0) };
        _start.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { disc, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Glyphs.Label("Empieza una sesión de enfoque", 14, FontWeights.SemiBold), Glyphs.Label("El tiempo se queda a la vista en la isla.", 12, FontWeights.Normal, Ink.Secondary) } } } });
        var row = new DockPanel { LastChildFill = false, VerticalAlignment = VerticalAlignment.Bottom, Height = 32 };
        foreach (var minutes in new[] { 15, 25, 50 }) { var chip = IslandButton.Chip($"{minutes} min", () => Begin(minutes)); chip.Margin = new Thickness(0, 0, 6, 0); row.Children.Add(chip); }
        var go = IslandButton.Chip("Empezar", () => Begin(_minutes), true); DockPanel.SetDock(go, Dock.Right); row.Children.Add(go);
        IslandButton Step(string glyph, string name, int by) { var button = new IslandButton(ButtonLook.Icon, 26, 26, Glyphs.Icon(glyph, 10), name); button.Click += (_, _) => { _minutes = Math.Clamp(_minutes + by, 5, 180); _custom.Text = _minutes.ToString(); }; return button; }
        _custom.Width = 30; _custom.TextAlignment = TextAlignment.Center;
        var length = new Border { Height = 26, CornerRadius = new CornerRadius(13), Background = Ink.Fill, Margin = new Thickness(0, 0, 6, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Step("", "Cinco minutos menos", -5), _custom, Step("", "Cinco minutos más", 5) } } };
        DockPanel.SetDock(length, Dock.Right); row.Children.Add(length); SetRow(row, 1); _start.Children.Add(row);

        _running.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); _running.ColumnDefinitions.Add(new ColumnDefinition());
        _clock.HorizontalAlignment = HorizontalAlignment.Center;
        _running.Children.Add(new Grid { Width = 92, Height = 92, HorizontalAlignment = HorizontalAlignment.Left, Children = { _ring, _clock } });
        _pause = new IslandButton(ButtonLook.Icon, 32, 32, Glyphs.Pause(13), "Pausa"); _pause.SetRest(0.08); _pause.Click += (_, _) => _timer.TogglePause();
        var more = IslandButton.Chip("+5 min", () => _timer.Extend(TimeSpan.FromMinutes(5))); more.Margin = new Thickness(8, 0, 0, 0);
        var stop = IslandButton.Chip("Terminar", () => _timer.Reset(_timer.Duration)); stop.Margin = new Thickness(8, 0, 0, 0);
        _ends.Margin = new Thickness(0, 4, 0, 14);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _state, _ends, new StackPanel { Orientation = Orientation.Horizontal, Children = { _pause, more, stop } } } }; SetColumn(words, 1); _running.Children.Add(words);

        var card = new EmptyCard(Glyphs.Check, "Sesión terminada", "Buen trabajo. Descansa un poco."); card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var again = IslandButton.Chip("Otra", () => Begin((int)Math.Max(1, _timer.Duration.TotalMinutes)), true); var close = IslandButton.Chip("Listo", () => { Completed = false; Refresh(); }); close.Margin = new Thickness(8, 0, 0, 0);
        var ends = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { again, close } }; SetColumn(ends, 2); card.Children.Add(ends); _done.Children.Add(card);

        _timer.Changed += (_, _) => Refresh(); _timer.Completed += (_, _) => { Completed = true; Refresh(); }; Refresh();
    }

    public void Begin(int minutes) { Completed = false; _timer.Start(minutes); }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) Refresh(); else if (Completed) { Completed = false; Refresh(); } }

    private double _height;
    private void Refresh()
    {
        if (_height != PreferredHeight) { _height = PreferredHeight!.Value; Height = _height; LayoutChanged?.Invoke(); }
        _start.Visibility = !Completed && !_timer.IsStarted ? Visibility.Visible : Visibility.Collapsed; _running.Visibility = !Completed && _timer.IsStarted ? Visibility.Visible : Visibility.Collapsed; _done.Visibility = Completed ? Visibility.Visible : Visibility.Collapsed;
        if (!_visible || !_timer.IsStarted) return;
        var paused = !_timer.IsRunning; _clock.Text = Clock(_timer.Remaining); _ring.Tint = paused ? Ink.Secondary : Ink.Focus; _ring.Set(Progress(_timer)); _ring.InvalidateVisual();
        _state.Text = paused ? "En pausa" : "Enfocado"; _ends.Text = paused ? $"Quedan {TodayCard.Span(_timer.Remaining)}" : $"Termina a las {DateTime.Now + _timer.Remaining:H:mm}";
        if (_pause.Tag2 != paused) { _pause.Tag2 = paused; _pause.Content = paused ? Glyphs.Play(13) : Glyphs.Pause(13); }
    }
    public static double Progress(FocusTimer timer) => 1 - timer.Remaining / timer.Duration;
    public static string Clock(TimeSpan left) { left = TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds)); return left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00}" : $"{left.Minutes}:{left.Seconds:00}"; }
}

internal sealed partial class IslandFeatures
{
    private readonly FocusTimer _focus = new();
    private bool _awake;

    private void StartFocus()
    {
        var card = new FocusCard(_focus); _island.AddCard(IslandTab.Focus, card);
        _focus.Changed += (_, _) => ShowFocus();
        _focus.Completed += (_, _) =>
        {
            System.Media.SystemSounds.Asterisk.Play();
            _island.Announce(new Notice(Glyphs.Check, Ink.FocusColor, "Sesión terminada", "Buen trabajo. Descansa un poco.", IslandTab.Focus, 8) { Action = "Otra", Run = () => card.Begin((int)Math.Max(1, _focus.Duration.TotalMinutes)) });
        };
    }

    private void ShowFocus()
    {
        var awake = _focus.IsRunning && _settings.Current.FocusAwake;
        if (awake != _awake) { _awake = awake; SetThreadExecutionState(awake ? 0x80000003 : 0x80000000); }
        _island.SetActivity("focus", !_focus.IsStarted ? null : new Activity("focus", 52, IslandTab.Focus, Glyphs.Timer, _focus.IsRunning ? Ink.FocusColor : Ink.WhiteColor(0.68)) { Text = FocusCard.Clock(_focus.Remaining), Ring = Math.Round(FocusCard.Progress(_focus), 2) });
    }
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    internal string DebugFocus(string what)
    {
        if (what.StartsWith("start ")) _focus.Start(TimeSpan.FromSeconds(int.Parse(what[6..]))); else if (what == "pause") _focus.TogglePause(); else if (what == "more") _focus.Extend(TimeSpan.FromMinutes(5)); else if (what == "stop") _focus.Reset(_focus.Duration); else return $"{_focus.Remaining}";
        return "ok";
    }
}
