using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Poe2Assistant.Core.Auras.Screen;

namespace Poe2Assistant.App;

/// <summary>
/// One picture of the whole game window per call, shared by every screen analyser. Pixels only: one
/// <c>CopyFromScreen</c> into a reused bitmap, copied into a reused buffer. Not thread-safe: one caller at a time.
/// </summary>
/// <remarks>
/// GGG's developer policy (pathofexile.com/developer/docs, checked 2026-12-21): "Reading from the screen or clipboard
/// may only be performed once per manual key press." So nothing may call <see cref="Capture"/> from a timer; each call
/// must come from one key press of the player's.
/// </remarks>
sealed class GameFrameSampler : IDisposable
{
    Bitmap? _bmp;
    byte[] _buffer = [];

    /// <summary>
    /// The game's client rect (screen pixels; may be negative on a second monitor) as a <see cref="Frame"/>, or null
    /// when the rect is empty or the screen can't be read (lock screen, UAC prompt). The frame's buffer is reused by
    /// the next call: read it before capturing again.
    /// </summary>
    public Frame? Capture((int L, int T, int R, int B) game)
    {
        int w = game.R - game.L, h = game.B - game.T;
        if (w <= 0 || h <= 0) return null;
        if (_bmp is null || _bmp.Width != w || _bmp.Height != h)
        {
            _bmp?.Dispose();
            _bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        }
        try
        {
            using (var g = Graphics.FromImage(_bmp)) g.CopyFromScreen(game.L, game.T, 0, 0, new Size(w, h));
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // secure desktop: nothing to read
        var data = _bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var stride = w * 4;
            if (_buffer.Length != stride * h) _buffer = new byte[stride * h];
            for (var y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, _buffer, y * stride, stride);
            return new Frame(_buffer, w, h, stride);
        }
        finally { _bmp.UnlockBits(data); }
    }

    public void Dispose() => _bmp?.Dispose();
}
