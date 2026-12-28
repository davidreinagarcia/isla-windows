using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Winisland.Services;

namespace Winisland.Island;

internal sealed partial class IslandFeatures
{
    private ClaudeService _claude = null!;

    private void StartClaude()
    {
        _claude = new ClaudeService(_ui) { HoldAsks = () => _settings.Current.ClaudeAsks };
        var card = new ClaudeCard(_claude, ClaudeFolder);
        card.ConnectRequested += () => { _island.Collapse(); SettingsRequested?.Invoke("claude"); };
        card.Typing += _island.TakeKeyboard;
        _island.AddCard(IslandTab.Claude, card);
        _claude.Changed += ShowClaude;
        _claude.Asked += ask =>
        {

            _island.Announce(new Notice(Glyphs.Spark, ClaudeCard.Clay, "Claude te pide permiso", ask.Detail.ReplaceLineEndings(" "), IslandTab.Claude, 30) { Action = "Ver", Run = () => _island.Expand(true, IslandTab.Claude) });
        };
        _claude.Finished += (session, words) =>
        {
            if (!_settings.Current.ClaudeNotices || ClaudeService.IsInFront(session)) return;
            _island.Announce(new Notice(Glyphs.Spark, ClaudeCard.Clay, session.Name, words.Length > 0 ? FirstLine(words) : "Claude ha terminado", IslandTab.Claude, 5) { Action = "Ir", Run = () => ClaudeService.BringToFront(session) });
        };
        _claude.TaskEnded += task => _island.Announce(new Notice(Glyphs.Spark, ClaudeCard.Clay, task.Failed ? "Claude no ha podido" : "Claude ha respondido", FirstLine(task.Answer ?? ""), IslandTab.Claude, 6));
        ShowClaude();
    }

    private static string FirstLine(string text) => ClaudeCard.Plain(text).Split('\n').FirstOrDefault(line => line.Trim().Length > 0)?.Trim() ?? "";
    private string ClaudeFolder() => _settings.Current.ClaudeFolder is { Length: > 0 } chosen && Directory.Exists(chosen) ? chosen : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private void ShowClaude()
    {
        var asking = _claude.Ask is not null; var working = _claude.Task is { Running: true } || _claude.Sessions.Any(session => session.Working);
        _island.SetActivity("claude", asking ? new Activity("claude", 95, IslandTab.Claude, Glyphs.Spark, ClaudeCard.Clay) { Text = "?" }
            : working && _settings.Current.ClaudeNotices ? new Activity("claude", 20, IslandTab.Claude, Glyphs.Spark, ClaudeCard.Clay) { Busy = true } : null);
    }

    private IEnumerable<UIElement> ClaudePage()
    {
        var now = _settings.Current; var connected = ClaudeService.Connected;
        yield return SettingsKit.Group("Conexión",
            SettingsKit.Actions(connected ? "Conectado con Claude Code" : "Conectar con Claude Code",
                connected ? "Desconectar quita solo lo que añadió la isla." : "Añade tres líneas a los ajustes de Claude Code para ver tu uso y responder permisos desde aquí. Antes guarda una copia.",
                IslandButton.Chip(connected ? "Desconectar" : "Conectar", () =>
                {
                    try { if (connected) _claude.Disconnect(); else _claude.Connect(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { Log.Error("Connect Claude Code", ex); }
                    PageChanged?.Invoke("claude");
                }, !connected)));
        yield return SettingsKit.Group("Avisos",
            SettingsKit.Toggle("Cuando trabaja y cuando termina", "Las barras se mueven mientras trabaja y la isla avisa al acabar.", now.ClaudeNotices, on => { Save(s => s with { ClaudeNotices = on }); ShowClaude(); }),
            SettingsKit.Toggle("Cuando pide permiso", "Si estás mirando su terminal, la pregunta se queda allí.", now.ClaudeAsks, on => Save(s => s with { ClaudeAsks = on })));
        yield return SettingsKit.Group("Encargos desde la isla",
            SettingsKit.Row("Carpeta de trabajo", "Claude trabaja aquí con tus permisos de siempre. Vacío es tu carpeta personal.", SettingsKit.Field("Carpeta de trabajo", now.ClaudeFolder, 240, path => Save(s => s with { ClaudeFolder = path.Trim().Trim('"') }))));
    }

    /// Asks the settings window to draw a page again.
    public event Action<string>? PageChanged;

    internal string DebugClaude(string what)
    {
        if (what.StartsWith("send ")) { _claude.Send(what[5..], ClaudeFolder()); return "ok"; }
        if (what is "allow" or "deny" && _claude.Ask is { } ask) { _claude.Answer(ask, what == "allow"); return "ok"; }
        if (what == "clear") { _claude.ClearTask(); return "ok"; }
        return $"sessions={string.Join(" | ", _claude.Sessions.Select(session => session.Name + ":" + session.Status))} ask={_claude.Ask?.Detail} task={_claude.Task?.Running}/{_claude.Task?.Doing}/{_claude.Task?.Answer} left={_claude.FiveHours?.Used}/{_claude.Week?.Used} connected={ClaudeService.Connected}";
    }
}
