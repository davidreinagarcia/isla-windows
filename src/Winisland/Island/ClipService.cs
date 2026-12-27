using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>
/// Listens to the Windows clipboard, keeps what may be kept, and pastes it back.
/// Reading happens on its own thread: an app that is slow to hand over its copy
/// must not hold up the island.
/// </summary>
internal sealed class ClipService : IDisposable
{
    private const string Own = "Winisland.Own";
    private readonly Dispatcher _ui;
    private readonly SettingsStore _settings;
    private readonly Thread _thread;
    private readonly Dispatcher _worker;
    private HwndSource? _window;
    private readonly List<ClipItem> _queue = new();
    private bool _queueing;
    private Guid _lastCopy;
    private long _lastCopyAt;

    public ClipStore Store { get; }
    public IReadOnlyList<ClipItem> Queue => _queue;
    /// Copies line up and each Ctrl+V pastes the next one.
    public bool Queueing => _queueing;
    /// While on, nothing is recorded.
    public Func<bool> Paused { get; set; } = () => false;
    public event Action<ClipItem>? Copied;
    public event Action? QueueChanged;

    public ClipService(Dispatcher ui, SettingsStore settings)
    {
        _ui = ui; _settings = settings;
        Store = new ClipStore(Path.Combine(SettingsStore.DirectoryPath, "clipboard"), () => Limits(settings.Current));
        var ready = new System.Threading.Tasks.TaskCompletionSource<Dispatcher>();
        _thread = new Thread(() =>
        {
            _window = new HwndSource(new HwndSourceParameters("Portapapeles de la isla") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
            _window.AddHook(OnMessage);
            if (!AddClipboardFormatListener(_window.Handle)) Log.Error("Listen to the clipboard", new System.ComponentModel.Win32Exception());
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Clipboard" };
        _thread.SetApartmentState(ApartmentState.STA); _thread.Start();
        _worker = ready.Task.Result;
        _settings.Changed += OnSettings;
    }

    private static ClipLimits Limits(IslandSettings settings) => new(TimeSpan.FromHours(settings.ClipHours), settings.ClipMaxItems, settings.ClipMaxMb * 1024L * 1024);
    private void OnSettings(object? sender, EventArgs args) => Store.Trim(DateTimeOffset.Now);

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x031D) { handled = true; Capture(); } // WM_CLIPBOARDUPDATE

        return IntPtr.Zero;
    }

    // Reading

    private uint _sequence;
    private void Capture()
    {
        var sequence = GetClipboardSequenceNumber();
        if (sequence == _sequence) return;
        _sequence = sequence;
        if (!_settings.Current.ClipboardOn || Paused()) return;
        var (path, name) = Owner();
        if (IsExcluded(name, _settings.Current.ClipExcluded)) return;
        // Another app may still hold the clipboard open.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (GetClipboardSequenceNumber() != sequence) return; // replaced meanwhile; its own message follows
                var data = Clipboard.GetDataObject();
                if (data is null || !MayKeep(data)) return;
                if (Read(data, path, name) is { } item) _ui.BeginInvoke(() => Accept(item));
                return;
            }
            catch (ExternalException) { Thread.Sleep(25 << attempt); }
            catch (Exception ex) when (ex is OutOfMemoryException or IOException or NotSupportedException or FileFormatException or ArgumentException or OverflowException) { Log.Error("Read the clipboard", ex); return; }
        }
    }

    /// <summary>The marks Windows and password managers put on things that must not be remembered.</summary>
    internal static bool MayKeep(IDataObject data)
    {
        if (data.GetDataPresent(Own) || data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || data.GetDataPresent("Clipboard Viewer Ignore")) return false;
        if (!data.GetDataPresent("CanIncludeInClipboardHistory")) return true;
        // A DWORD: zero means keep it out. If it cannot be read, take it as a no.
        return data.GetData("CanIncludeInClipboardHistory") switch
        {
            MemoryStream { Length: >= 4 } stream => BitConverter.ToInt32(stream.ToArray(), 0) != 0,
            byte[] { Length: >= 4 } bytes => BitConverter.ToInt32(bytes, 0) != 0,
            int number => number != 0,
            _ => false
        };
    }

    internal static bool IsExcluded(string app, string list) => app.Length > 0 && list.Split(new[] { ';', ',', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(name => app.Equals(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name, StringComparison.OrdinalIgnoreCase));

    private const int LongestText = 400_000, LargestImage = 60_000_000;
    internal ClipItem? Read(IDataObject data, string path, string name)
    {
        var item = new ClipItem { AppPath = path, AppName = name };
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            return item with { Kind = ClipKind.File, Files = files.Take(500).ToArray(), Text = string.Join("\n", files.Take(500)) };
        // Office puts a picture next to the text. The text is what people mean.
        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text && !string.IsNullOrWhiteSpace(text))
        {
            if (text.Length > LongestText) text = text[..LongestText];
            var kind = ClipSense.Kind(text);
            return item with { Kind = kind, Text = kind == ClipKind.Text ? text : text.Trim() };
        }
        if (ReadImage(data) is not { } image || (long)image.PixelWidth * image.PixelHeight > LargestImage) return null;
        using var png = new MemoryStream();
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); encoder.Save(png);
        var bytes = png.ToArray();
        return item with { Kind = ClipKind.Image, Width = image.PixelWidth, Height = image.PixelHeight, Bytes = bytes.Length, ImageFile = Store.WriteImage(item.Id, bytes) };
    }

    private static BitmapSource? ReadImage(IDataObject data)
    {
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png) return BitmapDecoder.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        if (!data.GetDataPresent(DataFormats.Dib) || data.GetData(DataFormats.Dib) is not MemoryStream dib || dib.Length < 40) return null;
        // A DIB is a BMP file without its first 14 bytes.
        var body = dib.ToArray(); int header = BitConverter.ToInt32(body, 0), bits = BitConverter.ToInt16(body, 14), compression = BitConverter.ToInt32(body, 16), used = BitConverter.ToInt32(body, 32);
        var palette = bits <= 8 ? (used > 0 ? used : 1 << bits) * 4 : compression == 3 && header == 40 ? 12 : 0;
        var file = new byte[body.Length + 14];
        file[0] = (byte)'B'; file[1] = (byte)'M'; BitConverter.GetBytes(file.Length).CopyTo(file, 2); BitConverter.GetBytes(14 + header + palette).CopyTo(file, 10); body.CopyTo(file, 14);
        var frame = BitmapDecoder.Create(new MemoryStream(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        // Many apps leave the alpha of a DIB at zero, which would make it invisible.
        var solid = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgr24, null, 0); solid.Freeze();
        return solid;
    }

    private static (string Path, string Name) Owner()
    {
        foreach (var window in new[] { GetClipboardOwner(), GetForegroundWindow() })
        {
            if (window == IntPtr.Zero) continue;
            GetWindowThreadProcessId(window, out var id);
            if (id == 0 || id == Environment.ProcessId) continue;
            var handle = OpenProcess(0x1000, false, id); // limited information only
            if (handle == IntPtr.Zero) continue;
            try
            {
                var buffer = new StringBuilder(1024); var length = buffer.Capacity;
                if (!QueryFullProcessImageNameW(handle, 0, buffer, ref length)) continue;
                var path = buffer.ToString(); var name = Path.GetFileNameWithoutExtension(path);
                // Store apps copy through a broker; the window in front is the real source.
                if (name is "RuntimeBroker" or "ApplicationFrameHost" or "svchost") continue;
                return (path, name);
            }
            finally { CloseHandle(handle); }
        }
        return ("", "");
    }

    private void Accept(ClipItem item)
    {
        if (CalendarFeed.IsSecret(item.Text)) return;
        item = Store.Add(item);
        // Many apps announce one copy twice. A second Ctrl+C of the same thing takes a person longer than this.
        var echo = item.Id == _lastCopy && Environment.TickCount64 - _lastCopyAt < 400;
        _lastCopy = item.Id; _lastCopyAt = Environment.TickCount64;
        if (echo) return;
        if (_queueing)
        {
            _queue.Add(item);
            // Whatever came first is what the next Ctrl+V should paste.
            if (_queue.Count > 1) Put(_queue[0], bump: false);
            QueueChanged?.Invoke();
        }
        Copied?.Invoke(item);
    }

    // Writing

    internal DataObject? Pack(ClipItem item, bool own = true)
    {
        var data = new DataObject();
        if (own) data.SetData(Own, new MemoryStream(new byte[] { 1 }));
        switch (item.Kind)
        {
            case ClipKind.File:
                var there = item.Files.Where(file => File.Exists(file) || Directory.Exists(file)).ToArray();
                if (there.Length == 0) return null;
                var list = new StringCollection(); list.AddRange(there); data.SetFileDropList(list); break;
            case ClipKind.Image:
                if (Store.ReadImage(item) is not { } png) return null;
                data.SetImage(ClipStore.Decode(png)); data.SetData("PNG", new MemoryStream(png)); break;
            default: data.SetText(item.Text, TextDataFormat.UnicodeText); break;
        }
        return data;
    }

    /// <summary>Puts an item on the clipboard, without recording it as a new copy.</summary>
    public bool Put(ClipItem item, bool bump = true)
    {
        try
        {
            if (Pack(item) is not { } data) return false;
            Clipboard.SetDataObject(data, copy: true);
            if (bump) Store.Bump(item);
            return true;
        }
        catch (ExternalException ex) { Log.Error("Write the clipboard", ex); return false; }
    }

    /// <summary>Pastes into an app: the one given, or the one in front.</summary>
    public async void Paste(ClipItem item, IntPtr into = default)
    {
        if (!Put(item)) return;
        if (into != IntPtr.Zero && GetForegroundWindow() != into) { SetForegroundWindow(into); await System.Threading.Tasks.Task.Delay(60); }
        // The keys of the shortcut that got us here must be up, or the app sees Win+Ctrl+V.
        for (var i = 0; i < 40 && new[] { 0x5B, 0x5C, 0x12, 0x10, 0x0D }.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0); i++) await System.Threading.Tasks.Task.Delay(15);
        _ownPasteUntil = Environment.TickCount64 + 250;
        SendPaste();
        if (_queue.Count == 0) return;
        // Something else was pasted in between: put the queue back in its place.
        await System.Threading.Tasks.Task.Delay(300);
        if (_queue.Count > 0) Put(_queue[0], bump: false);
    }
    private long _ownPasteUntil;

    private static void SendPaste()
    {
        static Input Key(ushort key, bool up) => new() { Type = 1, Keyboard = new KeyboardInput { Key = key, Flags = up ? 2u : 0 } };
        var keys = new[] { Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true) };
        if (SendInput(4, keys, Marshal.SizeOf<Input>()) != 4) Log.Error("Paste into the app in front", new System.ComponentModel.Win32Exception());
    }

    // The queue: watch for Ctrl+V, never swallow it, and line up the next item once the app has read this one.

    public void SetQueueing(bool on)
    {
        if (on == _queueing) return;
        _queueing = on; _queue.Clear(); _pasting = false;
        if (on) RawInputHub.Key += OnKey; else RawInputHub.Key -= OnKey;
        QueueChanged?.Invoke();
    }

    private bool _pasting;
    private void OnKey(int key, bool up)
    {
        if (key != 0x56) return; // V
        if (!up) _pasting |= (GetAsyncKeyState(0x11) & 0x8000) != 0 && Environment.TickCount64 > _ownPasteUntil;
        // On release: holding Ctrl+V down repeats, but to the queue it is one paste.
        else if (_pasting) { _pasting = false; Advance(); }
    }

    internal async void Advance()
    {
        // The app in front reads the clipboard when it gets the key. Give it time before changing it.
        await System.Threading.Tasks.Task.Delay(120);
        if (_queue.Count == 0) return;
        _queue.RemoveAt(0);
        if (_queue.Count > 0) { Put(_queue[0], bump: false); QueueChanged?.Invoke(); }
        else SetQueueing(false); // all pasted: back to normal
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettings;
        if (_queueing) SetQueueing(false);
        _worker.Invoke(() => { if (_window is not null) { RemoveClipboardFormatListener(_window.Handle); _window.Dispose(); } });
        _worker.InvokeShutdown(); Store.Dispose();
    }


    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KeyboardInput Keyboard; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);

}
