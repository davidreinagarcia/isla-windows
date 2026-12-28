using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>Where Spotify is sounding: this computer, an Echo, a television…</summary>
internal sealed record SpotifyDevice(string Name, string Type, double Volume, bool CanSet)
{
    /// Here the Windows volume is the one that counts.
    public bool Here => Type.Equals("Computer", StringComparison.OrdinalIgnoreCase)
        && (Name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) || Name.StartsWith("Web Player", StringComparison.OrdinalIgnoreCase));

    /// <summary>The device in an answer of /me/player, or null when nothing is active.</summary>
    public static SpotifyDevice? Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("device", out var device) || device.ValueKind != JsonValueKind.Object) return null;
        string Word(string name) => device.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        bool Is(string name, bool otherwise) => device.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.True : otherwise;
        var known = device.TryGetProperty("volume_percent", out var percent) && percent.ValueKind == JsonValueKind.Number;
        return new(Word("name"), Word("type"), known ? Math.Clamp(percent.GetDouble() / 100, 0, 1) : 0, known && Is("supports_volume", true) && !Is("is_restricted", false));
    }
}

/// <summary>
/// Spotify's own volume, for music that sounds on another device. Windows cannot
/// reach that one, so it goes through Spotify's Web API with the person's own
/// app id. The key that renews the access is kept encrypted for this account.
/// It only asks while the player can be seen.
/// </summary>
internal sealed class SpotifyRemote : IDisposable
{
    private sealed record Keys(string Client, string Refresh);
    public const int Port = 8912;
    public static readonly string ReturnAddress = $"http://127.0.0.1:{Port}/callback";
    private const string Scope = "user-read-playback-state user-modify-playback-state";
    private readonly string _file;
    private readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly HttpClient _web;
    private readonly SemaphoreSlim _renewing = new(1, 1);
    private Keys? _keys;
    private string _access = "";
    private long _accessUntil, _quietUntil, _heldUntil, _lookedAt = long.MinValue / 2;
    private bool _looking, _pushing, _disposed;
    private int? _want;
    private double _before = 0.3;
    private CancellationTokenSource? _signingIn;
    internal string Accounts = "https://accounts.spotify.com", Api = "https://api.spotify.com/v1";
    public bool Connected => _keys is not null;
    public SpotifyDevice? Device { get; private set; }
    /// Music on another device, so its volume is the one to move.
    public bool Elsewhere => Connected && Device is { Here: false };
    public string LastProblem { get; private set; } = "";
    public event Action? Changed;
    /// Spotify asks for a new sign-in every six months.
    public event Action? Expired;

