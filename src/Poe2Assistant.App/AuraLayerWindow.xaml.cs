using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Poe2Assistant.App.Win32;
using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.App;

/// <summary>
/// The overhead auras: a transparent, click-through, topmost window placed by <see cref="AuraPlacement"/> over the
/// game (default centred, 38% down, above the character). Draggable while the overlay's move mode is on.
/// </summary>
// ponytail: the window is the size of the aura group, not of the game: a game-sized transparent WPF window copies a
// whole 4K layered surface on every change. The tree glow has its own game-sized layer (TreeLayer), shown only while
// it has rings, which change only on a key press.
public partial class AuraLayerWindow : Window
{
    static readonly TimeSpan PulseLength = TimeSpan.FromMilliseconds(3 * 2 * 600), FadeOut = TimeSpan.FromMilliseconds(250);
    (int L, int T, int R, int B)? _game;
    double _x, _y;
    bool _moving;
    string? _drawn;
    readonly Dictionary<string, FrameworkElement> _tiles = [];
    readonly Dictionary<string, (Ellipse Ring, DateTimeOffset Until)> _pulses = [];
    readonly List<FrameworkElement> _fading = [];
    readonly Canvas _treeCanvas = new();
    IReadOnlyList<TreeGlow> _treeGlows = [];

    /// <summary>The game-sized, click-through layer the tree glow draws on; shown only while it has rings.</summary>
    public Window TreeLayer { get; }

    /// <summary>A mechanic's wiki icon (file name) once cached, else null and the tile shows a glyph.</summary>
    public Func<string?, ImageSource?> AuraIcon { get; set; } = _ => null;

    /// <summary>The player dragged the group: its new centre as fractions of the game window.</summary>
    public event Action<double, double>? Moved;

    public AuraLayerWindow(double x, double y)
    {
        InitializeComponent();
        (_x, _y) = (x, y);
        TreeLayer = new Window
        {
            Title = "PoE2 Assistant tree glow", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = null,
            ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false,
            Content = _treeCanvas,
        };
        TreeLayer.SourceInitialized += (_, _) => NativeMethods.SetClickThrough(new WindowInteropHelper(TreeLayer).Handle, true);
        SourceInitialized += (_, _) => NativeMethods.SetClickThrough(Handle, true);
        SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => Place();
        MouseLeftButtonDown += (_, e) =>
        {
            if (!_moving || e.ButtonState != MouseButtonState.Pressed) return;
            DragMove(); // returns on mouse up
            if (_game is not { } g) return;
            var dpi = Dpi;
            (_x, _y) = AuraPlacement.Fractions(g, Left, Top, ActualWidth * dpi, dpi);
            Moved?.Invoke(_x, _y);
            Place();
        };
    }

    nint Handle => new WindowInteropHelper(this).Handle;
    double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Follows the game's client rect (device pixels); null hides the layer (game gone, minimised, behind, or auras off).</summary>
    public void Follow((int L, int T, int R, int B)? game)
    {
        _game = game;
        if (game is null)
        {
            if (IsVisible) Hide();
            if (TreeLayer.IsVisible) TreeLayer.Hide();
            return;
        }
        if (!IsVisible) Show();
        Place();
        PlaceTree();
    }

    /// <summary>
    /// The rings on the in-game passive tree (game-window pixels); empty hides them. <paramref name="pulseNext"/>: the
    /// next pick just changed, so its ring pulses 3 times (never with Windows animations off).
    /// </summary>
    public void RenderTree(IReadOnlyList<TreeGlow> glows, bool pulseNext = false)
    {
        _treeGlows = glows;
        _treeCanvas.Children.Clear();
        if (glows.Count == 0) { if (TreeLayer.IsVisible) TreeLayer.Hide(); return; }
        var dpi = Dpi;
        foreach (var g in glows) _treeCanvas.Children.Add(Auras.TreeRing(g, dpi, pulseNext && g.Next));
        PlaceTree();
    }

