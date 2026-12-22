using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Poe2Assistant.Core.Agent;
using Poe2Assistant.Core.Ocr;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.App;

/// <summary>What the Settings window needs for build guides.</summary>
/// <param name="Load">Loads a guide from a link, code or text; returns an error message, or null on success.</param>
/// <param name="Stages">Stage names of the current character's guide (empty when none).</param>
public sealed record GuideHooks(Func<string, Task<string?>> Load, Func<IReadOnlyList<string>> Stages, Action OpenFolder);

/// <summary>What the Settings window needs for the AI agent. The key never goes into settings.json.</summary>
/// <param name="ListOllamaModels">Installed Ollama models that can use tools, for an endpoint.</param>
/// <param name="Test">Runs one tiny tool call with the form's values (key null = the saved key); returns a status line.</param>
public sealed record AgentHooks(Func<string, Task<IReadOnlyList<string>>> ListOllamaModels,
    Func<AgentProvider, string, string, string?, Task<string>> Test, Func<bool> HasKey, Action<string?> SaveKey);

public partial class SettingsWindow : Window
{
    const string AutoStage = "Auto (by progress)";
    readonly AppSettings _s;
    readonly Func<string, Task<string?>> _loadPob;
    bool _pobEdited;
    readonly Func<Task<string>> _signIn;
    readonly Action _saved;
    readonly GuideHooks _guide;
    readonly AgentHooks _agent;
    readonly Action? _openAuras;
    static readonly string[] Providers =
        ["Off", "Ollama (this computer)", "OpenAI-compatible (LM Studio, llama.cpp, OpenRouter, Groq, OpenAI…)", "Claude (sign in with ant auth login)"];

    /// <param name="loadPob">Loads a code; returns an error message, or null on success.</param>
    /// <param name="signIn">Runs GGG sign-in; returns a status line.</param>
    /// <param name="openAuras">Opens the Auras window; null hides its button.</param>
    public SettingsWindow(AppSettings s, Func<string, Task<string?>> loadPob, Func<Task<string>> signIn, Action saved, GuideHooks guide, AgentHooks agent,
        Action? openAuras = null)
    {
        InitializeComponent();
        Themes.Attach(this);
        (_s, _loadPob, _signIn, _saved, _guide, _agent, _openAuras) = (s, loadPob, signIn, saved, guide, agent, openAuras);
        AurasButton.Visibility = openAuras is null ? Visibility.Collapsed : Visibility.Visible;
        InRecordings.IsChecked = s.OverlayInRecordings;
        RefShots.IsChecked = s.ReferenceShots;
        FillStages();
        GamePath.Text = s.GamePath;
        CharacterName.Text = s.CharacterName;
        PobCode.Text = s.PobFor(s.ActiveCharacter);
        PobCode.TextChanged += (_, _) => _pobEdited = true; // after filling it, so only the player's own edits count
        if (string.IsNullOrWhiteSpace(s.CharacterName) && s.DetectedCharacter is { } found) CharacterLabel.Text += $" · detected: {found}";
        OllamaModel.Text = s.OllamaModel;
        CoachLine.Text = Poe2Assistant.Core.Advising.CoachStamp.Describe(Poe2Assistant.Core.Advising.CoachStamp.Read(Poe2Assistant.Core.Advising.CoachStamp.DefaultPath));
        LightWhilePlaying.IsChecked = s.LightAiWhilePlaying;
        OpenPlanner.IsChecked = s.OpenPlannerWhenGameCloses;
        ThemeBox.ItemsSource = Poe2Assistant.Core.Settings.ThemeNames.All;
        ThemeBox.SelectedItem = Poe2Assistant.Core.Settings.ThemeNames.All.FirstOrDefault(t => string.Equals(t, s.Theme, StringComparison.OrdinalIgnoreCase)) ?? "System";
        InGameModel.Text = s.InGameOllamaModel;
        ClientId.Text = s.GggClientId;
        Contact.Text = s.Contact;
        (OcrX.Text, OcrY.Text, OcrW.Text, OcrH.Text) = (F(s.Ocr.X), F(s.Ocr.Y), F(s.Ocr.W), F(s.Ocr.H));
        DataScanBox.Text = F(s.DataScanMinutes);
        OpacityBox.Text = F(s.OverlayOpacity);
        OnlyWithGame.IsChecked = s.OverlayOnlyWithGame;
        ClientId.TextChanged += (_, _) => SignIn.IsEnabled = !string.IsNullOrWhiteSpace(ClientId.Text);
        SignIn.IsEnabled = !string.IsNullOrWhiteSpace(ClientId.Text);

        foreach (var p in Providers) AgentProviderBox.Items.Add(p);
        AgentBaseUrl.Text = s.AgentBaseUrl;
        AgentModel.Text = s.AgentModel;
        AgentTokens.Text = s.AgentDailyTokens.ToString(CultureInfo.InvariantCulture);
        AgentPriceIn.Text = s.AgentInputUsdPerM?.ToString(CultureInfo.InvariantCulture) ?? "";
        AgentPriceOut.Text = s.AgentOutputUsdPerM?.ToString(CultureInfo.InvariantCulture) ?? "";
        PaidCap.Text = s.PaidFallbackDailyUsd.ToString(CultureInfo.InvariantCulture);
        UpdateFeed.Text = s.UpdateFeedUrl;
        AgentProviderBox.SelectedIndex = (int)s.AgentProvider; // runs AgentProvider_Changed
    }

