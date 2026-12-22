using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Poe2Assistant.Core.Auras.Screen;

namespace Poe2Assistant.App;

/// <summary>
/// Writes one reference shot: the <see cref="GameFrameSampler"/>'s frame as a PNG plus the last lines of Client.txt
/// beside it. The caller took the frame on a key press (GGG policy); this only writes files, off the UI thread.
/// </summary>
static class ReferenceCapture
{
    /// <summary>The frame's pixels copied now (the sampler reuses its buffer), written later by <see cref="SaveAsync"/>.</summary>
    public static Frame Copy(Frame f) => f with { Bgra = f.Bgra[..(f.Stride * f.Height)] };

    public static Task SaveAsync(Frame frame, string pngPath, string? clientLog, IEnumerable<string> toDelete) => Task.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        using (var bmp = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb))
        {
            var data = bmp.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (var y = 0; y < frame.Height; y++)
                    Marshal.Copy(frame.Bgra, y * frame.Stride, data.Scan0 + y * data.Stride, frame.Width * 4);
            }
            finally { bmp.UnlockBits(data); }
            bmp.Save(pngPath, ImageFormat.Png);
        }
        if (clientLog is not null && File.Exists(clientLog))
            File.WriteAllLines(LogFor(pngPath), LastLines(clientLog, 300));
        // best effort: a stale shot held open (e.g. in a viewer) stays until a later press prunes it; the new one is saved
        foreach (var old in toDelete.SelectMany(p => new[] { p, LogFor(p) }))
        {
            try { File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    });

    /// <summary><c>play-140309-3840x2160.png</c> → <c>play-140309.log</c> in the same folder.</summary>
    static string LogFor(string png) =>
        Path.Combine(Path.GetDirectoryName(png)!, string.Join('-', Path.GetFileNameWithoutExtension(png).Split('-').Take(2)) + ".log");

    /// <summary>The end of a log the game is still writing (Client.txt can be hundreds of MB): read only its last 256 KB.</summary>
    static IEnumerable<string> LastLines(string path, int count)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Seek(Math.Max(0, fs.Length - 256 * 1024), SeekOrigin.Begin);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        var lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.TakeLast(count);
    }
}
