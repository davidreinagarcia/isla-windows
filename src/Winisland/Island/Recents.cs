using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Winisland.Services;
using Path = System.IO.Path;

namespace Winisland.Island;

// What you just did, and a way back. Rules, wording and tiles after Veylit's Recents.swift and
// RecentViews.swift (MIT); how Windows is asked about it is our own.

internal enum RecentKind { Quit, Move, Rename, Trash }
internal sealed record FileMove(string From, string To);
internal sealed record RecentAction(RecentKind Kind, string Name, DateTimeOffset When)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Program { get; init; } = "";
    /// The name Windows knows a Store app by.
    public string AppId { get; init; } = "";
    public List<FileMove> Moves { get; init; } = new();
    public string What => Kind switch { RecentKind.Quit => "Cerrada", RecentKind.Move => "Movido", RecentKind.Rename => "Renombrado", _ => "Borrado" };
    public string Undo => Kind switch { RecentKind.Quit => "Reabrir", RecentKind.Rename => "Nombre de antes", _ => "Devolver" };
}

/// <summary>Only names and places, never what is inside a file. Encrypted for this Windows account.</summary>
internal sealed class RecentStore
{
    private readonly string _file;
    public List<RecentAction> Actions { get; private set; } = new();
    public RecentStore(string folder)
    {
        _file = Path.Combine(folder, "recientes.bin");
        try { if (File.Exists(_file)) Actions = JsonSerializer.Deserialize<List<RecentAction>>(WindowsCredentialProtection.Protect(File.ReadAllBytes(_file), false)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { Log.Error("Read recent actions", ex); }
    }
    public void Save()
    {
        try
        {
            if (Actions.Count == 0) { File.Delete(_file); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!); File.WriteAllBytes(_file + ".tmp", WindowsCredentialProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(Actions), true)); File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { Log.Error("Save recent actions", ex); }
    }
}

internal static class PutBack
{
    public static bool InTrash(string path) => path.Contains(@":\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase);
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static RecentKind KindOf(FileMove move) => InTrash(move.To) ? RecentKind.Trash : Same(Path.GetDirectoryName(move.From) ?? "", Path.GetDirectoryName(move.To) ?? "") ? RecentKind.Rename : RecentKind.Move;

    /// Leaves out hidden folders, half-finished downloads and what programs move for themselves.
    public static bool IsPersonal(string path)
    {
        if (InTrash(path)) return true;
        var name = Path.GetFileName(path); if (name.Length == 0 || name.StartsWith("~$")) return false;
        if (Path.GetExtension(path).ToLowerInvariant() is ".tmp" or ".crdownload" or ".part" or ".partial" or ".download") return false;
        if (path.Split('\\').Any(part => part.StartsWith('.') || Same(part, "node_modules") || Same(part, "AppData") || Same(part, "$Recycle.Bin"))) return false;
        return !new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }
            .Select(Environment.GetFolderPath).Any(root => root.Length > 0 && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// Never replaces anything: if the old place is taken, the file stays where it is. Says why it could not, or nothing.
    public static (string? Why, bool Gone) Run(FileMove move)
    {
        try
        {
            var folder = Directory.Exists(move.To);
            if (!folder && !File.Exists(move.To)) return (InTrash(move.To) ? "Ya no está en la Papelera." : "Se ha movido o borrado después.", true);
            // Changing only capitals looks taken, because it is the same file.
            if (!Same(move.From, move.To) && (File.Exists(move.From) || Directory.Exists(move.From))) return ("Ya hay algo con ese nombre en su sitio.", false);
            if (!Directory.Exists(Path.GetDirectoryName(move.From))) return ("La carpeta de la que salió ya no existe.", false);
            if (folder) Directory.Move(move.To, move.From); else File.Move(move.To, move.From, false);
            // The Recycle Bin keeps a note beside each thing it holds; without its file it would list a ghost.
            var name = Path.GetFileName(move.To);
            if (InTrash(move.To) && name.StartsWith("$R")) try { File.Delete(Path.Combine(Path.GetDirectoryName(move.To)!, "$I" + name[2..])); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Tidy the Recycle Bin", ex); }
            SHChangeNotify(folder ? 0x20000 : 1, 0x5, move.To, move.From);
            return (null, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Put a file back", ex); return ("Windows no lo ha permitido. Puedes moverlo desde el Explorador.", false); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern void SHChangeNotify(int what, uint flags, string first, string second);
}

/// <summary>Explorer says a move in two halves, gone from here and new over there. The name joins them.</summary>
internal sealed class MovePairs
{
    private readonly List<(string Path, bool Gone, DateTimeOffset At)> _waiting = new();
    public FileMove? Add(string path, bool gone, DateTimeOffset now)
    {
        _waiting.RemoveAll(half => now - half.At > TimeSpan.FromSeconds(2));
        // Between drives it is copied first and deleted later; on the same one, never in that order.
        var at = _waiting.FindIndex(half => half.Gone != gone && Same(Path.GetFileName(half.Path), Path.GetFileName(path)) && !Same(half.Path, path) && (half.Gone || !Same(Path.GetPathRoot(half.Path), Path.GetPathRoot(path))));
        if (at < 0) { if (_waiting.Count < 2000) _waiting.Add((path, gone, now)); return null; }
        var other = _waiting[at].Path; _waiting.RemoveAt(at); return gone ? new(path, other) : new(other, path);
    }
    public void Forget(string path) => _waiting.RemoveAll(half => Same(half.Path, path));
    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Remembers apps you close and files you move, rename or bin in Explorer. Windows tells us about
/// both: the shell announces its own file operations, and a process handle signals when it ends.
/// </summary>
internal sealed class RecentActions : IDisposable
{
    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ApplicationFrameHost", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "ShellHost", "TextInputHost", "LockApp", "LogonUI", "consent", "dllhost", "rundll32", "WerFault", "conhost", "OpenConsole",
        "SnippingTool", "ScreenClippingHost", "ScreenSketch", "PickerHost", "CredentialUIBroker", "msiexec", "setup", "uninstall", "GameBar", "taskhostw", "sihost", "SystemSettingsAdminFlows"
    };
    private sealed record Running(int Id, string Program, string AppId, long Since, SafeWaitHandle Handle) { public RegisteredWaitHandle? Wait; }

    private readonly Dispatcher _ui;
    private readonly RecentStore _store;
    private readonly Func<bool> _recording;
    private readonly Func<TimeSpan> _age;
    private readonly HwndSource _window;
    private readonly WinEvent _onFront;
    private readonly DispatcherTimer _tidy = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly Dictionary<int, Running> _apps = new();
    private readonly HashSet<string> _mine = new(StringComparer.OrdinalIgnoreCase);
    private IntPtr _hook;
    private uint _shell;
    private DateTime _leaving = DateTime.MinValue;
    private bool _busy, _disposed;
    public event Action? Changed;
    /// Title and detail of what came back, or did not.
    public event Action<string, string, bool>? Told;
    public IReadOnlyList<RecentAction> Actions => _store.Actions;

    public RecentActions(Dispatcher ui, RecentStore store, Func<bool> recording, Func<TimeSpan> age)
    {
        _ui = ui; _store = store; _recording = recording; _age = age; _onFront = OnFront;
        _window = new HwndSource(new HwndSourceParameters("Deshacer de la isla") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }); _window.AddHook(OnMessage);
        _tidy.Tick += (_, _) => Trim(); SystemEvents.SessionEnding += OnLeaving; Trim();
    }

    public void Watch(bool on)
    {
        if (on == (_hook != IntPtr.Zero) || _disposed) return;
        if (on)
        {
            _hook = SetWinEventHook(3, 3, IntPtr.Zero, _onFront, 0, 0, 0);
            EnumWindows((window, _) => { if (IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero && GetWindowTextLengthW(window) > 0) Track(window); return true; }, IntPtr.Zero);
            if (SHGetSpecialFolderLocation(IntPtr.Zero, 0, out var desktop) == 0)
            {
                // The root of the shell, everything below it, and only what the shell itself does: programs saving their files stay out.
                var entry = new ShellEntry { Item = desktop, Recursive = true }; _shell = SHChangeNotifyRegister(_window.Handle, 0x8002, 0x2001F, 0x0800, 1, ref entry); Marshal.FreeCoTaskMem(desktop);
            }
            if (_shell == 0) Log.Error("Watch Explorer", new InvalidOperationException("SHChangeNotifyRegister"));
            _tidy.Start();
        }
        else
        {
            UnhookWinEvent(_hook); _hook = IntPtr.Zero; if (_shell != 0) { SHChangeNotifyDeregister(_shell); _shell = 0; }
            foreach (var app in _apps.Values) Forget(app); _apps.Clear(); _tidy.Stop();
        }
    }
    private static void Forget(Running app) { app.Wait?.Unregister(null); app.Handle.Dispose(); }
    private void OnLeaving(object sender, SessionEndingEventArgs args) => _leaving = DateTime.UtcNow; // signing out closes everything; that is nothing to undo

    // Apps

    private void OnFront(IntPtr hook, uint what, IntPtr window, int objectId, int child, uint thread, uint time) { if (window != IntPtr.Zero && !_disposed) Track(window); }
    private void Track(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var id); if (id == 0 || id == Environment.ProcessId || _apps.ContainsKey(id)) return;
        var handle = OpenProcess(0x00100000 | 0x1000, false, id); if (handle == IntPtr.Zero) return;
        var program = ProgramOf(handle);
        if (string.Equals(Path.GetFileNameWithoutExtension(program), "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            // A Store app's window belongs to a host; the app is the process of the window inside.
            CloseHandle(handle); var inside = FindWindowExW(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null); if (inside == IntPtr.Zero) return;
            GetWindowThreadProcessId(inside, out id); if (id == 0 || _apps.ContainsKey(id)) return;
            handle = OpenProcess(0x00100000 | 0x1000, false, id); if (handle == IntPtr.Zero) return; program = ProgramOf(handle);
        }
        var appId = new StringBuilder(260); var length = appId.Capacity; if (GetApplicationUserModelId(handle, ref length, appId) != 0) appId.Clear();
        if (!IsApp(program)) { CloseHandle(handle); return; }
        var app = new Running(id, program, appId.ToString(), Environment.TickCount64, new SafeWaitHandle(handle, true)); _apps[id] = app;
        app.Wait = ThreadPool.RegisterWaitForSingleObject(new AutoResetEvent(false) { SafeWaitHandle = app.Handle }, (_, _) => _ui.BeginInvoke(() => Ended(app)), null, -1, true);
        if (Actions.Any(action => IsSame(action, app.Program, app.AppId))) { _store.Actions.RemoveAll(action => IsSame(action, app.Program, app.AppId)); Save(); } // it is open again
    }
    private static bool IsSame(RecentAction action, string program, string appId) => action.Kind == RecentKind.Quit && (appId.Length > 0 ? action.AppId == appId : string.Equals(action.Program, program, StringComparison.OrdinalIgnoreCase));
    internal static bool IsApp(string program)
    {
        if (program.Length == 0) return false;
        var name = Path.GetFileNameWithoutExtension(program); return !Never.Contains(name) && !name.Contains("setup", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
            && !program.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) && !program.Contains(@"\Windows\SystemApps\", StringComparison.OrdinalIgnoreCase);
    }
    private static string ProgramOf(IntPtr process) { var text = new StringBuilder(1024); var length = text.Capacity; return QueryFullProcessImageNameW(process, 0, text, ref length) ? text.ToString() : ""; }

    private async void Ended(Running app)
    {
        if (!_apps.TryGetValue(app.Id, out var now) || now != app) return;
        _apps.Remove(app.Id); Forget(app);
        if (Environment.TickCount64 - app.Since < 3000) return; // a passing window
        await Task.Delay(1500); // an app that restarts itself, or still has another copy, was not closed
        if (_disposed || DateTime.UtcNow - _leaving < TimeSpan.FromSeconds(90) || !_recording() || _apps.Values.Any(other => string.Equals(other.Program, app.Program, StringComparison.OrdinalIgnoreCase))) return;
        Quit(app.Program, app.AppId);
    }
    internal void Quit(string program, string appId, string? name = null)
    {
        _store.Actions.RemoveAll(action => IsSame(action, program, appId));
        Add(new RecentAction(RecentKind.Quit, name ?? NameOf(program), DateTimeOffset.Now) { Program = program, AppId = appId });
    }
    private static string NameOf(string program)
    {
        try { if (FileVersionInfo.GetVersionInfo(program).FileDescription is { } text && text.Trim() is { Length: > 1 and < 60 } name) return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return Path.GetFileNameWithoutExtension(program);
    }

    // Files

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x0800 || _shell == 0) return IntPtr.Zero;
        handled = true; var held = SHChangeNotification_Lock(wParam, (int)(long)lParam, out var items, out var what); if (held == IntPtr.Zero) return IntPtr.Zero;
        string from, to;
        try { from = PathOf(Marshal.ReadIntPtr(items)); to = PathOf(Marshal.ReadIntPtr(items, IntPtr.Size)); } finally { SHChangeNotification_Unlock(held); }
        if (from.Length == 0) return IntPtr.Zero;
        var now = DateTimeOffset.Now;
        if ((what & 0x20001) != 0) { if (to.Length > 0) Moved(new(from, to), now); }
        else if ((what & 0xA) != 0 && PutBack.InTrash(from)) _ = Binned(from);
        else if (_pairs.Add(from, (what & 0x14) != 0, now) is { } move && Exists(move.To) && !Exists(move.From)) Moved(move, now);
        return IntPtr.Zero;
    }
    private static string PathOf(IntPtr item) { if (item == IntPtr.Zero) return ""; var text = new StringBuilder(2048); return SHGetPathFromIDListEx(item, text, text.Capacity, 0) ? text.ToString() : ""; }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private readonly MovePairs _pairs = new();
    /// The Recycle Bin writes down where each thing came from.
    private async Task Binned(string path)
    {
        var name = Path.GetFileName(path); if (!name.StartsWith("$R")) return;
        var note = Path.Combine(Path.GetDirectoryName(path)!, "$I" + name[2..]);
        for (var i = 0; i < 4; i++)
        {
            try { if (File.Exists(note) && Origin(File.ReadAllBytes(note)) is { } from) { _pairs.Forget(from); if (!Ours.TryRemove(from, out _)) Moved(new(from, path), DateTimeOffset.Now); return; } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            await Task.Delay(150); if (_disposed) return;
        }
    }
    /// Version, size, date, and then the path: with its length since Windows 10, in 260 letters before.
    internal static string? Origin(byte[] note)
    {
        if (note.Length < 28) return null;
        var path = BitConverter.ToInt64(note) == 2 ? Encoding.Unicode.GetString(note, 28, Math.Clamp(BitConverter.ToInt32(note, 24) * 2, 0, (note.Length - 28) & ~1)) : Encoding.Unicode.GetString(note, 24, (note.Length - 24) & ~1);
        path = path.Split('\0')[0]; return Path.IsPathFullyQualified(path) ? path : null;
    }
    /// What the island sends to the bin itself.
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Ours = new(StringComparer.OrdinalIgnoreCase);

    internal void Moved(FileMove move, DateTimeOffset now)
    {
        // Windows may say the same thing twice, and our own way back is not something to undo.
        if (_mine.Contains(move.From + "|" + move.To) || !_recording() || string.Equals(move.From, move.To, StringComparison.Ordinal)) return;
        if (PutBack.InTrash(move.From) || !PutBack.IsPersonal(move.From) || !PutBack.IsPersonal(move.To)) return;
        var kind = PutBack.KindOf(move); var first = Actions.FirstOrDefault();
        if (first is not null && first.Moves.Contains(move) && now - first.When < TimeSpan.FromSeconds(3)) return;
        // Things moved together come back together.
        if (kind != RecentKind.Rename && first?.Kind == kind && now - first.When < TimeSpan.FromSeconds(1.5) && first.Moves.Count is > 0 and < 500 && string.Equals(Path.GetDirectoryName(first.Moves[^1].To), Path.GetDirectoryName(move.To), StringComparison.OrdinalIgnoreCase))
        {
            first.Moves.Add(move); _store.Actions[0] = first with { Name = first.Moves.Count + " elementos", When = now }; Save(); return;
        }
        Add(new RecentAction(kind, Path.GetFileName(kind == RecentKind.Rename ? move.To : move.From), now) { Moves = new() { move } });
    }
    /// Something the island does to a file itself.
    private void Ignore(FileMove move) { var key = move.From + "|" + move.To; _mine.Add(key); _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => _ui.BeginInvoke(() => _mine.Remove(key)), TaskScheduler.Default); }

    private void Add(RecentAction action) { _store.Actions.Insert(0, action); Trim(false); Save(); }
    public void Trim(bool save = true)
    {
        var since = DateTimeOffset.Now - _age(); var before = Actions.Count; _store.Actions.RemoveAll(action => action.When < since); if (_store.Actions.Count > 200) _store.Actions.RemoveRange(200, _store.Actions.Count - 200);
        if (save && before != Actions.Count) Save();
    }
    private void Save() { _store.Save(); Changed?.Invoke(); }
    public void Clear() { _store.Actions.Clear(); Save(); }
    public void Remove(RecentAction action) { _store.Actions.RemoveAll(other => other.Id == action.Id); Save(); }

    // The way back

    public void UndoLast() { if (Actions.Count == 0) Told?.Invoke("Nada que deshacer", "Lo que cierres o muevas esperará aquí", false); else _ = Undo(Actions[0]); }
    public async Task Undo(RecentAction action)
    {
        if (_busy) return; _busy = true;
        try
        {
            if (action.Kind == RecentKind.Quit)
            {
                if (!Reopen(action)) { Told?.Invoke("No se ha podido abrir", action.Name, false); return; }
                Remove(action); Told?.Invoke(action.Name, "Abierta otra vez", true); return;
            }
            var back = Enumerable.Reverse(action.Moves).ToArray(); foreach (var move in back) Ignore(new(move.To, move.From));
            var results = await Task.Run(() => back.Select(PutBack.Run).ToArray());
            // Keep only what is still out of place, unless it is gone for good.
            var why = results.FirstOrDefault(result => result.Why is not null).Why; var left = back.Where((_, i) => results[i] is { Why: not null, Gone: false }).Reverse().ToList();
            if (left.Count == 0) Remove(action); else { var at = _store.Actions.FindIndex(other => other.Id == action.Id); if (at >= 0) { _store.Actions[at] = action with { Moves = left, Name = left.Count == 1 ? Path.GetFileName(left[0].From) : left.Count + " elementos" }; Save(); } }
            var done = results.Count(result => result.Why is null);
            if (done == 0) Told?.Invoke("No se ha podido deshacer", why ?? "", false);
            else Told?.Invoke(action.Kind == RecentKind.Rename ? "Nombre recuperado" : done == 1 ? "De vuelta en su sitio" : $"{done} elementos de vuelta", why is null ? Path.GetFileName(back[0].From) : "Falta algo: " + why, true);
        }
        finally { _busy = false; }
    }
    private static bool Reopen(RecentAction action)
    {
        try
        {
            if (action.AppId.Length == 0 && !File.Exists(action.Program)) return false;
            var start = action.AppId.Length > 0 ? new ProcessStartInfo(@"shell:AppsFolder\" + action.AppId) : new ProcessStartInfo(action.Program) { WorkingDirectory = Path.GetDirectoryName(action.Program) ?? "" };
            start.UseShellExecute = true; Process.Start(start)?.Dispose(); return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { Log.Error("Reopen an app", ex); return false; }
    }

    public void Dispose() { Watch(false); _disposed = true; SystemEvents.SessionEnding -= OnLeaving; _window.Dispose(); }

    [StructLayout(LayoutKind.Sequential)] private struct ShellEntry { public IntPtr Item; [MarshalAs(UnmanagedType.Bool)] public bool Recursive; }
    private delegate void WinEvent(IntPtr hook, uint what, IntPtr window, int objectId, int child, uint thread, uint time);
    private delegate bool EachWindow(IntPtr window, IntPtr data);
    [DllImport("shell32.dll")] private static extern uint SHChangeNotifyRegister(IntPtr window, int sources, int events, uint message, int count, ref ShellEntry entry);
    [DllImport("shell32.dll")] private static extern bool SHChangeNotifyDeregister(uint id);
    [DllImport("shell32.dll")] private static extern IntPtr SHChangeNotification_Lock(IntPtr change, int process, out IntPtr items, out int what);
    [DllImport("shell32.dll")] private static extern bool SHChangeNotification_Unlock(IntPtr held);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListEx(IntPtr item, StringBuilder path, int length, int options);
    [DllImport("shell32.dll")] private static extern int SHGetSpecialFolderLocation(IntPtr window, int folder, out IntPtr item);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, WinEvent run, int process, int thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EachWindow run, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string type, string? title);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);
}

/// <summary>Apps closed and files moved, newest first. Click one to bring it back.</summary>
internal sealed class RecentCard : Grid, IIslandCard
{
    private readonly RecentActions _recent;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) }, _empty;
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _foot = Glyphs.Label("", 11, FontWeights.Normal, Ink.Secondary);
    private readonly IslandButton _last;
    private readonly Func<string> _kept;
    private bool _visible;
    public event Action? LayoutChanged { add { } remove { } }
    public double? PreferredHeight => 146;

    public RecentCard(RecentActions recent, Func<string> kept)
    {
        _recent = recent; _kept = kept; Height = 146;
        RowDefinitions.Add(new RowDefinition()); RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        _scroller = new ScrollViewer { Content = _row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        _scroller.PreviewMouseWheel += (_, args) => { _scroller.ScrollToHorizontalOffset(_scroller.HorizontalOffset - args.Delta * 0.6); args.Handled = true; };
        var icon = Glyphs.Icon(Glyphs.Undo, 20, Ink.Secondary); var title = Glyphs.Label("Nada que deshacer", 13, FontWeights.SemiBold); title.Margin = new Thickness(0, 7, 0, 3); var detail = Glyphs.Label("Aquí esperan las apps que cierres y lo que muevas o borres en el Explorador.", 12, FontWeights.Normal, Ink.Secondary);
        foreach (var text in new[] { title, detail }) text.HorizontalAlignment = HorizontalAlignment.Center;
        _empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { icon, title, detail } };
        _last = IslandButton.Chip("Deshacer lo último", () => _recent.UndoLast()); _last.HorizontalAlignment = HorizontalAlignment.Right;
        var foot = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Children = { _foot, _last } }; SetRow(foot, 1);
        Children.Add(_scroller); Children.Add(_empty); Children.Add(foot); _recent.Changed += Refresh;
    }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) { _recent.Trim(); Refresh(); } else _row.Children.Clear(); }

    private void Refresh()
    {
        if (!_visible) return;
        var none = _recent.Actions.Count == 0; _empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed; _scroller.Visibility = none ? Visibility.Collapsed : Visibility.Visible; _last.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        _foot.Text = none ? _kept() : "Haz clic en algo para recuperarlo"; _row.Children.Clear();
        foreach (var action in _recent.Actions.Take(40)) _row.Children.Add(Tile(action));
    }

    internal static string Ago(DateTimeOffset when, DateTimeOffset now) { var span = now - when; return span.TotalMinutes < 1 ? "Ahora" : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min" : span.TotalDays < 1 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalDays} d"; }

    private UIElement Tile(RecentAction action)
    {
        var picture = new Image { Width = 36, Height = 36 }; RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality); _ = Load();
        async Task Load() => picture.Source = action.Kind != RecentKind.Quit ? await SourceApp.FileIconAsync(action.Moves[0].To) : action.AppId.Length > 0 ? (await SourceApp.LoadAsync(action.AppId)).Icon : await SourceApp.FileIconAsync(action.Program);
        var sign = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Ink.Solid(Color.FromRgb(71, 71, 71)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -3), Child = Glyphs.Icon(action.Kind switch { RecentKind.Quit => Glyphs.Close, RecentKind.Rename => Glyphs.Pencil, RecentKind.Trash => Glyphs.Bin, _ => Glyphs.Arrow }, 8) };
        var name = new TextBlock { Text = action.Name, FontFamily = Fonts.Ui, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = Ink.Primary, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Margin = new Thickness(8, 7, 8, 0) };
        var foot = new Grid { Margin = new Thickness(9, 0, 9, 7), VerticalAlignment = VerticalAlignment.Bottom, Children = { Glyphs.Label(action.What, 10, FontWeights.Medium, Ink.Secondary) } }; var ago = Glyphs.Label(Ago(action.When, DateTimeOffset.Now), 10, FontWeights.Medium, Ink.Secondary); ago.HorizontalAlignment = HorizontalAlignment.Right; foot.Children.Add(ago);
        var hint = new Border { Height = 22, CornerRadius = new CornerRadius(11), Background = Ink.White(0.94), Margin = new Thickness(5), VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Hidden, Child = Glyphs.Label(action.Undo, 11, FontWeights.SemiBold, Brushes.Black) }; ((TextBlock)hint.Child).HorizontalAlignment = HorizontalAlignment.Center;
        var plate = new Border { CornerRadius = new CornerRadius(14), Background = Ink.Fill, Width = 112, Height = 104, Child = new Grid { Children = { new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { new Grid { Width = 36, Height = 36, Children = { picture, sign } }, name } }, foot, hint } } };
        var button = new IslandButton(ButtonLook.Bare, 112, 104, plate, $"{action.Undo}: {action.Name}") { Margin = new Thickness(0, 0, Gaps.S, 0), ToolTip = action.Moves.Count == 1 ? "Estaba en " + action.Moves[0].From : action.Name };
        button.MouseEnter += (_, _) => { plate.Background = Ink.FillHover; hint.Visibility = Visibility.Visible; }; button.MouseLeave += (_, _) => { plate.Background = Ink.Fill; hint.Visibility = Visibility.Hidden; };
        button.Click += (_, _) => _ = _recent.Undo(action); return button;
    }
}

