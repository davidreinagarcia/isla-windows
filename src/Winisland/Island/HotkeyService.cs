using System;
using System.Collections.Generic;
using System.Windows.Interop;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>Global shortcuts, registered with Windows and re-registered when the settings change.</summary>
internal sealed class HotkeyService : IDisposable
{
    private readonly SettingsStore _store;
    private readonly HwndSource _window;
    private readonly List<(Func<IslandSettings, string> Text, Action Run)> _actions = new();
    private readonly Dictionary<int, Action> _registered = new();
    private string _signature = "";
    /// Combinations another app already owns.
    public HashSet<string> Failed { get; } = new();

    public HotkeyService(SettingsStore store)
    {
        _store = store;
        _window = new HwndSource(new HwndSourceParameters("Atajos de la isla") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }); // message-only
        _window.AddHook(OnMessage);
        _store.Changed += OnSettings;
    }

    public void Add(Func<IslandSettings, string> text, Action run) => _actions.Add((text, run));
    private void OnSettings(object? sender, EventArgs args) => Apply();

    public void Apply()
    {
        var signature = string.Join('|', _actions.ConvertAll(action => action.Text(_store.Current)));
        if (signature == _signature) return;
        _signature = signature;
        Clear(); Failed.Clear();
        for (var i = 0; i < _actions.Count; i++)
        {
            var text = _actions[i].Text(_store.Current);
            if (Shortcut.Parse(text) is not { } shortcut) continue;
            if (NativeMethods.RegisterHotKey(_window.Handle, i + 1, shortcut.Native | 0x4000, shortcut.VirtualKey)) _registered[i + 1] = _actions[i].Run;
            else { Failed.Add(text); Log.Error("Register shortcut " + text, new System.ComponentModel.Win32Exception()); }
        }
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.WmHotkey && _registered.TryGetValue((int)wParam, out var run)) { handled = true; run(); }
        return IntPtr.Zero;
    }

    private void Clear() { foreach (var id in _registered.Keys) NativeMethods.UnregisterHotKey(_window.Handle, id); _registered.Clear(); }
    public void Dispose() { _store.Changed -= OnSettings; Clear(); _window.Dispose(); }
}
