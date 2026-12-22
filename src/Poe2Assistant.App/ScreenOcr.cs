using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Poe2Assistant.App.Win32;
using Poe2Assistant.Core.Auras.Screen;
using Poe2Assistant.Core.Ocr;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Poe2Assistant.App;

/// <summary>
/// One keypress, one screenshot of the Character panel region, read with Windows' built-in OCR. Reads pixels only;
/// nothing is sent to the game.
/// </summary>
static class ScreenOcr
{
    /// <summary>OCR text of the region, or null when the PoE2 window isn't found (not running or minimised).</summary>
    public static async Task<string?> CaptureAndReadAsync(OcrRegion region)
    {
        if (NativeMethods.FindGameWindow() is not { } game) return null;
        var r = game.Rect;
        var (x, y, w, h) = region.ToPixels(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        if (w <= 0 || h <= 0) return null;

        using var png = new MemoryStream();
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
            bmp.Save(png, ImageFormat.Png);
        }
        return await ReadPngAsync(png);
    }

    /// <summary>
    /// OCR text of a frame already captured on a key press (no new screen read). Throws
    /// <see cref="InvalidOperationException"/> when Windows has no OCR language installed.
    /// </summary>
    public static async Task<string> ReadAsync(Frame f)
    {
        if (f.Width <= 0 || f.Height <= 0) return "";
        using var png = new MemoryStream();
        var pin = GCHandle.Alloc(f.Bgra, GCHandleType.Pinned);
        try
        {
            using var bmp = new Bitmap(f.Width, f.Height, f.Stride, PixelFormat.Format32bppArgb, pin.AddrOfPinnedObject());
            bmp.Save(png, ImageFormat.Png);
        }
        finally { pin.Free(); }
        return await ReadPngAsync(png);
    }

    static async Task<string> ReadPngAsync(MemoryStream png)
    {
        png.Position = 0;
        var decoder = await BitmapDecoder.CreateAsync(png.AsRandomAccessStream());
        using var soft = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
                     ?? OcrEngine.TryCreateFromUserProfileLanguages()
                     ?? throw new InvalidOperationException("Windows OCR is not available: add the English language pack in Windows Settings");
        var result = await engine.RecognizeAsync(soft);
        return OcrRows.Join(result.Lines.SelectMany(l => l.Words)
            .Select(word => (word.Text, word.BoundingRect.X, word.BoundingRect.Y, word.BoundingRect.Height)));
    }
}
