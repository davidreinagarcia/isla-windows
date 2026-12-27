using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>Lets something in the island be dragged into another app, with its picture under the pointer.</summary>
internal static class DragOut
{
    /// A drag that started here is under way, so the island must not offer to catch it.
    public static bool Active { get; private set; }

    public static void Enable(FrameworkElement element, Func<IDataObject?> pack, Action<DragDropEffects>? done = null, Func<object, bool>? from = null,
        Func<ImageSource?>? ghost = null, Func<DragDropEffects>? allowed = null)
    {
        Point? start = null;
        element.PreviewMouseLeftButtonDown += (_, args) => start = from is null || from(args.OriginalSource) ? args.GetPosition(element) : null;
        element.PreviewMouseLeftButtonUp += (_, _) => start = null;
        element.PreviewMouseMove += (_, args) =>
        {
            if (start is not { } origin || args.LeftButton != MouseButtonState.Pressed) return;
            var now = args.GetPosition(element);
            if (Math.Abs(now.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            if (pack() is not { } data) return;
            args.Handled = true; Mouse.Capture(null);
            Active = true;
            var picture = ghost?.Invoke(); var follower = picture is null ? null : new Ghost(picture);
            GiveFeedbackEventHandler follow = (_, _) => follower?.Follow();
            var opacity = element.Opacity;
            var effect = DragDropEffects.None;
            try
            {
                follower?.Show(); follower?.Follow(); element.GiveFeedback += follow;
                // It has been picked up: it is no longer lying there.
                if (follower is not null) element.Opacity = 0.35;
                effect = DragDrop.DoDragDrop(element, data, allowed?.Invoke() ?? DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            }
            catch (COMException ex) { Log.Error("Drag out of the island", ex); }
            finally { Active = false; element.GiveFeedback -= follow; element.Opacity = opacity; follower?.Close(); }
            done?.Invoke(effect);
        };
    }

    /// <summary>The thing being dragged. Clicks and drops pass straight through it.</summary>
    private sealed class Ghost : Window
    {
        private IntPtr _handle;
        public Ghost(ImageSource picture)
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = null; ShowInTaskbar = false; ShowActivated = false; Topmost = true; IsHitTestVisible = false; ResizeMode = ResizeMode.NoResize;
            var ratio = picture.Width / Math.Max(1, picture.Height); double width = ratio >= 1.4 ? 150 : 96 * ratio, height = width / ratio;
            Width = width + 32; Height = height + 32; Left = Top = -10000;
            var fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(fill, BitmapScalingMode.HighQuality);
            var scale = new ScaleTransform(0.7, 0.7);
            Content = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(10), Background = fill, Opacity = 0.92, RenderTransform = scale, RenderTransformOrigin = new Point(0, 0), Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Direction = 270, Opacity = 0.4 } };
            new SpringValue(0.7, value => scale.ScaleX = scale.ScaleY = value, 0.002).To(1, Motion.Grow);
            SourceInitialized += (_, _) => { _handle = new WindowInteropHelper(this).Handle; SetWindowLongW(_handle, -20, GetWindowLongW(_handle, -20) | 0x20 | 0x80 | 0x08000000); }; // see-through to input, no taskbar, never active
        }
        public void Follow()
        {
            if (_handle != IntPtr.Zero && GetCursorPos(out var at)) SetWindowPos(_handle, new IntPtr(-1), at.X + 2, at.Y + 6, 0, 0, 0x0001 | 0x0010);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
