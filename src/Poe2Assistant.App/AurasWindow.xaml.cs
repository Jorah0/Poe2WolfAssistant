using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.App;

/// <summary>
/// The aura switches: the master switch, lock all, put every aura back, low %, size, and one switch per mechanic by category with a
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
        LockAll.IsChecked = s.AurasLocked;
        (Low.Value, Size.Value) = (s.AuraLowPct, s.AuraScale);
        ShowValues();
        Fill();

        // subscribed after filling, so only the player's changes save
        MasterOn.Click += (_, _) => { _s.AurasOn = MasterOn.IsChecked == true; _changed(); };
        LockAll.Click += (_, _) => { _s.AurasLocked = LockAll.IsChecked == true; Fill(); _changed(); };
        Dock.Click += (_, _) => { _s.AuraSpots.Clear(); _changed(); };
        // ponytail: saves on every slider step (a small JSON file); debounce if dragging ever feels slow
        Low.ValueChanged += (_, _) => { _s.AuraLowPct = Math.Round(Low.Value); ShowValues(); _changed(); };
        Size.ValueChanged += (_, _) => { _s.AuraScale = Math.Round(Size.Value, 1); ShowValues(); _changed(); };
        Search.TextChanged += (_, _) => Fill();
    }

    void ShowValues()
    {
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

    /// <summary>A mechanic's row: its on/off switch and its own lock (greyed while every aura is locked).</summary>
    StackPanel Switch(Mechanic m)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(OnOff(m));
        var locked = new CheckBox
        {
            Content = "Lock", IsChecked = _s.AurasLocked || _s.LockedAuras.Contains(m.Id), IsEnabled = !_s.AurasLocked,
            Margin = new Thickness(12, 1, 0, 1), ToolTip = "Keep this aura where it is when moving auras (Alt+Shift+O)",
        };
        AutomationProperties.SetName(locked, $"Lock {m.Name}");
        locked.Click += (_, _) =>
        {
            if (locked.IsChecked == true) _s.LockedAuras.Add(m.Id); else _s.LockedAuras.Remove(m.Id);
            _changed();
        };
        row.Children.Add(locked);
        return row;
    }

    CheckBox OnOff(Mechanic m)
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
