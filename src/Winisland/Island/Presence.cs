using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>
/// When the computer has been in use. The screen is the signal: it goes off
/// with the lid, with sleep and with the connected standby of recent laptops, and
/// stays on with the lid closed and a monitor plugged in. Windows reports it.
/// </summary>
internal sealed class Presence : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly Callback _callback; // Windows keeps the pointer: it must outlive the registration.
    private IntPtr _registration;
    private readonly DateTime _start;
    private readonly List<(DateTime From, DateTime To)> _away = new();
    public bool Off => _away.Count > 0 && _away[^1].To == DateTime.MaxValue;
    public event Action? Changed;

    public Presence(Dispatcher ui, DateTime start)
    {
        _ui = ui; _start = start; _callback = OnPower;
        var screen = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47"); var how = new Subscription { Callback = Marshal.GetFunctionPointerForDelegate(_callback) };
        var error = PowerSettingRegisterNotification(in screen, 2, in how, out _registration); if (error != 0) Log.Error("Watch the screen", new System.ComponentModel.Win32Exception((int)error));
    }

    private uint OnPower(IntPtr context, uint kind, IntPtr setting)
    {
        // POWERBROADCAST_SETTING: a GUID, the size, and 0 for off, 1 for on, 2 for dimmed.
        if (setting != IntPtr.Zero) { var off = Marshal.ReadInt32(setting, 20) == 0; var now = DateTime.Now; _ui.BeginInvoke(() => Screen(off, now)); }
        return 0;
    }
    internal void Screen(bool off, DateTime now)
    {
        if (off == Off) return;
        if (off) { _away.Add((now, DateTime.MaxValue)); if (_away.Count > 200) _away.RemoveAt(0); } else _away[^1] = (_away[^1].From, now);
        Changed?.Invoke();
    }
    /// <summary>Whether something from that moment found the person here.</summary>
    public bool Here(DateTime at) => at > _start && !_away.Any(gap => at >= gap.From && at <= gap.To);

    public void Dispose()
    {
        if (_registration != IntPtr.Zero) PowerSettingUnregisterNotification(_registration); _registration = IntPtr.Zero;
    }
    private delegate uint Callback(IntPtr context, uint kind, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)] private struct Subscription { public IntPtr Callback, Context; }
    [DllImport("powrprof.dll")] private static extern uint PowerSettingRegisterNotification(in Guid setting, uint flags, in Subscription recipient, out IntPtr registration);
    [DllImport("powrprof.dll")] private static extern uint PowerSettingUnregisterNotification(IntPtr registration);
}
