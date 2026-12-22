using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.App;

/// <summary>
/// The aura switches: the master switch, read rate, low %, size, and one switch per mechanic by category with a
/// search box; mechanics nothing can see are listed last with why. Every change saves at once (<c>changed</c>).
/// </summary>
public partial class AurasWindow : Window
{
    readonly AppSettings _s;
    readonly IReadOnlyList<Mechanic> _catalog;
    readonly Action _changed;

    public AurasWindow(AppSettings s, IReadOnlyList<Mechanic> catalog, Action changed)
    {
        InitializeComponent();
        Themes.Attach(this);
        (_s, _catalog, _changed) = (s, catalog, changed);
        MasterOn.IsChecked = s.AurasOn;
        (Reads.Value, Low.Value, Size.Value) = (s.AuraReadsPerSecond, s.AuraLowPct, s.AuraScale);
        ShowValues();
        Fill();

        // subscribed after filling, so only the player's changes save
        MasterOn.Click += (_, _) => { _s.AurasOn = MasterOn.IsChecked == true; _changed(); };
        // ponytail: saves on every slider step (a small JSON file); debounce if dragging ever feels slow
        Reads.ValueChanged += (_, _) => { _s.AuraReadsPerSecond = (int)Math.Round(Reads.Value); ShowValues(); _changed(); };
        Low.ValueChanged += (_, _) => { _s.AuraLowPct = Math.Round(Low.Value); ShowValues(); _changed(); };
        Size.ValueChanged += (_, _) => { _s.AuraScale = Math.Round(Size.Value, 1); ShowValues(); _changed(); };
        Search.TextChanged += (_, _) => Fill();
    }

    void ShowValues()
    {
        ReadsText.Text = Reads.Value.ToString("0", CultureInfo.InvariantCulture) + "/s";
        LowText.Text = Low.Value.ToString("0", CultureInfo.InvariantCulture) + "%";
        SizeText.Text = Size.Value.ToString("0.0", CultureInfo.InvariantCulture) + "×";
    }

    void Fill()
    {
        List.Children.Clear();
        var groups = MechanicCatalog.Filter(_catalog, Search.Text).ToList();
        if (groups.Count == 0)
        {
            var none = new TextBlock { Text = $"No mechanic matches “{Search.Text.Trim()}”." };
            none.SetResourceReference(TextBlock.ForegroundProperty, "WinDim");
            List.Children.Add(none);
        }
        foreach (var g in groups)
        {
            List.Children.Add(new TextBlock { Text = g.Key, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
            foreach (var m in g)
                List.Children.Add(g.Key == MechanicCatalog.CantTrack ? Untrackable(m) : Switch(m));
        }
    }

    CheckBox Switch(Mechanic m)
    {
        var name = m.Source == AuraSource.Screen ? m.Name + " (not verified)" : m.Name;
        var box = new CheckBox { Content = name, IsChecked = _s.IsAuraOn(m), ToolTip = m.Summary, Margin = new Thickness(8, 1, 0, 1) };
        AutomationProperties.SetName(box, $"{name}, {m.Category}");
        AutomationProperties.SetHelpText(box, m.Summary);
        box.Click += (_, _) =>
        {
            var on = box.IsChecked == true;
            if (on == m.DefaultOn) _s.AuraOverrides.Remove(m.Id); // back to the default: a later default change applies
            else _s.AuraOverrides[m.Id] = on;
            _changed();
        };
        return box;
    }

    static TextBlock Untrackable(Mechanic m)
    {
        var t = new TextBlock { Text = $"{m.Name}: {m.Untrackable}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 1, 0, 1), ToolTip = m.Summary };
        t.SetResourceReference(TextBlock.ForegroundProperty, "WinDim");
        return t;
    }
}