    /// <summary>Whether rings are on the tree now.</summary>
    public bool TreeShown => _treeGlows.Count > 0;

    void PlaceTree()
    {
        if (_game is not { } g || !IsVisible || _treeGlows.Count == 0) return;
        if (!TreeLayer.IsVisible) TreeLayer.Show();
        var dpi = Dpi;
        (TreeLayer.Left, TreeLayer.Top, TreeLayer.Width, TreeLayer.Height) = (g.L / dpi, g.T / dpi, (g.R - g.L) / dpi, (g.B - g.T) / dpi);
    }

    /// <summary>Move mode (the overlay's Alt+Shift+O): clicks stop passing through and the group can be dragged.</summary>
    public void SetMoveMode(bool on)
    {
        _moving = on;
        if (Handle != 0) NativeMethods.SetClickThrough(Handle, !on);
        Group.BorderBrush = on ? (Brush)FindResource("Amber") : Brushes.Transparent;
        Group.Background = on ? new SolidColorBrush(Color.FromArgb(0x55, 0x10, 0x14, 0x18)) : null;
        _drawn = null; // redraw: the placeholder shows or goes
    }

    /// <summary>Draws the frame's auras; redraws only when something shown changed.</summary>
    public void Render(AuraFrame frame, double scale)
    {
        var size = 48 * Math.Clamp(scale, 0.6, 2.0);
        var key = string.Join("|", frame.Shown.Select(a =>
            $"{a.Id}:{a.Label}:{a.Value}:{a.Severity}:{a.Progress?.ToString("0.00", CultureInfo.InvariantCulture)}:{AuraIcon(a.Icon) is not null}"))
            + $"+{frame.Overflow}@{size}{_moving}"; // an icon finishing its download redraws its tile
        if (key == _drawn) return;
        _drawn = key;

        var now = DateTimeOffset.Now;
        foreach (var id in _pulses.Where(p => p.Value.Until <= now || frame.Shown.All(a => a.Id != p.Key)).Select(p => p.Key).ToList()) _pulses.Remove(id);
        var animate = SystemParameters.ClientAreaAnimation;
        Tiles.Children.Clear();
        var shown = new Dictionary<string, FrameworkElement>();
        foreach (var a in frame.Shown)
        {
            if (a.JustStarted && animate) _pulses[a.Id] = (Auras.Pulse(size + 8, Auras.ForSeverity(a.Severity)), now + PulseLength);
            // the same ring goes into the redrawn tile, so its 3 pulses run to the end while the value ticks
            var tile = Auras.AuraTile(a, size, _pulses.TryGetValue(a.Id, out var p) ? p.Ring : null, AuraIcon(a.Icon));
            shown[a.Id] = tile;
            Tiles.Children.Add(tile);
        }
        if (frame.Overflow > 0) Tiles.Children.Add(Auras.Overflow(frame.Overflow, size));

        foreach (var (id, gone) in _tiles.Where(t => !shown.ContainsKey(t.Key)))
        {
            if (!animate) continue;
            _fading.Add(gone);
            var fade = new DoubleAnimation(0, FadeOut) { FillBehavior = FillBehavior.HoldEnd };
            fade.Completed += (_, _) => { _fading.Remove(gone); Tiles.Children.Remove(gone); };
            gone.BeginAnimation(OpacityProperty, fade);
        }
        foreach (var f in _fading) Tiles.Children.Add(f);
        _tiles.Clear();
        foreach (var (id, t) in shown) _tiles[id] = t;

        if (_moving && Tiles.Children.Count == 0)
            Tiles.Children.Add(new TextBlock { Text = "Auras: drag to move", Foreground = Brushes.White, Margin = new Thickness(8, 4, 8, 4) });
    }

    void Place()
    {
        if (_game is not { } g || !IsVisible) return;
        var dpi = Dpi;
        (Left, Top) = AuraPlacement.GroupOrigin(g, _x, _y, ActualWidth * dpi, dpi);
    }
}
