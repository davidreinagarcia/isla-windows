using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Winisland.Services;
using Forms = System.Windows.Forms;

namespace Winisland.Island;

/// <summary>Recording, copying text off the screen, and the microphone and camera.</summary>
internal sealed class ToolsCard : StackPanel, IIslandCard
{
    private const double RowHeight = 52, Gap = 6;
    private readonly IslandFeatures _all;
    private bool _visible;
    public double? PreferredHeight => RowHeight * 3 + Gap * 2;
    public event Action? LayoutChanged { add { } remove { } }
    public ToolsCard(IslandFeatures all) { _all = all; Height = PreferredHeight!.Value; }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) Refresh(); }

    public void Refresh()
    {
        if (!_visible) return;
        Children.Clear(); var settings = _all.Settings; var red = Ink.Solid(IslandFeatures.RecordRed);
        if (_all.Recording is { } recording)
        {
            var clock = Glyphs.Label(FocusCard.Clock(recording.Elapsed), 13, FontWeights.SemiBold, Ink.Primary, true); clock.Margin = new Thickness(0, 0, 12, 0);
            Children.Add(Row("", red, "Grabando", "La isla no sale en el vídeo", clock, IslandButton.Chip("Terminar", _all.StopRecording, true)));
        }
        else
            Children.Add(Row("", red, "Grabar la pantalla", settings.RecordSound ? settings.RecordMic ? "Con sonido y micro" : "Con el sonido del equipo" : settings.RecordMic ? "Con el micro" : "Sin sonido",
                IslandButton.Chip("Una zona", () => _all.Record(true)), IslandButton.Chip("Entera", () => _all.Record(false), true)));
        Children.Add(Row("", Ink.Solid(Color.FromRgb(125, 170, 255)), "Copiar texto de la pantalla", "Marca una zona y su texto queda copiado", IslandButton.Chip("Elegir zona", _all.GrabText, true)));
        var sensors = _all.Sensors; var busy = sensors.Camera.Select(app => app + " usa la cámara").Concat(sensors.Mic.Except(sensors.Camera).Select(app => app + " usa el micro")).ToArray();
        Children.Add(Row(_all.Mic.Muted ? "" : "", _all.Mic.Muted ? red : Ink.Alarm, _all.Mic.Muted ? "Micro silenciado" : _all.Mic.Any ? "Micro encendido" : "No hay micro", busy.Length > 0 ? string.Join(" · ", busy) : "Nadie usa el micro ni la cámara",
            IslandButton.Chip(_all.Mic.Muted ? "Activar" : "Silenciar", _all.ToggleMic, _all.Mic.Muted)));
        for (var i = 1; i < Children.Count; i++) ((FrameworkElement)Children[i]).Margin = new Thickness(0, Gap, 0, 0);
    }

    private static Border Row(string glyph, Brush tint, string title, string detail, params FrameworkElement[] end)
    {
        var row = new Grid(); foreach (var width in new[] { new GridLength(48), new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        row.Children.Add(Glyphs.Icon(glyph, 17, tint));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Glyphs.Label(title, 13, FontWeights.SemiBold), Glyphs.Label(detail, 11.5, FontWeights.Normal, Ink.Secondary) } }; Grid.SetColumn(words, 1); row.Children.Add(words);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0) };
        foreach (var one in end) { if (buttons.Children.Count > 0 && one is IslandButton) one.Margin = new Thickness(6, 0, 0, 0); buttons.Children.Add(one); }
        Grid.SetColumn(buttons, 2); row.Children.Add(buttons);
        return new Border { Height = RowHeight, CornerRadius = new CornerRadius(16), Background = Ink.Fill, Child = row };
    }
}

internal sealed partial class IslandFeatures
{
    public static readonly Color RecordRed = Color.FromRgb(255, 69, 58);
    internal IslandSettings Settings => _settings.Current;
    internal SensorWatch Sensors { get; private set; } = null!;
    internal MicControl Mic { get; } = new();
    internal ScreenRecorder? Recording { get; private set; }
    private ToolsCard _tools = null!;
    private readonly DispatcherTimer _recordTick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, DateTime> _sensorTold = new();

