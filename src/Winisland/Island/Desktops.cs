using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Winisland.Services;

namespace Winisland.Island;

internal sealed record DesktopInfo(Guid Id, string Name, string Wallpaper, bool Current);

/// <summary>
/// The virtual desktops. Windows publishes which one a window is on, but not the list, so that is
/// read from where Explorer keeps it. Nothing is written, and if it ever moves the tab just goes away.
/// Switching presses Ctrl+Win+arrow, the shortcut Windows documents.
/// </summary>
internal sealed class DesktopWatcher : IDisposable
{
    private const string Place = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
    private readonly Dispatcher _ui;
    private readonly AutoResetEvent _signal = new(false);
    private readonly RegisteredWaitHandle _wait;
    private readonly RegistryKey? _key;
    private bool _disposed;
    public IReadOnlyList<DesktopInfo> Desktops { get; private set; } = Array.Empty<DesktopInfo>();
    public event Action? Changed;

    public DesktopWatcher(Dispatcher ui)
    {
        _ui = ui; try { _key = Registry.CurrentUser.OpenSubKey(Place); } catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => _ui.BeginInvoke(() => { if (_disposed) return; Listen(); Read(); }), null, -1, false);
        Listen(); Read();
    }
    private void Listen() { if (_key is not null) RegNotifyChangeKeyValue(_key.Handle, true, 0x10000005, _signal.SafeWaitHandle, true); }
    private void Read()
    {
        try
        {
            var found = _key is null ? Array.Empty<DesktopInfo>() : Parse(_key.GetValue("VirtualDesktopIDs") as byte[], _key.GetValue("CurrentVirtualDesktop") as byte[], id =>
            {
                using var one = _key.OpenSubKey(@"Desktops\" + id.ToString("B").ToUpperInvariant()); return (one?.GetValue("Name") as string ?? "", one?.GetValue("Wallpaper") as string ?? "");
            });
            if (found.SequenceEqual(Desktops)) return;
            Desktops = found; Changed?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Error("Read the desktops", ex); }
    }
    internal static DesktopInfo[] Parse(byte[]? all, byte[]? current, Func<Guid, (string Name, string Wallpaper)> about)
    {
        if (all is null || all.Length == 0 || all.Length % 16 != 0 || current?.Length != 16) return Array.Empty<DesktopInfo>();
        var now = new Guid(current);
        return Enumerable.Range(0, all.Length / 16).Select(i => { var id = new Guid(all.AsSpan(i * 16, 16)); var (name, wallpaper) = about(id); return new DesktopInfo(id, name.Length > 0 ? name : "Escritorio " + (i + 1), wallpaper, id == now); }).ToArray();
    }

    /// The programs with a window on each desktop, the front ones first.
    public static Dictionary<Guid, List<string>> Programs()
    {
        var found = new Dictionary<Guid, List<string>>(); IVirtualDesktopManager? manager = null;
        try
        {
            manager = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"))!)!;
            EnumWindows((window, _) =>
            {
                if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero || GetWindowTextLengthW(window) == 0 || (GetWindowLongW(window, -20) & 0x80) != 0) return true;
                if (manager.GetWindowDesktopId(window, out var desktop) != 0 || desktop == Guid.Empty) return true;
                GetWindowThreadProcessId(window, out var id); if (id == Environment.ProcessId) return true;
                var handle = OpenProcess(0x1000, false, id); if (handle == IntPtr.Zero) return true;
                var text = new StringBuilder(1024); var length = text.Capacity; var known = QueryFullProcessImageNameW(handle, 0, text, ref length); CloseHandle(handle);
                var program = text.ToString(); if (!known || program.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return true;
                if (!found.TryGetValue(desktop, out var list)) found[desktop] = list = new(); if (!list.Contains(program)) list.Add(program); return true;
            }, IntPtr.Zero);
        }
        catch (COMException ex) { Log.Error("Ask which desktop a window is on", ex); }
        finally { if (manager is not null) Marshal.ReleaseComObject(manager); }
        return found;
    }

    /// How many presses of the arrow, and to which side.
    internal static int Steps(IReadOnlyList<DesktopInfo> desktops, Guid target) { int from = -1, to = -1; for (var i = 0; i < desktops.Count; i++) { if (desktops[i].Current) from = i; if (desktops[i].Id == target) to = i; } return from < 0 || to < 0 ? 0 : to - from; }
    public void Go(Guid target)
    {
        var steps = Steps(Desktops, target); if (steps == 0) return;
        const ushort control = 0x11, windows = 0x5B; var arrow = (ushort)(steps > 0 ? 0x27 : 0x25); var keys = new List<Input> { Key(control, false), Key(windows, false) };
        for (var i = 0; i < Math.Abs(steps); i++) { keys.Add(Key(arrow, false)); keys.Add(Key(arrow, true)); }
        keys.Add(Key(windows, true)); keys.Add(Key(control, true));
        if (SendInput(keys.Count, keys.ToArray(), Marshal.SizeOf<Input>()) != keys.Count) Log.Error("Switch desktop", new System.ComponentModel.Win32Exception());
    }
    private static Input Key(ushort key, bool up) => new() { Type = 1, Key = key, Flags = (up ? 2u : 0) | (key is 0x25 or 0x27 or 0x5B ? 1u : 0) };

    internal void Pretend(params DesktopInfo[] desktops) { Desktops = desktops; Changed?.Invoke(); }
    public void Dispose() { _disposed = true; _wait.Unregister(null); _key?.Dispose(); _signal.Dispose(); }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr window, out int on);
        [PreserveSig] int GetWindowDesktopId(IntPtr window, out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(IntPtr window, in Guid desktop);
    }
    // The size of INPUT on 64 bits, with only the keyboard's fields.
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public ushort Key; [FieldOffset(12)] public uint Flags; }
    private delegate bool EachWindow(IntPtr window, IntPtr data);
    [DllImport("advapi32.dll")] private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool below, int what, SafeWaitHandle signal, bool later);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SendInput(int count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EachWindow run, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder path, ref int length);
}

