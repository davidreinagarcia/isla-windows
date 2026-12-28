using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>What other apps have said, by conversation, newest first.</summary>
internal sealed class NoticesCard : Grid, IIslandCard
{
    public static readonly Color Green = Color.FromRgb(74, 214, 120);
    private static readonly Color[] People = { Color.FromRgb(125, 170, 255), Color.FromRgb(255, 158, 135), Color.FromRgb(190, 150, 255), Color.FromRgb(120, 215, 190), Color.FromRgb(255, 200, 110), Color.FromRgb(255, 140, 190) };
    private const double RowHeight = 48, Reading = 156, HeadHeight = 32;
    private readonly NoticeCenter _center;
    private readonly Func<bool> _visibleText;
    private bool _visible;
    private string? _open;
    public double? PreferredHeight { get; private set; } = 72;
    public event Action? LayoutChanged;
    public event Action? Read;
    public event Action<Conversation>? MuteRequested;
    public event Action<string>? OpenApp;

    public NoticesCard(NoticeCenter center, Func<bool> visibleText)
    {
        _center = center; _visibleText = visibleText;
        _center.Changed += Refresh; Refresh();
    }

    public void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        if (visible) { _center.SeeAll(); Read?.Invoke(); Refresh(); }
    }
    /// <summary>Goes straight to one conversation.</summary>
    public void Show(Conversation one) => Go(one.Key);
    public string? Showing => _visible ? _open : null;
    public bool Listing => _visible && _open is null;

    private void Go(string? key)
    {
        _open = key;
        if (Current is { } one) _center.MarkRead(one); Read?.Invoke(); Refresh();
    }
    private Conversation? Current => _center.All.FirstOrDefault(one => one.Key == _open);

    private void Resize(double height) { Height = height; if (PreferredHeight == height) return; PreferredHeight = height; LayoutChanged?.Invoke(); }

    private void Refresh()
    {
        var one = Current; if (one is null) _open = null;
        var rows = Math.Min(4, _center.All.Count); var hint = _center.Toasts.WindowsOff;
        Resize(one is not null ? HeadHeight + Reading : rows == 0 ? hint ? 72 + 8 + 44 : 72 : rows * (RowHeight + 4) - 4 + (hint ? 52 : 0));
        if (!_visible) return;
        Children.Clear();
        if (one is not null) { Children.Add(Reader(one)); return; }
        var stack = new StackPanel();
        if (rows == 0) stack.Children.Add(new EmptyCard("\uEA8F", "Todo al día", "Aquí verás los mensajes y avisos de tus apps.") { Height = 72 });
        else
        {
            var list = new StackPanel(); foreach (var chat in _center.All) list.Children.Add(Row(chat));
            var scroll = SettingsKit.Scroller(list); scroll.Height = rows * (RowHeight + 4) - 4; stack.Children.Add(scroll);
        }
        if (hint) stack.Children.Add(Offer());
        Children.Add(stack);
    }

    private static Border Offer()
    {
        var words = Glyphs.Label("Windows tiene las notificaciones apagadas", 12.5, FontWeights.Medium, Ink.Secondary); words.Margin = new Thickness(14, 0, 0, 0);
        var button = IslandButton.Chip("Abrir ajustes", () => TodayCard.Open(new Uri("ms-settings:notifications")), true);
        button.HorizontalAlignment = HorizontalAlignment.Right; button.Margin = new Thickness(0, 0, 9, 0);
        return new Border { Height = 44, Margin = new Thickness(0, 8, 0, 0), CornerRadius = new CornerRadius(14), Background = Ink.Fill, Child = new Grid { Children = { words, button } } };
    }

    // The list

    private static Color Tint(string name) { var sum = 0; foreach (var letter in name) sum = sum * 31 + letter & 0xFFFFFF; return People[sum % People.Length]; }
    private static Border Face(Conversation one, double size)
    {
        if (one.Icon is { } icon) return new Border { Width = size, Height = size, Child = new Image { Source = icon, Width = size * 0.8, Height = size * 0.8 } };
        var tint = Tint(one.Title); var letter = one.Title.FirstOrDefault(char.IsLetterOrDigit);
        return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Ink.Solid(Color.FromArgb(52, tint.R, tint.G, tint.B)), Child = new Grid { Children = { Centre(Glyphs.Label(letter == 0 ? "?" : char.ToUpper(letter).ToString(), size * 0.42, FontWeights.SemiBold, Ink.Solid(tint))) } } };
    }
    private static TextBlock Centre(TextBlock text) { text.HorizontalAlignment = HorizontalAlignment.Center; return text; }
    private static string When(DateTime at) => at.Date == DateTime.Today ? at.ToString("H:mm") : at.Date == DateTime.Today.AddDays(-1) ? "Ayer" : at.ToString("d MMM", TodayCard.Spanish);
    private string Words(ChatLine line) => _visibleText() ? line.Text.ReplaceLineEndings(" ") : "Mensaje nuevo";

    private IslandButton Row(Conversation one)
    {
        var row = new Grid(); foreach (var width in new[] { new GridLength(50), new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var face = Face(one, 32); face.HorizontalAlignment = HorizontalAlignment.Center; row.Children.Add(face);
        var fresh = one.Unread > 0 && !one.Muted; var last = one.Lines[^1];
        var name = Glyphs.Label(one.Title, 13, fresh ? FontWeights.SemiBold : FontWeights.Medium);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0), Children = { name, Glyphs.Label(last.Text.Length == 0 ? one.App : Words(last), 12, FontWeights.Normal, fresh ? Ink.Primary : Ink.Secondary) } }; SetColumn(words, 1); row.Children.Add(words);
        var end = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var time = Glyphs.Label(When(last.At), 11, FontWeights.Medium, fresh ? Ink.Solid(Green) : Ink.Tertiary, true); time.HorizontalAlignment = HorizontalAlignment.Right; end.Children.Add(time);
        if (one.Unread > 0)
        {
            var many = Centre(Glyphs.Label(one.Unread > 99 ? "99+" : one.Unread.ToString(), 10.5, FontWeights.Bold, one.Muted ? Ink.Secondary : Brushes.Black)); many.Margin = new Thickness(5, 0, 5, 0);
            end.Children.Add(new Border { Height = 16, MinWidth = 16, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 3, 0, 0), Background = one.Muted ? Ink.White(0.14) : Ink.Solid(Green), Child = many });
        }
        else if (one.Muted) { var bell = Glyphs.Icon("\uE7ED", 10, Ink.Tertiary); bell.HorizontalAlignment = HorizontalAlignment.Right; bell.Margin = new Thickness(0, 4, 0, 0); end.Children.Add(bell); }
        SetColumn(end, 2); row.Children.Add(end);
        var button = new IslandButton(ButtonLook.Row, double.NaN, RowHeight, row, $"{one.Title}, {one.Unread} sin leer") { Tag = new CornerRadius(14), Margin = new Thickness(0, 0, 0, 4) };
        button.SetRest(fresh ? 0.09 : 0.05); button.Click += (_, _) => Go(one.Key); return button;
    }

    // One conversation

    private Grid Reader(Conversation one)
    {
        IslandButton Small(string glyph, string name, Action run) { var button = new IslandButton(ButtonLook.Icon, 26, 26, Glyphs.Icon(glyph, 12, Ink.Secondary), name); button.Click += (_, _) => run(); return button; }
        var head = new DockPanel { Height = HeadHeight, VerticalAlignment = VerticalAlignment.Top, LastChildFill = true };
        var back = Small("\uE72B", "Volver", () => Go(null)); head.Children.Add(back);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children = { Small(one.Muted ? "\uE7ED" : "\uEA8F", one.Muted ? "Volver a avisar" : "Silenciar", () => MuteRequested?.Invoke(one)), Small("\uE8A7", "Abrir la app", () => OpenApp?.Invoke(one.AppId)), Small(Glyphs.Close, "Quitar", () => { _open = null; _center.Dismiss(one); }) } };
        DockPanel.SetDock(tools, Dock.Right); head.Children.Add(tools);
        var face = Face(one, 24); face.Margin = new Thickness(6, 0, 8, 0); head.Children.Add(face); head.Children.Add(Glyphs.Label(one.Title, 13.5, FontWeights.SemiBold));

        var lines = new StackPanel { Margin = new Thickness(0, 4, 8, 4) };
        foreach (var line in one.Lines)
        {
            var words = SettingsKit.Text(_visibleText() ? line.Text.Length > 0 ? line.Text : one.App : "Mensaje nuevo", 12.5, FontWeights.Normal); words.MaxWidth = 320;
            var time = Glyphs.Label(When(line.At), 10, FontWeights.Medium, Ink.Tertiary, true); time.VerticalAlignment = VerticalAlignment.Bottom; time.Margin = new Thickness(6, 0, 6, 3);
            var bubble = new Border { CornerRadius = new CornerRadius(13), Padding = new Thickness(11, 6, 11, 7), Background = Ink.White(0.1), Child = words };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2), Children = { bubble, time } };
            lines.Children.Add(row);
        }
        var scroll = SettingsKit.Scroller(lines); scroll.Height = Reading; scroll.VerticalAlignment = VerticalAlignment.Top; scroll.Margin = new Thickness(0, HeadHeight, 0, 0); scroll.Loaded += (_, _) => scroll.ScrollToEnd();
        return new Grid { VerticalAlignment = VerticalAlignment.Top, Height = HeadHeight + Reading, Children = { head, scroll } };
    }
}

