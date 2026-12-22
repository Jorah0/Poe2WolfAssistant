using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Poe2Assistant.Core.Guides;

namespace Poe2Assistant.Core.Agent;

public sealed record Release(string Version, string PageUrl, string? InstallerUrl);

public sealed record UpdateFindings(IReadOnlyList<AgentTrigger> Triggers, Guide? NewGuide, Release? NewRelease, IReadOnlyList<string> Errors);

/// <summary>
/// Looks for updates: new PoE2 patch notes, new passive-tree data in Path of Building, a changed guide and a newer
/// release of this app. The first check only records what exists, so old news is never reported.
/// </summary>
public sealed partial class UpdateMonitor(HttpClient http, AgentState state, string appVersion, string? coachStampPath = null)
{
    public const string CoachStaleLine = "PoE2 Coach was built before this patch; it refreshes automatically when the game is closed.";

    public const string TreeVersionsUrl = "https://api.github.com/repos/PathOfBuildingCommunity/PathOfBuilding-PoE2/contents/src/TreeData";
    const long MaxJson = 1024 * 1024;
    const int MaxPatchesPerCheck = 3;

    public async Task<UpdateFindings> CheckAsync(Guide? guide, Func<string, CancellationToken, Task<Guide>>? loadGuide, string? releaseFeed, CancellationToken ct)
    {
        var triggers = new List<AgentTrigger>();
        var errors = new List<string>();

        try
        {
            var threads = await PatchFeed.FetchAsync(http, ct);
            if (state.LastPatchPage is { } last)
            {
                var coach = coachStampPath is null ? null : Advising.CoachStamp.Read(coachStampPath);
                foreach (var t in threads.Where(t => t.Id > last && PatchFeed.ChangesGame(t.Title)).Take(MaxPatchesPerCheck).Reverse())
                {
                    var full = await PatchFeed.WithTextAsync(http, t, ct);
                    var stale = coach?.PatchThreadId is { } built && full.Id > built ? "\n\n" + CoachStaleLine : "";
                    triggers.Add(new(TriggerKind.Patch, "New PoE2 patch: " + full.Title, PatchFacts(full) + stale, full.Url));
                    state.LatestPatch = PatchSummary.From(full); // oldest first, so the newest wins
                }
            }
            if (threads.Count > 0) state.LastPatchPage = Math.Max(state.LastPatchPage ?? 0, threads[0].Id);
        }
        catch (Exception e) when (IsFeedError(e)) { errors.Add("Patch notes: " + e.Message); }

        try
        {
            var dirs = JsonNode.Parse(await Web.GetTextAsync(http, TreeVersionsUrl, MaxJson, ct)) as JsonArray ?? [];
            var latest = dirs.Where(d => d?["type"]?.GetValue<string>() == "dir").Select(d => d?["name"]?.GetValue<string>())
                .OfType<string>().Where(n => TreeVersionRe().IsMatch(n)).MaxBy(TreeKey);
            var known = state.TreeVersion is { } v && TreeVersionRe().IsMatch(v) ? v : null; // unreadable → baseline again
            if (latest is not null && (known is null || TreeKey(latest) > TreeKey(known)))
            {
                if (known is not null)
                    triggers.Add(new(TriggerKind.Patch, $"Path of Building has new passive tree data ({latest})",
                        $"Path of Building for PoE2 published passive tree data {latest} (was {known}). The player should update Path of Building, re-import the character and paste the new PoB code."));
                state.TreeVersion = latest;
            }
        }
        catch (Exception e) when (IsFeedError(e)) { errors.Add("Tree data: " + e.Message); }

        Guide? newGuide = null;
        if (guide?.Source is { } source && loadGuide is not null)
        {
            try
            {
                var fresh = await loadGuide(source, ct);
                if (GuideDiff.Describe(guide, fresh) is { } changes)
                {
                    newGuide = fresh;
                    triggers.Add(new(TriggerKind.Guide, $"Guide updated by its author: {guide.Title}", $"{guide.Title} ({source}) changed:\n{changes}"));
                }
            }
            catch (Exception e) when (e is GuideException || IsFeedError(e)) { errors.Add("Guide: " + e.Message); }
        }

        Release? release = null;
        if (!string.IsNullOrWhiteSpace(releaseFeed))
        {
            try
            {
                if (ParseRelease(await Web.GetTextAsync(http, releaseFeed, MaxJson, ct)) is { } r && IsNewer(r.Version, appVersion))
                {
                    release = r;
                    if (state.ReleaseNotified != r.Version)
                    {
                        triggers.Add(new(TriggerKind.App, $"PoE2 Assistant {r.Version} is available (tray icon → Install update)", r.PageUrl));
                        state.ReleaseNotified = r.Version;
                    }
                }
            }
            catch (Exception e) when (IsFeedError(e)) { errors.Add("App update: " + e.Message); }
        }

        return new(triggers, newGuide, release, errors);
    }

