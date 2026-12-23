using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Core.Auras.Screen;

/// <summary>One captured picture of the game window: 32-bit BGRA rows, <paramref name="Stride"/> bytes apart.</summary>
public sealed record Frame(byte[] Bgra, int Width, int Height, int Stride)
{
    /// <summary>A copy of the part of the frame a fraction region covers, clamped to the frame.</summary>
    public Frame Crop(OcrRegion r) => Crop(r.ToPixels(0, 0, Width, Height));

    /// <summary>A copy of a pixel box, clamped to the frame.</summary>
    public Frame Crop((int X, int Y, int W, int H) box)
    {
        var (x, y, w, h) = box;
        x = Math.Clamp(x, 0, Width);
        y = Math.Clamp(y, 0, Height);
        w = Math.Clamp(w, 0, Width - x);
        h = Math.Clamp(h, 0, Height - y);
        var px = new byte[w * h * 4];
        for (var row = 0; row < h; row++) Buffer.BlockCopy(Bgra, (y + row) * Stride + x * 4, px, row * w * 4, w * 4);
        return new Frame(px, w, h, w * 4);
    }

    /// <summary>The pixel's (b, g, r).</summary>
    public (byte B, byte G, byte R) At(int x, int y)
    {
        var i = y * Stride + x * 4;
        return (Bgra[i], Bgra[i + 1], Bgra[i + 2]);
    }
}
