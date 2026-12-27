using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>
/// Hears clicks and keys anywhere, without ever holding them back from other
/// apps. Windows allows one listener per process, so everything shares this one,
/// and it is only registered while somebody is listening. UI thread only.
/// </summary>
internal static class RawInputHub
{
    private static HwndSource? _window;
    private static Action? _click;
    private static Action<int, bool>? _key;

    public static event Action Click { add { _click += value; Apply(2, _click); } remove { _click -= value; Apply(2, _click); } }
    /// The virtual key, and whether it was let go.
    public static event Action<int, bool> Key { add { _key += value; Apply(6, _key); } remove { _key -= value; Apply(6, _key); } }

    private static void Apply(ushort usage, Delegate? listeners)
    {
        if (_window is null)
        {
            if (listeners is null) return;
            _window = new HwndSource(new HwndSourceParameters("Entrada de la isla") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
            _window.AddHook(OnMessage);
        }
        var on = listeners is not null;
        var device = new[] { new RawDevice { Page = 1, Usage = usage, Flags = on ? 0x100u : 1u, Target = on ? _window.Handle : IntPtr.Zero } };
        if (!RegisterRawInputDevices(device, 1, (uint)Marshal.SizeOf<RawDevice>()) && on) Log.Error("Listen for clicks and keys", new System.ComponentModel.Win32Exception());
    }

    private static IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != 0x00FF) return IntPtr.Zero;
        var header = IntPtr.Size == 8 ? 24 : 16; uint size = 64; var buffer = Marshal.AllocHGlobal(64);
        int type, first, second;
        try
        {
            if (GetRawInputData(lParam, 0x10000003, buffer, ref size, (uint)header) == uint.MaxValue) return IntPtr.Zero;
            type = Marshal.ReadInt32(buffer);
            first = type == 0 ? Marshal.ReadInt16(buffer, header + 4) : Marshal.ReadInt16(buffer, header + 6);
            second = Marshal.ReadInt16(buffer, header + 2);
        }
        finally { Marshal.FreeHGlobal(buffer); }
        if (type == 0 && (first & 0x0005) != 0) _click?.Invoke(); // left or right down
        else if (type == 1) _key?.Invoke(first, (second & 1) != 0);
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr handle, uint command, IntPtr data, ref uint size, uint headerSize);
}