internal sealed partial class IslandFeatures
{
    private RecentActions _recent = null!;
    private void StartRecents()
    {
        _recent = new RecentActions(_ui, new RecentStore(SettingsStore.DirectoryPath), () => _settings.Current.UndoOn && !Private, () => TimeSpan.FromDays(_settings.Current.UndoDays));
        _island.AddCard(IslandTab.Undo, new RecentCard(_recent, () => _settings.Current.UndoDays == 1 ? "Se guarda 24 horas, solo en este equipo" : $"Se guarda {_settings.Current.UndoDays} días, solo en este equipo"));
        _hotkeys.Add(settings => settings.HotkeyUndo, () => { if (Private) TellPrivate("Lo reciente está oculto"); else _recent.UndoLast(); });
        _recent.Told += (title, detail, good) => _island.Announce(new Notice(good ? Glyphs.Undo : Glyphs.Hint, good ? Ink.FocusColor : Ink.WhiteColor(1), title, detail, IslandTab.Undo, good ? 2.6 : 4));
        _settings.Changed += OnRecentSettings; OnRecentSettings(null, EventArgs.Empty);
    }
    private void OnRecentSettings(object? sender, EventArgs args) { var on = _settings.Current.UndoOn; _recent.Watch(on); _island.SetAvailable(IslandTab.Undo, on); }

