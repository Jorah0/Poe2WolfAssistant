using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Poe2Assistant.App.Win32;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Auras;

namespace Poe2Assistant.App;

/// <summary>Top-left panel drawn from <see cref="OverlayState"/>. Click-through while playing.</summary>
public partial class OverlayWindow : Window
{
    static readonly string[][] Rows = [["Life", "ES", "Mana", "Spirit"], ["Fire", "Cold", "Light", "Chaos"], ["Armour", "Eva", "Block", "DPS"]];
    static readonly FontFamily Mono = new("Consolas");

    public bool Interactive { get; private set; }
    string? _trackerKey;
    public event Action<double, double>? Moved;

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => NativeMethods.OverGame(this, clickThrough: true);
        MouseLeftButtonDown += (_, e) => { if (Interactive && e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        MouseWheel += (_, e) => { if (Interactive) { e.Handled = true; Resized?.Invoke(e.Delta); } };
    }

    /// <summary>The wheel turned over the panel in move mode, by this delta.</summary>
    public event Action<int>? Resized;

    /// <summary>Draws the whole panel, text included, this much bigger (1: 340 wide).</summary>
    public void SetScale(double scale)
    {
        if (Math.Abs(Width - 340 * scale) < 0.5) return;
        Width = 340 * scale;
        Panel.LayoutTransform = new ScaleTransform(scale, scale);
    }

    /// <summary>From where the player put it, back in when it sticks out of the game window. Outside the window (a second screen) it stays.</summary>
    public void KeepInside((int L, int T, int R, int B) game, double left, double top)
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (Interactive || left * dpi < game.L || left * dpi >= game.R || top * dpi < game.T || top * dpi >= game.B) return;
        var (x, y) = AuraPlacement.Inside(game, left, top, ActualWidth * dpi, ActualHeight * dpi, dpi);
        if (Math.Abs(x - Left) > 0.5 || Math.Abs(y - Top) > 0.5) (Left, Top) = (x, y);
    }

    public void SetOpacity(double opacity) => PanelBrush.Opacity = Math.Clamp(opacity, 0.2, 1.0);

    public void ToggleInteractive()
    {
        Interactive = !Interactive;
        NativeMethods.SetClickThrough(new WindowInteropHelper(this).Handle, !Interactive);
        Panel.BorderBrush = Interactive ? (Brush)FindResource("Amber") : Brushes.Transparent;
        if (!Interactive) Moved?.Invoke(Left, Top);
    }

    /// <summary>The "done" hotkey, shown after the to-do so the player knows how to tick it in game.</summary>
    public string? DoneKey { get; set; }

    public void Render(OverlayState s)
    {
        Lines.Children.Clear();
        Add(new Run(s.Header) { FontWeight = FontWeights.SemiBold });

        var stats = s.Stats.ToDictionary(l => l.Label);
        foreach (var row in Rows)
        {
            var tb = Block();
            foreach (var label in row)
            {
                if (!stats.TryGetValue(label, out var line)) continue;
                tb.Inlines.Add(new Run(label + " ") { Foreground = Dim });
                tb.Inlines.Add(new Run(line.Value + "  ") { FontFamily = Mono, Foreground = line.Value.EndsWith('!') ? Res("Red") : Res("Ink") });
            }
            var tag = string.Join(", ", row.Select(l => stats.GetValueOrDefault(l)?.SourceTag).Where(t => !string.IsNullOrEmpty(t)).Distinct());
            if (tag.Length > 0) tb.Inlines.Add(new Run($"[{tag}]") { Foreground = Dim, FontSize = 10 });
            Lines.Children.Add(tb);
        }

        // the talent tracker as auras; its tiles pulse only when what to take next changed (not on every stat redraw),
        // and only where the player can see it: a change while hidden pulses at the first redraw once it shows again
        var pulseKey = s.Tracker?.PulseKey();
        if (Auras.Group(s.Tracker, pulse: IsVisible && pulseKey != _trackerKey) is { } tracker) Lines.Children.Add(tracker);
        if (IsVisible) _trackerKey = pulseKey;
        foreach (var w in s.Warnings) Lines.Children.Add(Auras.Alert(w, Res("Amber")));
        if (s.Tips.Count > 0) Add(new Run("Next: " + string.Join(" · ", s.Tips.Take(2).Select(t => t.Text))));
        if (s.NextStep is not null) Add(new Run(s.NextStep + (DoneKey is { } k ? $"   ({k} when done)" : "")) { Foreground = Res("Ai") });
        if (s.MathLine is not null) Add(new Run(s.MathLine) { Foreground = Res("Ai") });
        if (s.GuideLine is not null && s.Tracker?.Stage is null) Add(new Run(s.GuideLine) { Foreground = Res("Ai") }); // the bar says it otherwise
        if (s.AiLine is not null) Add(new Run("AI: " + s.AiLine) { Foreground = Res("Ai") });
        Add(new Run(s.AiStatus + "   (Alt+Shift+A full report)") { Foreground = Dim, FontSize = 10 });
        foreach (var n in s.Notices.TakeLast(3)) Add(new Run("• " + n) { Foreground = Dim });
    }

    Brush Dim => Res("Dim");
    Brush Res(string key) => (Brush)FindResource(key);

    static TextBlock Block() => new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };

    void Add(Run run)
    {
        var tb = Block();
        tb.Inlines.Add(run);
        Lines.Children.Add(tb);
    }
}
