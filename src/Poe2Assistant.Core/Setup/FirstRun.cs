using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.Core.Setup;

/// <summary>One line of Ollama's /api/pull stream (github.com/ollama/ollama docs/api.md).</summary>
public sealed record PullProgress(string Status, double? Percent, string? Error, bool Done);

/// <summary>Installing Ollama and downloading its models for the first-run setup.</summary>
public static class OllamaSetup
{
    /// <summary>Ollama's own link; it redirects to the installer on Ollama's GitHub releases.</summary>
    public const string InstallerUrl = "https://ollama.com/download/OllamaSetup.exe";
    public const long MaxInstallerBytes = 4L << 30;

    public static PullProgress? ParsePull(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (r.TryGetProperty("error", out var err)) return new("error", null, err.GetString() ?? "unknown error", false);
            var status = r.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
            double? pct = r.TryGetProperty("total", out var t) && t.TryGetInt64(out var total) && total > 0
                && r.TryGetProperty("completed", out var c) && c.TryGetInt64(out var done) ? done * 100.0 / total : null;
            return new(status, pct, null, status == "success");
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Downloads <paramref name="model"/> into Ollama, reporting progress; throws with Ollama's reason on failure.</summary>
    public static async Task PullAsync(HttpClient http, string baseUrl, string model, IProgress<string> progress, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/api/pull") { Content = JsonContent.Create(new { model }) };
        HttpResponseMessage resp;
        try { resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException e) { throw new InvalidOperationException("Ollama is not running: install or start it first", e); }
        using (resp)
        {
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Ollama answered {(int)resp.StatusCode} for {model}");
            using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (ParsePull(line) is not { } p) continue;
                if (p.Error is { } e) throw new InvalidOperationException($"{model}: {e}");
                progress.Report(p.Percent is { } pct ? string.Create(CultureInfo.InvariantCulture, $"{model}: {p.Status} {pct:0}%") : $"{model}: {p.Status}");
                if (p.Done) return;
            }
        }
        throw new InvalidOperationException($"{model}: the download stopped before it finished (run it again: it resumes)");
    }

    /// <summary>The models Ollama has, or null when Ollama isn't running.</summary>
    public static async Task<IReadOnlyList<string>?> InstalledAsync(HttpClient http, string baseUrl, CancellationToken ct)
    {
        try
        {
            var tags = await http.GetFromJsonAsync<JsonObject>(baseUrl.TrimEnd('/') + "/api/tags", ct);
            return tags?["models"]?.AsArray().Select(m => m?["name"]?.GetValue<string>()).OfType<string>().ToList() ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>The model trained for this app (training/refresh.py imports it into Ollama).</summary>
    public const string Coach = "poe2-coach";
    const string OldInGameDefault = "llama3.2";

    /// <summary>
    /// <see cref="Coach"/> when the in-game model is still the old default, the coach is installed and this was never
    /// done before (<paramref name="offered"/>), else null: a model the player chose, llama3.2 included, stays.
    /// </summary>
    public static string? PreferCoach(string inGameModel, IReadOnlyList<string> installed, bool offered) =>
        !offered && inGameModel.Trim() == OldInGameDefault && Has(installed, Coach) ? Coach : null;

    public static bool Has(IReadOnlyList<string> installed, string model) =>
        installed.Any(m => m.Equals(model, StringComparison.OrdinalIgnoreCase) || m.Equals(model + ":latest", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True only for a file signed by Ollama Inc. with a certificate chain Windows trusts (unlike our own self-update,
    /// which compares against its own certificate). Time validity is left to the Authenticode timestamp.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static bool IsGenuineInstaller(string path)
    {
        using var cert = Authenticode.VerifiedSigner(path);
        if (cert is null) return false;
        var org = cert.SubjectName.EnumerateRelativeDistinguishedNames()
            .FirstOrDefault(n => n.GetSingleElementType().Value == "2.5.4.10")?.GetSingleElementValue();
        if (org != "Ollama Inc.") return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.3")); // code signing
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Online; // ponytail: no revocation server reachable = refused; install by hand then
        chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(15);
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        return chain.Build(cert);
    }
}

/// <summary>What the setup found when it checked each source.</summary>
public sealed record SetupProbe(bool OllamaRunning, IReadOnlyList<string> Models, bool ClaudeAvailable, bool GggSignedIn, bool LogFound, bool PobLoaded);

public static class FirstRun
{
    /// <summary>The setup opens by itself once, on a start by hand (not the quiet start with Windows).</summary>
    public static bool OpensOnStart(AppSettings s, bool startedFromLogin) => !s.SetupDone && !startedFromLogin;

    /// <summary>One line per source: what will be used, then what takes over when it can't answer.</summary>
    public static IReadOnlyList<string> Summary(AppSettings s, SetupProbe p)
    {
        string Local(string model) => !p.OllamaRunning ? "Ollama not running"
            : OllamaSetup.Has(p.Models, model) ? model : $"{model} missing: Download models";
        var cap = s.PaidFallbackDailyUsd.ToString("0.00", CultureInfo.InvariantCulture);
        var paid = FallbackAdvisor.ChoosePaid(s, p.ClaudeAvailable) switch
        {
            PaidSource.Agent => $" → {s.AgentModel} at your prices, up to ${cap}/day",
            PaidSource.Claude => $" → Claude (low effort), up to ${cap}/day",
            _ => "",
        };
        var lines = new List<string>
        {
            $"Routine tips: local AI ({Local(s.OllamaModel)}){paid} → fixed rules",
            $"Full report: Claude{(p.ClaudeAvailable ? "" : " (not signed in)")} → local AI full review → fixed rules + Build math",
            $"Character data: GGG live ({(s.GggClientId is null ? "not set up" : p.GggSignedIn ? "signed in" : "not signed in")})"
                + $" → PoB code ({(p.PobLoaded ? "loaded" : "none yet")}) → Character panel read"
                + $" → game log ({(p.LogFound ? "found" : "not found: set the PoE2 folder")})",
        };
        if (s.InGameOllamaModel.Length > 0 && p.OllamaRunning) lines.Add($"While playing: local AI ({Local(s.InGameOllamaModel)})");
        lines.Add(s.DataScanMinutes <= 0 ? "Interval scans: off"
            : string.Create(CultureInfo.InvariantCulture, $"Interval scans: GGG and history every {s.DataScanMinutes:0.#} min (screen and clipboard only on a hotkey)"));
        return lines;
    }
}