    AgentProvider Provider => (AgentProvider)Math.Max(0, AgentProviderBox.SelectedIndex);

    void AgentProvider_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var p = Provider;
        if (p == AgentProvider.Ollama && !AgentModels.IsLocal(AgentBaseUrl.Text)) AgentBaseUrl.Text = OllamaModels.DefaultBase;
        AgentBaseUrl.IsEnabled = AgentModel.IsEnabled = p is AgentProvider.Ollama or AgentProvider.OpenAiCompatible;
        ListModels.Visibility = p == AgentProvider.Ollama ? Visibility.Visible : Visibility.Collapsed;
        AgentKey.IsEnabled = ForgetKey.IsEnabled = p == AgentProvider.OpenAiCompatible;
        AgentKeyLabel.Text = "API key (stored encrypted for your Windows user)" + (_agent.HasKey() ? " · a key is saved" : "");
        TestAgent.IsEnabled = p != AgentProvider.Off;
    }

    async void ListModels_Click(object sender, RoutedEventArgs e)
    {
        ListModels.IsEnabled = false;
        AgentStatus.Foreground = Brushes.Gray;
        AgentStatus.Text = "Asking Ollama…";
        try
        {
            var models = await _agent.ListOllamaModels(AgentBaseUrl.Text);
            AgentModel.Items.Clear();
            foreach (var m in models) AgentModel.Items.Add(m);
            if (models.Count > 0 && !models.Contains(AgentModel.Text)) AgentModel.Text = models[0];
            AgentStatus.Foreground = models.Count > 0 ? Brushes.SeaGreen : Brushes.Firebrick;
            AgentStatus.Text = models.Count > 0 ? $"{models.Count} installed model(s) can use tools."
                : "No installed model can use tools. Try: ollama pull mistral-small3.2:24b";
        }
        catch (Exception ex) { AgentStatus.Foreground = Brushes.Firebrick; AgentStatus.Text = ex.Message; }
        finally { ListModels.IsEnabled = true; }
    }

    void ForgetKey_Click(object sender, RoutedEventArgs e)
    {
        _agent.SaveKey(null);
        AgentKey.Clear();
        AgentProvider_Changed(sender, null!);
    }

    async void TestAgent_Click(object sender, RoutedEventArgs e)
    {
        TestAgent.IsEnabled = false;
        AgentStatus.Foreground = Brushes.Gray;
        AgentStatus.Text = "Testing (a local model may take a minute to load)…";
        try { AgentStatus.Text = await _agent.Test(Provider, AgentBaseUrl.Text.Trim(), AgentModel.Text.Trim(), Blank(AgentKey.Password)); }
        catch (Exception ex) { AgentStatus.Text = "Test failed: " + ex.Message; }
        finally { TestAgent.IsEnabled = true; }
        AgentStatus.Foreground = AgentStatus.Text.StartsWith("Works", StringComparison.Ordinal) ? Brushes.SeaGreen : Brushes.Firebrick;
    }

    static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    string StageKey => Blank(CharacterName.Text) ?? "";

    void FillStages()
    {
        GuideStage.Items.Clear();
        GuideStage.Items.Add(AutoStage);
        foreach (var name in _guide.Stages()) GuideStage.Items.Add(name);
        GuideStage.SelectedItem = _s.GuideStagePins.TryGetValue(StageKey, out var pin) && GuideStage.Items.Contains(pin) ? pin : AutoStage;
    }

    async void LoadPob_Click(object sender, RoutedEventArgs e) => await LoadPobAsync(keepName: false);

    /// <summary>
    /// Loads the code for the character named in the box (the code is kept per character). The typed name stays only
    /// when Save asked and the load worked; otherwise the saved name is put back.
    /// </summary>
    async Task<bool> LoadPobAsync(bool keepName)
    {
        LoadPob.IsEnabled = false;
        PobStatus.Foreground = Brushes.Gray;
        PobStatus.Text = "Loading…";
        var savedName = _s.CharacterName;
        _s.CharacterName = Blank(CharacterName.Text);
        string? error = "not loaded";
        try { error = await _loadPob(PobCode.Text); }
        catch (Exception ex) { error = "Couldn't load it: " + ex.Message; }
        finally
        {
            LoadPob.IsEnabled = true;
            if (!keepName || error is not null) _s.CharacterName = savedName;
        }
        if (error is null) _pobEdited = false;
        PobStatus.Foreground = error is null ? Brushes.SeaGreen : Brushes.Firebrick;
        PobStatus.Text = error ?? "Loaded. The overlay now shows this build.";
        return error is null;
    }

    async void LoadGuide_Click(object sender, RoutedEventArgs e)
    {
        if (!Apply()) return; // the guide is tied to the character name typed above
        LoadGuide.IsEnabled = false;
        GuideStatus.Foreground = Brushes.Gray;
        GuideStatus.Text = "Loading guide…";
        string? error;
        try { error = await _guide.Load(GuideInput.Text); }
        catch (Exception ex) { error = "Couldn't load it: " + ex.Message; }
        finally { LoadGuide.IsEnabled = true; }
        GuideStatus.Foreground = error is null ? Brushes.SeaGreen : Brushes.Firebrick;
        GuideStatus.Text = error ?? $"Loaded: {_guide.Stages().Count} stage(s). The overlay now compares you to it.";
        if (error is null) { GuideInput.Text = ""; FillStages(); }
    }

    void OpenGuides_Click(object sender, RoutedEventArgs e)
    {
        if (Apply()) _guide.OpenFolder();
    }

    async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        if (!Apply()) return;
        SignIn.IsEnabled = false;
        SignInStatus.Text = "Waiting for the browser sign-in…";
        try { SignInStatus.Text = await _signIn(); }
        catch (Exception ex) { SignInStatus.Text = "Sign-in failed: " + ex.Message; }
        finally { SignIn.IsEnabled = true; }
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        // A freshly pasted code is loaded on Save too, so first-run players don't have to find the Load button. Only a
        // code typed or pasted here: the one shown at opening belongs to the old name, not to a newly typed one.
        if (_pobEdited && Blank(PobCode.Text) is not null && !await LoadPobAsync(keepName: true)) return;
        if (Apply()) Close();
    }

    bool Apply()
    {
        static bool Num(string t, double min, double max, out double v) =>
            double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= min && v <= max;
        if (!Num(OcrX.Text, 0, 1, out var x) || !Num(OcrY.Text, 0, 1, out var y) || !Num(OcrW.Text, 0.01, 1, out var w) ||
            !Num(OcrH.Text, 0.01, 1, out var h) || !Num(OpacityBox.Text, 0.2, 1, out var op))
        {
            SaveStatus.Text = "OCR numbers must be fractions between 0 and 1; opacity between 0.2 and 1.";
            return false;
        }
        if (!Num(DataScanBox.Text, 0, 1440, out var dataMin))
        {
            SaveStatus.Text = "Data scan: minutes 0–1440 (0 turns it off).";
            return false;
        }
        static bool Usd(string t, out decimal? v) => AppSettings.TryParseUsd(t, out v);
        if (!Usd(AgentPriceIn.Text, out var priceIn) || !Usd(AgentPriceOut.Text, out var priceOut) || !Usd(PaidCap.Text, out var cap))
        {
            SaveStatus.Text = "Prices and the daily cap must be dollar amounts like 0.50 (or empty for no price).";
            return false;
        }
        if (!long.TryParse(AgentTokens.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tokens) || tokens < 0)
        {
            SaveStatus.Text = "The daily token budget must be a whole number (0 or more).";
            return false;
        }
        if (Blank(UpdateFeed.Text) is { } feed && !(Uri.TryCreate(feed, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps))
        {
            SaveStatus.Text = "The update feed must be an https URL.";
            return false;
        }
        _s.GamePath = Blank(GamePath.Text);
        _s.CharacterName = Blank(CharacterName.Text);
        _s.OllamaModel = Blank(OllamaModel.Text) ?? "gemma3:12b";
        _s.LightAiWhilePlaying = LightWhilePlaying.IsChecked == true;
        _s.OpenPlannerWhenGameCloses = OpenPlanner.IsChecked == true;
        _s.Theme = ThemeBox.SelectedItem as string ?? "System";
        _s.InGameOllamaModel = InGameModel.Text.Trim();
        _s.GggClientId = Blank(ClientId.Text);
        _s.Contact = Blank(Contact.Text);
        _s.Ocr = new OcrRegion(x, y, w, h);
        _s.DataScanMinutes = dataMin;
        _s.OverlayOpacity = op;
        _s.OverlayOnlyWithGame = OnlyWithGame.IsChecked == true;
        _s.OverlayInRecordings = InRecordings.IsChecked == true;
        _s.ReferenceShots = RefShots.IsChecked == true;
        _s.AgentProvider = Provider;
        _s.AgentBaseUrl = Blank(AgentBaseUrl.Text) ?? OllamaModels.DefaultBase;
        _s.AgentModel = AgentModel.Text.Trim();
        _s.AgentDailyTokens = tokens;
        (_s.AgentInputUsdPerM, _s.AgentOutputUsdPerM, _s.PaidFallbackDailyUsd) = (priceIn, priceOut, cap ?? 0);
        _s.UpdateFeedUrl = Blank(UpdateFeed.Text);
        if (Blank(AgentKey.Password) is { } key) { _agent.SaveKey(key); AgentKey.Clear(); }
        if (GuideStage.SelectedItem is string stage && stage != AutoStage) _s.GuideStagePins[StageKey] = stage;
        else _s.GuideStagePins.Remove(StageKey);
        SaveStatus.Text = "";
        _saved();
        return true;
    }

    void Auras_Click(object sender, RoutedEventArgs e) => _openAuras?.Invoke();

    void OpenRefFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = Poe2Assistant.Core.Auras.ReferenceShots.DefaultRoot;
        try
        {
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            SaveStatus.Text = "Could not open the folder: " + ex.Message;
        }
    }

    static string? Blank(string? t) => string.IsNullOrWhiteSpace(t) ? null : t.Trim();
}
