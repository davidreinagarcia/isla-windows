using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>What the music views show: the Windows media session plus its app, artwork colour and glow.</summary>
internal sealed class NowPlaying : IDisposable
{
    private readonly MediaService _media;
    private readonly Dispatcher _dispatcher;
    private string _source = "", _trackKey = "";
    private ImageSource? _artwork;
    /// Set in private mode: says that something plays, but not what.
    public bool Concealed { get; set; }
    public MediaSnapshot Track => Concealed && _media.Current.HasSession ? _media.Current with { Title = "Título oculto", Artist = "", Album = "", Artwork = null } : _media.Current;
    internal string Trace => string.Join(" ## ", _media.Trace) + $" ## icon={ArtworkIsIcon} art={_artwork is not null}";
    public bool Active => _media.Current.HasSession;
    public bool FromSpotify => Active && _source.Contains("spotify", StringComparison.OrdinalIgnoreCase);
    public string AppName { get; private set; } = "";
    public BitmapSource? AppIcon { get; private set; }
    public ImageSource? Artwork => Concealed ? null : _artwork;
    public ImageSource? Glow { get => Concealed ? null : _glow; private set => _glow = value; }
    private ImageSource? _glow;
    private Color _accent = Colors.White;
    /// Browsers often send their own logo when a page has no picture.
    public bool ArtworkIsIcon { get; private set; }
    public Color Accent { get => Concealed ? Colors.White : _accent; private set => _accent = value; }
    public event Action? Changed;
    public event Action? TrackChanged;

    public NowPlaying(MediaService media, Dispatcher dispatcher)
    {
        _media = media; _dispatcher = dispatcher;
        _media.Changed += OnChanged;
    }

    public double Elapsed => _media.EstimatedPosition.TotalSeconds;
    public string Artist => string.IsNullOrWhiteSpace(Track.Artist) ? AppName : Track.Artist;

    private void OnChanged(object? sender, EventArgs args)
    {
        var track = _media.Current;
        if (track.Source != _source) { _source = track.Source; AppName = SourceApp.PlainName(_source); AppIcon = null; _ = LoadAppAsync(_source); }
        if (!ReferenceEquals(track.Artwork, _artwork)) ApplyArtwork(track.Artwork as BitmapSource);
        var key = track.HasSession && track.Title != "Not playing" ? $"{track.Source}\n{track.Title}\n{track.Artist}" : "";
        var first = _trackKey.Length == 0;
        var isNew = key.Length > 0 && key != _trackKey;
        // The first notification names the app only; wait for the song.
        if (key.Length == 0 && track.HasSession) { Changed?.Invoke(); return; }
        _trackKey = key;
        Changed?.Invoke();
        if (isNew && !first && track.IsPlaying) TrackChanged?.Invoke();
    }

    private void ApplyArtwork(BitmapSource? image)
    {
        _artwork = image;
        Accent = image is null ? Colors.White : ArtworkColor.Accent(image);
        ArtworkIsIcon = image is not null && BrowserVolumeBridge.IsBrowserSource(_source) && AppIcon is not null && ArtworkColor.LooksLike(image, AppIcon);
        Glow = image is null || ArtworkIsIcon ? null : ArtworkColor.Glow(image);
    }

    private async Task LoadAppAsync(string source)
    {
        var (name, icon) = await SourceApp.LoadAsync(source);
        if (source != _source) return;
        if (name.Length > 0) AppName = name;
        AppIcon = icon;
        ApplyArtwork(_artwork as BitmapSource);
        Changed?.Invoke();
    }

    public void OpenApp() => SourceApp.Open(_source);
    public void Toggle() => _ = _media.ToggleAsync();
    public void Next() => _ = _media.NextAsync();
    public void Previous() => _ = _media.PreviousAsync();
    public void Seek(double seconds) => _ = _media.SeekAsync(seconds);
    public void Dispose() => _media.Changed -= OnChanged;
}

internal static class ArtworkColor
{
    private static byte[] Pixels(BitmapSource image, int size)
    {
        var scaled = new TransformedBitmap(image, new ScaleTransform((double)size / image.PixelWidth, (double)size / image.PixelHeight));
        var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return pixels;
    }