internal sealed partial class IslandFeatures
{
    private NoticeCenter _notices = null!;
    private NoticesCard _noticesCard = null!;
    private readonly NoticeGate _gate = new();

    private void StartNotices()
    {
        _notices = new NoticeCenter(_ui, () => _settings.Current); _noticesCard = new NoticesCard(_notices, () => _settings.Current.NoticeText);
        _noticesCard.OpenApp += id => { if (id.Length > 0) { _island.Collapse(); SourceApp.Open(id); } };
        _noticesCard.MuteRequested += one => Mute(one.Key, !one.Muted); _noticesCard.Read += () => { foreach (var one in _notices.All) if (one.News == 0) _gate.Seen(one.Key); };
        _island.AddCard(IslandTab.Notices, _noticesCard); _notices.Changed += ShowNotices; _notices.Arrived += TellNotice; _settings.Changed += OnNoticeSettings; OnNoticeSettings(null, EventArgs.Empty);
    }
    private void OnNoticeSettings(object? sender, EventArgs args)
    {
        _notices.Toasts.Use(_settings.Current.NoticesOn);
    }
    private void Mute(string key, bool on)
    {
        var list = _settings.Current.ChatsMuted.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(one => one != key); if (on) list = list.Append(key);
        Save(s => s with { ChatsMuted = string.Join('\n', list) }); foreach (var one in _notices.All) if (one.Key == key) one.Muted = on; _notices.Remute();
    }

