using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using NAudio.CoreAudioApi;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>Calls back whenever anything under a registry key changes. Windows does the waiting.</summary>
internal sealed class RegistryWatch : IDisposable
{
    private readonly RegistryKey? _key;
    private readonly AutoResetEvent _signal = new(false);
    private readonly RegisteredWaitHandle? _wait;
    private bool _disposed;
    public RegistryWatch(string path, Dispatcher ui, Action changed)
    {
        _key = Registry.CurrentUser.OpenSubKey(path); if (_key is null) return;
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => ui.BeginInvoke(() => { if (_disposed) return; Listen(); changed(); }), null, -1, false);
        Listen();
    }
    // 0x10000000: the watch must outlive the thread that asked for it.
    private void Listen() => RegNotifyChangeKeyValue(_key!.Handle, true, 0x10000005, _signal.SafeWaitHandle, true);
    public void Dispose() { if (_disposed) return; _disposed = true; _wait?.Unregister(null); _key?.Dispose(); _signal.Dispose(); }
    [DllImport("advapi32.dll")] private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool below, int what, SafeWaitHandle signal, bool later);
}

/// <summary>
/// Which apps are using the microphone and the camera right now, from the same
/// record Windows keeps for its own privacy settings.
/// </summary>
internal sealed class SensorWatch : IDisposable
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    private readonly RegistryWatch _micWatch, _cameraWatch;
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> Mic { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> Camera { get; private set; } = Array.Empty<string>();
    public event Action? Changed;
    /// An app that has just started: true for the camera.
    public event Action<string, bool>? Started;

    public SensorWatch(Dispatcher ui)
    {
        _micWatch = new RegistryWatch(Store + "microphone", ui, Read); _cameraWatch = new RegistryWatch(Store + "webcam", ui, Read);
        Mic = Users("microphone"); Camera = Users("webcam");
    }
    private void Read() => Take(Users("microphone"), Users("webcam"));
    internal void Take(IReadOnlyList<string> mic, IReadOnlyList<string> camera)
    {
        var (oldMic, oldCamera) = (Mic, Camera); if (mic.SequenceEqual(oldMic) && camera.SequenceEqual(oldCamera)) return;
        Mic = mic; Camera = camera; Changed?.Invoke();
        // A video call starts both at once. One message is enough.
        var seen = camera.Except(oldCamera).ToArray(); foreach (var app in seen) Started?.Invoke(app, true);
        foreach (var app in mic.Except(oldMic).Except(seen)) Started?.Invoke(app, false);
    }

    private List<string> Users(string sensor)
    {
        var found = new List<string>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Store + sensor); if (root is null) return found;
            foreach (var name in root.GetSubKeyNames()) if (name != "NonPackaged" && InUse(root, name)) found.Add(Name(name, false));
            using var plain = root.OpenSubKey("NonPackaged");
            if (plain is not null) foreach (var name in plain.GetSubKeyNames()) if (InUse(plain, name) && Alive(name)) found.Add(Name(name, true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Error("Read who uses the " + sensor, ex); }
        return found.Distinct().ToList();
    }
    private static bool InUse(RegistryKey root, string name) { using var app = root.OpenSubKey(name); return app?.GetValue("LastUsedTimeStart") is long and > 0 && app.GetValue("LastUsedTimeStop") is long and 0; }
    // An app that crashed never says it stopped. And the island recording its own video is not news.
    private static bool Alive(string key)
    {
        var path = key.Replace('#', '\\'); if (path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return false;
        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)); foreach (var process in running) process.Dispose(); return running.Length > 0;
    }
    private string Name(string key, bool plain)
    {
        if (_names.TryGetValue(key, out var known)) return known;
        string? name = null;
        try
        {
            if (plain) { var path = key.Replace('#', '\\'); name = FileVersionInfo.GetVersionInfo(path).FileDescription; if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(path); }
            else name = new Windows.Management.Deployment.PackageManager().FindPackagesForUser("", key).FirstOrDefault()?.DisplayName;
        }
        catch (Exception ex) when (ex is IOException or COMException or UnauthorizedAccessException or ArgumentException) { }
        if (string.IsNullOrWhiteSpace(name)) name = key.Split('_')[0].Split('.', '#')[^1];
        return _names[key] = name.Trim();
    }
    public void Dispose() { _micWatch.Dispose(); _cameraWatch.Dispose(); }
}

/// <summary>Mutes every microphone at once, whatever app is using it.</summary>
internal sealed class MicControl
{
    public bool Muted { get; private set; }
    public bool Any { get; private set; }
    public void Read() => Each(null);
    public void Toggle() { Read(); Each(!Muted); }
    private void Each(bool? mute)
    {
        try
        {
            using var devices = new MMDeviceEnumerator(); var all = true; var any = false;
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                using (device) { if (mute is { } value) device.AudioEndpointVolume.Mute = value; any = true; all &= device.AudioEndpointVolume.Mute; }
            Any = any; Muted = any && all;
        }
        catch (COMException ex) { Log.Error("Mute the microphone", ex); }
    }
}
