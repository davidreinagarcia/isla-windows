using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>The next meeting with its countdown and a button to join, then what else is coming. After Veylit's TodayCard (MIT).</summary>
internal sealed class TodayCard : Grid, IIslandCard
{
    private static readonly Color[] Tints = { Color.FromRgb(125, 170, 255), Color.FromRgb(255, 158, 135), Color.FromRgb(190, 150, 255), Color.FromRgb(120, 215, 190) };
    public static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");
    private const int Rows = 3;
    private readonly CalendarFeed _feed;
    private readonly StackPanel _stack = new();
    private bool _visible;
    public event Action? LayoutChanged;
    public event Action? ConnectRequested;
    public double? PreferredHeight { get; private set; } = 72;
    public static Color Tint(Meeting meeting) => Tints[meeting.Calendar % Tints.Length];

    public TodayCard(CalendarFeed feed)
    {
        _feed = feed; Children.Add(_stack);
        _feed.Changed += Refresh; _feed.Minute += Refresh; Refresh();
    }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) Refresh(); }

    /// <summary>The one to talk about: running now or next, and never one that lasts all day.</summary>
    public static Meeting? Next(IReadOnlyList<Meeting> meetings, DateTime now)
    {
        // Something starting soon matters more than a long block already under way.
        var coming = meetings.FirstOrDefault(m => !m.AllDay && m.Start > now); var running = meetings.LastOrDefault(m => !m.AllDay && m.Start <= now && m.End > now);
        return running is null || coming is not null && coming.Start - now <= TimeSpan.FromMinutes(15) ? coming ?? running : running;
    }

    private void Refresh()
    {
        var now = DateTime.Now; var next = Next(_feed.Meetings, now);
        var later = _feed.Meetings.Where(m => m != next && m.End > now && (m.AllDay ? m.Start.Date <= now.Date.AddDays(1) : m.Start > now)).OrderBy(m => m.Start.Date <= now.Date ? now.Date : m.Start.Date).ThenBy(m => !m.AllDay).ThenBy(m => m.Start).Take(Rows).ToArray();
        var height = _feed.State == FeedState.None ? 72 : 68 + (later.Length > 0 ? 8 + 12 + later.Length * 28 : 0);
        if (height != PreferredHeight) { PreferredHeight = height; LayoutChanged?.Invoke(); }
        Height = height;
        if (!_visible) return;
        _stack.Children.Clear();
        if (_feed.State == FeedState.None)
        {
            var empty = new EmptyCard(Glyphs.Calendar, "Aquí verás tu próxima reunión", "Conecta Google Calendar una vez y listo.") { Height = 72 };
            empty.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chip = IslandButton.Chip("Conectar", () => ConnectRequested?.Invoke(), true); SetColumn(chip, 2); empty.Children.Add(chip); _stack.Children.Add(empty); return;
        }
        _stack.Children.Add(next is null ? Free() : Big(next, now));
        if (later.Length == 0) return;
        var list = new StackPanel(); foreach (var meeting in later) list.Children.Add(Small(meeting, now));
        _stack.Children.Add(new Border { Background = Ink.Fill, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 8, 0, 0), Child = list });
    }

    private Border Free()
    {
        var words = _feed.State switch { FeedState.Loading => "Leyendo el calendario", FeedState.Offline when _feed.Meetings.Count == 0 => "No he podido leer el calendario. Lo reintento solo.", _ => "No hay más reuniones esta semana" };
        var icon = Glyphs.Icon(Glyphs.Calendar, 16, Ink.Secondary); icon.Margin = new Thickness(4, 0, 14, 0);
        return new Border { Height = 68, Background = Ink.Fill, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 0, 14, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, Glyphs.Label(words, 13, FontWeights.Medium, Ink.Secondary) } } };
    }

    private static Border Big(Meeting meeting, DateTime now)
    {
        var tint = Ink.Solid(Tint(meeting)); var live = meeting.Start <= now;
        var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new Border { Width = 4, Height = 40, CornerRadius = new CornerRadius(2), Background = tint, Margin = new Thickness(0, 0, 12, 0) });
        var when = Glyphs.Label(live ? $"Ahora · {Left(meeting.End - now)}" : $"Después · en {Span(meeting.Start - now)}", 11, FontWeights.SemiBold, tint);
        var title = Glyphs.Label(meeting.Title, 14, FontWeights.SemiBold); title.Margin = new Thickness(0, 2, 0, 2);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { when, title, Glyphs.Label(Range(meeting, now), 11, FontWeights.Normal, Ink.Tertiary) } };
        SetColumn(words, 1); row.Children.Add(words);
        if (meeting.Join is { } link)
        {
            var join = IslandButton.Chip("Unirse", () => Open(link), meeting.Start - now < TimeSpan.FromMinutes(15)); join.Margin = new Thickness(12, 0, 0, 0); SetColumn(join, 2); row.Children.Add(join);
        }
        return new Border { Height = 68, Background = Ink.Fill, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 0, 14, 0), Child = row };
    }

    private static Grid Small(Meeting meeting, DateTime now)
    {
        var row = new Grid { Height = 28 }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) }); row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Ink.Solid(Tint(meeting)), HorizontalAlignment = HorizontalAlignment.Left });
        var when = Glyphs.Label(meeting.AllDay ? Day(meeting.Start, now) is { Length: > 0 } day ? day : "Todo el día" : (Day(meeting.Start, now) + " " + meeting.Start.ToString("H:mm")).Trim(), 12, FontWeights.Medium, Ink.Secondary, true);
        var title = Glyphs.Label(meeting.Title, 12.5, FontWeights.Medium); SetColumn(when, 1); SetColumn(title, 2); row.Children.Add(when); row.Children.Add(title); return row;
    }

    public static void Open(Uri link) { try { Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true })?.Dispose(); } catch (System.ComponentModel.Win32Exception ex) { Log.Error("Open the meeting", ex); } }

    private static string Day(DateTime date, DateTime now) => date.Date <= now.Date ? "" : date.Date == now.Date.AddDays(1) ? "Mañana" : Capital(date.ToString("ddd d", Spanish));
    private static string Capital(string text) => char.ToUpper(text[0], Spanish) + text[1..];
    private static string Range(Meeting meeting, DateTime now) => $"{Day(meeting.Start, now)} {meeting.Start:H:mm} a {meeting.End:H:mm}{(meeting.Place.Length > 0 && !meeting.Place.StartsWith("http") ? " · " + meeting.Place.ReplaceLineEndings(" ") : "")}".Trim();
    internal static string Span(TimeSpan span)
    {
        var minutes = Math.Max(0, (int)Math.Ceiling(span.TotalMinutes));
        return minutes >= 1440 ? minutes / 1440 == 1 ? "1 día" : $"{minutes / 1440} días" : minutes >= 60 ? minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min";
    }
    private static string Left(TimeSpan span) => (Math.Ceiling(span.TotalMinutes) == 1 ? "queda " : "quedan ") + Span(span);

    /// Minutes until it starts, within the last half hour before it and its first two minutes.
    public static int? MinutesAway(DateTime start, DateTime now)
    {
        var seconds = (start - now).TotalSeconds;
        return seconds is > -120 and <= 1800 ? Math.Max(0, (int)Math.Ceiling(seconds / 60)) : null;
    }
}

