using System.Text.Json;
using System.Text.Json.Serialization;
using Poe2Assistant.Core.Ocr;

namespace Poe2Assistant.Core.Settings;

/// <summary>Which model runs the update agent. Off until the player picks one.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentProvider>))]
public enum AgentProvider { Off, Ollama, OpenAiCompatible, Claude }

/// <summary>%APPDATA%\Poe2Assistant\settings.json. Tokens are not stored here (DPAPI file instead).</summary>
public sealed class AppSettings
{
    public string? GamePath { get; set; }
    public string? CharacterName { get; set; }
    public string? LastPobCode { get; set; }
    public string OllamaModel { get; set; } = "gemma3:12b";
    /// <summary>While PoE2 is in front: a small local model, small context, unloaded after each answer (PlayMode).</summary>
    public bool LightAiWhilePlaying { get; set; } = true;
    /// <summary>Open the Planner window when PoE2 closes after a play session.</summary>
    public bool OpenPlannerWhenGameCloses { get; set; } = true;
    /// <summary>The local model used while playing; blank = <see cref="OllamaModel"/> with the lighter settings.</summary>
    public string InGameOllamaModel { get; set; } = "llama3.2";
    public string? GggClientId { get; set; }
    public string? Contact { get; set; }
    public double OverlayLeft { get; set; } = 8;
    public double OverlayTop { get; set; } = 8;
    public double OverlayOpacity { get; set; } = 0.82;
    /// <summary>Show the overlay only while the PoE2 window exists.</summary>
    public bool OverlayOnlyWithGame { get; set; } = true;
    public OcrRegion Ocr { get; set; } = OcrRegion.Default4K;
    /// <summary>Data scan (clipboard PoB code, GGG, a history entry) every this many minutes; 0 = off.</summary>
    public double DataScanMinutes { get; set; } = 5;
    /// <summary>While PoE2 is in front, read the Character panel every this many seconds; 0 = off.</summary>
    public double PanelReadSeconds { get; set; } = 15;
    /// <summary>Guide stage pinned per character (key: character name, "" when unset). Missing = pick by progress.</summary>
    public Dictionary<string, string> GuideStagePins { get; set; } = [];

    /// <summary>The build profile the player chose, per character ("_default" when no name is set).</summary>
    public Dictionary<string, BuildMath.BuildProfile> Profiles { get; set; } = [];

    public BuildMath.BuildProfile ProfileFor(string? character) =>
        Profiles.TryGetValue(ProfileKey(character), out var p) ? p : new();

    public static string ProfileKey(string? character) => string.IsNullOrWhiteSpace(character) ? "_default" : character.Trim();
    /// <summary>Update agent (Settings → AI agent). Its API key is in agentkey.bin (DPAPI), never here.</summary>
    public AgentProvider AgentProvider { get; set; } = AgentProvider.Off;
    public string AgentBaseUrl { get; set; } = "http://127.0.0.1:11434/v1";
    public string AgentModel { get; set; } = "";
    /// <summary>Tokens a day the agent may use on endpoints not on this computer (Claude, cloud APIs).</summary>
    public long AgentDailyTokens { get; set; } = 300_000;
    /// <summary>The agent's cloud prices in US$ per 1M tokens; both needed before it may stand in for the local AI.</summary>
    public decimal? AgentInputUsdPerM { get; set; }
    public decimal? AgentOutputUsdPerM { get; set; }
    /// <summary>Daily US$ the paid fallback may spend on routine tips while the local AI is down; 0 = never.</summary>
    public decimal PaidFallbackDailyUsd { get; set; } = 1.00m;

    /// <summary>Party members' PoB codes for the DPS meter's party table.</summary>
    public List<Dps.PartyMember> Party { get; set; } = [];
    /// <summary>Where the boss health bar is, as fractions of the game window (top-centre strip).</summary>
    // ponytail: guessed for 3840x2160 at default UI scale; confirm against a real screenshot.
    public OcrRegion BossBarRegion { get; set; } = new(0.30, 0.005, 0.40, 0.06);
    /// <summary>What counts as boss-health red for the DPS meter (tune with a real screenshot).</summary>
    public Dps.BarColour BossBarColour { get; set; } = Dps.BarColour.Default;

    /// <summary>A dollar amount typed in Settings: digits and one '.', empty = none. A comma is refused, so "1,50" can't become $150.</summary>
    public static bool TryParseUsd(string text, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        const System.Globalization.NumberStyles style = System.Globalization.NumberStyles.AllowDecimalPoint
            | System.Globalization.NumberStyles.AllowLeadingWhite | System.Globalization.NumberStyles.AllowTrailingWhite;
        if (!decimal.TryParse(text, style, System.Globalization.CultureInfo.InvariantCulture, out var d)) return false;
        value = d;
        return true;
    }
    /// <summary>The first-run setup was finished or skipped; it still opens from the tray.</summary>
    public bool SetupDone { get; set; }
    /// <summary>A GitHub "releases/latest" API URL for this app's own updates; empty = never check.</summary>
    public string? UpdateFeedUrl { get; set; }
    public Dictionary<string, string> Hotkeys { get; set; } = new()
    {
        ["ToggleInteractive"] = "Alt+Shift+O", ["Hide"] = "Alt+Shift+H", ["Ocr"] = "Alt+Shift+S",
        ["Report"] = "Alt+Shift+A", ["Refresh"] = "Alt+Shift+R", ["Upgrade"] = "Alt+Shift+U",
        ["Done"] = "Alt+Shift+D",
    };

    /// <summary>Look of the app's windows: one of <see cref="ThemeNames.All"/>.</summary>
    public string Theme { get; set; } = "System";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings();
            foreach (var (k, v) in new AppSettings().Hotkeys) s.Hotkeys.TryAdd(k, v); // new hotkeys added in later versions
            return s;
        }
        catch (JsonException)
        {
            File.Move(path, path + ".bad", overwrite: true); // keep it for the player to inspect, start clean
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>The window themes. "System" follows Windows' own light/dark app setting.</summary>
public static class ThemeNames
{
    public static readonly IReadOnlyList<string> All = ["System", "Light", "Night", "Ember", "Midnight"];

    public static string Resolve(string? setting, bool windowsUsesLight)
    {
        var name = All.FirstOrDefault(t => string.Equals(t, setting?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "Light";
        return name == "System" ? (windowsUsesLight ? "Light" : "Night") : name;
    }
}
