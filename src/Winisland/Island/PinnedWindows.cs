using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Winisland.Services;

namespace Winisland.Island;

internal enum PinResult { Pinned, Released, NotAWindow, TooBig, Refused }

/// <summary>
/// Keeps other apps' windows in front of the rest, with a thin green edge so it shows which ones.
/// Everything pinned here is let go when the island closes.
/// </summary>
internal sealed class PinnedWindows : IDisposable
{
    private const int Edge = 34, NoColor = -1, Green = 0x9EDB5C; // blue, green, red
    private readonly HashSet<IntPtr> _pinned = new();
    public event Action? Changed;
    public int Count { get { _pinned.RemoveWhere(window => !IsWindow(window)); return _pinned.Count; } }

    public (PinResult Result, string Title) Toggle(IntPtr window)
    {
        if (window != IntPtr.Zero) window = GetAncestor(window, 2);
        if (window == IntPtr.Zero || !IsWindowVisible(window) || IsShell(ClassOf(window))) return (PinResult.NotAWindow, "");
        GetWindowThreadProcessId(window, out var process); if (process == Environment.ProcessId) return (PinResult.NotAWindow, "");
        var title = TitleOf(window);
        // What counts is how the window is now, so one left pinned by a crash can still be let go.
        if (IsOnTop(window)) { var free = Put(window, false); if (free) _pinned.Remove(window); Changed?.Invoke(); return (free ? PinResult.Released : PinResult.Refused, title); }
        // One that fills the screen would leave everything else out of reach.
        if (IsZoomed(window) || NativeMethods.IsFullscreenWindowOn(window, System.Windows.Forms.Screen.FromHandle(window).DeviceName, IntPtr.Zero)) return (PinResult.TooBig, title);
        if (!Put(window, true)) return (PinResult.Refused, title);
        _pinned.Add(window); Changed?.Invoke(); return (PinResult.Pinned, title);
    }
    public void ReleaseAll() { foreach (var window in _pinned.Where(IsWindow).ToArray()) Put(window, false); _pinned.Clear(); Changed?.Invoke(); }

    private static bool Put(IntPtr window, bool top)
    {
        // Windows run as administrator do not take orders from normal ones.
        if (!SetWindowPos(window, new IntPtr(top ? -1 : -2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010) || IsOnTop(window) != top) return false;
        var color = top ? Green : NoColor; DwmSetWindowAttribute(window, Edge, ref color, 4); return true;
    }
    private static bool IsOnTop(IntPtr window) => (GetWindowLongW(window, -20) & 8) != 0;
    internal static bool IsShell(string type) => type is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow" or "Windows.UI.Core.CoreWindow" or "";
    private static string ClassOf(IntPtr window) { var text = new StringBuilder(256); GetClassNameW(window, text, text.Capacity); return text.ToString(); }
    private static string TitleOf(IntPtr window) { var text = new StringBuilder(300); GetWindowTextW(window, text, text.Capacity); return text.ToString(); }
    public void Dispose() => ReleaseAll();

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int length);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
}

internal sealed partial class IslandFeatures
{
    private readonly PinnedWindows _pins = new();
    private void StartPins()
    {
        _hotkeys.Add(settings => settings.HotkeyPin, () => PinWindow(ClipService.GetForegroundWindow()));
        _pins.Changed += () => _island.KeepAbove = _pins.Count > 0;
    }
    private PinResult PinWindow(IntPtr window)
    {
        var (result, title) = _pins.Toggle(window); if (Private || title.Length == 0) title = "La ventana";
        var (glyph, tint, head, detail) = result switch
        {
            PinResult.Pinned => (Glyphs.Pinned, Ink.FocusColor, "Ventana fijada", title),
            PinResult.Released => (Glyphs.Pin, Ink.WhiteColor(1), "Ventana suelta", title),
            PinResult.TooBig => (Glyphs.Hint, Ink.WhiteColor(1), "Ocupa toda la pantalla", "Hazla más pequeña y vuelve a fijarla"),
            PinResult.Refused => (Glyphs.Hint, Ink.WhiteColor(1), "Windows no lo permite", "Pasa con apps abiertas como administrador"),
            _ => (Glyphs.Hint, Ink.WhiteColor(1), "No hay ventana que fijar", "Haz clic en una y vuelve a probar")
        };
        _island.Announce(new Notice(glyph, tint, head, detail, null, result is PinResult.Pinned or PinResult.Released ? 2.2 : 3.6), always: true); return result;
    }
    private UIElement PinsGroup() => SettingsKit.Group("Ventanas fijadas",
        SettingsKit.Actions("Dejar una ventana siempre a la vista", $"Con la ventana delante, pulsa {Shortcut.Show(_settings.Current.HotkeyPin)}. Otra vez para soltarla. Llevan un borde verde y se sueltan al cerrar la isla.", IslandButton.Chip("Soltar todas", _pins.ReleaseAll)));

    internal string DebugPin(string what) => what.Length > 0 ? PinWindow(new IntPtr(long.Parse(what))).ToString() : $"fijadas={_pins.Count} atajos ocupados={string.Join(',', _hotkeys.Failed)}";
}