    /// <summary>Average colour, lifted so it stays legible on black.</summary>
    public static Color Accent(BitmapSource image)
    {
        var pixels = Pixels(image, 16);
        double r = 0, g = 0, b = 0, total = 0;
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3] / 255.0;
            b += pixels[i] * alpha; g += pixels[i + 1] * alpha; r += pixels[i + 2] * alpha; total += alpha;
        }
        return total == 0 ? Colors.White : Lift(r / total / 255, g / total / 255, b / total / 255);
    }

    internal static Color Lift(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        var saturation = max == 0 ? 0 : delta / max;
        if (saturation < 0.12) return Color.FromRgb(235, 235, 235); // greyscale art: soft white
        var hue = max == r ? (g - b) / delta % 6 : max == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
        if (hue < 0) hue += 6;
        saturation = Math.Min(0.75, Math.Max(0.42, saturation * 1.15));
        var value = Math.Max(0.82, max);
        double Channel(double n)
        {
            var k = (n + hue) % 6;
            return value - value * saturation * Math.Max(0, Math.Min(k, Math.Min(4 - k, 1)));
        }
        return Color.FromRgb((byte)Math.Round(Channel(5) * 255), (byte)Math.Round(Channel(3) * 255), (byte)Math.Round(Channel(1) * 255));
    }

    /// <summary>True when two pictures are nearly the same in the middle, corners ignored.</summary>
    public static bool LooksLike(BitmapSource first, BitmapSource second)
    {
        var a = Pixels(first, 16); var b = Pixels(second, 16);
        if (a.Length != b.Length || a.Length != 1024) return false;
        var sum = 0;
        for (var y = 4; y < 12; y++) for (var x = 4; x < 12; x++) for (var c = 0; c < 3; c++)
            sum += Math.Abs(a[(y * 16 + x) * 4 + c] - b[(y * 16 + x) * 4 + c]);
        return sum / (64.0 * 3) < 34;
    }

    /// <summary>
    /// The artwork's colours bleeding softly behind it. Blurred once here, so
    /// drawing it later is only a small picture. Covers twice the artwork's size.
    /// </summary>
    public static BitmapSource Glow(BitmapSource image)
    {
        const int size = 48, inner = 24, offset = (size - inner) / 2;
        var source = Pixels(image, inner);
        if (source.Length != inner * inner * 4) return image;
        var canvas = new float[size * size * 4];
        for (var y = 0; y < inner; y++) for (var x = 0; x < inner; x++) for (var c = 0; c < 4; c++)
            canvas[((y + offset) * size + x + offset) * 4 + c] = source[(y * inner + x) * 4 + c] * (c == 3 ? 1 : source[(y * inner + x) * 4 + 3] / 255f);
        // Three box passes are close to a gaussian.
        for (var pass = 0; pass < 3; pass++) { canvas = Box(canvas, size, true); canvas = Box(canvas, size, false); }
        var pixels = new byte[canvas.Length];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)Math.Clamp(canvas[i], 0, 255);
        var result = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
        result.Freeze();
        return result;
    }

    private static float[] Box(float[] input, int size, bool horizontal)
    {
        const int radius = 5;
        var output = new float[input.Length];
        for (var y = 0; y < size; y++) for (var x = 0; x < size; x++) for (var c = 0; c < 4; c++)
        {
            float sum = 0;
            for (var k = -radius; k <= radius; k++)
            {
                var sx = horizontal ? x + k : x; var sy = horizontal ? y : y + k;
                if (sx >= 0 && sy >= 0 && sx < size && sy < size) sum += input[(sy * size + sx) * 4 + c];
            }
            output[(y * size + x) * 4 + c] = sum / (radius * 2 + 1);
        }
        return output;
    }
}

