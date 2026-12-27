using System;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace Winisland.Island;

/// <summary>
/// Averages what is on screen around the island into 8 by 2 colours, the only
/// thing kept. The island itself is left out, so its own glass never feeds back.
/// </summary>
internal static class BackdropSampler
{
    /// <summary>Screen pixels. The top row comes from beside the island, the bottom row from below it.</summary>
    public static Color[]? Read(int left, int top, int width, int height, int margin)
    {
        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        IntPtr memory = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            const int columns = IslandSurface.Columns;
            memory = CreateCompatibleDC(screen);
            var info = new BitmapInfo { Size = 40, Width = columns, Height = -2, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(memory, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero) return null;
            previous = SelectObject(memory, bitmap);
            SetStretchBltMode(memory, 4); // HALFTONE averages every source pixel.
            const int half = columns / 2;
            var ok = StretchBlt(memory, 0, 0, half, 1, screen, left - margin * 2, top, margin * 2, height, 0x00CC0020)
                & StretchBlt(memory, half, 0, half, 1, screen, left + width, top, margin * 2, height, 0x00CC0020)
                & StretchBlt(memory, 0, 1, columns, 1, screen, left, top + height, width, margin, 0x00CC0020);
            if (!ok) return null;
            GdiFlush();
            var raw = new byte[columns * 2 * 4];
            Marshal.Copy(bits, raw, 0, raw.Length);
            var colors = new Color[columns * 2];
            for (var i = 0; i < colors.Length; i++) colors[i] = Color.FromRgb(raw[i * 4 + 2], raw[i * 4 + 1], raw[i * 4]);
            return Soften(colors);
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // Neighbours bleed into each other, as they would under a wide blur.
    internal static Color[] Soften(Color[] colors)
    {
        const int columns = IslandSurface.Columns;
        var result = new Color[colors.Length];
        for (var i = 0; i < colors.Length; i++)
        {
            var row = i / columns * columns; var column = i - row;
            double r = 0, g = 0, b = 0, total = 0;
            for (var k = -2; k <= 2; k++)
            {
                var weight = 3 - Math.Abs(k);
                var c = colors[row + Math.Clamp(column + k, 0, columns - 1)];
                r += c.R * weight; g += c.G * weight; b += c.B * weight; total += weight;
            }
            result[i] = Color.FromRgb((byte)(r / total), (byte)(g / total), (byte)(b / total));
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, X, Y, Used, Important, Colors; }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int swidth, int sheight, uint operation);
}
