using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using FocusTimer = Winisland.Services.FocusTimer;

namespace Winisland.Island;

/// <summary>Checks the island's logic without opening a window.</summary>
internal static class IslandVerification
{
    /// Only the island's own checks, listed in a file. The exit code is how many failed.
    public static int WriteReport(string path)
    {
        var lines = new System.Collections.Generic.List<string>(); var failed = 0;
        try { Run((passed, name) => { lines.Add((passed ? "ok    " : "FALLO ") + name); if (!passed) failed++; }); }
        catch (Exception ex) { lines.Add("FALLO " + ex); failed++; }
        File.WriteAllLines(path, lines); return failed;
    }

    public static void Run(Action<bool, string> assert)
    {
        ComingAndGoing(assert); NewFeatures(assert); Arriving(assert); FarVolume(assert); Springs(assert); Sizes(assert); Hover(assert); Colours(assert); Clips(assert); Shots(assert); Claude(assert); Calendar(assert); Notes(assert); Pets(assert); Recents(assert); Desktops(assert); Shortcuts(assert);
        assert(MediaCard.Clock(65) == "1:05" && MediaCard.Clock(3725) == "1:02:05" && MediaCard.Clock(double.NaN) == "0:00", "Island clock formats");
        assert(SourceApp.PlainName("Spotify.exe") == "Spotify" && SourceApp.PlainName("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") == "SpotifyMusic", "Island media app names");
        assert(SystemAudio.GlyphFor("Auriculares (AirPods Pro)") == Glyphs.Headphones && SystemAudio.GlyphFor("Altavoces (Realtek)") == Glyphs.Speaker, "Island output icons");
    }

