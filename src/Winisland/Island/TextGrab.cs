using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Winisland.Island;

internal readonly record struct ReadLine(string Text, double Top, double Bottom, double Left);

/// <summary>Reads the words in a picture with the recogniser built into Windows. Nothing leaves the PC.</summary>
internal static class TextGrab
{
    public static async Task<string> Read(BitmapSource picture, Int32Rect area)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(found => found is not null)
            ?? throw new InvalidOperationException("Windows no tiene ningún idioma para leer texto");
        BitmapSource cut = new CroppedBitmap(picture, area);
        // Screen letters are small for it. Twice the size reads far better, and a margin saves the ones at the edge.
        var scale = Math.Min(area.Height < 1100 && area.Width < 2400 ? 2.0 : 1, (OcrEngine.MaxImageDimension - 80.0) / Math.Max(area.Width, area.Height));
        const int margin = 24; int width = (int)(area.Width * scale) + margin * 2, height = (int)(area.Height * scale) + margin * 2;
        var pixel = new byte[4]; cut.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        var visual = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(pixel[2], pixel[1], pixel[0])), null, new Rect(0, 0, width, height));
            context.DrawImage(cut, new Rect(margin, margin, area.Width * scale, area.Height * scale));
        }
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); target.Render(visual);
        var bytes = new byte[width * height * 4]; target.CopyPixels(bytes, width * 4, 0);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        return Join(result.Lines.Select(line => new ReadLine(line.Text, line.Words.Min(word => word.BoundingRect.Top), line.Words.Max(word => word.BoundingRect.Bottom), line.Words.Min(word => word.BoundingRect.Left))).ToArray());
    }

    /// <summary>Lines top to bottom, those at one height on one line, and a blank line where the picture had a gap.</summary>
    internal static string Join(ReadLine[] lines)
    {
        if (lines.Length == 0) return "";
        var height = lines.Select(line => line.Bottom - line.Top).OrderBy(size => size).ElementAt(lines.Length / 2);
        var rows = new List<List<ReadLine>>();
        foreach (var line in lines.OrderBy(line => line.Top + line.Bottom))
        {
            var middle = (line.Top + line.Bottom) / 2;
            if (rows.Count > 0 && Math.Abs(rows[^1].Average(one => (one.Top + one.Bottom) / 2) - middle) < height * 0.45) rows[^1].Add(line); else rows.Add(new() { line });
        }
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0) text.Append(rows[i].Min(line => line.Top) - rows[i - 1].Max(line => line.Bottom) > height * 1.3 ? "\n\n" : "\n");
            text.Append(string.Join("  ", rows[i].OrderBy(line => line.Left).Select(line => line.Text.Trim())));
        }
        return text.ToString();
    }

    /// The clipboard can be busy for a moment with another app.
    public static async Task<bool> Copy(string text)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try { Clipboard.SetDataObject(text, true); return true; } catch (System.Runtime.InteropServices.COMException) { await Task.Delay(60); }
        }
        return false;
    }
}
