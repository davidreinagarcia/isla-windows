using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Winisland.Services;

namespace Winisland.Island;

internal sealed record AudioOutput(string Id, string Name, string Glyph, bool Current);

/// <summary>The default output's volume and the list of outputs. Windows reports every change; nothing is polled.</summary>
internal sealed class SystemAudio : IDisposable, IMMNotificationClient
{
    private readonly Dispatcher _dispatcher;
    private readonly MMDeviceEnumerator _devices = new();
    private MMDevice? _device;
    private bool _registered, _disposed, _queued;
    public double Volume { get; private set; }
    public bool Muted { get; private set; }
    public bool Available => _device is not null;
    public string DeviceName { get; private set; } = "";
    /// The argument is true when the level moved, false when the output changed.
    public event Action<bool>? Changed;

    public SystemAudio(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        try { _registered = _devices.RegisterEndpointNotificationCallback(this) >= 0; }
        catch (COMException ex) { Log.Error("Watch audio outputs", ex); }
        Attach();
    }

    private void Attach()
    {
        Detach();
        DeviceName = "";
        try
        {
            if (!_devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return;
            _device = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            DeviceName = _device.FriendlyName;
            Volume = _device.AudioEndpointVolume.MasterVolumeLevelScalar; Muted = _device.AudioEndpointVolume.Mute;
            _device.AudioEndpointVolume.OnVolumeNotification += OnVolume;
        }
        catch (COMException ex) { Log.Error("Read audio output", ex); Detach(); }
    }

    private void Detach()
    {
        if (_device is null) return;
        try { _device.AudioEndpointVolume.OnVolumeNotification -= OnVolume; _device.Dispose(); }
        catch (COMException) { /* The output was already unplugged. */ }
        _device = null;
    }

    private void OnVolume(AudioVolumeNotificationData data) => _dispatcher.BeginInvoke(() =>
    {
        if (_disposed || (Math.Abs(Volume - data.MasterVolume) < 0.0005 && Muted == data.Muted)) return;
        Volume = data.MasterVolume; Muted = data.Muted;
        Changed?.Invoke(true);
    });

    public void SetVolume(double value)
    {
        if (_device is null) return;
        try
        {
            _device.AudioEndpointVolume.MasterVolumeLevelScalar = (float)Math.Clamp(value, 0, 1);
            if (Muted && value > 0) _device.AudioEndpointVolume.Mute = false;
        }
        catch (COMException ex) { Log.Error("Set volume", ex); }
    }

    public void ToggleMute()
    {
        if (_device is null) return;
        try { _device.AudioEndpointVolume.Mute = !_device.AudioEndpointVolume.Mute; }
        catch (COMException ex) { Log.Error("Mute output", ex); }
    }

    public IReadOnlyList<AudioOutput> Outputs()
    {
        try
        {
            var current = _device?.ID;
            var list = new List<AudioOutput>();
            foreach (var device in _devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (device) list.Add(new(device.ID, device.FriendlyName, GlyphFor(device.FriendlyName), device.ID == current));
            // What is playing now first, then real devices, then the virtual ones some apps install.
            return list.OrderByDescending(output => output.Current)
                .ThenBy(output => output.Name.Contains("Streaming", StringComparison.OrdinalIgnoreCase) || output.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
                .ThenBy(output => output.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (COMException ex) { Log.Error("List audio outputs", ex); return Array.Empty<AudioOutput>(); }
    }

    internal static string GlyphFor(string name)
    {
        bool Has(params string[] words) => words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (Has("airpods", "headphone", "headset", "auricular", "cascos", "buds", "beats", "earphone")) return Glyphs.Headphones;
        if (Has("hdmi", "displayport", "display audio", "nvidia", "monitor", " tv")) return Glyphs.Screen;
        return Glyphs.Speaker;
    }

    /// Windows writes "Auriculares (WH-1000XM5)": the part people recognise comes first here.
    internal static (string Name, string Kind) Split(string name)
    {
        var open = name.IndexOf('(');
        return open > 1 && name.EndsWith(')') ? (name[(open + 1)..^1].Trim(), name[..open].Trim()) : (name, "");
    }

    public string CurrentGlyph => GlyphFor(DeviceName);

    /// Windows has no public call for this. Sound switchers all use this interface, unchanged since Windows 7.
    public bool SetDefault(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            var ok = true;
            for (var role = 0; role < 3; role++) ok &= policy.SetDefaultEndpoint(id, role) >= 0;
            Marshal.ReleaseComObject(policy);
            return ok;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { Log.Error("Switch audio output", ex); return false; }
    }

    private void QueueAttach()
    {
        if (_queued || _disposed) return;
        _queued = true;
        _dispatcher.BeginInvoke(() =>
        {
            _queued = false;
            if (_disposed) return;
            Attach(); Changed?.Invoke(false);
        }, DispatcherPriority.Background);
    }
    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string id) { if (flow == DataFlow.Render && role == Role.Multimedia) QueueAttach(); }
    void IMMNotificationClient.OnDeviceStateChanged(string id, DeviceState state) { }
    void IMMNotificationClient.OnDeviceAdded(string id) { }
    void IMMNotificationClient.OnDeviceRemoved(string id) { }
    void IMMNotificationClient.OnPropertyValueChanged(string id, PropertyKey key) { }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered) { try { _devices.UnregisterEndpointNotificationCallback(this); } catch (COMException) { } _registered = false; }
        Detach(); _devices.Dispose();
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] private class PolicyConfigClient { }
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int Unused1(); [PreserveSig] int Unused2(); [PreserveSig] int Unused3(); [PreserveSig] int Unused4(); [PreserveSig] int Unused5();
        [PreserveSig] int Unused6(); [PreserveSig] int Unused7(); [PreserveSig] int Unused8(); [PreserveSig] int Unused9(); [PreserveSig] int Unused10();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
