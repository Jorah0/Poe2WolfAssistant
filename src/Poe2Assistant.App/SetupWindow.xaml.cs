using System.Windows;
using Poe2Assistant.Core.Settings;
using Poe2Assistant.Core.Setup;

namespace Poe2Assistant.App;

/// <summary>What the setup asks the app to do.</summary>
public sealed record SetupHooks(
    Func<Task<SetupProbe>> Probe,
    Action OpenSettings,
    Action OpenPlanner,
    Func<IProgress<string>, CancellationToken, Task> InstallOllama,
    Func<IProgress<string>, CancellationToken, Task> PullModels);

/// <summary>
/// First-run setup: shows what each source has, installs Ollama and its models, and links to the Settings fields
/// for the rest. Every step can be skipped; closing it counts as done (it still opens from the tray).
/// </summary>
public partial class SetupWindow : Window
{
    readonly AppSettings _settings;
    readonly SetupHooks _hooks;
    readonly CancellationTokenSource _cts = new();

    public SetupWindow(AppSettings settings, SetupHooks hooks)
    {
        InitializeComponent();
        Themes.Attach(this);
        (_settings, _hooks) = (settings, hooks);
        Loaded += async (_, _) => await RecheckAsync();
        Closed += (_, _) => _cts.Cancel(); // stops a download in progress (a model pull resumes next time)
    }

    async Task RecheckAsync()
    {
        RecheckButton.IsEnabled = false;
        Summary.Text = "Checking…";
        try
        {
            var p = await _hooks.Probe();
            GameStatus.Text = (p.LogFound ? "Game log found." : "Game log not found: set the PoE2 folder in Settings.")
                + (_settings.ActiveCharacter is not { } who ? " Character: found by itself at your first level-up (or type it in Settings)."
                    : $" Character: {who}{(string.IsNullOrWhiteSpace(_settings.CharacterName) ? " (detected)" : "")}.");
            var wanted = new[] { _settings.OllamaModel, _settings.InGameOllamaModel }.Where(m => m.Length > 0).Distinct().ToList();
            var missing = wanted.Where(m => !OllamaSetup.Has(p.Models, m)).ToList();
            LocalStatus.Text = !p.OllamaRunning ? "Ollama isn't running. Install it (or start it if it is installed), then press Check again."
                : missing.Count == 0 ? $"Ollama is running with {string.Join(" and ", wanted)}."
                : $"Ollama is running. Still to download: {string.Join(", ", missing)} (gemma3:12b is about 8 GB, llama3.2 about 2 GB).";
            InstallButton.IsEnabled = !p.OllamaRunning;
            PullButton.IsEnabled = p.OllamaRunning && missing.Count > 0;
            Summary.Text = string.Join("\n", FirstRun.Summary(_settings, p));
        }
        finally { RecheckButton.IsEnabled = true; }
    }

    async Task RunAsync(Func<IProgress<string>, CancellationToken, Task> work)
    {
        InstallButton.IsEnabled = PullButton.IsEnabled = false;
        try { await work(new Progress<string>(t => Progress.Text = t), _cts.Token); }
        catch (OperationCanceledException) { return; } // window closed
        catch (Exception e) { Progress.Text = e.Message; }
        if (IsLoaded) await RecheckAsync();
    }

    async void Install_Click(object sender, RoutedEventArgs e) => await RunAsync(_hooks.InstallOllama);
    async void Pull_Click(object sender, RoutedEventArgs e) => await RunAsync(_hooks.PullModels);
    async void Recheck_Click(object sender, RoutedEventArgs e) => await RecheckAsync();
    void Settings_Click(object sender, RoutedEventArgs e) => _hooks.OpenSettings();
    void Planner_Click(object sender, RoutedEventArgs e) => _hooks.OpenPlanner();
    void Done_Click(object sender, RoutedEventArgs e) => Close();
}
