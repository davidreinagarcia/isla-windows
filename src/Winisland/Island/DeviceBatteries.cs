using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Winisland.Services;
using Panel = System.Windows.Controls.Panel;

namespace Winisland.Island;

internal sealed record BluetoothItem(string Address, string Name, int? Battery);

/// <summary>
/// Connected Bluetooth devices and the battery level Windows keeps for them.
/// Connections arrive as events. The level has none, so it is read again every
/// few minutes, and only while something that reports it is connected.
/// </summary>
internal sealed partial class DeviceBatteries : IDisposable
{
    private const string Connected = "System.Devices.Aep.IsConnected";
    private readonly Dispatcher _ui;
    private readonly List<DeviceWatcher> _watchers = new();
    private readonly Dictionary<string, DeviceInformation> _seen = new();
    private readonly HashSet<string> _fresh = new(), _low = new();
    private readonly DispatcherTimer _read = new();
    private int _ready;
    private bool _disposed;
    public IReadOnlyList<BluetoothItem> Items { get; private set; } = Array.Empty<BluetoothItem>();
    public event Action? Changed;
    public event Action<BluetoothItem>? Arrived;
    public event Action<BluetoothItem>? Low;

    public DeviceBatteries(Dispatcher ui)
    {
        _ui = ui; _read.Tick += (_, _) => Read();
        try
        {
            foreach (var selector in new[] { BluetoothDevice.GetDeviceSelectorFromPairingState(true), BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
            {
                var watcher = DeviceInformation.CreateWatcher(selector, new[] { Connected }, DeviceInformationKind.AssociationEndpoint); _watchers.Add(watcher);
                watcher.Added += (_, info) => On(() => { _seen[info.Id] = info; Moved(info); });
                watcher.Updated += (_, update) => On(() => { if (_seen.TryGetValue(update.Id, out var info)) { info.Update(update); Moved(info); } });
                watcher.Removed += (_, update) => On(() => { _seen.Remove(update.Id); Soon(1); });
                watcher.EnumerationCompleted += (_, _) => On(() => { _ready++; Soon(1); });
                watcher.Start();
            }
        }
        catch (Exception ex) { Log.Error("Watch Bluetooth", ex); }
    }
    private void On(Action run) { if (!_ui.HasShutdownStarted) _ui.BeginInvoke(() => { if (!_disposed) run(); }); }
    private static bool IsConnected(DeviceInformation info) => info.Properties.TryGetValue(Connected, out var value) && value is true;
    private void Moved(DeviceInformation info)
    {
        var address = AddressOf(info.Id);
        // Those already connected at the start are not news. The level takes a moment to follow.
        if (!IsConnected(info)) _fresh.Remove(address); else if (_ready >= _watchers.Count && Items.All(item => item.Address != address)) _fresh.Add(address);
        Soon(_ready < _watchers.Count ? 2 : IsConnected(info) ? 4 : 0.5);
    }
    private void Soon(double seconds) { _read.Stop(); _read.Interval = TimeSpan.FromSeconds(seconds); _read.Start(); }

    private async void Read()
    {
        _read.Stop();
        var here = _seen.Values.Where(IsConnected).Select(info => (Address: AddressOf(info.Id), info.Name)).Where(device => device.Address.Length > 0).DistinctBy(device => device.Address).ToArray();
        var levels = here.Length == 0 ? new() : await Task.Run(Levels);
        if (_disposed) return;
        Items = here.Select(device => new BluetoothItem(device.Address, device.Name, levels.TryGetValue(device.Address, out var level) ? level : null)).ToList();
        Changed?.Invoke();
        foreach (var item in Items)
        {
            if (_fresh.Remove(item.Address)) Arrived?.Invoke(item);
            if (item.Battery is null or > 25) _low.Remove(item.Address); else if (item.Battery <= 20 && _low.Add(item.Address)) Low?.Invoke(item);
        }
        if (Items.Any(item => item.Battery is not null)) Soon(300);
    }

    /// The twelve digits at the end of an endpoint, or after the last separator of a device path.
    internal static string AddressOf(string id) => Address().Matches(id) is { Count: > 0 } found ? found[^1].Value.Replace(":", "").ToUpperInvariant() : "";
    [GeneratedRegex(@"(?<![0-9A-Fa-f])(?:[0-9A-Fa-f]{12}|(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2})(?![0-9A-Fa-f])")] private static partial Regex Address();

    // The level lives on one of the nodes Windows makes for each device (hands-free for headsets, the device itself for LE).
    private static Dictionary<string, int> Levels()
    {
        var found = new Dictionary<string, int>(); var key = new PropertyKey { Id = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), Index = 2 };
        foreach (var root in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE", "BTHHFENUM" })
        {
            if (CM_Get_Device_ID_List_SizeW(out var length, root, 0x101) != 0 || length <= 1) continue; // one enumerator, present only
            var buffer = new char[length]; if (CM_Get_Device_ID_ListW(root, buffer, length, 0x101) != 0) continue;
            foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (AddressOf(id) is not { Length: > 0 } address || CM_Locate_DevNodeW(out var node, id, 0) != 0) continue;
                var value = new byte[4]; var size = 4;
                if (CM_Get_DevNode_PropertyW(node, key, out _, value, ref size, 0) == 0 && size == 1 && value[0] <= 100) found[address] = value[0];
            }
        }
        return found;
    }

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Id; public uint Index; }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_ID_List_SizeW(out int length, string filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, int length, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Locate_DevNodeW(out uint node, string id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, [Out] byte[] value, ref int size, int flags);

    internal void Pretend(params BluetoothItem[] items) { Items = items; Changed?.Invoke(); if (items.Length > 0) Arrived?.Invoke(items[0]); }

    public void Dispose()
    {
        _disposed = true; _read.Stop();
        foreach (var watcher in _watchers) try { if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop(); } catch (Exception ex) { Log.Error("Stop watching Bluetooth", ex); }
    }
}

/// <summary>One tile per connected device. The tab only exists while there is something to show.</summary>
internal sealed class DevicesCard : UniformRow, IIslandCard
{
    public event Action? LayoutChanged { add { } remove { } }
    public double? PreferredHeight => 88;
    private readonly DeviceBatteries _devices;
    private bool _visible;
    public DevicesCard(DeviceBatteries devices) { _devices = devices; Height = 88; _devices.Changed += Refresh; }
    public void SetVisible(bool visible) { if (_visible == visible) return; _visible = visible; if (visible) Refresh(); }
    private void Refresh()
    {
        if (!_visible) return;
        Children.Clear();
        foreach (var item in _devices.Items.OrderByDescending(item => item.Battery is not null).Take(3))
        {
            var many = _devices.Items.Count > 2; var side = many ? 32 : 40;
            var name = Glyphs.Label(item.Name, many ? 12 : 13, FontWeights.SemiBold); name.TextWrapping = TextWrapping.Wrap; name.MaxHeight = many ? 33 : 36; name.ToolTip = item.Name;
            var ring = new ProgressRing(side) { Thickness = many ? 3 : 3.5, Tint = item.Battery <= 20 ? Ink.Red : Ink.Focus }; ring.Set((item.Battery ?? 0) / 100.0, false);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(many ? 8 : 12, 0, 0, 0), Children = { name, Glyphs.Label(item.Battery is { } level ? $"{level} %" : many ? "Sin datos" : "Sin dato de batería", many ? 11.5 : 12, FontWeights.Normal, Ink.Secondary, true) } };
            var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition()); Grid.SetColumn(words, 1);
            row.Children.Add(new Grid { Children = { ring, Glyphs.Icon(DevicesCard.Glyph(item.Name), many ? 13 : 16) } }); row.Children.Add(words);
            Children.Add(new Border { Background = Ink.Fill, CornerRadius = new CornerRadius(14), Padding = many ? new Thickness(9, 0, 6, 0) : new Thickness(14, 0, 12, 0), Child = row });
        }
    }
    public static string Glyph(string name) => name.ToLowerInvariant() is var low && (low.Contains("mouse") || low.Contains("mx master") || low.Contains("ratón")) ? "" : low.Contains("keyboard") || low.Contains("teclado") || low.Contains("keys") ? "" : low.Contains("controller") || low.Contains("xbox") || low.Contains("dualsense") ? "" : low.Contains("phone") || low.Contains("pixel") || low.Contains("galaxy") ? "" : Glyphs.Headphones;
}