/// <summary>Finds the name and icon of the app behind a media session.</summary>
internal static class SourceApp
{
    private static readonly Dictionary<string, (string Name, BitmapSource? Icon)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] Browsers = { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "chromium", "comet" };

    public static bool IsBrowser(string source) => Browsers.Any(name => source.StartsWith(name, StringComparison.OrdinalIgnoreCase)
        || source.Contains('.' + name, StringComparison.OrdinalIgnoreCase)) || source.StartsWith("308046B0AF4A39CB", StringComparison.OrdinalIgnoreCase);

    public static string PlainName(string source)
    {
        var name = source.Split('!')[0];
        name = name[(Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/')) + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.Split('_')[0].Split('.')[^1];
    }

    public static Task<(string Name, BitmapSource? Icon)> LoadAsync(string source)
    {
        if (source.Length == 0) return Task.FromResult(("", (BitmapSource?)null));
        lock (Cache) if (Cache.TryGetValue(source, out var hit)) return Task.FromResult(hit);
        // Shell items want a single-threaded apartment of their own.
        var result = new TaskCompletionSource<(string, BitmapSource?)>();
        var worker = new System.Threading.Thread(() =>
        {
            var found = ("", (BitmapSource?)null);
            try
            {
                found = Read(@"shell:AppsFolder\" + source);
                if (found.Item2 is null && ExecutablePath(source) is { } path) { found = Read(path); found.Item1 = PlainName(source); }
            }
            catch (Exception ex) { Log.Error("Read media app icon", ex); }
            if (found.Item2 is not null) lock (Cache) { if (Cache.Count > 24) Cache.Clear(); Cache[source] = found; }
            result.SetResult(found);
        }) { IsBackground = true, Name = "Media app icon" };
        worker.SetApartmentState(System.Threading.ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    /// <summary>What Explorer would show for a file: a small preview, or its icon.</summary>
    public static Task<BitmapSource?> FileIconAsync(string path, int size = 64)
    {
        var key = size + "|" + path;
        lock (Cache) if (Cache.TryGetValue(key, out var hit)) return Task.FromResult(hit.Icon);
        var result = new TaskCompletionSource<BitmapSource?>();
        var worker = new System.Threading.Thread(() =>
        {
            BitmapSource? icon = null;
            try { icon = Read(path, size, 0).Item2; } catch (Exception ex) { Log.Error("Read file icon", ex); }
            if (icon is not null) lock (Cache) { if (Cache.Count > 60) Cache.Clear(); Cache[key] = ("", icon); }
            result.SetResult(icon);
        }) { IsBackground = true, Name = "File icon" };
        worker.SetApartmentState(System.Threading.ApartmentState.STA); worker.Start();
        return result.Task;
    }

    private static string? ExecutablePath(string source)
    {
        foreach (var process in Process.GetProcessesByName(PlainName(source)))
            using (process)
                try { if (process.MainModule?.FileName is { } path) return path; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return null;
    }

    private static (string, BitmapSource?) Read(string path, int size = 64, int flags = 4)
    {
        var id = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, id, out var item) < 0 || item is null) return ("", null);
        try
        {
            var name = item.GetDisplayName(0, out var text) >= 0 ? Marshal.PtrToStringUni(text) ?? "" : "";
            Marshal.FreeCoTaskMem(text);
            if (((IShellItemImageFactory)item).GetImage(new Size32 { Width = size, Height = size }, flags, out var bitmap) < 0) return (name, null);
            try { return (name, FromBitmap(bitmap)); }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    // CreateBitmapSourceFromHBitmap drops alpha, so copy the premultiplied pixels.
    private static BitmapSource? FromBitmap(IntPtr handle)
    {
        if (GetObjectW(handle, Marshal.SizeOf<DibSection>(), out var dib) == 0 || dib.Bits == IntPtr.Zero || dib.BitsPixel != 32)
        {
            var plain = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            plain.Freeze(); return plain;
        }
        var stride = dib.WidthBytes; var pixels = new byte[stride * dib.Height];
        Marshal.Copy(dib.Bits, pixels, 0, pixels.Length);
        if (dib.HeaderHeight > 0)
            for (int top = 0, bottom = dib.Height - 1; top < bottom; top++, bottom--)
                for (var i = 0; i < stride; i++) (pixels[top * stride + i], pixels[bottom * stride + i]) = (pixels[bottom * stride + i], pixels[top * stride + i]);
        var image = BitmapSource.Create(dib.Width, dib.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        image.Freeze();
        return image;
    }

    public static void Open(string source)
    {
        if (source.Length == 0) return;
        try
        {
            // A classic app is already running: bring its window forward instead of starting another.
            foreach (var process in Process.GetProcessesByName(PlainName(source)))
                using (process)
                    if (process.MainWindowHandle != IntPtr.Zero)
                    {
                        if (IsIconic(process.MainWindowHandle)) ShowWindow(process.MainWindowHandle, 9);
                        SetForegroundWindow(process.MainWindowHandle); return;
                    }
            var start = new ProcessStartInfo("explorer.exe"); start.ArgumentList.Add(@"shell:AppsFolder\" + source);
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Error("Open media app", ex); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Size32 { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct DibSection
    {
        public int Type, Width, Height, WidthBytes; public short Planes, BitsPixel; public IntPtr Bits;
        public int HeaderSize, HeaderWidth, HeaderHeight; public short HeaderPlanes, HeaderBits;
        public int Compression, SizeImage, XPels, YPels, Used, Important, Mask0, Mask1, Mask2; public IntPtr Section; public int Offset;
    }
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, in Guid handler, in Guid id, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(Size32 size, int flags, out IntPtr bitmap); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);
    [DllImport("gdi32.dll")] private static extern int GetObjectW(IntPtr handle, int size, out DibSection section);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
}