    private static void ComingAndGoing(Action<bool, string> assert)
    {
        var words = Winisland.Services.Installation.Invitation("https://ejemplo.es/isla?a=1&b=2");
        var link = Winisland.Services.Installation.WhatsAppLink(words);
        assert(Uri.TryCreate(link, UriKind.Absolute, out var sent) && Uri.UnescapeDataString(sent.Query["?text=".Length..]) == words, "The invitation survives the trip to WhatsApp");
        assert(Winisland.Services.Installation.MailLink(words).Split('&').Length == 2, "A link with & does not break the e-mail");
        var folder = Path.Combine(Path.GetTempPath(), "isla-prueba-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Path.Combine(folder, "clips"));
        try
        {
            var refused = false; try { Winisland.Services.Installation.Forget(folder); } catch (InvalidOperationException) { refused = true; }
            assert(refused && Directory.Exists(folder), "A folder that is not the island's is never deleted");
            File.WriteAllText(Path.Combine(folder, "settings.json"), "{}"); File.WriteAllText(Path.Combine(folder, "clips", "a.bin"), "x");
            Winisland.Services.Installation.Forget(folder); assert(!Directory.Exists(folder), "Forgetting leaves nothing");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    private static void Arriving(Action<bool, string> assert)
    {
        var open = new DateTime(2027, 1, 15, 10, 0, 0); using var presence = new Presence(System.Windows.Threading.Dispatcher.CurrentDispatcher, open);
        presence.Screen(true, open.AddMinutes(3)); assert(!presence.Here(open.AddMinutes(-1)) && presence.Here(open.AddMinutes(1)) && !presence.Here(open.AddMinutes(4)), "With the screen off nothing is news");
        presence.Screen(false, open.AddMinutes(6)); assert(presence.Here(open.AddMinutes(1)) && !presence.Here(open.AddMinutes(4)) && presence.Here(open.AddMinutes(8)), "What came before closing the lid still waits after opening it");
    }

    /// A pretend Spotify: answers from a list and writes down what it was asked.
    private sealed class PretendSpotify : System.Net.Http.HttpMessageHandler
    {
        public readonly System.Collections.Generic.List<string> Asked = new();
        public string Player = "{\"device\":{\"name\":\"Echo\",\"type\":\"Speaker\",\"volume_percent\":40,\"supports_volume\":true,\"is_restricted\":false}}"; public bool Refuse, Stale; public int Keys;
        protected override async System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken stop)
        {
            var form = request.Content is null ? "" : await request.Content.ReadAsStringAsync(stop); Asked.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {form}");
            System.Net.Http.HttpResponseMessage Say(int code, string body) => new((System.Net.HttpStatusCode)code) { Content = new System.Net.Http.StringContent(body) };
            if (request.RequestUri.AbsolutePath == "/api/token") return Refuse ? Say(400, "{\"error\":\"invalid_grant\"}") : Say(200, $"{{\"access_token\":\"a{++Keys}\",\"expires_in\":3600,\"refresh_token\":\"r{Keys}\"}}");
            if (Stale) { Stale = false; return Say(401, "{}"); }
            return request.Method == System.Net.Http.HttpMethod.Get ? Say(200, Player) : Say(204, "");
        }
    }

    private static void FarVolume(Action<bool, string> assert)
    {
        assert(SpotifyDevice.Read("") is null && SpotifyDevice.Read("{\"device\":null}") is null, "Nothing playing means no device");
        assert(SpotifyDevice.Read("{\"device\":{\"name\":\"Tele\",\"type\":\"TV\",\"volume_percent\":null}}") is { CanSet: false, Here: false }, "A device without volume is left alone");
        assert(new SpotifyDevice(Environment.MachineName, "Computer", 1, true).Here && !new SpotifyDevice("Echo", "Speaker", 1, true).Here, "This computer keeps the Windows volume");
        assert(SpotifyRemote.Answer("GET /callback?code=a%2Fb&state=s HTTP/1.1", "s") == (true, "a/b"), "The sign-in answer is read");
        assert(!SpotifyRemote.Answer("GET /callback?code=x&state=other HTTP/1.1", "s").Mine && !SpotifyRemote.Answer("GET /favicon.ico HTTP/1.1", "s").Mine && SpotifyRemote.Answer("GET /callback?error=access_denied&state=s HTTP/1.1", "s") == (true, null), "A stranger's answer is refused");
        var folder = Path.Combine(Path.GetTempPath(), "isla-spotify-" + Guid.NewGuid().ToString("N"));
        try
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                var fake = new PretendSpotify(); var remote = new SpotifyRemote(folder, fake); var client = new string('a', 32);
                assert((await remote.Connect("corto", _ => { })).Length > 0 && fake.Asked.Count == 0, "A wrong client id never leaves");
                Uri? page = null;
                var wrong = await remote.Connect(client, address =>
                {
                    page = address; var asked = address.Query[1..].Split('&').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
                    _ = System.Threading.Tasks.Task.Run(async () => { using var web = new System.Net.Http.HttpClient(); await web.GetStringAsync($"{asked["redirect_uri"]}?code=c0d1g0&state={asked["state"]}"); });
                });
                assert(wrong == "" && remote.Elsewhere && remote.Device is { Name: "Echo", Volume: 0.4 }, "Signing in finds the speaker: " + wrong);
                assert(page!.Query.Contains("code_challenge_method=S256") && fake.Asked[0].Contains("code_verifier=") && !page.Query.Contains("code_verifier"), "The sign-in secret is not in the address");
                assert(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "spotify.bin"))).Contains("Refresh"), "The key is stored encrypted");
                fake.Asked.Clear(); for (var i = 41; i <= 80; i++) { remote.SetVolume(i / 100.0); await System.Threading.Tasks.Task.Delay(5); }
                await System.Threading.Tasks.Task.Delay(900); var moves = fake.Asked.Where(one => one.StartsWith("PUT")).ToArray();
                assert(moves.Length <= 4 && moves[^1].Contains("volume_percent=80"), $"A drag sends a few steps and always the last ({moves.Length})");
                await remote.Look(); assert(remote.Device!.Volume == 0.8, "An old answer does not make the bar jump back");
                remote.ToggleMute(); var silent = remote.Device.Volume; remote.ToggleMute(); assert(silent == 0 && remote.Device.Volume == 0.8, "Mute goes back to where it was");
                await System.Threading.Tasks.Task.Delay(700); fake.Stale = true; var keys = fake.Keys; await remote.Look(); assert(fake.Keys == keys + 1 && remote.Connected, "A stale access renews itself");
                remote.Dispose(); fake = new PretendSpotify { Refuse = true }; remote = new SpotifyRemote(folder, fake); var expired = false; remote.Expired += () => expired = true;
                assert(remote.Connected, "It stays connected after restarting"); await remote.Look(); assert(expired && !remote.Connected && !File.Exists(Path.Combine(folder, "spotify.bin")), "Access taken away is forgotten, and told"); remote.Dispose();
            }).Wait(20000);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    private static void NewFeatures(Action<bool, string> assert)
    {
        // Places
        assert(Place.Order.Length == Enum.GetValues<IslandTab>().Length && Place.Order.Distinct().Count() == Place.Order.Length, "Every tab lives in exactly one place");
        assert(Place.Beside(IslandTab.Home, -1, _ => true) is null && Place.Beside(IslandTab.Media, 1, tab => tab != IslandTab.Today) == IslandTab.Weather, "A swipe skips hidden tabs and stops at the ends");

        // Messages that keep coming
        var start = new DateTime(2027, 1, 15, 10, 0, 0); var gate = new NoticeGate();
        assert(gate.Decide("a", start, false) == Say.Now, "The first message speaks");
        assert(gate.Decide("a", start.AddSeconds(2), true) == Say.Amend, "While it is showing, the next one updates it");
        var said = 0; for (var i = 3; i < 1003; i++) if (gate.Decide("a", start.AddSeconds(i), false) == Say.Now) said++;
        assert(said <= 3, $"A thousand messages in seventeen minutes speak three times at most ({said})");
        assert(gate.Decide("a", start.AddHours(1), false) == Say.Now, "After a quiet spell the chat is news again");
        gate = new NoticeGate(); gate.Decide("a", start, false); gate.Seen("a"); assert(gate.Decide("a", start.AddSeconds(20), false) == Say.Now, "Once read, the next message speaks");
        gate = new NoticeGate(); var many = Enumerable.Range(0, 12).Select(i => gate.Decide("chat" + i, start.AddSeconds(i), false)).ToArray();
        assert(many.Count(one => one == Say.Now) == 3 && many.Count(one => one == Say.Digest) == 1, "A dozen chats at once are three messages and one summary");

        // Weather
        using var sky = System.Text.Json.JsonDocument.Parse("""{"current":{"time":"2027-01-13T09:00","temperature_2m":8.4,"apparent_temperature":6,"weather_code":3,"is_day":1,"wind_speed_10m":12.2,"precipitation":0},"minutely_15":{"time":["2027-01-13T09:00","2027-01-13T09:15","2027-01-13T09:30"],"precipitation":[0,null,0.4]},"hourly":{"time":["2027-01-13T09:00","2027-01-13T10:00"],"temperature_2m":[8,9],"weather_code":[3,61],"is_day":[1,1],"precipitation_probability":[10,80]},"daily":{"temperature_2m_max":[12],"temperature_2m_min":[2]}}""");
        assert(WeatherFeed.Parse(sky.RootElement) is { Sky: Sky.Cloudy, RainIn: 30, Hours: [{ Sky: Sky.Rain, Chance: 80 }] }, "Rain on the way is noticed");

        // Text off the screen
        assert(TextGrab.Join(new ReadLine[] { new("mundo", 11, 21, 60), new("Hola", 10, 20, 0), new("Abajo", 24, 34, 0), new("Lejos", 80, 90, 0) }) == "Hola  mundo\nAbajo\n\nLejos", "Lines come out in reading order, with their gaps");
        assert(TextGrab.Join(Array.Empty<ReadLine>()) == "", "No text is no text");
    }

    private static void Springs(Action<bool, string> assert)
    {
        var spring = new Spring(0);
        spring.To(100, Motion.Grow, 10);
        var (before, speed) = spring.Sample(10.09);
        spring.To(0, Motion.Shrink, 10.09);
        var (after, kept) = spring.Sample(10.09);
        assert(before is > 5 and < 100 && speed > 0, "Island spring is under way");
        assert(Math.Abs(before - after) < 1e-9 && Math.Abs(speed - kept) < 1e-6, "Interrupted spring keeps its position and velocity");
        assert(spring.Value(10.1) > before, "Interrupted spring carries its momentum before turning back");
        assert(spring.Settled(12) && Math.Abs(spring.Value(12)) < 0.01, "Spring comes to rest on its target");
        var overshoot = 0.0; var grow = new Spring(0); grow.To(1, Motion.Grow, 0);
        for (var t = 0.0; t < 1; t += 0.002) overshoot = Math.Max(overshoot, grow.Value(t) - 1);
        // exp(-pi z / sqrt(1 - z^2)) for z = 0.8.
        assert(Math.Abs(overshoot - 0.0152) < 0.0005, "Opening overshoots as much as Veylit's spring");
        var step = 1e-5;
        assert(Math.Abs((grow.Value(0.1 + step) - grow.Value(0.1 - step)) / (2 * step) - grow.Velocity(0.1)) < 1e-3, "Spring velocity matches its movement");
        var reduced = new Spring(0); reduced.To(1, Motion.Grow, 0, reduceMotion: true);
        var highest = 0.0; for (var t = 0.0; t < 0.4; t += 0.005) highest = Math.Max(highest, reduced.Value(t));
        assert(highest <= 1 && reduced.Settled(Motion.ReducedSeconds), "Reduced motion never overshoots");
    }

    private static void Sizes(Action<bool, string> assert)
    {
        var model = new IslandModel();
        assert(model.Mode == IslandMode.Compact && model.Size == new IslandSize(180, 26) && model.TopInset == 3, "Resting island size");
        model.MediaActive = model.MediaPlaying = true;
        assert(model.Size.Width == 252, "Music adds two wings");
        model.Peeking = true;
        assert(model.Size == new IslandSize(372, 60) && model.CornerRadius == 26, "Peek size");
        model.Expanded = true;
        assert(model.Mode == IslandMode.Expanded && model.Size == new IslandSize(528, 210), "Open island wins over a peek");
        foreach (var style in Enum.GetValues<IslandStyle>()) foreach (var tab in Enum.GetValues<IslandTab>())
        {
            model.Style = style; model.Tab = tab;
            // Room for the shadow on every side.
            assert(model.TopInset + model.Size.Height + 38 < IslandModel.CanvasHeight && model.Size.Width + 60 < IslandModel.CanvasWidth, $"Island fits its window ({style}, {tab})");
        }
    }

    private static void Clips(Action<bool, string> assert)
    {
        assert(ClipSense.Kind("https://github.com/6fmh/winisland") == ClipKind.Link && ClipSense.Kind("mira https://a.com") == ClipKind.Text && ClipSense.Kind("C:\\cosas") == ClipKind.Text, "Links are told from text");
        assert(ClipSense.Color("#0af") == Color.FromRgb(0, 170, 255) && ClipSense.Color("rgb(1, 2, 3)") == Color.FromRgb(1, 2, 3) && ClipSense.Color("rgb(300,0,0)") is null && ClipSense.Kind("#hola") == ClipKind.Text, "Colours are recognised");
        assert(ClipSense.Plain("Año CAFÉ") == "ano cafe", "Search ignores accents and capitals");

        DataObject With(string format, object value) { var data = new DataObject(); data.SetText("secreto"); data.SetData(format, value); return data; }
        assert(ClipService.MayKeep(new DataObject(DataFormats.UnicodeText, "hola")), "Ordinary copies are kept");
        assert(!ClipService.MayKeep(With("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]))), "Excluded copies are never kept");
        assert(!ClipService.MayKeep(With("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]))), "Copies barred from history are never kept");
        assert(ClipService.MayKeep(With("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(1)))), "Copies allowed in history are kept");
        assert(!ClipService.MayKeep(With("CanIncludeInClipboardHistory", "?")), "An unreadable mark counts as a no");
        assert(ClipService.IsExcluded("KeePass", "Bitwarden; keepass.exe") && !ClipService.IsExcluded("KeePassXC", "KeePass") && !ClipService.IsExcluded("", "KeePass"), "Excluded apps match by name");

        var folder = Path.Combine(Path.GetTempPath(), "winisland-clips-" + Guid.NewGuid().ToString("N"));
        try
        {
            var limits = new ClipLimits(TimeSpan.FromHours(24), 5, 1000); var now = DateTimeOffset.Now;
            ClipItem Text(string text, double hoursAgo = 0) => new() { Kind = ClipKind.Text, Text = text, Date = now.AddHours(-hoursAgo), AppName = "Code" };
            using (var store = new ClipStore(folder, () => limits))
            {
                store.Add(Text("primero")); store.Add(Text("contraseña larga")); store.Add(Text("primero"));
                assert(store.Items.Count == 2 && store.Items[0].Text == "primero", "Copying again moves it to the top");
                assert(store.Find("CONTRASENA", ClipFilter.All).Count == 1 && store.Find("code larga", ClipFilter.Text).Count == 1 && store.Find("larga", ClipFilter.Links).Count == 0, "Search by words, app and kind");
                store.TogglePin(store.Items[1]); for (var i = 0; i < 9; i++) store.Add(Text("n" + i));
                assert(store.Items.Count(item => !item.Pinned) == 5 && store.Items.Any(item => item.Pinned), "The count limit spares pinned copies");
                assert(store.Find("", ClipFilter.All)[0].Pinned, "Pinned copies come first");
                var gone = store.Items[1]; store.Delete(gone);
                assert(store.Items.All(item => item.Id != gone.Id) && store.UndoDelete()?.Id == gone.Id && store.Items[1].Id == gone.Id, "Undo puts a deleted copy back in its place");
                ClipItem Picture(byte seed, int size) { var id = Guid.NewGuid(); var bytes = new byte[size]; bytes[0] = seed; return new ClipItem { Id = id, Kind = ClipKind.Image, Width = 1, Height = 1, Bytes = size, ImageFile = store.WriteImage(id, bytes), Date = now }; }
                var first = store.Add(Picture(1, 600)); store.Add(Picture(1, 600));
                assert(store.Items.Count(item => item.Kind == ClipKind.Image) == 1 && Directory.GetFiles(folder, "*.img").Length == 1, "The same picture twice is kept once");
                store.Add(Picture(2, 600));
                assert(store.Items.Count(item => item.Kind == ClipKind.Image) == 1 && !File.Exists(Path.Combine(folder, first.ImageFile!)), "Old pictures leave the disk when they no longer fit");
                assert(store.ReadImage(store.Items[0]) is { Length: 600 } back && back[0] == 2, "A picture survives encryption");
                store.Flush();
                assert(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "history.dat"))).Contains("primero"), "The history is not readable on disk");
            }
            using (var again = new ClipStore(folder, () => limits))
            {
                assert(again.Items.Count == 6 && again.Items.Any(item => item.Pinned && item.Text == "contraseña larga"), "The history survives a restart");
                again.Trim(now.AddHours(25));
                assert(again.Items.Count == 1 && again.Items[0].Pinned && Directory.GetFiles(folder, "*.img").Length == 0, "Everything but the pinned copies expires");
            }
            File.WriteAllText(Path.Combine(folder, "history.dat"), "roto");
            using var broken = new ClipStore(folder, () => limits);
            assert(broken.Items.Count == 0 && File.Exists(Path.Combine(folder, "history.dat.unreadable")), "A damaged history does not stop the island");
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    private static void Shots(Action<bool, string> assert)
    {
        var root = Path.Combine(Path.GetTempPath(), "winisland-shots-" + Guid.NewGuid().ToString("N")); var previous = Environment.GetEnvironmentVariable("WINISLAND_DATA_DIR");
        Environment.SetEnvironmentVariable("WINISLAND_DATA_DIR", root);
        try
        {
            var settings = new Services.SettingsStore(); var folder = Path.Combine(root, "capturas"); var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            using var clips = new ClipStore(Path.Combine(root, "clips"), () => new ClipLimits(TimeSpan.FromHours(1), 50, 1 << 24));
            using var keeper = new ShotKeeper(folder, ui, settings, clips, null);
            byte[] png; using (var stream = new MemoryStream())
            {
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgr32, null, new byte[40 * 20 * 4], 160))); encoder.Save(stream); png = stream.ToArray();
            }
            ClipItem Copy(string app) { var id = Guid.NewGuid(); return clips.Add(new ClipItem { Id = id, Kind = ClipKind.Image, Width = 40, Height = 20, Bytes = png.Length + clips.Items.Count, ImageFile = clips.WriteImage(id, png), AppName = app }); }
            keeper.OnCopied(Copy("chrome"));
            assert(keeper.Shots.Count == 0, "A picture copied from an app is not a screenshot");
            var copy = Copy("SnippingTool"); keeper.OnCopied(copy);
            assert(keeper.Shots.Count == 1 && File.Exists(keeper.Shots[0].Path), "A screenshot is held as a file");
            var shot = keeper.Shots[0]; var data = keeper.Pack(shot);
            assert(data is not null && data.GetDataPresent(DataFormats.FileDrop) && data.GetDataPresent(DataFormats.Bitmap), "A screenshot drags as a file and as a picture");
            var now = DateTimeOffset.Now; keeper.Deliver(shot, now);
            assert(keeper.Shots.Count == 0 && clips.Items.All(item => item.Id != copy.Id) && File.Exists(shot.Path), "Once dropped it leaves the island, and the file waits for slow apps");
            keeper.Clean(now + ShotKeeper.Grace + TimeSpan.FromSeconds(1));
            assert(!File.Exists(shot.Path), "The local copy goes away after the wait");
            keeper.OnCopied(Copy("SnippingTool")); keeper.Clean(DateTimeOffset.Now.AddHours(25));
            assert(keeper.Shots.Count == 0 && Directory.GetFiles(folder, "*.png").Length == 0, "Forgotten screenshots do not pile up");
        }
        finally { Environment.SetEnvironmentVariable("WINISLAND_DATA_DIR", previous); try { Directory.Delete(root, true); } catch (IOException) { } }
        var names = new byte[76 + 520]; System.Text.Encoding.Unicode.GetBytes("..\\..\\mal:o.png").CopyTo(names, 76);
        assert(ShelfCard.VirtualName(names) == "mal_o.png" && ShelfCard.VirtualName(new byte[10]) is null, "A dropped file cannot choose its folder");
    }

    private static void Claude(Action<bool, string> assert)
    {
        static System.Text.Json.JsonElement Json(string text) => System.Text.Json.JsonDocument.Parse(text).RootElement;
        var (hours, week) = ClaudeService.ParseLimits(Json("""{"rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":2000000000}}}"""));
        assert(hours is { Used: 23.5 } && week is null && Math.Abs(hours.Left(DateTimeOffset.FromUnixTimeSeconds(1999999999)) - 0.765) < 1e-9 && hours.Left(hours.Resets) == 1, "Usage left, whole again after it resets");
        assert(ClaudeService.ParseLimits(Json("{}")) == (null, null) && ClaudeService.ParseLimits(Json("""{"rate_limits":null}""")) == (null, null), "Usage may be missing");
        assert(ClaudeService.ParseSession(Json("""{"pid":5,"sessionId":"a","cwd":"C:\\x\\web","status":"busy"}""")) is { Working: true, Name: "web" } && ClaudeService.ParseSession(Json("[]")) is null, "Sessions are read, with the folder as a name");
        assert(ClaudeService.ParseAsk("k", Json("""{"tool_name":"Bash","tool_input":{"command":"npm test","description":"d"}}"""), false)?.Detail == "npm test", "A question shows the exact command");
        assert(ClaudeService.ParseAsk("k", Json("""{"tool_name":"mcp__x","tool_input":{"a":"ñ"}}"""), false)?.Detail == """{"a":"ñ"}""" && ClaudeService.ParseAsk("k", Json("""{"tool_name":"AskUserQuestion"}"""), false) is null, "An unknown tool shows all it was given");
        var original = """{"model":"opus","statusLine":{"type":"command","command":"mia.sh","padding":2},"hooks":{"Stop":[{"hooks":[{"type":"command","command":"otro.sh"}]}]}}""";
        var root = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject(); var old = ClaudeService.Hook(root, what => "bash \"C:/d/isla.sh\" " + what);
        assert(old == "mia.sh" && root["hooks"]!["Stop"]!.AsArray().Count == 2 && root["hooks"]!["PermissionRequest"] is not null && (string?)root["model"] == "opus", "Connecting adds to the settings without replacing");
        ClaudeService.Unhook(root, old);
        assert(root.ToJsonString() == original, "Disconnecting leaves the settings exactly as they were");
        var step = ClaudeService.Read(Json("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"C:\\a\\b.cs"}}]}}"""));
        assert(step is { Text: "Leyendo b.cs", Final: false } && ClaudeService.Read(Json("""{"type":"result","result":"ok","is_error":true}""")) is { Final: true, Failed: true }, "Progress is told in words");
        assert(ClaudeCard.Plain("## Hola\n**dos** `tres`") == "Hola\ndos tres", "Answers lose their marks");
    }

    private static void Calendar(Action<bool, string> assert)
    {
        string Event(string body) => "BEGIN:VEVENT\r\n" + body.Replace("|", "\r\n") + "\r\nEND:VEVENT\r\n";
        // Wednesday 2026-03-25, days before Spain moves its clocks on the 29th.
        var now = new DateTime(2026, 3, 25, 9, 0, 0); var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        DateTime Local(int day, int hour, int month = 3) => TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, month, day, hour, 0, 0), madrid).ToLocalTime();
        var text = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:x\r\n" +
            Event("UID:semanal|DTSTART;TZID=Europe/Madrid:20250106T100000|DTEND;TZID=Europe/Madrid:20250106T110000|RRULE:FREQ=WEEKLY;BYDAY=WE,MO|EXDATE;TZID=Europe/Madrid:20260330T100000|SUMMARY:Clase|X-GOOGLE-CONFERENCE:https://meet.google.com/aaa-bbbb-ccc") +
            Event("UID:semanal|RECURRENCE-ID;TZID=Europe/Madrid:20260401T100000|DTSTART;TZID=Europe/Madrid:20260401T120000|DTEND;TZID=Europe/Madrid:20260401T130000|SUMMARY:Clase movida") +
            Event("UID:dia|DTSTART;VALUE=DATE:20260326|DTEND;VALUE=DATE:20260327|SUMMARY:Fiesta") +
            Event("UID:no|DTSTART:20260326T100000Z|DTEND:20260326T110000Z|SUMMARY:Rechazada|ATTENDEE;PARTSTAT=DECLINED:mailto:yo@ejemplo.es") +
            Event("UID:cancel|STATUS:CANCELLED|DTSTART:20260326T100000Z|DTEND:20260326T110000Z|SUMMARY:Anulada") +
            Event("UID:viejo|DTSTART:20200326T100000Z|DTEND:20200326T110000Z|SUMMARY:Vieja") + "END:VCALENDAR\r\n";
        var read = CalendarFeed.Read(text, now, 0, "yo@ejemplo.es");
        assert(string.Join(", ", read.Select(m => m.Title)) == "Clase, Fiesta, Clase movida", "Repeats, exceptions, moved, declined and cancelled events are worked out: " + string.Join(", ", read.Select(m => m.Title + " " + m.Start)));
        assert(read[0].Start == Local(25, 10) && read[2].Start == Local(1, 12, 4), "Times survive the clock change");
        assert(read[0].Join?.Host == "meet.google.com" && read[1].AllDay && read[1].Start == new DateTime(2026, 3, 26), "The call link and whole days are read");
        assert(CalendarFeed.JoinLink(new[] { "https://evil.example/meet.google.com https://us02web.zoom.us/j/1?pwd=x." })?.AbsoluteUri == "https://us02web.zoom.us/j/1?pwd=x", "Only known call services get a button");
        assert(CalendarFeed.Check("http://x.es/a.ics").Address is null && CalendarFeed.Check("https://calendar.google.com/calendar/u/0?cid=1").Address is null && CalendarFeed.Check("webcal://x.es/a.ics").Address?.Scheme == "https", "Only safe calendar addresses are accepted");
        assert(CalendarFeed.IsSecret("https://calendar.google.com/calendar/ical/yo%40x.es/private-0a1b2c/basic.ics") && !CalendarFeed.IsSecret("https://calendar.google.com/calendar/u/0/r"), "The secret address stays out of the clipboard history");
        assert(TodayCard.MinutesAway(now.AddMinutes(9.2), now) == 10 && TodayCard.MinutesAway(now.AddMinutes(31), now) is null && TodayCard.MinutesAway(now.AddMinutes(-1), now) == 0, "The countdown covers the last half hour");
        var timer = new FocusTimer(); timer.Start(TimeSpan.FromMinutes(10)); timer.Extend(TimeSpan.FromMinutes(5));
        assert(timer.Duration.TotalMinutes == 15 && timer.Remaining.TotalMinutes is > 14.9 and <= 15 && FocusCard.Clock(TimeSpan.FromSeconds(3725)) == "1:02:05", "Five more minutes keep the session going"); timer.Dispose();
    }

    private static void Notes(Action<bool, string> assert)
    {
        var folder = Path.Combine(Path.GetTempPath(), "isla-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new NoteStore(folder); store.Save(new NoteBook { Notes = new() { "clave del wifi", "dos" }, Open = 7, Width = 5 });
            var again = new NoteStore(folder).Book;
            assert(again.Notes.Count == 2 && again.Notes[0] == "clave del wifi" && again.Open == 1 && again.Width == 260, "Notes come back after a restart, within bounds");
            assert(!File.ReadAllText(Path.Combine(folder, "notas.bin"), System.Text.Encoding.Latin1).Contains("wifi"), "Notes are encrypted on disk");
            File.WriteAllText(Path.Combine(folder, "notas.bin"), "roto"); assert(new NoteStore(folder).Book.Notes.Count == 1 && File.Exists(Path.Combine(folder, "notas.bin.ilegible")), "Unreadable notes are set aside, not lost");
        }
        finally { Directory.Delete(folder, true); }
        assert(DeviceBatteries.AddressOf(@"Bluetooth#Bluetooth00:1a:7d:da:71:13-94:db:56:aa:bb:cc") == "94DB56AABBCC" && DeviceBatteries.AddressOf(@"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0D58\7&2E1C0D9&0&94DB56AABBCC_C00000000") == "94DB56AABBCC", "A device is recognised by its address");
    }

    private static void Recents(Action<bool, string> assert)
    {
        const string trash = @"C:\$Recycle.Bin\S-1-5-21-1\$RABC.txt";
        assert(PutBack.KindOf(new(@"C:\a\x.txt", @"C:\a\y.txt")) == RecentKind.Rename && PutBack.KindOf(new(@"C:\a\x.txt", @"C:\b\x.txt")) == RecentKind.Move && PutBack.KindOf(new(@"C:\a\x.txt", trash)) == RecentKind.Trash, "Tells a rename from a move and from the bin");
        assert(PutBack.IsPersonal(@"D:\fotos\a.jpg") && !PutBack.IsPersonal(@"C:\x\.git\a") && !PutBack.IsPersonal(@"C:\x\a.crdownload") && !PutBack.IsPersonal(@"C:\Users\a\AppData\b.txt") && !PutBack.IsPersonal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "a.txt")), "Leaves out what programs move for themselves");
        var pairs = new MovePairs(); var noon = DateTimeOffset.Now;
        assert(pairs.Add(@"C:\a\x.txt", true, noon) is null && pairs.Add(@"C:\b\y.txt", false, noon) is null && pairs.Add(@"C:\b\x.txt", false, noon.AddSeconds(1)) == new FileMove(@"C:\a\x.txt", @"C:\b\x.txt"), "Joins the two halves of a move");
        assert(pairs.Add(@"C:\c\z.txt", false, noon) is null && pairs.Add(@"C:\a\z.txt", true, noon) is null && pairs.Add(@"D:\w.txt", false, noon) is null && pairs.Add(@"C:\a\w.txt", true, noon) == new FileMove(@"C:\a\w.txt", @"D:\w.txt"), "A copy is not a move, except between drives");
        assert(pairs.Add(@"C:\a\t.txt", true, noon) is null && pairs.Add(@"C:\b\t.txt", false, noon.AddSeconds(5)) is null, "Halves too far apart are not a move");
        var note = BitConverter.GetBytes(2L).Concat(new byte[16]).Concat(BitConverter.GetBytes(9)).Concat(System.Text.Encoding.Unicode.GetBytes("C:\\ñ.txt\0")).ToArray();
        assert(RecentActions.Origin(note) == @"C:\ñ.txt" && RecentActions.Origin(note[..20]) is null, "Reads where a binned file came from");
        using (var pins = new PinnedWindows()) assert(pins.Toggle(IntPtr.Zero).Result == PinResult.NotAWindow && PinnedWindows.IsShell("Progman") && !PinnedWindows.IsShell("Notepad"), "The desktop is not a window to pin");
        assert(RecentActions.IsApp(@"C:\Program Files\App\app.exe") && !RecentActions.IsApp(@"C:\Windows\explorer.exe") && !RecentActions.IsApp(@"C:\x\AppSetup-1.2.exe"), "Only apps count as closed");
        var root = Path.Combine(Path.GetTempPath(), "winisland-recientes-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Path.Combine(root, "b"));
        try
        {
            string old = Path.Combine(root, "a.txt"), now = Path.Combine(root, "b", "a.txt"); File.WriteAllText(now, "1"); File.WriteAllText(old, "2");
            assert(PutBack.Run(new(old, now)).Why is not null && File.ReadAllText(old) == "2" && File.Exists(now), "Never replaces what is already there");
            File.Delete(old); assert(PutBack.Run(new(old, now)).Why is null && File.ReadAllText(old) == "1" && !File.Exists(now), "Puts a file back");
            assert(PutBack.Run(new(now, Path.Combine(root, "nada"))) is { Gone: true }, "Knows when it is gone");
            var store = new RecentStore(root); using var recent = new RecentActions(System.Windows.Threading.Dispatcher.CurrentDispatcher, store, () => true, () => TimeSpan.FromDays(1)); var at = DateTimeOffset.Now;
            recent.Moved(new(@"C:\u\1.txt", trash), at); recent.Moved(new(@"C:\u\2.txt", trash.Replace("ABC", "DEF")), at.AddSeconds(0.4)); recent.Moved(new(@"C:\u\2.txt", trash.Replace("ABC", "DEF")), at.AddSeconds(0.5));
            assert(recent.Actions.Count == 1 && recent.Actions[0].Moves.Count == 2, "Things binned together come back together");
            recent.Quit(@"C:\x\uno.exe", "", "Uno"); recent.Quit(@"C:\x\uno.exe", "", "Uno"); assert(recent.Actions.Count == 2 && new RecentStore(root).Actions.Count == 2, "An app closed twice is listed once, and survives a restart");
            assert(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root, "recientes.bin"))).Contains("Uno"), "The list is not readable on disk");
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static void Desktops(Action<bool, string> assert)
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(); var list = DesktopWatcher.Parse(a.ToByteArray().Concat(b.ToByteArray()).Concat(c.ToByteArray()).ToArray(), b.ToByteArray(), id => (id == c ? "Trabajo" : "", ""));
        assert(list.Length == 3 && list[1].Current && list[0].Name == "Escritorio 1" && list[2].Name == "Trabajo", "Reads the desktops in order");
        assert(DesktopWatcher.Steps(list, c) == 1 && DesktopWatcher.Steps(list, a) == -1 && DesktopWatcher.Steps(list, Guid.NewGuid()) == 0, "Knows which way each desktop is");
        assert(DesktopWatcher.Parse(new byte[7], null, _ => ("", "")).Length == 0, "Nothing to show if Windows changes it");
    }

    private static void Pets(Action<bool, string> assert)
    {
        foreach (var kind in Enum.GetValues<PetKind>())
        {
            var actor = new PetActor(kind, new Random(7)) { Width = 180 }; double moved = 0, low = 999, high = -999, paused = 0; var visual = new DrawingVisual();
            for (var i = 0; i < 60 * 180; i++)
            {
                var x = actor.X; if (!actor.Advance(1.0 / 60)) paused++; moved += Math.Abs(actor.X - x); low = Math.Min(low, actor.X); high = Math.Max(high, actor.X);
                if (i % 97 == 0) using (var context = visual.RenderOpen()) PetArt.Draw(kind, actor.Pose, context);
            }
            assert(moved > 200 && low >= 16 && high <= 164 && paused > 1500, $"{kind} walks, stays inside and rests ({moved:0}, {low:0} a {high:0}, {paused / 108:0} % quieta)");
            actor.Visit(); var opened = false; for (var i = 0; i < 60 * 90 && !actor.Finished; i++) { actor.Advance(1.0 / 60); opened |= actor.FloorDown; }
            assert(actor.Finished && opened && !actor.FloorDown, $"{kind} crosses and leaves");
        }
    }

    private static void Shortcuts(Action<bool, string> assert)
    {
        assert(Shortcut.Parse("Win+Alt+V") is { } v && v.Native == 9 && v.VirtualKey == 0x56 && v.ToString() == "Win+Alt+V", "A shortcut reads and writes the same");
        assert(Shortcut.Parse("Ctrl+1")?.ToString() == "Ctrl+1" && Shortcut.Parse("Win+") is null && Shortcut.Parse("") is null, "Digits work and nonsense does not");
        assert(Shortcut.Parse("Ctrl+Alt+E")!.Value.Problem is not null && Shortcut.Parse("Win+Alt+E")!.Value.Problem is null && Shortcut.Parse("A")!.Value.Problem is not null, "AltGr combinations are refused");
    }

    private static void Hover(Action<bool, string> assert)
    {
        var passing = new HoverIntent(); var opened = false;
        for (var i = 0; i < 40; i++) opened |= passing.Wants(400 + i * 6, 20, 380, 700, 0, false, i * 0.03);
        assert(!opened, "Crossing the island does not open it");
        var resting = new HoverIntent();
        assert(!resting.Wants(500, 20, 380, 700, 0, false, 0) && !resting.Wants(500, 21, 380, 700, 0, false, 0.2) && resting.Wants(500, 21, 380, 700, 0, false, 0.27), "Resting on the island opens it");
        var thrown = new HoverIntent();
        thrown.Wants(500, 0, 380, 700, 0, false, 0);
        assert(thrown.Wants(515, 0, 380, 700, 0, false, 0.11), "Throwing the pointer at the top edge opens it sooner");
    }

    private static void Colours(Action<bool, string> assert)
    {
        assert(ArtworkColor.Lift(0.3, 0.3, 0.31) == Color.FromRgb(235, 235, 235), "Grey artwork gives a white accent");
        var red = ArtworkColor.Lift(0.4, 0.02, 0.02);
        assert(red.R == 209 && red.G < 60 && red.G == red.B, "Dark artwork gives a bright accent of the same hue");
        assert(IslandSurface.Glass(Colors.White, 1, 255).R == 0 && IslandSurface.Glass(Colors.White, 0.66, 255).R is > 130 and < 140, "Glass darkens what is behind it");
        var field = new Color[IslandSurface.Columns * IslandSurface.Rows];
        for (var i = 0; i < field.Length; i++) field[i] = i < IslandSurface.Columns ? Colors.White : Colors.Black;
        var soft = BackdropSampler.Soften(field);
        assert(soft[3].R == 255 && soft[IslandSurface.Columns + 3].R == 0, "Glass colours blend along a row only");
    }
}
