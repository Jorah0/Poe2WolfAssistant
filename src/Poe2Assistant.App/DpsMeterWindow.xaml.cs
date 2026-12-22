using System.Windows;
using System.Windows.Threading;
using Poe2Assistant.Core.Dps;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.App;

/// <summary>What the meter asks the app for.</summary>
public sealed record DpsMeterHooks(Func<BuildSnapshot?> Build, Action SaveSettings);

/// <summary>
/// The DPS meter: PoB's DPS per ability and party members' DPS from their PoB codes. There is no live boss-bar meter:
/// it read the screen 4 times a second, and GGG's developer policy allows screen reads only once per manual key press.
/// </summary>
public partial class DpsMeterWindow : Window
{
    const int MaxCodeChars = 200_000; // a PoB code is a few KB; anything this big is not one
    readonly AppSettings _settings;
    readonly DpsMeterHooks _hooks;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    BuildSnapshot? _shownBuild;

    public DpsMeterWindow(AppSettings settings, DpsMeterHooks hooks)
    {
        InitializeComponent();
        Themes.Attach(this);
        (_settings, _hooks) = (settings, hooks);
        _timer.Tick += (_, _) => { if (!ReferenceEquals(_hooks.Build(), _shownBuild)) ShowAbilities(); }; // a new PoB code
        Loaded += (_, _) => { ShowAbilities(); ShowParty(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    void ShowAbilities()
    {
        _shownBuild = _hooks.Build();
        var rows = _shownBuild is null ? [] : DpsBreakdown.Of(_shownBuild);
        AbilitiesText.Text = _shownBuild is null ? "Paste your PoB code in Settings to see your DPS per ability."
            : rows.Count == 0 ? "This PoB code has no DPS numbers (export it again from Path of Building)."
            : string.Join("\n", rows.Select(DpsText.Ability));
    }

    void ShowParty()
    {
        PartyList.ItemsSource = DpsBreakdown.Party(_settings.Party).Select(DpsText.Party).ToList();
        PartyStatus.Text = _settings.Party.Count == 0 ? "Ask your party for their PoB codes." : "";
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var name = MemberName.Text.Trim();
        var code = MemberCode.Text.Trim();
        if (name.Length == 0 || code.Length == 0) { PartyStatus.Text = "Type a name and paste their PoB code."; return; }
        if (code.Length > MaxCodeChars) { PartyStatus.Text = "That's too long to be a PoB code."; return; }
        _settings.Party.RemoveAll(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); // same name: replaces
        _settings.Party.Add(new PartyMember(name, code));
        _hooks.SaveSettings();
        MemberName.Clear();
        MemberCode.Clear();
        ShowParty();
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        var i = PartyList.SelectedIndex;
        if (i < 0 || i >= _settings.Party.Count) { PartyStatus.Text = "Pick a party member first."; return; }
        _settings.Party.RemoveAt(i);
        _hooks.SaveSettings();
        ShowParty();
    }
}
