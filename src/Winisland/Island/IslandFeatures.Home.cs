using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using Winisland.Services;

namespace Winisland.Island;

internal sealed partial class IslandFeatures
{
    private HomeCard? _home;

    private void StartHome()
    {
        var quick = new[]
        {
            new Quick("Grabar", "", RecordRed, () => Recording is not null, () => { if (Recording is null) Record(true); else StopRecording(); }),
            new Quick("Texto", "", Ink.WhiteColor(1), () => false, GrabText),
            new Quick("Micro", "", RecordRed, () => Mic.Muted, ToggleMic),
            new Quick("Nota", Glyphs.Note, Ink.WhiteColor(1), () => false, () => { _island.Collapse(); ToggleNote(); }),
            new Quick("Enfoque", Glyphs.Timer, Ink.FocusColor, () => _focus.IsRunning, () => _island.Select(IslandTab.Focus)),
            new Quick("Privado", Glyphs.Hide, Ink.WhiteColor(1), () => Private, () => SetPrivate(!Private))
        };
        _home = new HomeCard(_island.Media, Tiles, quick); _home.Opened += _island.Select; _island.AddCard(IslandTab.Home, _home);
        _calendar.Changed += _home.Poke; _calendar.Minute += _home.Poke; _claude.Changed += _home.Poke;
    }

    // Always in the same order, so each thing is where it was yesterday.
    private IEnumerable<Tile> Tiles()
    {
        if (Private) yield break;
        if (_calendar.State != FeedState.None)
        {
            var now = DateTime.Now; var next = TodayCard.Next(_calendar.Meetings, now);
            yield return next is null ? new Tile(IslandTab.Today, Glyphs.Calendar, Ink.WhiteColor(1), "Agenda", "Nada más esta semana", "")
                : new Tile(IslandTab.Today, Glyphs.Calendar, TodayCard.Tint(next), next.Start <= now ? "Ahora" : "En " + TodayCard.Span(next.Start - now), next.Title, next.Start.ToString("H:mm")) { Hot = next.Start - now < TimeSpan.FromMinutes(15) };
        }
        if (WeatherTile() is { } weather) yield return weather;
        if (_notices.Unread > 0 && _notices.All.FirstOrDefault(one => one.Unread > 0 && !one.Muted) is { } chat)
            yield return new Tile(IslandTab.Notices, "", NoticesCard.Green, _notices.Unread == 1 ? "1 mensaje" : $"{_notices.Unread} mensajes", chat.Title, "") { Hot = true };
        if (_claude.FiveHours is { } limit || _claude.Sessions.Count > 0)
        {
            var spent = _claude.FiveHours is { } five ? 1 - five.Left(DateTimeOffset.Now) : (double?)null; var working = _claude.Sessions.Count(one => one.Working);
            yield return new Tile(IslandTab.Claude, Glyphs.Spark, ClaudeCard.Clay, "Claude", working > 0 ? working == 1 ? "Trabajando" : $"{working} trabajando" : "En espera", spent is { } used ? $"llevas {used * 100:0} %" : "") { Progress = spent };
        }
    }
}
