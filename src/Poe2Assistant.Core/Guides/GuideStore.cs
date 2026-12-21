using System.Text.Json;

namespace Poe2Assistant.Core.Guides;

/// <summary>
/// A character's guide folder: guide.json (what the player loaded, so it works offline) plus any .txt/.md files the
/// player dropped in, read again on every load (links inside them are followed).
/// </summary>
public static class GuideStore
{
    public const string FileName = "guide.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Save(Guide g, string dir)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(g, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public static async Task<Guide?> LoadAsync(string dir, GuideLoader loader, CancellationToken ct)
    {
        if (!Directory.Exists(dir)) return null;
        Guide? g = null;
        var path = Path.Combine(dir, FileName);
        if (File.Exists(path))
        {
            try { g = JsonSerializer.Deserialize<Guide>(await File.ReadAllTextAsync(path, ct), Json); }
            catch (JsonException) { File.Move(path, path + ".bad", overwrite: true); }
        }

        foreach (var f in Directory.EnumerateFiles(dir).Where(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Order())
        {
            var text = await File.ReadAllTextAsync(f, ct);
            if (text.Trim().Length == 0) continue;
            var dropped = await loader.LoadAsync(text, ct);
            g = g is null ? dropped with { Title = Path.GetFileNameWithoutExtension(f) } : g.Merge(dropped);
        }
        return g;
    }
}