/// <summary>Each desktop with its wallpaper and the apps on it. Click one to go there.</summary>
internal sealed class DesktopsCard : Grid, IIslandCard
{
    private readonly DesktopWatcher _watcher;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<string, ImageSource?> _papers = new(StringComparer.OrdinalIgnoreCase);
    private bool _visible;
    public event Action? LayoutChanged { add { } remove { } }
    public double? PreferredHeight => 122;

    public DesktopsCard(DesktopWatcher watcher)
    {
        _watcher = watcher; Height = 122;
        var scroller = new ScrollViewer { Content = _row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        scroller.PreviewMouseWheel += (_, args) => { scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - args.Delta * 0.6); args.Handled = true; };
        Children.Add(scroller); _watcher.Changed += Refresh;
    }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) Refresh(); else { _row.Children.Clear(); _papers.Clear(); } }

    private void Refresh()
    {
        if (!_visible) return;
        _row.Children.Clear(); var programs = DesktopWatcher.Programs();
        foreach (var desktop in _watcher.Desktops) _row.Children.Add(Tile(desktop, programs.TryGetValue(desktop.Id, out var list) ? list : new()));
    }
    private UIElement Tile(DesktopInfo desktop, List<string> programs)
    {
        var paper = new Border { CornerRadius = new CornerRadius(11), Background = Ink.Fill }; _ = Paint();
        async Task Paint() { if (await Paper(desktop.Wallpaper) is { } picture) paper.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }; }
        var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 7) };
        foreach (var program in programs.Take(5)) { var icon = new Image { Width = 20, Height = 20, Margin = new Thickness(2, 0, 2, 0) }; RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality); _ = Load(program, icon); icons.Children.Add(icon); }
        static async Task Load(string program, Image into) => into.Source = await SourceApp.FileIconAsync(program);
        var shade = new Border { CornerRadius = new CornerRadius(11), Background = new LinearGradientBrush(Color.FromArgb(20, 0, 0, 0), Color.FromArgb(150, 0, 0, 0), 90) };
        var frame = new Border { Width = 150, Height = 92, CornerRadius = new CornerRadius(13.5), BorderThickness = new Thickness(2), BorderBrush = desktop.Current ? Ink.Primary : Brushes.Transparent, Padding = new Thickness(1), Child = new Grid { Children = { paper, shade, icons } } };
        var name = Glyphs.Label(desktop.Name, 11.5, desktop.Current ? FontWeights.SemiBold : FontWeights.Medium, desktop.Current ? Ink.Primary : Ink.Secondary); name.HorizontalAlignment = HorizontalAlignment.Center; name.Margin = new Thickness(0, 7, 0, 0); name.MaxWidth = 146;
        var button = new IslandButton(ButtonLook.Bare, 150, 120, new StackPanel { Children = { frame, name } }, "Ir a " + desktop.Name) { Margin = new Thickness(0, 0, Gaps.S, 0) };
        button.MouseEnter += (_, _) => { if (!desktop.Current) frame.BorderBrush = Ink.White(0.35); }; button.MouseLeave += (_, _) => { if (!desktop.Current) frame.BorderBrush = Brushes.Transparent; };
        button.Click += (_, _) => _watcher.Go(desktop.Id); return button;
    }
    private async Task<ImageSource?> Paper(string path)
    {
        if (path.Length == 0) return null; if (_papers.TryGetValue(path, out var known)) return known;
        var picture = await Task.Run(() =>
        {
            try { if (!File.Exists(path)) return null; var small = new BitmapImage(); small.BeginInit(); small.CacheOption = BitmapCacheOption.OnLoad; small.DecodePixelWidth = 260; small.UriSource = new Uri(path); small.EndInit(); small.Freeze(); return small; }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or UriFormatException or FileFormatException) { return null; }
        });
        if (_visible) _papers[path] = picture; return picture;
    }
}

internal sealed partial class IslandFeatures
{
    private DesktopWatcher _desktops = null!;
    private void StartDesktops()
    {
        _desktops = new DesktopWatcher(_ui); _island.AddCard(IslandTab.Desktops, new DesktopsCard(_desktops));
        _desktops.Changed += ShowDesktops; _settings.Changed += OnDesktopSettings; ShowDesktops();
    }
    private void OnDesktopSettings(object? sender, EventArgs args) => ShowDesktops();
    private void ShowDesktops() => _island.SetAvailable(IslandTab.Desktops, _settings.Current.DesktopsOn && _desktops.Desktops.Count > 1);

    internal string DebugDesktops(string what)
    {
        if (what == "sample" && _desktops.Desktops.Count > 0) { var real = _desktops.Desktops[0]; _desktops.Pretend(real, new(Guid.NewGuid(), "Trabajo", @"C:\Windows\Web\Wallpaper\ThemeB\img24.jpg", false), new(Guid.NewGuid(), "Escritorio 3", "", false)); return "ok"; }
        return string.Join(" | ", _desktops.Desktops.Select(desktop => $"{desktop.Name} actual={desktop.Current}"));
    }
}
