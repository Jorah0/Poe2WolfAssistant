using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Poe2Assistant.Core.Tree;

/// <summary>
/// Downloads PoB-PoE2's tree.json for a tree version and caches it with its ETag, so each start re-checks cheaply
/// for a newer copy. Offline or missing versions fall back to the cache.
/// </summary>
public sealed class TreeDataStore(HttpClient http, string cacheDir)
{
    const string UrlFormat = "https://raw.githubusercontent.com/PathOfBuildingCommunity/PathOfBuilding-PoE2/dev/src/TreeData/{0}/tree.json";

    public async Task<(PassiveTree Tree, string? Warning)> GetAsync(string treeVersion, CancellationToken ct)
    {
        // The version comes from shared PoB codes: it goes into a path and a URL, so only "0_4"-shaped values pass.
        if (!System.Text.RegularExpressions.Regex.IsMatch(treeVersion, @"^\d{1,3}_\d{1,3}$"))
            throw new InvalidOperationException($"unknown tree version '{treeVersion}'");
        Directory.CreateDirectory(cacheDir);
        var file = Path.Combine(cacheDir, treeVersion + ".json");
        var etagFile = Path.Combine(cacheDir, treeVersion + ".etag");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, string.Format(CultureInfo.InvariantCulture, UrlFormat, treeVersion));
            if (File.Exists(file) && File.Exists(etagFile) && EntityTagHeaderValue.TryParse(File.ReadAllText(etagFile), out var tag))
                req.Headers.IfNoneMatch.Add(tag);
            using var resp = await http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return await Fallback(treeVersion);
            if (resp.IsSuccessStatusCode)
            {
                var tmp = file + ".tmp";
                await File.WriteAllBytesAsync(tmp, await resp.Content.ReadAsByteArrayAsync(ct), ct);
                await Load(tmp); // never cache a broken download
                File.Move(tmp, file, overwrite: true);
                if (resp.Headers.ETag is { } etag) File.WriteAllText(etagFile, etag.ToString());
                else File.Delete(etagFile);
            }
            // 304 or other errors: use the cache below.
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { } // timeout

        return File.Exists(file) ? (await Load(file), null) : await Fallback(treeVersion);
    }

    async Task<(PassiveTree, string?)> Fallback(string wanted)
    {
        var best = Directory.EnumerateFiles(cacheDir, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(v => v != wanted && v!.Split('_') is [var a, var b] && int.TryParse(a, out _) && int.TryParse(b, out _))
            .OrderByDescending(v => int.Parse(v!.Split('_')[0])).ThenByDescending(v => int.Parse(v!.Split('_')[1]))
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"Passive tree data {wanted} is not available and nothing is cached.");
        return (await Load(Path.Combine(cacheDir, best + ".json")), $"tree data {wanted} not found, using {best}");
    }

    // off the caller's (UI) thread: parsing the 2.4 MB file takes 0.1 to 0.4 s
    static Task<PassiveTree> Load(string file) => Task.Run(() => { using var f = File.OpenRead(file); return PassiveTree.Load(f); });
}