    private IEnumerable<UIElement> RecentsPage()
    {
        var now = _settings.Current;
        yield return PinsGroup();
        yield return SettingsKit.Group("Deshacer",
            SettingsKit.Toggle("Recordar lo que cierras y mueves", "Apps cerradas y archivos que mueves, renombras o borras en el Explorador. Solo nombres y rutas, cifrados en este equipo.", now.UndoOn, on => Save(s => s with { UndoOn = on })),
            SettingsKit.Choice("Guardar durante", "", new[] { (1, "24 horas"), (7, "7 días") }, now.UndoDays, days => { Save(s => s with { UndoDays = days }); _recent.Trim(); }),
            SettingsKit.Actions("Olvidarlo todo", "No toca tus archivos.", IslandButton.Chip("Borrar lista", () => _recent.Clear())));
        yield return SettingsKit.Group("Escritorios",
            SettingsKit.Toggle("Ver los escritorios virtuales", "Una pestaña con cada escritorio y sus apps. Sale cuando tienes dos o más.", now.DesktopsOn, on => Save(s => s with { DesktopsOn = on })));
    }

    internal string DebugRecent(string what)
    {
        if (what == "undo") { _recent.UndoLast(); return "ok"; }
        if (what == "clear") { _recent.Clear(); return "ok"; }
        return string.Join(" | ", _recent.Actions.Take(8).Select(action => $"{action.Kind} {action.Name} {action.AppId}{(action.Moves.Count > 0 ? action.Moves[0].From + " > " + action.Moves[0].To : action.Program)}"));
    }
}