    public SpotifyRemote(string folder, HttpMessageHandler? handler = null)
    {
        _file = Path.Combine(folder, "spotify.bin"); _keys = Load();
        _web = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30) }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1 << 20 };
        _look.Tick += (_, _) => _ = Look();
    }

    /// <summary>Follows the device while the player is on screen, and rests otherwise.</summary>
    public void Watch(bool on)
    {
        on &= Connected && !_disposed; if (on == _look.IsEnabled) return;
        if (!on) { _look.Stop(); return; }
        _look.Start(); if (Environment.TickCount64 - _lookedAt > 1500) _ = Look();
    }

    internal async Task Look()
    {
        if (_looking || _disposed || !Connected || Environment.TickCount64 < _quietUntil) return;
        _looking = true; _lookedAt = Environment.TickCount64;
        try
        {
            var (code, body) = await Call(HttpMethod.Get, "/me/player"); if (_disposed) return;
            if (code is not (HttpStatusCode.OK or HttpStatusCode.NoContent)) return;
            var next = SpotifyDevice.Read(body);
            // Spotify takes a moment to believe a change: until then, keep what the person chose.
            if (next is not null && Environment.TickCount64 < _heldUntil && Device?.Name == next.Name) next = next with { Volume = Device.Volume };
            if (next == Device) return;
            Device = next; Changed?.Invoke();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { /* No network: the next look will tell. */ }
        finally { _looking = false; }
    }

    public void SetVolume(double value)
    {
        if (Device is not { CanSet: true } device) return;
        value = Math.Clamp(value, 0, 1); Device = device with { Volume = value }; _heldUntil = Environment.TickCount64 + 3000; _want = (int)Math.Round(value * 100);
        Changed?.Invoke(); _ = Push();
    }
    public void ToggleMute()
    {
        if (Device is not { } device) return;
        if (device.Volume > 0.004) { _before = device.Volume; SetVolume(0); } else SetVolume(_before);
    }

    /// A drag gives dozens of values: only the newest one leaves, a few times a second.
    private async Task Push()
    {
        if (_pushing) return; _pushing = true;
        try
        {
            while (_want is { } percent && !_disposed)
            {
                _want = null; var (code, _) = await Call(HttpMethod.Put, "/me/player/volume?volume_percent=" + percent);
                if ((int)code is < 200 or > 299) { Log.Error("Set the Spotify volume", new HttpRequestException($"Answer {(int)code}")); _want = null; _heldUntil = 0; _lookedAt = 0; await Task.Delay(400); await Look(); return; }
                _heldUntil = Environment.TickCount64 + 3000; await Task.Delay(280);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { _want = null; _heldUntil = 0; }
        finally { _pushing = false; }
    }

    private async Task<(HttpStatusCode Code, string Body)> Call(HttpMethod method, string path)
    {
        for (var again = false; ; again = true)
        {
            if (!await Renew(again)) return (HttpStatusCode.Unauthorized, "");
            using var request = new HttpRequestMessage(method, Api + path); request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _access);
            if (method == HttpMethod.Put) request.Content = new ByteArrayContent(Array.Empty<byte>());
            using var answer = await _web.SendAsync(request);
            if (answer.StatusCode == HttpStatusCode.Unauthorized && !again) continue;
            if (answer.StatusCode == HttpStatusCode.TooManyRequests) _quietUntil = Environment.TickCount64 + (long)(answer.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30)).TotalMilliseconds;
            return (answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }
    }

    // Access

    private async Task<bool> Renew(bool force)
    {
        var old = _access; await _renewing.WaitAsync();
        try
        {
            if (_keys is not { } keys) return false;
            if (_access.Length > 0 && Environment.TickCount64 < _accessUntil && (!force || _access != old)) return true;
            var (ok, problem) = await Ask(keys.Client, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = keys.Refresh, ["client_id"] = keys.Client }, keys.Refresh);
            if (!ok && problem == "invalid_grant") { Forget(); LastProblem = "Spotify pide que vuelvas a conectar."; Expired?.Invoke(); }
            return ok;
        }
        finally { _renewing.Release(); }
    }

    private async Task<(bool Ok, string Problem)> Ask(string client, Dictionary<string, string> form, string refresh)
    {
        using var answer = await _web.PostAsync(Accounts + "/api/token", new FormUrlEncodedContent(form)); var body = await answer.Content.ReadAsStringAsync();
        try
        {
            using var json = JsonDocument.Parse(body); var root = json.RootElement;
            if (!answer.IsSuccessStatusCode) return (false, root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString()! : "");
            _access = root.GetProperty("access_token").GetString()!; _accessUntil = Environment.TickCount64 + (root.GetProperty("expires_in").GetInt64() - 60) * 1000;
            // Each new key cancels the one before it.
            if (root.TryGetProperty("refresh_token", out var next) && next.GetString() is { Length: > 0 } fresh) refresh = fresh;
            if (refresh.Length == 0) return (false, "");
            var keys = new Keys(client, refresh); if (keys != _keys) { _keys = keys; Save(); }
            return (true, "");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return (false, ""); }
    }

    public static bool IsClient(string text) => text.Length == 32 && text.All(char.IsAsciiHexDigit);

    /// <summary>Opens Spotify's own page to give permission. Returns what went wrong, or nothing.</summary>
    public async Task<string> Connect(string client, Action<Uri> open)
    {
        client = client.Trim(); if (!IsClient(client)) return "El Client ID son 32 letras y números. Cópialo entero de la página de tu app.";
        _signingIn?.Cancel(); using var giveUp = _signingIn = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var door = new TcpListener(IPAddress.Loopback, Port);
        try
        {
            // Spotify accepts any port on this computer, so a busy one is no problem.
            try { door.Start(); } catch (SocketException) { door = new TcpListener(IPAddress.Loopback, 0); door.Start(); }
            var back = $"http://127.0.0.1:{((IPEndPoint)door.LocalEndpoint).Port}/callback";
            var secret = Url(RandomNumberGenerator.GetBytes(48)); var state = Url(RandomNumberGenerator.GetBytes(16));
            open(new Uri($"{Accounts}/authorize?client_id={client}&response_type=code&redirect_uri={Uri.EscapeDataString(back)}&state={state}&scope={Uri.EscapeDataString(Scope)}&code_challenge_method=S256&code_challenge={Url(SHA256.HashData(Encoding.ASCII.GetBytes(secret)))}"));
            var code = await Wait(door, state, giveUp.Token); if (code is null) return "No has dado permiso en la página de Spotify.";
            var (ok, problem) = await Ask(client, new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = back, ["client_id"] = client, ["code_verifier"] = secret }, "");
            if (!ok) return problem == "invalid_client" ? "Spotify no reconoce ese Client ID." : "Spotify no ha aceptado la conexión. Prueba otra vez.";
            LastProblem = ""; _lookedAt = 0; Changed?.Invoke(); await Look(); return "";
        }
        catch (OperationCanceledException) { return "Se ha acabado el tiempo. Pulsa Conectar para intentarlo otra vez."; }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException) { Log.Error("Connect Spotify", ex); return "No he podido hablar con Spotify. Comprueba la conexión."; }
        finally { door.Stop(); if (_signingIn == giveUp) _signingIn = null; }
    }
    private static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// The browser comes back here with the answer. Anything else that knocks is sent away.
    private static async Task<string?> Wait(TcpListener door, string state, CancellationToken stop)
    {
        while (true)
        {
            using var visitor = await door.AcceptTcpClientAsync(stop); using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop); patience.CancelAfter(3000);
            try
            {
                var stream = visitor.GetStream(); var buffer = new byte[8192]; var length = 0;
                while (length < buffer.Length && !Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n")) { var read = await stream.ReadAsync(buffer.AsMemory(length), patience.Token); if (read == 0) break; length += read; }
                var (mine, code) = Answer(Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n")[0], state);
                var page = !mine ? "" : $"<!doctype html><html lang=es><meta charset=utf-8><title>Isla</title><body style=\"margin:0;height:100vh;display:grid;place-content:center;text-align:center;background:#121214;color:#fff;font:16px 'Segoe UI',sans-serif\"><h1 style=\"font-size:24px;margin:0 0 8px\">{(code is null ? "No se ha conectado" : "Spotify conectado")}</h1><p style=\"margin:0;opacity:.65\">Ya puedes cerrar esta pestaña.</p>";
                var body = Encoding.UTF8.GetBytes(page);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(mine ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), patience.Token);
                await stream.WriteAsync(body, patience.Token); if (mine) return code;
            }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException && !stop.IsCancellationRequested) { /* A connection the browser opened and never used. */ }
        }
    }
    /// <summary>Whether a request line is the reply being waited for, and the code it brings.</summary>
    internal static (bool Mine, string? Code) Answer(string line, string state)
    {
        var parts = line.Split(' '); if (parts.Length < 2 || parts[0] != "GET" || !parts[1].StartsWith("/callback?")) return (false, null);
        var values = parts[1]["/callback?".Length..].Split('&').Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2).GroupBy(pair => pair[0]).ToDictionary(pair => pair.Key, pair => Uri.UnescapeDataString(pair.First()[1]));
        if (!values.TryGetValue("state", out var given) || given != state) return (false, null);
        return (true, values.GetValueOrDefault("code") is { Length: > 0 } code ? code : null);
    }

    public void Forget() { _signingIn?.Cancel(); _keys = null; _access = ""; Device = null; _want = null; _look.Stop(); Save(); Changed?.Invoke(); }

    private Keys? Load()
    {
        try { return File.Exists(_file) ? JsonSerializer.Deserialize<Keys>(WindowsCredentialProtection.Protect(File.ReadAllBytes(_file), false)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { Log.Error("Read the Spotify access", ex); return null; }
    }
    private void Save()
    {
        try
        {
            if (_keys is null) { File.Delete(_file); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file + ".tmp", WindowsCredentialProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(_keys), true)); File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { Log.Error("Save the Spotify access", ex); }
    }
    public void Dispose() { _disposed = true; _look.Stop(); _signingIn?.Cancel(); _web.Dispose(); }
}

internal sealed partial class IslandFeatures
{
    private SpotifyRemote _spotify = null!;

    private void StartSpotify()
    {
        _spotify = new SpotifyRemote(SettingsStore.DirectoryPath); _island.UseSpotify(_spotify);
        _spotify.Expired += () => { PageChanged?.Invoke("spotify"); _island.Announce(new Notice(Glyphs.Music, NoticesCard.Green, "Spotify se ha desconectado", "Vuelve a conectarlo en Ajustes", IslandTab.Media, 6) { Opened = () => SettingsRequested?.Invoke("spotify") }); };
    }

    private IEnumerable<UIElement> SpotifyPage()
    {
        if (_spotify.Connected)
        {
            yield return SettingsKit.Group("Volumen de Spotify",
                SettingsKit.Actions("Conectado", _spotify.Device is { } device ? $"Ahora suena en {device.Name}." : "Cuando suene en un Echo, la tele u otro altavoz, la barra de la isla moverá su volumen.",
                    IslandButton.Chip("Desconectar", () => { _spotify.Forget(); PageChanged?.Invoke("spotify"); })),
                SettingsKit.Row("Si suena en este portátil", "La barra mueve el volumen de Windows, como siempre.", null),
                SettingsKit.Row("Cada seis meses", "Spotify obliga a dar permiso otra vez. La isla te avisará.", null));
            yield break;
        }
        var problem = SettingsKit.Text(_spotify.LastProblem, 11.5, FontWeights.Medium, Ink.Alarm); problem.Margin = new Thickness(4, -12, 0, 18); problem.MinHeight = 16;
        var box = SettingsKit.Field("Client ID", "", 250, _ => { }); box.MaxLength = 80;
        IslandButton copy = null!; var attempt = 0;
        copy = IslandButton.Chip("Copiar", () => { try { Clipboard.SetDataObject(SpotifyRemote.ReturnAddress, true); ((System.Windows.Controls.TextBlock)copy.Content).Text = "Copiada"; } catch (System.Runtime.InteropServices.COMException ex) { Log.Error("Copy the return address", ex); } });
        var connect = IslandButton.Chip("Conectar", async () =>
        {
            var mine = ++attempt; problem.Foreground = Ink.Secondary; problem.Text = SpotifyRemote.IsClient(box.Text.Trim()) ? "Pulsa «Aceptar» en la página que se ha abierto. Si ahí sale un error, revisa los pasos 3 y 4 y pulsa Conectar otra vez." : "";
            var wrong = await _spotify.Connect(box.Text, TodayCard.Open); if (mine != attempt) return; problem.Foreground = Ink.Alarm; problem.Text = wrong;
            if (wrong.Length == 0) PageChanged?.Invoke("spotify");
        }, true);
        yield return SettingsKit.Group("Volumen en Alexa y otros altavoces",
            SettingsKit.Row("Para qué sirve", "Cuando Spotify suena en un Echo, la tele u otro altavoz, la barra de la isla mueve el volumen de ese altavoz. Si solo escuchas en este ordenador, no te hace falta.", null),
            SettingsKit.Row("Qué necesitas", "Spotify Premium y unos cinco minutos. Spotify pide que cada persona registre su propia app: es gratis y se hace una vez.", null));
        yield return SettingsKit.Group("Cómo se conecta",
            SettingsKit.Actions("1. Entra en Spotify para desarrolladores", "Inicia sesión con tu cuenta de siempre y acepta las condiciones si te las enseña.", IslandButton.Chip("Abrir", () => TodayCard.Open(new Uri("https://developer.spotify.com/dashboard/create")))),
            SettingsKit.Row("2. Rellena el formulario", "En «App name» y «App description» escribe lo que quieras, por ejemplo «Mi isla». Si pregunta qué API vas a usar, marca «Web API».", null),
            SettingsKit.Actions("3. Pega esta dirección en «Redirect URIs»", SpotifyRemote.ReturnAddress + "\nTiene que quedar igual, letra por letra. Si ves un botón «Add», púlsalo. Después, «Save».", copy),
            SettingsKit.Row("4. Copia el «Client ID» y pégalo aquí", "Sale en la página de tu app. El «Client secret» no hace falta: no lo compartas.", box),
            SettingsKit.Actions("5. Da permiso", "Se abre la página de Spotify y pulsas «Aceptar». La isla solo lo usa para ver dónde suena y mover el volumen.", connect));
        yield return problem;
        if (Installation.ShareUrl.EndsWith('/')) yield return SettingsKit.Group("¿Te has atascado?", SettingsKit.Actions("Guía paso a paso", "Lo mismo, más despacio, y qué hacer si algo falla.", IslandButton.Chip("Abrir", () => TodayCard.Open(new Uri(Installation.ShareUrl + "spotify.html")))));
    }

    internal string DebugSpotify(string what)
    {
        // Points at a pretend Spotify on this computer. Only reachable with --island-debug.
        if (what.StartsWith("fake ")) { _spotify.Accounts = _spotify.Api = "http://127.0.0.1:" + int.Parse(what[5..]); return "ok"; }
        if (what.StartsWith("connect ")) { _ = _spotify.Connect(what[8..], address => _ = Task.Run(async () => { using var web = new HttpClient(); await web.GetStringAsync(address); })); return "ok"; }
        if (what.StartsWith("volume ")) { _spotify.SetVolume(int.Parse(what[7..]) / 100.0); return "ok"; }
        if (what == "mute") { _spotify.ToggleMute(); return "ok"; }
        return $"connected={_spotify.Connected} elsewhere={_spotify.Elsewhere} device={_spotify.Device}";
    }
}