    /// <summary>A GitHub "releases/latest" answer: the tag without its "v", the page, and the first .exe asset.</summary>
    public static Release? ParseRelease(string json)
    {
        var root = JsonNode.Parse(json);
        if (root?["tag_name"]?.GetValue<string>() is not { } tag) return null;
        var exe = (root["assets"] as JsonArray ?? []).Select(a => a?["browser_download_url"]?.GetValue<string>())
            .FirstOrDefault(u => u?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true);
        return new Release(tag.TrimStart('v', 'V'), root["html_url"]?.GetValue<string>() ?? "", exe);
    }

    public static bool IsNewer(string tag, string current) =>
        Version.TryParse(tag.TrimStart('v', 'V'), out var a) && Version.TryParse(current, out var b) && a > b;

    /// <summary>A feed that answered with something unexpected (an HTML challenge page, a changed shape).</summary>
    static bool IsFeedError(Exception e) => e is FetchException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException;

    static Version TreeKey(string v) => Version.Parse(v.Replace('_', '.'));

    const int MaxPatchText = 6000;

    /// <summary>The patch's own text, cut for a small model; the rest stays reachable through read_page with find.</summary>
    static string PatchFacts(PatchThread t) =>
        $"{t.Title}\n{t.Url}\n\n" + (t.Text.Length <= MaxPatchText ? t.Text
            : t.Text[..MaxPatchText] + $"\n… ({t.Text.Length:N0} characters in all: use read_page on {t.Url} with find set to this build's skills and gems for the rest)");

    [GeneratedRegex(@"^\d{1,3}_\d{1,3}$")] private static partial Regex TreeVersionRe();
}

/// <summary>What a guide's author changed between two versions, stage by stage. Null when the stages are the same.</summary>
public static class GuideDiff
{
    public static string? Describe(Guide old, Guide neu)
    {
        var lines = new List<string>();
        foreach (var s in neu.Stages)
        {
            if (old.Stages.FirstOrDefault(o => o.Name == s.Name) is not { } o) { lines.Add("new stage: " + s.Name); continue; }
            var parts = new List<string>();
            int added = s.Nodes.Except(o.Nodes).Count(), removed = o.Nodes.Except(s.Nodes).Count();
            if (added + removed > 0) parts.Add($"+{added} / -{removed} passives");
            if (s.Gems.Except(o.Gems).ToList() is { Count: > 0 } ga) parts.Add("gems added: " + string.Join(", ", ga));
            if (o.Gems.Except(s.Gems).ToList() is { Count: > 0 } gr) parts.Add("gems removed: " + string.Join(", ", gr));
            var gear = s.Items.Except(o.Items).Concat(o.Items.Except(s.Items)).Select(i => i.Slot).Distinct().ToList();
            if (gear.Count > 0) parts.Add("gear changed: " + string.Join(", ", gear));
            if (parts.Count > 0) lines.Add($"{s.Name}: {string.Join("; ", parts)}");
        }
        lines.AddRange(old.Stages.Where(o => neu.Stages.All(s => s.Name != o.Name)).Select(o => "stage removed: " + o.Name));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}
