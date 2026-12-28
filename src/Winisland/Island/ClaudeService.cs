using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

internal sealed record ClaudeSession(int Pid, string Id, string Name, string Folder, string Status, DateTimeOffset Since)
{
    public bool Working => Status == "busy";
}

/// <summary>How much of an allowance is used, and when it starts again.</summary>
internal sealed record ClaudeLimit(double Used, DateTimeOffset Resets)
{
    public double Left(DateTimeOffset now) => now >= Resets ? 1 : Math.Clamp(1 - Used / 100, 0, 1);
}

/// <summary>Claude wants to do something and waits for a yes or a no.</summary>
internal sealed record ClaudeAsk(string Key, string SessionId, string Tool, string Detail, bool Ours);

/// <summary>Something asked of Claude from the island.</summary>
internal sealed class ClaudeTask
{
    public string Prompt { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Doing { get; set; } = "Empezando";
    public string? Answer { get; set; }
    public bool Failed { get; set; }
    public bool Running { get; set; } = true;
    public Process? Process { get; set; }
}

/// <summary>
/// Follows Claude Code on this PC through the files it and our small hook script
/// leave: nothing here reads its credentials or talks to the network.
/// </summary>
internal sealed class ClaudeService : IDisposable
{
    public const string Script = "isla.sh";
    private readonly Dispatcher _ui;
    private readonly string _claude, _folder;
    private readonly FileSystemWatcher? _sessionsWatch;
    private readonly FileSystemWatcher _inbox;
    private readonly DispatcherTimer _settle, _asks;
    private readonly Dictionary<string, DateTimeOffset> _workingSince = new();
    private readonly Dictionary<string, string> _lastWords = new();
    private readonly List<ClaudeAsk> _asked = new();
    private string? _resume;

    public IReadOnlyList<ClaudeSession> Sessions { get; private set; } = Array.Empty<ClaudeSession>();
    public ClaudeLimit? FiveHours { get; private set; }
    public ClaudeLimit? Week { get; private set; }
    public DateTimeOffset LimitsAt { get; private set; }
    public ClaudeAsk? Ask => _asked.FirstOrDefault();
    public ClaudeTask? Task { get; private set; }
    public bool Installed => Executable() is not null || Directory.Exists(_claude);
    /// Whether questions from a terminal may be answered here.
    public Func<bool> HoldAsks { get; set; } = () => true;
    public event Action? Changed;
    public event Action<ClaudeAsk>? Asked;
    /// A session that was working for a while has stopped, with its last words if known.
    public event Action<ClaudeSession, string>? Finished;
    public event Action<ClaudeTask>? TaskEnded;

    public ClaudeService(Dispatcher ui)
    {
        _ui = ui;
        _claude = ConfigFolder; _folder = OwnFolder;
        Directory.CreateDirectory(_folder);
        foreach (var pattern in new[] { "ask-*", "answer-*", "alive-*", "seen-*", "ev-*" }) foreach (var old in Directory.EnumerateFiles(_folder, pattern)) TryDelete(old);
        WriteScript();
        File.WriteAllText(Path.Combine(_folder, "on"), "");

        _settle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _settle.Tick += (_, _) => { _settle.Stop(); ReadSessions(); };
        _asks = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; _asks.Tick += (_, _) => CheckAsks();
        var sessions = Path.Combine(_claude, "sessions");
        if (Directory.Exists(sessions))
        {
            _sessionsWatch = new FileSystemWatcher(sessions, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler poke = (_, _) => _ui.BeginInvoke(() => { if (!_settle.IsEnabled) _settle.Start(); });
            _sessionsWatch.Changed += poke; _sessionsWatch.Created += poke; _sessionsWatch.Deleted += poke; _sessionsWatch.Renamed += (_, _) => poke(this, null!);
            _sessionsWatch.EnableRaisingEvents = true;
        }
        _inbox = new FileSystemWatcher(_folder, "*.json") { NotifyFilter = NotifyFilters.FileName };
        _inbox.Renamed += (_, args) => _ui.BeginInvoke(() => OnMail(args.FullPath)); _inbox.EnableRaisingEvents = true;
        ReadSessions(); ReadLimits();
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    // Sessions

    private void ReadSessions()
    {
        var folder = Path.Combine(_claude, "sessions"); var found = new List<ClaudeSession>(); var now = DateTimeOffset.Now;
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var json = JsonDocument.Parse(stream);
                    if (ParseSession(json.RootElement) is { } session && IsRunning(session.Pid) && session.Pid != Task?.Process?.Id) found.Add(session);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        found = found.OrderByDescending(session => session.Working).ThenByDescending(session => session.Since).ToList();
        foreach (var session in found)
        {
            if (session.Working) { _workingSince.TryAdd(session.Id, now); continue; }
            if (_workingSince.Remove(session.Id, out var since) && now - since > TimeSpan.FromSeconds(10)) _ = Tell(session);
        }
        if (found.SequenceEqual(Sessions)) return;
        Sessions = found; Changed?.Invoke();
    }

    private async Task Tell(ClaudeSession session)
    {
        await System.Threading.Tasks.Task.Delay(700); // its last words arrive separately
        _lastWords.Remove(session.Id, out var words); Finished?.Invoke(session, words ?? "");
    }

    internal static ClaudeSession? ParseSession(JsonElement json)
    {
        string Text(string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var id)) return null;
        var folder = Text("cwd"); var name = Text("name"); if (name.Length == 0) name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        var since = json.TryGetProperty("statusUpdatedAt", out var at) && at.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : default;
        return new ClaudeSession(id, Text("sessionId"), name, folder, Text("status"), since);
    }
    private static bool IsRunning(int pid) { try { using var process = Process.GetProcessById(pid); return !process.HasExited; } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; } }

