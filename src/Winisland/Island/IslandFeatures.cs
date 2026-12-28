using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>Everything the island does besides music, plugged into the window, the shortcuts and the settings.</summary>
internal sealed partial class IslandFeatures : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly IslandWindow _island;
    private readonly HotkeyService _hotkeys;
    private readonly Dispatcher _ui;
    public event Action<string>? SettingsRequested;

    public IslandFeatures(SettingsStore settings, IslandWindow island, HotkeyService hotkeys, FileShelf shelf, Dispatcher ui)
    {
        _settings = settings; _island = island; _hotkeys = hotkeys; _shelf = shelf; _ui = ui;
        StartClipboard(); StartShelf(); StartClaude(); StartToday(); StartFocus(); StartSignals(); StartNotes(); StartPrivacy(); StartDevices(); StartRecents(); StartDesktops(); StartPins(); StartPets();
        StartSpotify(); StartTools(); StartNotices(); StartWeather(); StartHome();
    }

    private void Save(Func<IslandSettings, IslandSettings> change)
    {
        try { _settings.Update(change(_settings.Current)); } catch (Exception ex) { Log.Error("Save settings", ex); }
    }

    public IEnumerable<SettingsPage> Pages()
    {
        yield return new("clips", "Portapapeles", Glyphs.Clips, ClipboardPage);
        yield return new("shelf", "Bandeja y capturas", Glyphs.Tray, ShelfPage);
        yield return new("spotify", "Spotify", Glyphs.Music, SpotifyPage);
        yield return new("notices", "Avisos", "\uE8BD", NoticesPage);
        yield return new("tools", "Grabar y micro", "\uE7C8", ToolsPage);
        yield return new("claude", "Claude", Glyphs.Spark, ClaudePage);
        yield return new("today", "Agenda y tiempo", Glyphs.Calendar, TodayPage);
        yield return new("signals", "Indicadores", Glyphs.Volume3, SignalsPage);
        yield return new("privacy", "Privacidad", Glyphs.Hide, PrivacyPage);
        yield return new("recent", "Ventanas y deshacer", Glyphs.Undo, RecentsPage);
        yield return new("pets", "Mascotas", "", PetsPage);
    }

    public void Dispose()
    {
        _settings.Changed -= OnNoticeSettings; _settings.Changed -= OnWeatherSettings; StopTools(); _spotify.Dispose(); _notices.Dispose(); _weather.Dispose();
        _settings.Changed -= OnPetSettings; _settings.Changed -= OnPrivacySettings; _settings.Changed -= OnRecentSettings; _settings.Changed -= OnDesktopSettings; _pins.Dispose(); _recent.Dispose(); _desktops.Dispose(); _note?.Shut(); _devices.Dispose(); _signals.Dispose(); _calendar.Dispose(); _focus.Dispose();
        _claude.Dispose(); _shots.Dispose(); StopClipboard();
    }

    // Shelf and screenshots

    private readonly FileShelf _shelf;
    private ShotKeeper _shots = null!;
    private DispatcherTimer? _fresh;

    private void StartShelf()
    {
        var folder = System.IO.Path.Combine(SettingsStore.DirectoryPath, "capturas");
        // Test runs keep away from the real screenshots.
        _shots = new ShotKeeper(folder, _ui, _settings, _clips.Store, Environment.GetEnvironmentVariable("WINISLAND_SHOTS_DIR") ?? ShotKeeper.ScreenshotsFolder());
        var card = new ShelfCard(_shelf, _shots, () => _settings.Current.ShelfMoves);
        _island.AddCard(IslandTab.Shelf, card);
        _island.Aimed += card.Aim;
        _island.Received += data =>
        {
            try { _shelf.Add(ShelfCard.Take(data, System.IO.Path.Combine(SettingsStore.DirectoryPath, "bandeja"))); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { Log.Error("Take a dropped file", ex); }
        };
        _clips.Copied += _shots.OnCopied;
        _shelf.Items.CollectionChanged += (_, _) => ShowShelf(); _shots.Changed += ShowShelf;
        _shots.Taken += shot =>
        {
            // For its first minute a screenshot outranks the music; then it waits quietly in the shelf.
            _fresh?.Stop(); _fresh = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) }; _fresh.Tick += (_, _) => { _fresh?.Stop(); _fresh = null; ShowShelf(); }; _fresh.Start();
            ShowShelf();
            _island.Announce(new Notice(Glyphs.Tray, Ink.WhiteColor(1), "Captura lista", "Arrástrala a donde quieras", IslandTab.Shelf, 5)
            { Picture = _shots.Thumb(shot), Drag = () => _shots.Pack(shot), Dropped = effect => _shots.Dropped(shot, effect) });
        };
        ShowShelf();
    }

    private void ShowShelf()
    {
        var count = _shelf.Items.Count + _shots.Shots.Count;
        if (count == 0) { _island.SetActivity("shelf", null); return; }
        var activity = new Activity("shelf", 10, IslandTab.Shelf, Glyphs.Tray, Ink.WhiteColor(0.85)) { Text = count.ToString() };
        if (_shots.Shots.Count > 0)
        {
            var shot = _shots.Shots[0];
            activity = activity with { Priority = _fresh is null ? 12 : 60, Picture = _shots.Thumb(shot), Drag = () => _shots.Pack(shot), Dropped = effect => _shots.Dropped(shot, effect) };
        }
        _island.SetActivity("shelf", activity);
    }

    private IEnumerable<UIElement> ShelfPage()
    {
        var now = _settings.Current;
        yield return SettingsKit.Group("Capturas de pantalla",
            SettingsKit.Toggle("Guardarlas en la isla", "Cada captura espera en la isla hasta que la arrastres a algún sitio.", now.ShotsOn, on => Save(s => s with { ShotsOn = on })),
            SettingsKit.Toggle("Borrarla de aquí al soltarla", "A los 10 minutos de soltarla, la copia de Imágenes\\Screenshots va a la Papelera. Así solo queda donde la pusiste.", now.ShotDeleteOnDrop, on => Save(s => s with { ShotDeleteOnDrop = on })));
        yield return SettingsKit.Group("Archivos",
            SettingsKit.Choice("Al arrastrarlos fuera", "Con «Mover», el Explorador los cambia de carpeta en vez de duplicarlos.", new[] { (false, "Copiar"), (true, "Mover") }, now.ShelfMoves, moves => Save(s => s with { ShelfMoves = moves })));
    }

    internal string DebugShelf(string what)
    {
        if (what.StartsWith("add ")) { _shelf.Add(what[4..].Split('|')); return "ok"; }
        if (what == "deliver") { _shots.Dropped(_shots.Shots[0], DragDropEffects.Copy); return "ok"; }
        if (what == "clear") { _shelf.Clear(); foreach (var shot in new List<HeldShot>(_shots.Shots)) _shots.Dismiss(shot); return "ok"; }
        return $"files={_shelf.Items.Count} shots={string.Join(" | ", System.Linq.Enumerable.Select(_shots.Shots, shot => $"{System.IO.Path.GetFileName(shot.Path)} {shot.Width}x{shot.Height} original={shot.Original is not null} clip={shot.Clip is not null}"))}";
    }

    // Clipboard

    private ClipService _clips = null!;
    private ClipBoard? _board;

    private void StartClipboard()
    {
        _clips = new ClipService(_ui, _settings);
        var card = new ClipsCard(_clips, () => _settings.Current.HotkeyClipboard);
        card.PasteStarted += _island.Collapse;
        card.BoardRequested += () => { _island.Collapse(); OpenBoard(ClipService.GetForegroundWindow()); };
        _island.AddCard(IslandTab.Clips, card);
        _hotkeys.Add(settings => settings.HotkeyClipboard, () => { if (_board is { IsVisible: true }) _board.Hide(true); else OpenBoard(ClipService.GetForegroundWindow()); });
        _hotkeys.Add(settings => settings.HotkeyQueue, ToggleQueue);
        _clips.QueueChanged += ShowQueue;
    }
    private void StopClipboard() { _board?.Shut(); _clips.Dispose(); }

    private void OpenBoard(IntPtr into)
    {
        if (Private) { TellPrivate("Las copias están ocultas"); return; }
        if (_board is null) { _board = new ClipBoard(_clips); _board.SettingsRequested += () => SettingsRequested?.Invoke("clips"); }
        _board.Open(into);
    }

    private void ToggleQueue()
    {
        _clips.SetQueueing(!_clips.Queueing);
        _island.Announce(_clips.Queueing
            ? new Notice(Glyphs.Clips, Ink.FocusColor, "Cola activada", "Copia varias cosas y pégalas en orden", IslandTab.Clips, 2.4)
            : new Notice(Glyphs.Clips, Ink.WhiteColor(1), "Cola desactivada", "El portapapeles vuelve a lo normal", IslandTab.Clips, 1.8));
    }
    private void ShowQueue() => _island.SetActivity("queue", !_clips.Queueing ? null
        : new Activity("queue", 90, IslandTab.Clips, Glyphs.Clips, Ink.FocusColor) { Text = _clips.Queue.Count.ToString() });

    private IEnumerable<UIElement> ClipboardPage()
    {
        var now = _settings.Current;
        yield return SettingsKit.Group("",
            SettingsKit.Toggle("Recordar lo que copio", "Se guarda solo en este equipo, cifrado con tu cuenta de Windows.", now.ClipboardOn, on => Save(s => s with { ClipboardOn = on })));
        yield return SettingsKit.Group("Cuánto se guarda",
            SettingsKit.Choice("Tiempo", "Lo fijado no caduca nunca.", new[] { (1, "1 hora"), (24, "1 día"), (168, "1 semana"), (720, "1 mes") }, now.ClipHours, hours => Save(s => s with { ClipHours = hours })),
            SettingsKit.Choice("Elementos", "", new[] { (100, "100"), (300, "300"), (1000, "1000") }, now.ClipMaxItems, count => Save(s => s with { ClipMaxItems = count })),
            SettingsKit.Choice("Espacio para imágenes", "Las más antiguas se van primero.", new[] { (50, "50 MB"), (200, "200 MB"), (1000, "1 GB") }, now.ClipMaxMb, size => Save(s => s with { ClipMaxMb = size })));
        yield return SettingsKit.Group("Privacidad",
            SettingsKit.Row("Apps que no se recuerdan", "Separadas por punto y coma. También se respeta la marca de «no guardar» de los gestores de contraseñas.", SettingsKit.Field("Apps que no se recuerdan", now.ClipExcluded, 240, list => Save(s => s with { ClipExcluded = list }))),
            SettingsKit.Actions("Borrar el historial", $"{_clips.Store.Items.Count} elementos guardados.", IslandButton.Chip("Conservar lo fijado", () => _clips.Store.Clear(true)), IslandButton.Chip("Borrar todo", () => _clips.Store.Clear(false))));
    }

    internal string DebugClip(string what)
    {
        switch (what)
        {
            case "board": OpenBoard(IntPtr.Zero); break;
            case "hide": _board?.Hide(false); break;
            case "queue": ToggleQueue(); break;
            case "advance": _clips.Advance(); break;
            // Only for screenshots: fills the list without touching the real clipboard.
            case var add when add.StartsWith("add "): _clips.Store.Add(new ClipItem { Kind = ClipSense.Kind(add[4..]), Text = add[4..].Replace("\\n", "\n"), AppName = "Code" }); break;
            case var file when file.StartsWith("file "): _clips.Store.Add(new ClipItem { Kind = ClipKind.File, Files = file[5..].Split('|'), Text = file[5..], AppName = "explorer" }); break;
            case var image when image.StartsWith("image "):
                var id = Guid.NewGuid(); var png = System.IO.File.ReadAllBytes(image[6..]); var picture = ClipStore.Decode(png);
                _clips.Store.Add(new ClipItem { Id = id, Kind = ClipKind.Image, Width = picture.PixelWidth, Height = picture.PixelHeight, Bytes = png.Length, ImageFile = _clips.Store.WriteImage(id, png), AppName = "SnippingTool" }); break;
            default:
                var items = _clips.Store.Items;
                return $"items={items.Count} queueing={_clips.Queueing} queue={_clips.Queue.Count} thumbs={_clips.Store.ThumbCount} first={(items.Count > 0 ? items[0].Kind + "/" + items[0].AppName : "")} failed={string.Join(' ', _hotkeys.Failed)}";
        }
        return "ok";
    }
}
