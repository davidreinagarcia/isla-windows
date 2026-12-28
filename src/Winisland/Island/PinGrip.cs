using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Winisland.Island;

/// <summary>
/// The handle on top of a pinned window. Many apps fill their title bar with buttons and
/// leave nowhere to take them by; this moves any of them. Double click lets it go.
/// </summary>
internal sealed class PinGrip : Window
{
    private const double Wide = 76, Tall = 20;
    private const uint NoSize = 0x0001, NoOrder = 0x0004, NoActivate = 0x0010, Async = 0x4000;
    private readonly IntPtr _target;
    private readonly Border _bar;
    private readonly WinEvent _heard;
    private readonly IntPtr _moves, _ends;
    private IntPtr _handle;
    private NativePoint _from;
    private Bounds _start;
    private bool _dragging, _shut;
    public event Action? Released;
    /// The window is no longer there.
    public event Action? Gone;

    public PinGrip(IntPtr target)
    {
        _target = target; _heard = OnEvent;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        Width = Wide; Height = Tall; Left = Top = -4000; WindowStartupLocation = WindowStartupLocation.Manual; Cursor = Cursors.SizeAll; Title = "Mover la ventana fijada";
        _bar = new Border { Width = 34, Height = 4, CornerRadius = new CornerRadius(2), Background = Ink.Solid(Ink.FocusColor), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
        Content = new Border { CornerRadius = new CornerRadius(Tall / 2), Background = Ink.Solid(Color.FromRgb(18, 18, 20)), BorderBrush = Ink.White(0.14), BorderThickness = new Thickness(1), Child = _bar, ToolTip = "Arrastra para mover. Doble clic para soltar" };
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            SetWindowLongW(_handle, -20, GetWindowLongW(_handle, -20) | 0x08000000 | 0x80); // never takes the focus, never in Alt+Tab
            Follow();
        };
        MouseEnter += (_, _) => _bar.Opacity = 1; MouseLeave += (_, _) => _bar.Opacity = 0.85;
        var thread = GetWindowThreadProcessId(target, out var process);
        _moves = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, _heard, process, thread, 0); _ends = SetWinEventHook(0x8001, 0x8003, IntPtr.Zero, _heard, process, thread, 0);
    }

    private void OnEvent(IntPtr hook, uint what, IntPtr window, int objectId, int child, uint thread, uint time)
    {
        if (_shut || window != _target || objectId != 0 || child != 0) return;
        if (what == 0x8001) Gone?.Invoke(); else Follow();
    }

    /// <summary>Sits just over the top edge, or inside it when there is no room above.</summary>
    private void Follow()
    {
        if (_shut || _handle == IntPtr.Zero) return;
        if (!IsWindowVisible(_target) || IsIconic(_target) || IsZoomed(_target) || !GetFrame(out var frame)) { ShowWindow(_handle, 0); return; }
        var scale = GetDpiForWindow(_target) / 96.0; int width = (int)(Wide * scale), height = (int)(Tall * scale);
        var roof = System.Windows.Forms.Screen.FromHandle(_target).WorkingArea.Top; var y = frame.Top - height + (int)(3 * scale); if (y < roof) y = frame.Top + (int)(2 * scale);
        SetWindowPos(_handle, new IntPtr(-1), frame.Left + (frame.Right - frame.Left - width) / 2, y, width, height, NoActivate | 0x0040);
    }
    // Without the invisible margin Windows leaves for resizing.
    private bool GetFrame(out Bounds frame) => DwmGetWindowAttribute(_target, 9, out frame, Marshal.SizeOf<Bounds>()) == 0 || GetWindowRect(_target, out frame);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs args)
    {
        args.Handled = true; if (args.ClickCount == 2) { ReleaseMouseCapture(); Released?.Invoke(); return; }
        if (GetCursorPos(out _from) && GetWindowRect(_target, out _start)) { _dragging = true; CaptureMouse(); }
    }
    protected override void OnMouseMove(MouseEventArgs args) { if (_dragging && GetCursorPos(out var at)) MoveBy(at.X - _from.X, at.Y - _from.Y); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs args) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs args) => _dragging = false;

    private void MoveBy(int x, int y)
    {
        // Part of the window always stays in reach.
        var area = System.Windows.Forms.SystemInformation.VirtualScreen; var width = _start.Right - _start.Left;
        x = Math.Clamp(_start.Left + x, area.Left - width + 120, Math.Max(area.Left - width + 120, area.Right - 120)); y = Math.Clamp(_start.Top + y, area.Top, area.Bottom - 80);
        SetWindowPos(_target, IntPtr.Zero, x, y, 0, 0, NoSize | NoOrder | NoActivate | Async);
    }
    internal void DebugMove(int x, int y) { if (GetWindowRect(_target, out _start)) MoveBy(x, y); }

    public void Shut()
    {
        if (_shut) return;
        _shut = true; UnhookWinEvent(_moves); UnhookWinEvent(_ends); Close();
    }

    private delegate void WinEvent(IntPtr hook, uint what, IntPtr window, int objectId, int child, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, WinEvent run, int process, int thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(IntPtr window, int index, int value);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int what, out Bounds value, int size);
}