/// <summary>Children side by side, all as wide, eight points apart.</summary>
internal class UniformRow : Panel
{
    protected override Size MeasureOverride(Size size) { foreach (UIElement child in InternalChildren) child.Measure(new Size(Width1(size.Width), size.Height)); return new Size(size.Width, double.IsInfinity(size.Height) ? 0 : size.Height); }
    protected override Size ArrangeOverride(Size size) { double x = 0; foreach (UIElement child in InternalChildren) { child.Arrange(new Rect(x, 0, Width1(size.Width), size.Height)); x += Width1(size.Width) + 8; } return size; }
    private double Width1(double all) => Math.Max(0, (all - 8 * (InternalChildren.Count - 1)) / Math.Max(1, InternalChildren.Count));
}

internal sealed partial class IslandFeatures
{
    private DeviceBatteries _devices = null!;
    private void StartDevices()
    {
        _devices = new DeviceBatteries(_ui); _island.AddCard(IslandTab.Devices, new DevicesCard(_devices));
        void Show() => _island.SetAvailable(IslandTab.Devices, _settings.Current.DevicesOn && _devices.Items.Count > 0);
        Show(); _devices.Changed += Show;
        _devices.Arrived += item => { if (_settings.Current.DevicesOn) _island.Announce(new Notice(DevicesCard.Glyph(item.Name), Ink.FocusColor, item.Name, item.Battery is { } level ? $"Conectado · {level} %" : "Conectado", IslandTab.Devices, 3.2) { Progress = item.Battery / 100.0 }); };
        _devices.Low += item => { if (_settings.Current.DevicesOn) _island.Announce(new Notice(DevicesCard.Glyph(item.Name), System.Windows.Media.Color.FromRgb(255, 69, 58), item.Name, $"Le queda un {item.Battery} %", IslandTab.Devices, 6)); };
    }
    internal string DebugDevices(string what)
    {
        if (what == "sample") { _devices.Pretend(new("A", "WH-1000XM4", 80), new("B", "MX Master 3", 15), new("C", "Xbox Controller", null)); return "ok"; }
        return string.Join(" | ", _devices.Items.Select(item => $"{item.Name} {item.Battery}"));
    }
}
