using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Winisland.Services;

namespace Winisland.Island;

internal enum Sky { Clear, Partly, Cloudy, Fog, Rain, Snow, Storm }

internal sealed record HourAhead(DateTime At, double Degrees, Sky Sky, bool Day, int Chance);
internal sealed record Forecast(DateTime Now, double Degrees, double Feels, Sky Sky, bool Day, double High, double Low, int WindKmh, IReadOnlyList<HourAhead> Hours, int? RainIn);

/// <summary>
/// The weather in the chosen city, from Open-Meteo: free, no account and no key.
/// Only the coordinates of the city are sent, never where this PC is.
/// </summary>
internal sealed class WeatherFeed : IDisposable
{
    public static readonly (string Id, double Latitude, double Longitude)[] Cities = { ("Atlanta", 33.749, -84.388), ("Alicante", 38.345, -0.481) };
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMinutes(20) };
    private readonly Dictionary<string, (Forecast Forecast, DateTime Read)> _known = new();
    private HttpClient? _web;
    private bool _disposed, _on, _busy;
    public string City { get; private set; } = "";
    public bool Failed { get; private set; }
    public Forecast? Now => _known.TryGetValue(City, out var known) ? known.Forecast : null;
    public event Action? Changed;

    public WeatherFeed(Dispatcher ui) { _ui = ui; _refresh.Tick += (_, _) => Refresh(); SystemEvents.PowerModeChanged += OnPower; }
    private void OnPower(object sender, PowerModeChangedEventArgs args) { if (args.Mode == PowerModes.Resume) _ui.BeginInvoke(async () => { await Task.Delay(9000); Refresh(); }); }

    public void Use(bool on, string city)
    {
        if (!Cities.Any(one => one.Id == city)) city = Cities[0].Id;
        if (on == _on && city == City) return;
        _on = on; City = city; if (on) _refresh.Start(); else _refresh.Stop(); Changed?.Invoke(); Refresh();
    }
    /// Asks again only if what it has is getting old.
    public void Refresh(bool force = false)
    {
        if (!_on || _disposed || _busy || !force && _known.TryGetValue(City, out var known) && DateTime.Now - known.Read < TimeSpan.FromMinutes(15)) return;
        _ = Read(City);
    }
    private async Task Read(string id)
    {
        _busy = true; var city = Cities.First(one => one.Id == id);
        try
        {
            _web ??= new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromSeconds(20) };
            var text = await _web.GetStringAsync(string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={city.Latitude}&longitude={city.Longitude}&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m,precipitation&minutely_15=precipitation&forecast_minutely_15=8&hourly=temperature_2m,weather_code,is_day,precipitation_probability&daily=temperature_2m_max,temperature_2m_min&forecast_days=2&timezone=auto"));
            if (_disposed) return; using var json = JsonDocument.Parse(text); _known[id] = (Parse(json.RootElement), DateTime.Now); Failed = false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { Failed = true; Log.Error("Read the weather", ex); }
        finally { _busy = false; }
        if (_disposed) return; Changed?.Invoke(); if (id != City) Refresh();
    }
    internal void Pretend(Forecast forecast) { _known[City] = (forecast, DateTime.Now); Changed?.Invoke(); }

    internal static Sky Of(int code) => code switch { 0 or 1 => Sky.Clear, 2 => Sky.Partly, 3 => Sky.Cloudy, 45 or 48 => Sky.Fog, >= 71 and <= 77 or 85 or 86 => Sky.Snow, >= 95 => Sky.Storm, >= 51 => Sky.Rain, _ => Sky.Cloudy };
    public static string NameOf(Sky sky, bool day) => sky switch { Sky.Clear => day ? "Soleado" : "Despejado", Sky.Partly => "Algo de nubes", Sky.Cloudy => "Nublado", Sky.Fog => "Niebla", Sky.Rain => "Lluvia", Sky.Snow => "Nieve", _ => "Tormenta" };

    /// Every time in it is the city's own.
    internal static Forecast Parse(JsonElement root)
    {
        static DateTime Time(JsonElement value) => DateTime.Parse(value.GetString()!, CultureInfo.InvariantCulture);
        static double Number(JsonElement value) => value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
        var current = root.GetProperty("current"); var now = Time(current.GetProperty("time")); var hourly = root.GetProperty("hourly"); var hours = new List<HourAhead>(); var times = hourly.GetProperty("time");
        for (var i = 0; i < times.GetArrayLength() && hours.Count < 8; i++)
        {
            var at = Time(times[i]); if (at <= now) continue;
            hours.Add(new(at, Number(hourly.GetProperty("temperature_2m")[i]), Of((int)Number(hourly.GetProperty("weather_code")[i])), Number(hourly.GetProperty("is_day")[i]) > 0, (int)Number(hourly.GetProperty("precipitation_probability")[i])));
        }
        int? rain = null; var soon = root.GetProperty("minutely_15"); var slots = soon.GetProperty("time");
        // Only a change is news: if it is raining already, everybody knows.
        if (Number(current.GetProperty("precipitation")) < 0.05) for (var i = 0; i < slots.GetArrayLength() && rain is null; i++) { var ahead = (int)(Time(slots[i]) - now).TotalMinutes; if (ahead is >= 0 and <= 60 && Number(soon.GetProperty("precipitation")[i]) >= 0.1) rain = ahead; }
        var daily = root.GetProperty("daily");
        return new(now, Number(current.GetProperty("temperature_2m")), Number(current.GetProperty("apparent_temperature")), Of((int)Number(current.GetProperty("weather_code"))), Number(current.GetProperty("is_day")) > 0, Number(daily.GetProperty("temperature_2m_max")[0]), Number(daily.GetProperty("temperature_2m_min")[0]), (int)Math.Round(Number(current.GetProperty("wind_speed_10m"))), hours, rain);
    }
    public void Dispose() { _disposed = true; _refresh.Stop(); SystemEvents.PowerModeChanged -= OnPower; _web?.Dispose(); }
}