    // Messages from the hook script

    private void OnMail(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            if (name == "status") { ReadLimits(); return; }
            if (name.StartsWith("ev-"))
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path)); TryDelete(path);
                if (json.RootElement.TryGetProperty("last_assistant_message", out var words) && json.RootElement.TryGetProperty("session_id", out var id)) _lastWords[id.GetString() ?? ""] = words.GetString() ?? "";
                return;
            }
            if (!name.StartsWith("ask-")) return;
            var key = name[4..]; File.WriteAllText(Path.Combine(_folder, "seen-" + key), "");
            using var asked = JsonDocument.Parse(File.ReadAllText(path));
            var ask = ParseAsk(key, asked.RootElement, key.StartsWith("isla"));
            // Questions with their own dialog, and a terminal the person is already looking at, are answered there.
            if (ask is null || !ask.Ours && !HoldAsks() || !ask.Ours && Sessions.FirstOrDefault(session => session.Id == ask.SessionId) is { } session && IsInFront(session)) { Reply(key, ""); return; }
            _asked.Add(ask); _asks.Start(); Changed?.Invoke(); Asked?.Invoke(ask);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log.Error("Read a message from Claude", ex); }
    }

    internal static ClaudeAsk? ParseAsk(string key, JsonElement json, bool ours)
    {
        string Text(JsonElement at, string name) => at.ValueKind == JsonValueKind.Object && at.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        var tool = Text(json, "tool_name"); if (tool is "" or "AskUserQuestion" or "ExitPlanMode") return null;
        json.TryGetProperty("tool_input", out var input);
        var detail = Text(input, "command"); if (detail.Length == 0) detail = Text(input, "file_path"); if (detail.Length == 0) detail = Text(input, "url");
        // Anything else is shown as it is: nobody should approve what they cannot read.
        if (detail.Length == 0) detail = input.ValueKind == JsonValueKind.Undefined ? "" : JsonSerializer.Serialize(input, Relaxed);
        return new ClaudeAsk(key, Text(json, "session_id"), tool, detail, ours);
    }

    internal static string Decision(bool allow) => allow
        ? """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}"""
        : """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"Denegado desde la isla"}}}""";

    public void Answer(ClaudeAsk ask, bool allow) { Reply(ask.Key, Decision(allow)); Drop(ask); }
    private void Reply(string key, string text)
    {
        var path = Path.Combine(_folder, "answer-" + key);
        try { File.WriteAllText(path + ".tmp", text); File.Move(path + ".tmp", path, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Answer Claude", ex); }
    }
    private void Drop(ClaudeAsk ask) { _asked.Remove(ask); if (_asked.Count == 0) _asks.Stop(); Changed?.Invoke(); }

    // Runs only while a question is open: was it answered elsewhere, or has the person gone to the terminal?
    private void CheckAsks()
    {
        foreach (var ask in _asked.ToArray())
        {
            var alive = new FileInfo(Path.Combine(_folder, "alive-" + ask.Key));
            if (!alive.Exists || DateTime.UtcNow - alive.LastWriteTimeUtc > TimeSpan.FromSeconds(4)) { foreach (var part in new[] { "ask-" + ask.Key + ".json", "alive-" + ask.Key, "seen-" + ask.Key }) TryDelete(Path.Combine(_folder, part)); Drop(ask); }
            else if (!ask.Ours && Sessions.FirstOrDefault(session => session.Id == ask.SessionId) is { } session && IsInFront(session)) { Reply(ask.Key, ""); Drop(ask); }
        }
    }

    private void ReadLimits()
    {
        var path = Path.Combine(_folder, "status.json");
        try
        {
            if (!File.Exists(path)) return;
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var (hours, week) = ParseLimits(json.RootElement);
            // Absent until the first answer of a session: keep what was known.
            if (hours is null && week is null) return;
            FiveHours = hours ?? FiveHours; Week = week ?? Week; LimitsAt = File.GetLastWriteTime(path); Changed?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log.Error("Read Claude usage", ex); }
    }
    internal static (ClaudeLimit?, ClaudeLimit?) ParseLimits(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object) return (null, null);
        ClaudeLimit? One(string name) => limits.TryGetProperty(name, out var limit) && limit.ValueKind == JsonValueKind.Object && limit.TryGetProperty("used_percentage", out var used) && used.TryGetDouble(out var percent)
            && limit.TryGetProperty("resets_at", out var resets) && resets.TryGetInt64(out var at) ? new ClaudeLimit(percent, DateTimeOffset.FromUnixTimeSeconds(at)) : null;
        return (One("five_hour"), One("seven_day"));
    }

    // The script Claude Code runs. It only moves text between files in our folder.

    private void WriteScript() => File.WriteAllText(Path.Combine(_folder, Script), """
        # Puente entre Claude Code y la isla. Lo escribe la isla: no hace falta tocarlo.
        cd "${0%/*}" || exit 0
        id="$2$$-$RANDOM"
        case "$1" in
          status)
            input=$(cat); printf '%s' "$input" > "status-$id.tmp" && mv -f "status-$id.tmp" status.json
            # La linea de estado que ya tuvieras sigue funcionando.
            [ -s statusline-original.sh ] && printf '%s' "$input" | bash statusline-original.sh ;;
          event)
            [ -e on ] || exit 0
            cat > "ev-$id.tmp" && mv -f "ev-$id.tmp" "ev-$id.json" ;;
          ask)
            [ -e on ] || exit 0
            cat > "ask-$id.tmp"; : > "alive-$id"; mv -f "ask-$id.tmp" "ask-$id.json"
            for ((i = 0; i < ${3:-120}; i++)); do
              : > "alive-$id"
              if [ -e "answer-$id" ]; then cat "answer-$id"; break; fi
              if [ $i -eq 8 ] && [ ! -e "seen-$id" ]; then break; fi
              sleep 0.35
            done
            rm -f "ask-$id.json" "answer-$id" "alive-$id" "seen-$id" ;;
        esac
        exit 0

        """.Replace("\r\n", "\n"), new UTF8Encoding(false));
    private string Command(string arguments) => $"bash \"{Path.Combine(_folder, Script).Replace('\\', '/')}\" {arguments}";

    // Connecting: a few lines in Claude Code's own settings

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };
    private static readonly JsonSerializerOptions Pretty = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    private static string ConfigFolder => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    private static string OwnFolder => Path.Combine(SettingsStore.DirectoryPath, "claude");
    private static string SettingsPath => Path.Combine(ConfigFolder, "settings.json");
    public static bool Connected { get { try { return File.Exists(SettingsPath) && File.ReadAllText(SettingsPath).Contains("/" + Script); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } } }

    public void Connect()
    {
        var root = ReadSettings(); if (File.Exists(SettingsPath)) File.Copy(SettingsPath, SettingsPath + ".antes-de-la-isla", true);
        Unhook(root, null); var old = Hook(root, Command);
        var keep = Path.Combine(_folder, "statusline-original.sh");
        if (old is not null) File.WriteAllText(keep, old, new UTF8Encoding(false)); else TryDelete(keep);
        WriteSettings(root); Changed?.Invoke();
    }
    public void Disconnect() { Unplug(); Changed?.Invoke(); }
    /// Leaves Claude Code as it was. Does nothing when it was never connected.
    public static void Unplug()
    {
        if (!Connected) return;
        var root = ReadSettings(); var keep = Path.Combine(OwnFolder, "statusline-original.sh");
        Unhook(root, File.Exists(keep) ? File.ReadAllText(keep) : null); WriteSettings(root); TryDelete(keep);
    }
    private static JsonObject ReadSettings() => File.Exists(SettingsPath) ? JsonNode.Parse(File.ReadAllText(SettingsPath), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject() : new JsonObject();
    private static void WriteSettings(JsonObject root) { Directory.CreateDirectory(ConfigFolder); File.WriteAllText(SettingsPath + ".isla.tmp", root.ToJsonString(Pretty) + "\n", new UTF8Encoding(false)); File.Move(SettingsPath + ".isla.tmp", SettingsPath, true); }

    /// Adds our lines. Returns the status line command that was there, so it can go on working behind ours.
    internal static string? Hook(JsonObject root, Func<string, string> command)
    {
        string? old = null;
        if (root["statusLine"] is JsonObject line) { old = (string?)line["command"]; line["command"] = command("status"); }
        else root["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = command("status") };
        if (root["hooks"] is not JsonObject hooks) root["hooks"] = hooks = new JsonObject();
        void Add(string name, JsonObject hook) { if (hooks[name] is not JsonArray list) hooks[name] = list = new JsonArray(); list.Add(new JsonObject { ["hooks"] = new JsonArray(hook) }); }
        Add("Stop", new JsonObject { ["type"] = "command", ["command"] = command("event x"), ["async"] = true });
        Add("PermissionRequest", new JsonObject { ["type"] = "command", ["command"] = command("ask x 120"), ["timeout"] = 75 });
        return old;
    }

    /// Takes out our lines and nothing else.
    internal static void Unhook(JsonObject root, string? statusLine)
    {
        static bool Ours(JsonNode? node) => node is JsonObject hook && ((string?)hook["command"])?.Contains("/" + Script) == true;
        if (Ours(root["statusLine"])) { if (statusLine is null) root.Remove("statusLine"); else root["statusLine"]!["command"] = statusLine; }
        if (root["hooks"] is not JsonObject hooks) return;
        foreach (var (name, value) in hooks.ToArray())
        {
            if (value is not JsonArray groups) continue;
            foreach (var group in groups.ToArray())
            {
                if (group is not JsonObject || group["hooks"] is not JsonArray list) continue;
                var before = list.Count; foreach (var hook in list.ToArray()) if (Ours(hook)) list.Remove(hook);
                if (list.Count == 0 && before > 0) groups.Remove(group);
            }
            if (groups.Count == 0) hooks.Remove(name);
        }
        if (hooks.Count == 0) root.Remove("hooks");
    }

    // Asking something from the island

    public static string? Executable()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Path.Combine(home, ".local", "bin", "claude.exe") }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(folder => { try { return Path.Combine(folder.Trim('"'), "claude.exe"); } catch (ArgumentException) { return ""; } })).FirstOrDefault(File.Exists);
    }

    public void Send(string prompt, string folder)
    {
        if (Task is { Running: true } || Executable() is not { } program) return;
        if (Task?.Folder != folder) _resume = null; // a conversation belongs to its folder
        var task = Task = new ClaudeTask { Prompt = prompt, Folder = folder };
        // Its own hook, given on the command line: works whether or not the island is connected.
        var hooks = new JsonObject { ["hooks"] = new JsonObject { ["PermissionRequest"] = new JsonArray(new JsonObject { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = Command("ask isla 1700"), ["timeout"] = 660 }) }) } };
        var settings = Path.Combine(_folder, "encargo.cfg"); File.WriteAllText(settings, hooks.ToJsonString(Relaxed), new UTF8Encoding(false));
        var start = new ProcessStartInfo(program) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false) };
        foreach (var argument in new[] { "-p", "--output-format", "stream-json", "--verbose", "--settings", settings }) start.ArgumentList.Add(argument);
        if (_resume is { } conversation) { start.ArgumentList.Add("--resume"); start.ArgumentList.Add(conversation); }
        // Started from a terminal inside Claude Code, the island would pass its session on.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) && name != "CLAUDE_CONFIG_DIR").ToArray()) start.Environment.Remove(name);
        Changed?.Invoke();
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var errors = "";
            try
            {
                using var process = Process.Start(start)!; task.Process = process;
                await process.StandardInput.WriteAsync(prompt); process.StandardInput.Close();
                var reading = process.StandardError.ReadToEndAsync();
                while (await process.StandardOutput.ReadLineAsync() is { } line) { var text = line; _ = _ui.BeginInvoke(() => OnLine(task, text)); }
                await process.WaitForExitAsync(); errors = await reading;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { errors = ex.Message; }
            _ = _ui.BeginInvoke(() =>
            {
                task.Running = false; task.Process = null;
                if (task.Answer is null) { task.Failed = true; task.Answer = task.Doing == "Detenido" ? "Detenido." : errors.Trim() is { Length: > 0 } text ? text : "Claude terminó sin responder."; }
                Changed?.Invoke(); if (Task == task) TaskEnded?.Invoke(task);
            });
        });
    }

    private void OnLine(ClaudeTask task, string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line); var root = json.RootElement;
            if (root.TryGetProperty("session_id", out var id) && Task == task) _resume = id.GetString();
            if (Read(root) is not { } step) return;
            if (step.Final) { task.Answer = step.Text; task.Failed = step.Failed; } else if (task.Running) task.Doing = step.Text;
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
    }

    /// One line of stream-json, in words.
    internal static (string Text, bool Final, bool Failed)? Read(JsonElement json)
    {
        string Text(JsonElement at, string name) => at.ValueKind == JsonValueKind.Object && at.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        var type = Text(json, "type");
        if (type == "result") return (Text(json, "result"), true, json.TryGetProperty("is_error", out var bad) && bad.ValueKind == JsonValueKind.True);
        if (type != "assistant" || !json.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return null;
        foreach (var block in content.EnumerateArray().Reverse())
        {
            if (Text(block, "type") == "text" && Text(block, "text").Trim() is { Length: > 0 } words) return (words, false, false);
            if (Text(block, "type") != "tool_use") continue;
            block.TryGetProperty("input", out var input); var file = Path.GetFileName(Text(input, "file_path"));
            return (Text(block, "name") switch
            {
                "Read" => "Leyendo " + file, "Edit" or "Write" or "NotebookEdit" => "Escribiendo " + file, "Glob" or "Grep" => "Buscando en los archivos", "WebSearch" or "WebFetch" => "Buscando en la web",
                "Bash" or "PowerShell" => Text(input, "description") is { Length: > 0 } what ? what : "Ejecutando una orden", "Agent" or "Task" => "Trabajando con un ayudante", var other => "Usando " + other
            }, false, false);
        }
        return null;
    }

    public void Stop()
    {
        if (Task is not { Running: true } task) return;
        task.Doing = "Detenido";
        try { task.Process?.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
    /// Forgets the conversation as well, so the next question starts afresh.
    public void ClearTask() { if (Task is { Running: true }) return; Task = null; _resume = null; Changed?.Invoke(); }

    // Its terminal

    private static IEnumerable<int> Ancestors(int pid)
    {
        var parents = new Dictionary<int, int>(); var snapshot = CreateToolhelp32Snapshot(2, 0); if (snapshot == new IntPtr(-1)) yield break;
        try { var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() }; for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry)) parents[entry.Id] = entry.Parent; }
        finally { CloseHandle(snapshot); }
        for (var i = 0; i < 12 && pid > 4; i++) { yield return pid; if (!parents.TryGetValue(pid, out pid)) yield break; }
    }
    public static bool IsInFront(ClaudeSession session) { GetWindowThreadProcessId(ClipService.GetForegroundWindow(), out var front); return front != 0 && Ancestors(session.Pid).Contains(front); }
    public static void BringToFront(ClaudeSession session)
    {
        foreach (var pid in Ancestors(session.Pid))
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.ProcessName is "explorer" || process.MainWindowHandle == IntPtr.Zero) continue;
                if (IsIconic(process.MainWindowHandle)) ShowWindow(process.MainWindowHandle, 9); SetForegroundWindow(process.MainWindowHandle); return;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
    }

    public void Dispose()
    {
        Stop(); foreach (var ask in _asked) Reply(ask.Key, ""); TryDelete(Path.Combine(_folder, "on"));
        _sessionsWatch?.Dispose(); _inbox.Dispose(); _settle.Stop(); _asks.Stop();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry { public int Size, Usage, Id; public IntPtr Heap; public int Module, Threads, Parent, Priority, Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File; }
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, int process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
}
