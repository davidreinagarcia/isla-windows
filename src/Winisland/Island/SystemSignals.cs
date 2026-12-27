using System;
using System.Collections.Generic;
using System.Management;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>Volume, brightness and the charger, shown for a moment at the ends of the island. Windows reports each one; nothing is polled.</summary>
internal sealed class SystemSignals : IDisposable
{
    private readonly IslandWindow _island;
    private readonly SettingsStore _settings;
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _end = new() { Interval = TimeSpan.FromSeconds(1.6) };
    private ManagementEventWatcher? _brightness;
    private BatterySnapshot _battery = NativeMethods.GetBattery();
    private bool _disposed;
    private DateTime _since = DateTime.Now;

    public SystemSignals(IslandWindow island, SettingsStore settings, Dispatcher ui)
    {
        _island = island; _settings = settings; _ui = ui;
        _end.Tick += (_, _) => { _end.Stop(); _island.SetActivity("signal", null); };
        _island.Audio.Changed += OnVolume; SystemEvents.PowerModeChanged += OnPower;
        // WMI takes a while to answer and laptops without a dimmable panel never do.
        _ = Task.Run(() =>
        {
            try
            {
                var watcher = new ManagementEventWatcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessEvent");
                watcher.EventArrived += (_, args) => { var level = Convert.ToInt32(args.NewEvent["Brightness"]); _ui.BeginInvoke(() => OnBrightness(level)); };
                watcher.Start(); if (_disposed) watcher.Dispose(); else _brightness = watcher;
            }
            catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { Log.Error("Watch the brightness", ex); }
        });
    }

    private void OnVolume(bool level)
    {
        if (!level || !_settings.Current.ShowVolumeHud) return;
        var muted = _island.Audio.Muted || _island.Audio.Volume < 0.001; var at = _island.Audio.Volume;
        Show(muted ? Glyphs.Mute : at < 0.34 ? Glyphs.Volume1 : at < 0.67 ? Glyphs.Volume2 : Glyphs.Volume3, muted ? 0 : at);
    }
    internal void OnBrightness(int percent)
    {
        // Adaptive brightness speaks once by itself while Windows starts.
        if (!_settings.Current.BrightnessHud || (DateTime.Now - _since).TotalSeconds < 5) return;
        Show("", percent / 100.0);
    }
    private void Show(string glyph, double level) { if (_island.Model.Mode == IslandMode.Expanded) return; _island.SetActivity("signal", new Activity("signal", 94, IslandTab.Media, glyph, Ink.WhiteColor(1)) { Level = level }); Again(1.6); }
    private void Again(double seconds) { _end.Stop(); _end.Interval = TimeSpan.FromSeconds(seconds); _end.Start(); }

    private void OnPower(object sender, PowerModeChangedEventArgs args) { if (args.Mode == PowerModes.StatusChange) _ui.BeginInvoke(() => OnBattery(NativeMethods.GetBattery())); }
    internal void OnBattery(BatterySnapshot now)
    {
        var before = _battery; _battery = now;
        if (_disposed || !_settings.Current.BatteryHud || now is not { HasBattery: true, Percent: { } percent }) return;
        if (now.PluggedIn != before.PluggedIn)
        {
            _island.SetActivity("signal", new Activity("signal", 94, IslandTab.Media, now.PluggedIn ? "" : Glyphs.Battery(percent, false), now.PluggedIn ? Ink.FocusColor : Ink.WhiteColor(1)) { Text = percent + "%" }); Again(2.6);
        }
        else if (!now.PluggedIn && before.Percent is { } old)
            foreach (var mark in new[] { 20, 10, 5 })
                if (old > mark && percent <= mark) { _island.Announce(new Notice(Glyphs.Battery(percent, false), System.Windows.Media.Color.FromRgb(255, 69, 58), "Batería baja", $"Queda un {percent} %", null, 6)); break; }
    }

    public void Dispose() { _disposed = true; _end.Stop(); _island.Audio.Changed -= OnVolume; SystemEvents.PowerModeChanged -= OnPower; try { _brightness?.Dispose(); } catch (ManagementException) { } }
}

internal sealed partial class IslandFeatures
{
    private SystemSignals _signals = null!;
    private void StartSignals() => _signals = new SystemSignals(_island, _settings, _ui);

    private IEnumerable<UIElement> SignalsPage()
    {
        var now = _settings.Current;
        yield return SettingsKit.Group("Se ven un momento en la isla",
            SettingsKit.Toggle("Volumen", "El indicador de Windows también aparece: no deja que otra app lo quite.", now.ShowVolumeHud, on => Save(s => s with { ShowVolumeHud = on })),
            SettingsKit.Toggle("Brillo", "", now.BrightnessHud, on => Save(s => s with { BrightnessHud = on })),
            SettingsKit.Toggle("Cargador y batería baja", "", now.BatteryHud, on => Save(s => s with { BatteryHud = on })),
            SettingsKit.Toggle("Dispositivos Bluetooth", "Avisa al conectarse y añade una pestaña con su batería, si Windows la conoce.", now.DevicesOn, on => Save(s => s with { DevicesOn = on })));
    }

    internal string DebugSignal(string what)
    {
        switch (what)
        {
            case "plug": _signals.OnBattery(new(true, 54, false, false)); _signals.OnBattery(new(true, 54, true, true)); break;
            case "low": _signals.OnBattery(new(true, 21, false, false)); _signals.OnBattery(new(true, 20, false, false)); break;
            case var light when light.StartsWith("light "): _signals.OnBrightness(int.Parse(light[6..])); break;
            default: return "?";
        }
        return "ok";
    }
}