/// <summary>The sky, drawn: Windows' icon font has no colour weather.</summary>
internal sealed class SkyIcon : FrameworkElement
{
    private static readonly Brush Sun = Ink.Solid(Color.FromRgb(255, 204, 72)), Moon = Ink.Solid(Color.FromRgb(214, 222, 255)), Pale = Ink.Solid(Color.FromRgb(226, 232, 242)), Dark = Ink.Solid(Color.FromRgb(168, 178, 196)), Wet = Ink.Solid(Color.FromRgb(104, 178, 255));
    private static readonly Geometry CloudShape = Frozen("M 7,19 C 3.6,19 1.5,16.8 1.5,14.2 C 1.5,11.7 3.4,9.8 5.8,9.6 C 6.5,6.6 9,4.6 12.1,4.6 C 15.4,4.6 18,6.8 18.6,9.8 C 21,10 22.6,11.9 22.6,14.3 C 22.6,17 20.6,19 17.9,19 Z");
    private static readonly Geometry MoonShape = Frozen("M 20,14.6 A 9,9 0 1 1 10.2,3.2 A 7.2,7.2 0 0 0 20,14.6 Z"), Bolt = Frozen("M 13,15 L 9,21 L 12,21 L 10.6,25.5 L 15.6,19 L 12.6,19 L 14.6,15 Z");
    private static Geometry Frozen(string data) { var shape = Geometry.Parse(data); shape.Freeze(); return shape; }
    private readonly Sky _sky; private readonly bool _day;
    public SkyIcon(Sky sky, bool day, double size) { _sky = sky; _day = day; Width = Height = size; IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext context)
    {
        context.PushTransform(new ScaleTransform(Width / 24, Width / 24));
        void Star(double x, double y, double size)
        {
            context.PushTransform(new MatrixTransform(size, 0, 0, size, x - 12 * size, y - 12 * size));
            if (!_day) context.DrawGeometry(Moon, null, MoonShape);
            else { context.DrawEllipse(Sun, null, new Point(12, 12), 5.2, 5.2); var ray = new Pen(Sun, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; for (var i = 0; i < 8; i++) { var (sin, cos) = Math.SinCos(i * Math.PI / 4); context.DrawLine(ray, new Point(12 + cos * 8.2, 12 + sin * 8.2), new Point(12 + cos * 10.4, 12 + sin * 10.4)); } }
            context.Pop();
        }
        void Cloud(Brush brush, double y) { context.PushTransform(new TranslateTransform(0, y)); context.DrawGeometry(brush, null, CloudShape); context.Pop(); }
        switch (_sky)
        {
            case Sky.Clear: Star(12, 12, 1); break;
            case Sky.Partly: Star(16, 8, 0.72); Cloud(Pale, 1.5); break;
            case Sky.Cloudy: context.PushOpacity(0.55); context.PushTransform(new TranslateTransform(3, -3)); context.DrawGeometry(Dark, null, CloudShape); context.Pop(); context.Pop(); Cloud(Pale, 1); break;
            case Sky.Fog: Cloud(Pale, -3); var line = new Pen(Dark, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; context.DrawLine(line, new Point(4, 19), new Point(17, 19)); context.DrawLine(line, new Point(7, 22.4), new Point(20, 22.4)); break;
            default:
                Cloud(_sky == Sky.Snow ? Pale : Dark, -3.6); if (_sky == Sky.Storm) { context.PushTransform(new TranslateTransform(0, -1.8)); context.DrawGeometry(Sun, null, Bolt); context.Pop(); }
                var wet = new Pen(Wet, 1.9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                foreach (var x in _sky == Sky.Storm ? new[] { 6.5, 18.5 } : new[] { 7.0, 12, 17 }) if (_sky == Sky.Snow) context.DrawEllipse(Brushes.White, null, new Point(x, x == 12 ? 21.6 : 19), 1.35, 1.35); else context.DrawLine(wet, new Point(x + 0.8, 18), new Point(x - 0.6, 21.8)); break;
        }
        context.Pop();
    }
}

/// <summary>Now, and the next eight hours.</summary>
internal sealed class WeatherCard : StackPanel, IIslandCard
{
    private readonly WeatherFeed _feed;
    private readonly ContentControl _top = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch }, _hours = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private bool _visible;
    public double? PreferredHeight => 60 + 10 + 84;
    public event Action? LayoutChanged { add { } remove { } }

    public WeatherCard(WeatherFeed feed, Action<string> chosen)
    {
        _feed = feed; Height = PreferredHeight!.Value;
        var cities = new Segments("Ciudad", WeatherFeed.Cities.Select(one => one.Id).ToArray(), Math.Max(0, Array.FindIndex(WeatherFeed.Cities, one => one.Id == feed.City)), at => chosen(WeatherFeed.Cities[at].Id)) { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        Children.Add(new Grid { Height = 60, Children = { _top, cities } }); _hours.Margin = new Thickness(0, 10, 0, 0); Children.Add(_hours); _feed.Changed += Refresh;
    }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) { _feed.Refresh(); Refresh(); } }

    private void Refresh()
    {
        if (!_visible) return;
        if (_feed.Now is not { } now) { var words = Glyphs.Label(_feed.Failed ? "No he podido leer el tiempo. Lo reintento solo." : "Mirando el cielo", 13, FontWeights.Medium, Ink.Secondary); _top.Content = words; _hours.Content = null; return; }
        var degrees = Glyphs.Label($"{Math.Round(now.Degrees):0}°", 38, FontWeights.Light, digits: true); degrees.Margin = new Thickness(12, -4, 14, 0);
        _top.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new SkyIcon(now.Sky, now.Day, 46) { Margin = new Thickness(4, 0, 0, 0) }, degrees,
            new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Glyphs.Label(now.RainIn is { } rain ? rain == 0 ? "Empieza a llover" : $"Lluvia en {rain} min" : WeatherFeed.NameOf(now.Sky, now.Day), 14, FontWeights.SemiBold, now.RainIn is null ? Ink.Primary : Ink.Solid(Color.FromRgb(104, 178, 255))),
                Glyphs.Label($"Sensación {Math.Round(now.Feels):0}° · {Math.Round(now.High):0}° / {Math.Round(now.Low):0}° · {now.WindKmh} km/h", 12, FontWeights.Normal, Ink.Secondary) } } } };
        var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        foreach (var hour in now.Hours)
        {
            var name = Glyphs.Label(hour.At.ToString("H:mm"), 11, FontWeights.Medium, Ink.Tertiary, true); var heat = Glyphs.Label($"{Math.Round(hour.Degrees):0}°", 13, FontWeights.SemiBold, digits: true); var chance = Glyphs.Label(hour.Chance >= 20 ? hour.Chance + "%" : "", 10, FontWeights.SemiBold, Ink.Solid(Color.FromRgb(104, 178, 255)), true); chance.Height = 13;
            var icon = new SkyIcon(hour.Sky, hour.Day, 20) { Margin = new Thickness(0, 3, 0, 0) }; foreach (FrameworkElement one in new FrameworkElement[] { name, icon, chance, heat }) one.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, icon, chance, heat } });
        }
        _hours.Content = new Border { Height = 84, CornerRadius = new CornerRadius(16), Background = Ink.Fill, Padding = new Thickness(6, 0, 6, 0), Child = row };
    }
}