    private void ShowNotices()
    {
        // On screen already: seen as it comes.
        if (_noticesCard.Listing && _island.Model.Expanded && _notices.News > 0) { _notices.SeeAll(); return; }
        var unread = _notices.News; _island.SetBadge(IslandTab.Notices, unread > 0); _home?.Poke();
        _island.SetActivity("notices", unread == 0 ? null : new Activity("notices", 8, IslandTab.Notices, "\uE8BD", NoticesCard.Green) { Text = unread > 99 ? "99+" : unread.ToString() });
    }

    private void TellNotice(Conversation one, ChatLine line)
    {
        if (one.Muted) return;
        if (_noticesCard.Showing == one.Key && _island.Model.Expanded) { _notices.MarkRead(one); return; }
        if (_noticesCard.Listing && _island.Model.Expanded) return;
        bool Same(Notice notice) => notice.Id == one.Key;
        var how = _gate.Decide(one.Key, DateTime.Now, _island.Showing(Same)); if (how == Say.Quiet) return;
        var text = _settings.Current.NoticeText ? line.Text.ReplaceLineEndings(" ") : "Mensaje nuevo";
        if (how == Say.Digest)
        {
            var chats = _notices.All.Count(chat => chat.News > 0 && !chat.Muted);
            _island.Announce(new Notice("\uE8BD", NoticesCard.Green, $"{_notices.News} mensajes", $"En {chats} conversaciones", IslandTab.Notices, 4)); return;
        }
        var notice = new Notice("\uEA8F", NoticesCard.Green, one.Title, one.News > 1 ? $"{one.News} nuevos · {text}" : text, IslandTab.Notices, 5)
        { Id = one.Key, Picture = one.Icon, Opened = () => _noticesCard.Show(one) };
        if (how == Say.Amend) _island.Amend(Same, notice); else _island.Announce(notice);
    }
    private IEnumerable<UIElement> NoticesPage()
    {
        var now = _settings.Current;
        yield return SettingsKit.Group("Avisos de otras apps",
            SettingsKit.Toggle("Mostrar las notificaciones de Windows", _notices.Toasts.WindowsOff ? "Ahora no llega ninguna: Windows las tiene apagadas." : _notices.Toasts.Refused ? "Windows no ha dado permiso para leerlas." : "Con No molestar activado, Windows no enseña las suyas y la isla sí.", now.NoticesOn, on => Save(s => s with { NoticesOn = on })),
            SettingsKit.Actions("Notificaciones en Windows", "Elige qué apps pueden avisar.", IslandButton.Chip("Abrir", () => TodayCard.Open(new Uri("ms-settings:notifications")))));
        yield return SettingsKit.Group("Cómo avisan",
            SettingsKit.Toggle("Enseñar el texto", "Si lo quitas, solo dice de quién es.", now.NoticeText, on => Save(s => s with { NoticeText = on })),
            SettingsKit.Row("Solo lo que llega contigo delante", "Lo que entra con el ordenador apagado, suspendido o con la tapa cerrada no avisa ni suma. Al abrir la pestaña Avisos desaparece el contador.", null),
            SettingsKit.Row("Si alguien escribe mucho", "Avisa una vez y va sumando. Luego espera 2 minutos, 5, 12, hasta 30, mientras siga escribiendo.", null));
        var muted = now.ChatsMuted.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (muted.Length > 0) yield return SettingsKit.Group("Silenciados en la isla", muted.Select(key => (UIElement)SettingsKit.Actions(_notices.All.FirstOrDefault(one => one.Key == key)?.Title ?? key.Split('|')[^1], key.Split('|')[0], IslandButton.Chip("Volver a avisar", () => { Mute(key, false); PageChanged?.Invoke("notices"); }))).ToArray());
    }

    internal string DebugNotices(string what)
    {
        if (what is "screen off" or "screen on") { _notices.Presence.Screen(what == "screen off", DateTime.Now); return "ok"; }
        if (what.StartsWith("toast ")) { var part = what[6..].Split('|'); _notices.OnToast(new ToastReader.Toast((uint)Random.Shared.Next(), part[0], "", part[1], part[2], DateTime.Now)); return "ok"; }
        if (what.StartsWith("open ")) { _noticesCard.Show(_notices.All[int.Parse(what[5..])]); return "ok"; }

        return $"chats={_notices.All.Count} news={_notices.News} unread={_notices.All.Sum(one => one.Unread)} off={_notices.Presence.Off} windowsOff={_notices.Toasts.WindowsOff} refused={_notices.Toasts.Refused}";
    }
}