internal sealed partial class IslandFeatures
{
    private CalendarFeed _calendar = null!;
    private readonly HashSet<(string, DateTime, bool)> _told = new();

    private void StartToday()
    {
        _calendar = new CalendarFeed(SettingsStore.DirectoryPath, _ui);
        var card = new TodayCard(_calendar); card.ConnectRequested += () => { _island.Collapse(); SettingsRequested?.Invoke("today"); };
        _island.AddCard(IslandTab.Today, card);
        _calendar.Changed += ShowToday; _calendar.Minute += ShowToday;
    }

    private void ShowToday()
    {
        var now = DateTime.Now; var next = TodayCard.Next(_calendar.Meetings, now);
        if (next is null || TodayCard.MinutesAway(next.Start, now) is not { } minutes) { _island.SetActivity("meeting", null); return; }
        // In its last ten minutes a meeting outranks the music.
        _island.SetActivity("meeting", new Activity("meeting", minutes <= 10 ? 55 : 15, IslandTab.Today, Glyphs.Calendar, TodayCard.Tint(next)) { Text = minutes == 0 ? "Ya" : $"{minutes} min", Center = next.Title });
        var starting = minutes == 0;
        if (!_settings.Current.MeetingPeek || !starting && minutes > _settings.Current.MeetingLead || !_told.Add((next.Id, next.Start, starting))) return;
        _island.Announce(new Notice(Glyphs.Calendar, TodayCard.Tint(next), next.Title, starting ? "Empieza ahora" : $"Empieza en {minutes} min", IslandTab.Today, starting ? 10 : 6)
        { Action = next.Join is null ? null : "Unirse", Run = next.Join is { } link ? () => TodayCard.Open(link) : null });
    }