internal sealed partial class IslandFeatures
{
    private WeatherFeed _weather = null!;
    private DateTime _rainTold;

    private void StartWeather()
    {
        _weather = new WeatherFeed(_ui); OnWeatherSettings(null, EventArgs.Empty); _settings.Changed += OnWeatherSettings; _weather.Changed += ShowWeather;
        _island.AddCard(IslandTab.Weather, new WeatherCard(_weather, city => Save(s => s with { WeatherCity = city })));
    }
    private void OnWeatherSettings(object? sender, EventArgs args) { var now = _settings.Current; _weather.Use(now.WeatherOn, now.WeatherCity); _island.SetAvailable(IslandTab.Weather, now.WeatherOn); _home?.Poke(); }
    private void ShowWeather()
    {
        _home?.Poke(); if (_weather.Now?.RainIn is not { } minutes || !_settings.Current.WeatherRain || !_island.CanAnnounce || DateTime.Now - _rainTold < TimeSpan.FromHours(3)) return;
        _rainTold = DateTime.Now; _island.Announce(new Notice("", Color.FromRgb(104, 178, 255), minutes <= 5 ? "Va a empezar a llover" : $"Lluvia en {minutes} min", _weather.City, IslandTab.Weather, 5));
    }
    private Tile? WeatherTile() => !_settings.Current.WeatherOn || _weather.Now is not { } now ? null
        : new Tile(IslandTab.Weather, "", Color.FromRgb(104, 178, 255), _weather.City, $"{Math.Round(now.Degrees):0}° · {(now.RainIn is { } rain ? $"Lluvia en {rain} min" : WeatherFeed.NameOf(now.Sky, now.Day))}", $"{Math.Round(now.High):0}° / {Math.Round(now.Low):0}°") { Art = new SkyIcon(now.Sky, now.Day, 30), Hot = now.RainIn is not null };

    private UIElement WeatherGroup()
    {
        var now = _settings.Current;
        return SettingsKit.Group("Tiempo",
            SettingsKit.Toggle("Mostrar el tiempo", "De Open-Meteo. Solo se envía la ciudad elegida, no dónde estás.", now.WeatherOn, on => Save(s => s with { WeatherOn = on })),
            SettingsKit.Choice("Ciudad", "También se cambia desde la isla.", WeatherFeed.Cities.Select(one => (one.Id, one.Id)).ToArray(), now.WeatherCity, city => Save(s => s with { WeatherCity = city })),
            SettingsKit.Toggle("Avisar si va a llover", "Con menos de una hora de antelación.", now.WeatherRain, on => Save(s => s with { WeatherRain = on })));
    }
    internal string DebugWeather(string what)
    {
        if (what == "rain" && _weather.Now is { } now) { _rainTold = default; _weather.Pretend(now with { RainIn = 25, Sky = Sky.Rain }); return "ok"; }
        return $"city={_weather.City} failed={_weather.Failed} now={_weather.Now?.Degrees} {_weather.Now?.Sky} hours={_weather.Now?.Hours.Count} rain={_weather.Now?.RainIn}";
    }
}