    private void StartTools()
    {
        Sensors = new SensorWatch(_ui); _tools = new ToolsCard(this); _island.AddCard(IslandTab.Tools, _tools);
        Sensors.Changed += ShowSensors; Sensors.Started += TellSensor; Mic.Read(); ShowSensors();
        _settings.Changed += OnToolSettings;
        _hotkeys.Add(settings => settings.HotkeyMic, ToggleMic); _hotkeys.Add(settings => settings.HotkeyText, GrabText);
        _hotkeys.Add(settings => settings.HotkeyRecord, () => { if (Recording is null) Record(true); else StopRecording(); });
        _recordTick.Tick += (_, _) => ShowRecording();
    }
    private void OnToolSettings(object? sender, EventArgs args) { ShowSensors(); _tools.Refresh(); }
    private void StopTools()
    {
        _settings.Changed -= OnToolSettings; _recordTick.Stop(); Sensors.Dispose();
        // Closing mid-recording still leaves a video that plays.
        if (Recording is { } recording) System.Threading.Tasks.Task.Run(recording.Stop).Wait(4000);
    }

    // Microphone and camera

    private void ShowSensors() { _island.SetSensors(_settings.Current.SensorDots && Sensors.Camera.Count > 0, _settings.Current.SensorDots && Sensors.Mic.Count > 0); _tools.Refresh(); _home?.Poke(); }
    private void TellSensor(string app, bool camera)
    {
        var now = DateTime.Now; var key = app + camera;
        // Some apps open and close the microphone all the time.
        if (!_settings.Current.SensorNotices || _sensorTold.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
        _sensorTold[key] = now;
        _island.Announce(new Notice(camera ? "" : "", camera ? Ink.FocusColor : Ink.AlarmColor, app, camera ? "Está usando la cámara" : "Está usando el micro", IslandTab.Tools, 2.6) { Action = camera ? null : "Silenciar", Run = camera ? null : ToggleMic });
    }
    internal void ToggleMic()
    {
        Mic.Toggle(); _tools.Refresh(); _home?.Poke();
        if (!Mic.Any) { _island.Announce(new Notice("", Ink.WhiteColor(1), "No hay micro", "Windows no encuentra ninguno", IslandTab.Tools, 2)); return; }
        _island.Announce(new Notice(Mic.Muted ? "" : "", Mic.Muted ? RecordRed : Ink.FocusColor, Mic.Muted ? "Micro silenciado" : "Micro encendido", Mic.Muted ? "Ninguna app te oye" : "", IslandTab.Tools, 1.8));
        _island.SetActivity("muted", Mic.Muted ? new Activity("muted", 20, IslandTab.Tools, "", RecordRed) : null);
    }

    // Text off the screen

    internal async void GrabText()
    {
        _island.Collapse(); _island.EndPeek();
        try
        {
            if (await RegionPicker.Pick("Marca el texto que quieres copiar") is not { } region) return;
            var text = await TextGrab.Read(region.Picture, region.Area);
            if (text.Length == 0) { _island.Announce(new Notice("", Ink.WhiteColor(1), "No veo texto ahí", "Prueba con una zona algo más grande", null, 2.4)); return; }
            if (!await TextGrab.Copy(text)) { _island.Announce(new Notice("", Ink.AlarmColor, "No se ha podido copiar", "Otra app tiene ocupado el portapapeles", null, 2.6)); return; }
            _island.Announce(new Notice(Glyphs.Check, Ink.FocusColor, "Texto copiado", text.ReplaceLineEndings(" "), IslandTab.Clips, 3));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException)
        {
            Log.Error("Read text off the screen", ex); _island.Announce(new Notice("", Ink.AlarmColor, "No he podido leerlo", ex is InvalidOperationException ? ex.Message : "Inténtalo otra vez", null, 3));
        }
    }

    // Recording

    private bool _startingRecord;
    internal async void Record(bool part)
    {
        if (Recording is not null || _startingRecord) return;
        _startingRecord = true; _island.Collapse(); _island.EndPeek();
        try
        {
            Forms.Screen screen; Int32Rect? area = null;
            if (part) { if (await RegionPicker.Pick("Marca la zona que quieres grabar") is not { } region) return; screen = region.Screen; area = region.Area; }
            else screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
            await Begin(screen, area);
        }
        finally { _startingRecord = false; }
    }
    private async System.Threading.Tasks.Task Begin(Forms.Screen screen, Int32Rect? area)
    {
        var now = _settings.Current; var recorder = new ScreenRecorder();
        var folder = now.RecordFolder.Length > 0 && Directory.Exists(now.RecordFolder) ? now.RecordFolder : Path.Combine(Environment.GetEnvironmentVariable("WINISLAND_DATA_DIR") ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Grabaciones");
        _island.SetHiddenFromCapture(true);
        try
        {
            var centre = new NativePoint { X = screen.Bounds.X + screen.Bounds.Width / 2, Y = screen.Bounds.Y + screen.Bounds.Height / 2 };
            await recorder.Start(MonitorFromPoint(centre, 2), area, now.RecordSound, now.RecordMic, now.RecordFps, Path.Combine(folder, $"Grabación {DateTime.Now:yyyy-MM-dd HH.mm.ss}.mp4"));
            Recording = recorder; _recordTick.Start(); ShowRecording(); _home?.Poke();
        }
        catch (Exception ex)
        {
            Log.Error("Start a recording", ex); _island.SetHiddenFromCapture(now.HideFromCapture);
            _island.Announce(new Notice("", Ink.AlarmColor, "No he podido grabar", ex is InvalidOperationException ? ex.Message : "Windows no lo permite ahora mismo", null, 4));
        }
    }
    private void ShowRecording()
    {
        _island.SetActivity("record", Recording is not { } now ? null : new Activity("record", 95, IslandTab.Tools, "", RecordRed) { Text = FocusCard.Clock(now.Elapsed) }); _tools.Refresh();
    }
    internal async void StopRecording()
    {
        if (Recording is not { } recorder) return;
        Recording = null; _recordTick.Stop(); ShowRecording(); _home?.Poke();
        try
        {
            await recorder.Stop(); _shelf.Add(new[] { recorder.Path });
            IDataObject Pack() { var data = new DataObject(); data.SetFileDropList(new System.Collections.Specialized.StringCollection { recorder.Path }); return data; }
            _island.Announce(new Notice("", RecordRed, "Grabación lista", $"{FocusCard.Clock(recorder.Elapsed)} · {Size(new FileInfo(recorder.Path).Length)} · Arrástrala", IslandTab.Shelf, 6) { Drag = Pack });
        }
        catch (Exception ex) { Log.Error("Finish a recording", ex); _island.Announce(new Notice("", Ink.AlarmColor, "La grabación ha fallado", "El vídeo puede estar incompleto", null, 4)); }
        finally { _island.SetHiddenFromCapture(_settings.Current.HideFromCapture); }
    }

    private IEnumerable<UIElement> ToolsPage()
    {
        var now = _settings.Current;
        yield return SettingsKit.Group("Grabación",
            SettingsKit.Toggle("Sonido del equipo", "", now.RecordSound, on => Save(s => s with { RecordSound = on })),
            SettingsKit.Toggle("Micro", "Se mezcla con el sonido del equipo.", now.RecordMic, on => Save(s => s with { RecordMic = on })),
            SettingsKit.Choice("Fluidez", "60 pesa el doble.", new[] { (30, "30 fps"), (60, "60 fps") }, now.RecordFps, fps => Save(s => s with { RecordFps = fps })),
            SettingsKit.Row("Carpeta", "Vacío es Vídeos\\Grabaciones.", SettingsKit.Field("Carpeta de las grabaciones", now.RecordFolder, 240, path => Save(s => s with { RecordFolder = path.Trim().Trim('"') }))));
        yield return SettingsKit.Group("Micro y cámara",
            SettingsKit.Toggle("Punto de color mientras se usan", "Verde para la cámara y naranja para el micro, como en el móvil.", now.SensorDots, on => Save(s => s with { SensorDots = on })),
            SettingsKit.Toggle("Avisar cuando una app empieza", "", now.SensorNotices, on => Save(s => s with { SensorNotices = on })));
    }

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes / 1048576.0:0} MB";
    internal string DebugTools(string what)
    {
        var words = what.Split(' ');
        switch (words[0])
        {
            case "sensors": Sensors.Take(words[1] is "mic" or "both" ? new[] { "Zoom" } : Array.Empty<string>(), words[1] is "camera" or "both" ? new[] { "Zoom" } : Array.Empty<string>()); return "ok";
            case "text": GrabText(); return "ok";
            case "region": RegionPicker.DebugPick(int.Parse(words[1]), int.Parse(words[2]), int.Parse(words[3]), int.Parse(words[4])); return "ok";
            case "record": _ = Begin(Forms.Screen.PrimaryScreen!, words.Length > 4 ? new Int32Rect(int.Parse(words[1]), int.Parse(words[2]), int.Parse(words[3]), int.Parse(words[4])) : null); return "ok";
            case "stop": StopRecording(); return "ok";
            default: return $"mic=[{string.Join(',', Sensors.Mic)}] camera=[{string.Join(',', Sensors.Camera)}] muted={Mic.Muted} any={Mic.Any} recording={Recording?.Elapsed}";
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
}