    private IEnumerable<UIElement> TodayPage()
    {
        var now = _settings.Current; var rows = new List<UIElement>();
        for (var i = 0; i < _calendar.Count; i++) { var index = i; rows.Add(SettingsKit.Actions(_calendar.HostOf(i), "Conectado. La dirección está cifrada y no se vuelve a mostrar.", IslandButton.Chip("Quitar", () => { _calendar.Remove(index); PageChanged?.Invoke("today"); }))); }
        var answer = SettingsKit.Text("", 11.5, FontWeights.Normal, Ink.Alarm); answer.Margin = new Thickness(16, 0, 16, 10); answer.Visibility = Visibility.Collapsed;
        TextBox field = null!; field = SettingsKit.Field("Dirección secreta del calendario", "", 250, async text =>
        {
            if (text.Trim().Length == 0) return;
            field.Text = ""; answer.Foreground = Ink.Secondary; answer.Text = "Comprobando."; answer.Visibility = Visibility.Visible;
            var problem = await _calendar.Add(text); foreach (var copy in _clips.Store.Items.Where(item => item.Text.Contains(text.Trim())).ToArray()) _clips.Store.Remove(copy);
            if (problem.Length == 0) { PageChanged?.Invoke("today"); return; }
            answer.Foreground = Ink.Alarm; answer.Text = problem;
        });
        rows.Add(new StackPanel { Children = { SettingsKit.Row(_calendar.Count == 0 ? "Conectar Google Calendar" : "Añadir otro calendario", "Pega aquí la dirección secreta y pulsa Intro.", field), answer } });
        yield return SettingsKit.Group("Calendarios", rows.ToArray());
        yield return SettingsKit.Group("Dónde está esa dirección",
            SettingsKit.Actions("En Google Calendar, desde el ordenador", "Configuración, elige tu calendario a la izquierda, baja hasta «Integrar el calendario» y copia «Dirección secreta en formato iCal». Quien la tenga puede leer tu calendario, así que no la compartas.",
                IslandButton.Chip("Abrir", () => TodayCard.Open(new Uri("https://calendar.google.com/calendar/u/0/r/settings")))));
        yield return SettingsKit.Group("Avisos",
            SettingsKit.Toggle("Avisar antes de cada reunión", "La isla crece un momento, con el botón para unirte.", now.MeetingPeek, on => Save(s => s with { MeetingPeek = on })),
            SettingsKit.Choice("Con cuánta antelación", "", new[] { (2, "2 min"), (5, "5 min"), (10, "10 min"), (15, "15 min") }, now.MeetingLead, lead => Save(s => s with { MeetingLead = lead })));
        yield return WeatherGroup();
        yield return SettingsKit.Group("Enfoque",
            SettingsKit.Toggle("No dejar que el equipo se duerma", "Mientras dura una sesión de enfoque.", now.FocusAwake, on => Save(s => s with { FocusAwake = on })));
    }

    internal string DebugToday(string what)
    {
        if (what == "sample")
        {
            var now = DateTime.Now;
            _calendar.Pretend(new List<Meeting> { new("1", "Revisión del proyecto", now.AddMinutes(9.5), now.AddMinutes(55), false, "Sala 2", new Uri("https://meet.google.com/abc"), 0), new("2", "Comida con Marta", now.AddHours(3), now.AddHours(4), false, "", null, 1), new("3", "Cumpleaños de Ana", now.Date.AddDays(1), now.Date.AddDays(2), true, "", null, 2), new("4", "Dentista", now.Date.AddDays(3).AddHours(10), now.Date.AddDays(3).AddHours(11), false, "", null, 0) });
            return "ok";
        }
        return $"state={_calendar.State} calendars={_calendar.Count} meetings={_calendar.Meetings.Count}";
    }
}
