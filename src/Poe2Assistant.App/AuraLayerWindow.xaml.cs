using System.Globalization;
using System.Windows;
using System.Windows.Automation;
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
/// game (default centred, 38% down, above the character). In the overlay's move mode every switched-on aura shows:
/// drag the group to move it, drag one aura out to give it its own spot (<see cref="AuraSpot"/>), double-click a
/// lone aura to put it back. Locked auras (<see cref="CanDrag"/> false) stay put and let clicks through.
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
    string _layout = "";
    List<string> _looks = [];
    readonly Dictionary<string, FrameworkElement> _tiles = [];
    readonly Dictionary<string, (Ellipse Ring, DateTimeOffset Until)> _pulses = [];
    readonly List<FrameworkElement> _fading = [];
    readonly Canvas _treeCanvas = new();
    IReadOnlyList<TreeGlow> _treeGlows = [];
    readonly Dictionary<string, Window> _solos = []; // auras with their own spot, one small window each
    readonly HashSet<string> _dragging = []; // mid-drag ("" = the group): the 250 ms tick neither places nor closes them
    (string Id, DateTimeOffset At) _lastClick;
    double _size = 48;

    /// <summary>The game-sized, click-through layer the tree glow draws on; shown only while it has rings.</summary>
    public Window TreeLayer { get; }

    /// <summary>A mechanic's wiki icon (file name) once cached, else null and the tile shows a glyph.</summary>
    public Func<string?, ImageSource?> AuraIcon { get; set; } = _ => null;

    /// <summary>The player dragged the group: its new centre as fractions of the game window.</summary>
    public event Action<double, double>? Moved;

    /// <summary>The player dragged one aura to its own spot (fractions of the game window).</summary>
    public event Action<string, AuraSpot>? AuraMoved;

    /// <summary>The player double-clicked a lone aura: it goes back into the group.</summary>
    public event Action<string>? AuraDocked;

    /// <summary>A lone aura's window was made, before it shows (the app hides it from screen capture).</summary>
    public event Action<Window>? WindowCreated;

    /// <summary>The lone auras' windows (the app re-applies "show in recordings" to them).</summary>
    public IEnumerable<Window> Solos => _solos.Values;

    /// <summary>Whether this aura (or the group: null) may be dragged now.</summary>
    public Func<string?, bool> CanDrag { get; set; } = _ => false;

    /// <summary>The wheel turned over the group (null) or a lone aura in move mode, by this delta.</summary>
    public event Action<string?, int>? Resized;

    /// <summary>The auras with their own spot.</summary>
    public Func<IReadOnlyDictionary<string, AuraSpot>> Spots { get; set; } = () => new Dictionary<string, AuraSpot>();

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
        TreeLayer.SourceInitialized += (_, _) => NativeMethods.OverGame(TreeLayer, clickThrough: true);
        SourceInitialized += (_, _) => NativeMethods.OverGame(this, !CanDrag(null)); // move mode may be on before the first show
        MouseWheel += (_, e) => { if (CanDrag(null)) { e.Handled = true; Resized?.Invoke(null, e.Delta); } };
        SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => Place();
        MouseLeftButtonDown += (_, e) =>
        {
            if (!CanDrag(null) || e.ButtonState != MouseButtonState.Pressed) return;
            _dragging.Add("");
            try { DragMove(); } // returns on mouse up
            finally { _dragging.Remove(""); }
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
            foreach (var w in _solos.Values) w.Hide();
            return;
        }
        if (!IsVisible) Show();
        Place();
        PlaceTree();
        PlaceSolos();
    }

    /// <summary>
    /// The rings on the in-game passive tree (game-window pixels); empty hides them. <paramref name="pulseNext"/>: the
    /// next pick just changed, so its ring pulses 3 times (never with Windows animations off).
    /// </summary>
    public void RenderTree(IReadOnlyList<TreeGlow> glows, bool pulseNext = false, IReadOnlyList<TreeGlowLine>? lines = null)
    {
        _treeGlows = glows;
        _treeCanvas.Children.Clear();
        if (glows.Count == 0) { if (TreeLayer.IsVisible) TreeLayer.Hide(); return; }
        var dpi = Dpi;
        foreach (var l in lines ?? []) _treeCanvas.Children.Add(Auras.TreeLine(l, dpi)); // under the rings
        foreach (var g in glows.OrderBy(g => g.Kind == GlowKind.WeaponSet ? 0 : 1)) _treeCanvas.Children.Add(Auras.TreeRing(g, dpi, pulseNext && g.Next));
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

    /// <summary>
    /// Move mode (the overlay's Alt+Shift+O) or a lock changed: what can be dragged stops letting clicks through, a
    /// locked group gets a grey frame instead of amber. Redraws.
    /// </summary>
    public void SetMoveMode(bool on)
    {
        _moving = on;
        var drag = CanDrag(null);
        if (Handle != 0) NativeMethods.SetClickThrough(Handle, !drag);
        Group.BorderBrush = !on ? Brushes.Transparent : drag ? (Brush)FindResource("Amber") : Brushes.Gray;
        Group.Background = on ? new SolidColorBrush(Color.FromArgb(0x55, 0x10, 0x14, 0x18)) : null;
        _drawn = null; // redraw: the placeholder and lock marks show or go
    }

    /// <summary>Draws the frame's auras; redraws only when something shown changed.</summary>
    public void Render(AuraFrame frame, double scale)
    {
        var size = _size = 48 * HudScale.Draw(_game is { } r ? r.B - r.T : 1440, scale, Dpi);
        var spots = Spots();
        var looks = frame.Shown.Select(a =>
            $"{a.Label}:{a.Value}:{a.Severity}:{a.Progress?.ToString("0.00", CultureInfo.InvariantCulture)}:{AuraIcon(a.Icon) is not null}").ToList();
        var layout = string.Join("|", frame.Shown.Select(a => a.Id + (spots.TryGetValue(a.Id, out var sp) ? $"@{sp}" : "") + (CanDrag(a.Id) ? "" : "#")))
            + $"+{frame.Overflow}@{size}{_moving}";
        var key = layout + "\n" + string.Join("|", looks); // an icon finishing its download redraws its tile
        if (key == _drawn) return;
        var sameTiles = _drawn is not null && layout == _layout && !_moving && _pulses.Count == 0 && _fading.Count == 0 && !frame.Shown.Any(a => a.JustStarted);
        var was = _looks;
        (_drawn, _layout, _looks) = (key, layout, looks);

        var alone = frame.Shown.Where(a => spots.ContainsKey(a.Id)).ToList();
        if (sameTiles) // a timer ticked: only the tiles that look different are made again
        {
            var solosChanged = false;
            for (var i = 0; i < looks.Count; i++)
            {
                if (looks[i] == was[i]) continue;
                var a = frame.Shown[i];
                if (spots.ContainsKey(a.Id)) { solosChanged = true; continue; }
                var at = Tiles.Children.IndexOf(_tiles[a.Id]);
                Tiles.Children.RemoveAt(at); // the collection refuses to overwrite a place still in use
                Tiles.Children.Insert(at, _tiles[a.Id] = Tile(a, size));
            }
            if (solosChanged) RenderSolos(alone, size);
            return;
        }
        RenderSolos(alone, size);
        frame = frame with { Shown = frame.Shown.Where(a => !spots.ContainsKey(a.Id)).ToList() };

        var now = DateTimeOffset.Now;
        foreach (var id in _pulses.Where(p => p.Value.Until <= now || frame.Shown.All(a => a.Id != p.Key)).Select(p => p.Key).ToList()) _pulses.Remove(id);
        var animate = SystemParameters.ClientAreaAnimation;
        Tiles.Children.Clear();
        var shown = new Dictionary<string, FrameworkElement>();
        foreach (var a in frame.Shown)
        {
            if (a.JustStarted && animate) _pulses[a.Id] = (Auras.Pulse(size + 8, Auras.ForSeverity(a.Severity)), now + PulseLength);
            // the same ring goes into the redrawn tile, so its 3 pulses run to the end while the value ticks
            var tile = Tile(a, size, _pulses.TryGetValue(a.Id, out var p) ? p.Ring : null);
            if (_moving)
            {
                var aura = a;
                tile.MouseLeftButtonDown += (_, e) =>
                {
                    if (!CanDrag(aura.Id) || e.ButtonState != MouseButtonState.Pressed) return; // else the group drags
                    e.Handled = true;
                    Detach(aura, tile);
                };
            }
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
            Tiles.Children.Add(new TextBlock
            {
                Text = CanDrag(null) ? "Auras: drag to move, wheel to resize" : "Auras: locked", Foreground = Brushes.White, Margin = new Thickness(8, 4, 8, 4),
            });
    }

    /// <summary>A tile; in move mode a locked one carries a lock mark.</summary>
    FrameworkElement Tile(ActiveAura a, double size, Ellipse? pulse = null)
    {
        var tile = Auras.AuraTile(a, size, pulse, AuraIcon(a.Icon));
        if (!_moving || CanDrag(a.Id)) return tile;
        var marked = new Grid();
        marked.Children.Add(tile);
        marked.Children.Add(new TextBlock
        {
            Text = "\uE72E", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = Math.Max(10, size * 0.25), Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 6, 0),
        });
        AutomationProperties.SetName(marked.Children[1], "locked"); // the glyph itself is a private-use character
        return marked;
    }

    /// <summary>Drag one aura out of the group: it gets its own window where the tile was, then follows the mouse.</summary>
    void Detach(ActiveAura a, FrameworkElement tile)
    {
        if (_game is not { } g) return;
        var dpi = Dpi;
        var at = tile.PointToScreen(new Point(0, 0)); // device pixels
        var solo = Solo(a, _size);
        _dragging.Add(a.Id); // a redraw mid-drag must not close it or put it back in the group
        double left, top;
        try
        {
            (solo.Left, solo.Top) = (at.X / dpi, at.Y / dpi);
            solo.Show();
            solo.UpdateLayout();
            Tiles.Children.Remove(tile);
            _tiles.Remove(a.Id);
            (left, top) = (solo.Left, solo.Top);
            if (Mouse.LeftButton == MouseButtonState.Pressed) solo.DragMove(); // returns on mouse up
        }
        finally { _dragging.Remove(a.Id); }
        if (solo.Left == left && solo.Top == top)
        {
            // a click, not a drag: the aura stays in the group
            _solos.Remove(a.Id);
            solo.Close();
            _drawn = null;
            return;
        }
        dpi = SoloDpi(solo);
        var (x, y) = AuraPlacement.Fractions(g, solo.Left, solo.Top, solo.ActualWidth * dpi, dpi);
        _drawn = null;
        AuraMoved?.Invoke(a.Id, new AuraSpot(x, y));
    }

    /// <summary>The lone auras' windows: made or redrawn for those shown, closed for the rest.</summary>
    void RenderSolos(IReadOnlyList<ActiveAura> alone, double size)
    {
        foreach (var id in _solos.Keys.Where(id => !_dragging.Contains(id) && alone.All(a => a.Id != id)).ToList())
        {
            _solos[id].Close();
            _solos.Remove(id);
        }
        foreach (var a in alone)
        {
            if (_solos.TryGetValue(a.Id, out var w)) Fill(w, a, size);
            else Solo(a, size);
        }
        PlaceSolos();
    }

    Window Solo(ActiveAura a, double size)
    {
        if (_solos.TryGetValue(a.Id, out var w)) { Fill(w, a, size); return w; }
        w = new Window
        {
            Title = "PoE2 Assistant aura", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = null,
            ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false,
            SizeToContent = SizeToContent.WidthAndHeight,
        };
        var id = a.Id;
        w.SourceInitialized += (_, _) => NativeMethods.OverGame(w, !CanDrag(id));
        AutomationProperties.SetName(w, a.Label);
        w.Closed += (_, _) => { if (_solos.TryGetValue(id, out var open) && open == w) _solos.Remove(id); }; // e.g. Alt+F4
        w.MouseWheel += (_, e) => { if (CanDrag(id)) { e.Handled = true; Resized?.Invoke(id, e.Delta); } };
        w.MouseLeftButtonDown += (_, e) =>
        {
            if (!CanDrag(id) || e.ButtonState != MouseButtonState.Pressed || _game is not { } g) return;
            var now = DateTimeOffset.Now;
            // own double-click: DragMove's move loop eats the button-up WPF's ClickCount needs
            if (_lastClick.Id == id && now - _lastClick.At <= TimeSpan.FromMilliseconds(NativeMethods.DoubleClickMs))
            {
                _lastClick = default;
                _drawn = null;
                AuraDocked?.Invoke(id);
                return;
            }
            _lastClick = (id, now);
            var (left, top) = (w.Left, w.Top);
            _dragging.Add(id);
            try { w.DragMove(); }
            finally { _dragging.Remove(id); }
            if (w.Left == left && w.Top == top) return; // a click, not a move: nothing to save
            _lastClick = default; // a real drag is not the first half of a double-click
            var dpi = SoloDpi(w);
            var (x, y) = AuraPlacement.Fractions(g, w.Left, w.Top, w.ActualWidth * dpi, dpi);
            _drawn = null;
            AuraMoved?.Invoke(id, new AuraSpot(x, y, Spots().GetValueOrDefault(id)?.Scale ?? 1));
        };
        w.DpiChanged += (_, _) => PlaceSolos();
        Fill(w, a, size);
        _solos[id] = w;
        WindowCreated?.Invoke(w);
        return w;
    }

    void Fill(Window w, ActiveAura a, double size)
    {
        var drag = CanDrag(a.Id);
        var h = new WindowInteropHelper(w).Handle;
        if (h != 0) NativeMethods.SetClickThrough(h, !drag);
        w.Content = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(4),
            BorderBrush = !_moving ? Brushes.Transparent : drag ? (Brush)FindResource("Amber") : Brushes.Gray,
            Background = _moving ? new SolidColorBrush(Color.FromArgb(0x55, 0x10, 0x14, 0x18)) : null,
            Child = Tile(a, size * Math.Clamp(Spots().GetValueOrDefault(a.Id)?.Scale ?? 1, 0.4, 3)), ToolTip = _moving && drag ? "Drag to move, wheel to resize, double-click to put it back in the group" : null,
        };
    }

    void PlaceSolos()
    {
        if (_game is not { } g || !IsVisible) return;
        var spots = Spots();
        var dpi = Dpi;
        foreach (var (id, w) in _solos)
        {
            if (_dragging.Contains(id) || !spots.TryGetValue(id, out var s)) continue;
            if (!w.IsVisible) w.Show();
            w.UpdateLayout();
            var d = SoloDpi(w);
            var (left, top) = AuraPlacement.GroupOrigin(g, s.X, s.Y, w.ActualWidth * d, d);
            (w.Left, w.Top) = AuraPlacement.Inside(g, left, top, w.ActualWidth * d, w.ActualHeight * d, d);
        }
    }

    /// <summary>A lone aura's own dpi: it may sit on another monitor than the group.</summary>
    double SoloDpi(Window w) => PresentationSource.FromVisual(w) is null ? Dpi : VisualTreeHelper.GetDpi(w).DpiScaleX;

    void Place()
    {
        if (_game is not { } g || !IsVisible || _dragging.Contains("")) return;
        var dpi = Dpi;
        var (left, top) = AuraPlacement.GroupOrigin(g, _x, _y, ActualWidth * dpi, dpi);
        (Left, Top) = AuraPlacement.Inside(g, left, top, ActualWidth * dpi, ActualHeight * dpi, dpi);
    }
}
