using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Winisland.Island;

/// <summary>What was chosen: the screen, the rectangle inside it in real pixels, and how it looked.</summary>
internal sealed record Region(Forms.Screen Screen, Int32Rect Area, BitmapSource Picture);

/// <summary>
/// Freezes the screens, dims them and lets the person draw a rectangle, like the
/// Windows snipping tool. Esc or the right button cancels.
/// </summary>
internal sealed class RegionPicker
{
    private readonly List<Pane> _panes = new();
    private readonly TaskCompletionSource<Region?> _done = new();
    private readonly IntPtr _before = ClipService.GetForegroundWindow();
    private static RegionPicker? _open;

    public static Task<Region?> Pick(string hint)
    {
        if (_open is not null) return Task.FromResult<Region?>(null);
        _open = new RegionPicker(hint); return _open._done.Task;
    }

    private RegionPicker(string hint)
    {
        foreach (var screen in Forms.Screen.AllScreens) _panes.Add(new Pane(screen, Shot(screen.Bounds), hint, Finish));
        foreach (var pane in _panes) pane.Show();
        var pointer = Forms.Cursor.Position; var here = _panes.FirstOrDefault(pane => pane.Screen.Bounds.Contains(pointer)) ?? _panes[0];
        here.Activate(); here.Focus();
    }
    private void Finish(Region? region)
    {
        if (_done.Task.IsCompleted) return;
        _open = null; foreach (var pane in _panes) pane.Close();
        if (_before != IntPtr.Zero) SetForegroundWindow(_before);
        _done.SetResult(region);
    }
    internal static void DebugPick(int x, int y, int width, int height)
    {
        if (_open is not { } open) return;
        var pane = open._panes[0]; open.Finish(width == 0 ? null : new Region(pane.Screen, new Int32Rect(x, y, width, height), pane.Picture));
    }

    /// <summary>The screen as it is now, in real pixels.</summary>
    public static BitmapSource Shot(System.Drawing.Rectangle bounds)
    {
        using var bitmap = new System.Drawing.Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap)) graphics.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
        var data = bitmap.LockBits(new(0, 0, bounds.Width, bounds.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try { var picture = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * bounds.Height, data.Stride); picture.Freeze(); return picture; }
        finally { bitmap.UnlockBits(data); }
    }

    private sealed class Pane : Window
    {
        public Forms.Screen Screen { get; }
        public BitmapSource Picture { get; }
        private readonly Veil _veil;
        private readonly Action<Region?> _finish;
        private System.Drawing.Point? _from;

        public Pane(Forms.Screen screen, BitmapSource picture, string hint, Action<Region?> finish)
        {
            Screen = screen; Picture = picture; _finish = finish;
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; Background = Brushes.Black; Cursor = Cursors.Cross; Title = "Elige una zona";
            WindowStartupLocation = WindowStartupLocation.Manual; Content = _veil = new Veil(picture, hint);
            SourceInitialized += (_, _) => Place(); Loaded += (_, _) => Place();
            MouseLeftButtonDown += (_, _) => { _from = Forms.Cursor.Position; CaptureMouse(); };
            MouseMove += (_, _) => { if (_from is not null) _veil.Mark(Local(Chosen())); };
            MouseLeftButtonUp += (_, _) =>
            {
                if (_from is null) return;
                var chosen = Chosen(); _from = null; ReleaseMouseCapture();
                if (chosen.Width < 6 || chosen.Height < 6) { _veil.Mark(null); return; }
                _finish(new Region(Screen, new Int32Rect(chosen.X - Screen.Bounds.X, chosen.Y - Screen.Bounds.Y, chosen.Width, chosen.Height), Picture));
            };
            MouseRightButtonDown += (_, _) => _finish(null);
            KeyDown += (_, args) => { if (args.Key == Key.Escape) _finish(null); };
        }
        private void Place() => SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), Screen.Bounds.X, Screen.Bounds.Y, Screen.Bounds.Width, Screen.Bounds.Height, 0x0040);
        // Real pixels all the way: mixed scaling between monitors cannot shift the result.
        private System.Drawing.Rectangle Chosen()
        {
            var (a, b) = (_from!.Value, Forms.Cursor.Position);
            return System.Drawing.Rectangle.Intersect(Screen.Bounds, System.Drawing.Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        }
        private Rect Local(System.Drawing.Rectangle area)
        {
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            return new Rect((area.X - Screen.Bounds.X) / scale, (area.Y - Screen.Bounds.Y) / scale, area.Width / scale, area.Height / scale);
        }
    }

    private sealed class Veil : FrameworkElement
    {
        private static readonly Brush Dim = Ink.Solid(Color.FromArgb(120, 0, 0, 0));
        private readonly BitmapSource _picture; private readonly string _hint; private Rect? _mark;
        public Veil(BitmapSource picture, string hint) { _picture = picture; _hint = hint; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor); }
        public void Mark(Rect? mark) { _mark = mark; InvalidateVisual(); }
        protected override void OnRender(DrawingContext context)
        {
            var all = new Rect(0, 0, ActualWidth, ActualHeight); context.DrawImage(_picture, all);
            if (_mark is { } mark)
            {
                context.DrawGeometry(Dim, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(mark, 4, 4)));
                context.DrawRoundedRectangle(null, new Pen(Brushes.White, 1.5), mark, 4, 4); return;
            }
            context.DrawRectangle(Dim, null, all);
            var text = new FormattedText(_hint, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Fonts.Ui, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 14, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var plate = new Rect((ActualWidth - text.Width) / 2 - 18, 60, text.Width + 36, 38);
            context.DrawRoundedRectangle(Ink.Solid(Color.FromArgb(230, 20, 20, 22)), null, plate, 19, 19); context.DrawText(text, new Point(plate.X + 18, plate.Y + (38 - text.Height) / 2));
        }
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}
