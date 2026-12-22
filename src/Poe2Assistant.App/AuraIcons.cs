using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Poe2Assistant.Core;

namespace Poe2Assistant.App;

/// <summary>
/// The wiki icons on the aura tiles. Each icon is downloaded once from poe2wiki.net into
/// <c>%LOCALAPPDATA%\Poe2Assistant\icons\</c>; until it is there (or when the download fails) the tile keeps its glyph.
/// </summary>
// ponytail: one try per icon per run; a failed download waits for the next start.
sealed class AuraIcons(HttpClient http, string folder)
{
    const long MaxBytes = 512 * 1024; // a wiki status icon is a few KB
    readonly ConcurrentDictionary<string, ImageSource?> _loaded = new();
    readonly ConcurrentDictionary<string, byte> _tried = new();

    /// <summary>The icon (a poe2wiki file name like "Ignited status icon.png"), or null while it isn't cached yet.</summary>
    public ImageSource? Image(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon) || Path.GetFileName(icon) != icon || icon.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        if (_loaded.TryGetValue(icon, out var img)) return img;
        var path = Path.Combine(folder, icon);
        if (File.Exists(path))
        {
            if (Load(path) is { } loaded) return _loaded[icon] = loaded;
            Discard(path); // not a picture (say a saved error page): drop it so the next download replaces it
        }
        if (_tried.TryAdd(icon, 0)) _ = DownloadAsync(icon, path);
        return null;
    }

    static void Discard(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the glyph stays; retried next run
    }

    async Task DownloadAsync(string icon, string path)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var url = "https://www.poe2wiki.net/wiki/Special:FilePath/" + Uri.EscapeDataString(icon.Replace(' ', '_'));
            var part = path + ".part";
            await Web.DownloadAsync(http, url, part, MaxBytes, CancellationToken.None);
            File.Move(part, path, overwrite: true);
        }
        catch (Exception e) when (e is FetchException or IOException or UnauthorizedAccessException) { } // the glyph stays
    }

    /// <summary>A frozen image (usable from any thread), or null when the file isn't a picture.</summary>
    static ImageSource? Load(string path)
    {
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad; // reads the file now and lets it go
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or FileFormatException) { return null; }
    }
}
