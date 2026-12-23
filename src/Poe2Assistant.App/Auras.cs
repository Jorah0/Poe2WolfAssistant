using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Auras;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.App;

/// <summary>
/// Aura-style displays for the talent tracker, the same in the overlay and the Planner: a stage progress bar, and
/// talent tiles shaped by kind (circle, big circle for a notable, diamond for a keystone) with an order badge.
/// Green is the guide, blue the AI, red a talent to refund or move; each weapon set has its own colour. The next talent
/// glows, and a ring pulses around it a few times when it changes.
/// </summary>
static class Auras
{
    public static readonly Brush Guide = Frozen(Color.FromRgb(0x5b, 0xd9, 0x8a)), AiBlue = Frozen(Color.FromRgb(0x8e, 0xc5, 0xff)),
        Track = Frozen(Color.FromRgb(0x26, 0x2d, 0x35)), TileFill = Frozen(Color.FromRgb(0x1b, 0x21, 0x29)),
        BadgeInk = Frozen(Color.FromRgb(0x10, 0x14, 0x18)), Refund = Frozen(Color.FromRgb(0xff, 0x55, 0x4a));

    static readonly Brush[] SetColours =
        [Frozen(Color.FromRgb(0xb1, 0x8c, 0xff)), Frozen(Color.FromRgb(0xff, 0x9a, 0x3d)), Frozen(Color.FromRgb(0x35, 0xd0, 0xc0))];

    /// <summary>The colour of a weapon set's line and rings: 1 violet, 2 orange, 3 teal. The shared way ahead (0) is the guide's green.</summary>
    public static Brush ForSet(int set) => set <= 0 ? Guide : SetColours[(set - 1) % SetColours.Length];

    /// <summary>A weapon set as the game numbers it: I, II, III.</summary>
    public static string SetMark(int set) => set switch { 0 => "all", 1 => "I", 2 => "II", 3 => "III", _ => set.ToString(System.Globalization.CultureInfo.InvariantCulture) };

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>The whole tracker: the stage bar (with a guide) and a row of the guide's next talents and the AI's pick.</summary>
    public static UIElement? Group(TalentTracker? t, bool pulse, double tile = 34)
    {
        if (t is null || t is { Stage: null, Next.Count: 0, AiPick: null }) return null; // weapon-set lines alone belong on the tree
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        if (t.Stage is not null) panel.Children.Add(Bar($"{t.Stage} · talents {t.Taken}/{t.Total}", t.Taken, t.Total));
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        for (var i = 0; i < t.Next.Count; i++)
            row.Children.Add(Tile(t.Next[i], (i + 1).ToString(), Guide, glow: i == 0, pulse, tile,
                $"Guide, take {(i == 0 ? "next" : $"number {i + 1}")}: {t.Next[i].Name}"));
        if (t.Stage is not null && t.Next.Count == 0)
            row.Children.Add(new TextBlock
            {
                Text = t.Taken >= t.Total ? "Stage done" : "The guide's next talent isn't connected to your tree yet",
                Foreground = Guide, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 200,
            });
        if (t.AiPick is { } ai)
            row.Children.Add(Tile(ai, "AI", AiBlue, glow: t.Next.Count == 0, pulse, tile,
                $"{(t.AiTier == "claude" ? "Claude" : "Local AI")} suggests: {ai.Name}"));
        panel.Children.Add(row);
        var fix = t.Remove.Select(n => n.Name).Concat(t.Changes.Select(n => $"{n.Name} → {(n.Set == 0 ? "both sets" : "set " + SetMark(n.Set))}")).ToList();
        if (fix.Count > 0)
            panel.Children.Add(new TextBlock
            {
                Text = "Refund or move: " + string.Join(" · ", fix.Take(2)) + (fix.Count > 2 ? $" · +{fix.Count - 2}" : ""),
                Foreground = Refund, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
        return panel;
    }

    /// <summary>A progress bar with its label on it; total 0 shows an empty track.</summary>
    public static UIElement Bar(string label, int value, int total)
    {
        var done = Math.Clamp(value, 0, Math.Max(total, 0));
        var grid = new Grid { Height = 16 };
        AutomationProperties.SetName(grid, label);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(done, 0.0001), GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(total - done, 0.0001), GridUnitType.Star) });
        var track = new Border { Background = Track, CornerRadius = new CornerRadius(3) };
        Grid.SetColumnSpan(track, 2);
        grid.Children.Add(track);
        if (done > 0)
            grid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = new LinearGradientBrush(Color.FromRgb(0x2f, 0x9e, 0x5c), Color.FromRgb(0x5b, 0xd9, 0x8a), 0),
            });
        var text = new TextBlock
        {
            Text = label, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
            Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumnSpan(text, 2);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>One talent: its shape by kind in the colour of who picked it, the badge, and its name underneath.</summary>
    public static UIElement Tile(TrackerNode n, string badge, Brush color, bool glow, bool pulse, double size, string spoken)
    {
        var box = new Grid { Width = size + 8, Height = size + 8 };
        Shape shape = n.Kind switch
        {
            NodeKind.Keystone => new Rectangle { Width = size * 0.72, Height = size * 0.72, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(45) },
            NodeKind.Notable => new Ellipse { Width = size, Height = size },
            _ => new Ellipse { Width = size * 0.7, Height = size * 0.7 },
        };
        shape.Stroke = color;
        shape.StrokeThickness = n.Kind is NodeKind.Notable or NodeKind.Keystone ? 3 : 2;
        shape.Fill = glow ? Tint(color) : TileFill;
        shape.HorizontalAlignment = HorizontalAlignment.Center;
        shape.VerticalAlignment = VerticalAlignment.Center;
        if (glow && pulse && SystemParameters.ClientAreaAnimation) box.Children.Add(Halo(size + 6, color));
        if (glow) shape.Effect = new DropShadowEffect { Color = (color as SolidColorBrush)?.Color ?? Colors.White, BlurRadius = 16, ShadowDepth = 0, Opacity = 0.9 };
        box.Children.Add(shape);
        box.Children.Add(new Border
        {
            Background = color, CornerRadius = new CornerRadius(7), MinWidth = 14, Height = 14, Padding = new Thickness(3, 0, 3, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = badge, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = BadgeInk, HorizontalAlignment = HorizontalAlignment.Center },
        });
        var tile = new StackPanel { Width = Math.Max(size + 30, 64), Margin = new Thickness(0, 0, 6, 0) };
        AutomationProperties.SetName(tile, n.Toward is null ? spoken : $"{spoken}, toward {n.Toward}");
        tile.Children.Add(box);
        tile.Children.Add(new TextBlock
        {
            Text = n.Name, FontSize = 10, Foreground = color, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 28, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (n.Toward is { } toward)
            tile.Children.Add(new TextBlock
            {
                Text = "→ " + toward, FontSize = 9, Foreground = color, Opacity = 0.75, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        return tile;
    }

    /// <summary>A warning as an amber alert aura: glyph, text, tinted background.</summary>
    public static UIElement Alert(string text, Brush amber)
    {
        var b = new Border
        {
            BorderBrush = amber, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Background = Tint(amber, 0x22), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 2, 0, 2),
            Child = new TextBlock { Text = "⚠  " + text, Foreground = amber, TextWrapping = TextWrapping.Wrap },
        };
        AutomationProperties.SetName(b, "Warning: " + text);
        return b;
    }

    public static readonly Brush WarnAmber = Frozen(Color.FromRgb(0xE8, 0xA3, 0x3D)), DangerRed = Frozen(Color.FromRgb(0xE5, 0x53, 0x4B));
    static readonly Brush Sweep = Frozen(Color.FromArgb(0x66, 0, 0, 0));

    public static Brush ForSeverity(AuraSeverity s) => s switch { AuraSeverity.Danger => DangerRed, AuraSeverity.Warning => WarnAmber, _ => AiBlue };

    /// <summary>
    /// One mechanic aura, WeakAuras style: a rounded square with a border in its severity colour and a static glow,
    /// a glyph, the value on it, a clockwise sweep darkening the part of its time that has run out, the label under it.
    /// Fades in (150 ms) when it just started; <paramref name="pulse"/> is its running <see cref="Pulse"/> ring, kept by
    /// the caller across redraws so the 3 pulses finish. Nothing animates with Windows animations off.
    /// </summary>
    public static FrameworkElement AuraTile(ActiveAura a, double size, Ellipse? pulse = null, ImageSource? icon = null)
    {
        var color = ForSeverity(a.Severity);
        var face = new Grid { Width = size, Height = size, ClipToBounds = true };
        if (icon is not null) face.Children.Add(new Image { Source = icon, Stretch = Stretch.UniformToFill });
        else face.Children.Add(new TextBlock
        {
            // a letter glyph until the wiki icon is cached (AuraIcons)
            Text = a.Label.Length > 0 ? char.ToUpperInvariant(a.Label[0]).ToString() : "?",
            FontSize = size * 0.5, FontWeight = FontWeights.Bold, Foreground = color, Opacity = 0.45,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        if (a.Progress is { } p && 1 - p > 0.001) face.Children.Add(new System.Windows.Shapes.Path { Fill = Sweep, Data = Pie(size, 1 - Math.Clamp(p, 0, 1)) });
        if (a.Value is { Length: > 0 } v)
            face.Children.Add(new TextBlock
            {
                Text = v, FontSize = size * 0.3, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 1, Color = Colors.Black },
            });
        var square = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.18), BorderBrush = color, BorderThickness = new Thickness(2),
            Background = TileFill, Child = face,
            Effect = new DropShadowEffect { Color = ((SolidColorBrush)color).Color, BlurRadius = size * 0.35, ShadowDepth = 0, Opacity = 0.8 },
        };
        face.Clip = new RectangleGeometry(new Rect(0, 0, size - 4, size - 4), size * 0.15, size * 0.15);
        var box = new Grid { Width = size + 10, Height = size + 10 };
        if (pulse is not null)
        {
            (pulse.Parent as Panel)?.Children.Remove(pulse); // from the tile this one replaces
            box.Children.Add(pulse);
        }
        box.Children.Add(square);
        var tile = new StackPanel { Width = Math.Max(size + 24, 60), Margin = new Thickness(3, 0, 3, 0) };
        AutomationProperties.SetName(tile, a.Value is null ? a.Label : $"{a.Label}: {a.Value}");
        tile.Children.Add(box);
        tile.Children.Add(new TextBlock
        {
            Text = a.Label, FontSize = Math.Max(10, size * 0.22), FontWeight = FontWeights.SemiBold, Foreground = color,
            TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 1, Color = Colors.Black },
        });
        if (a.JustStarted && SystemParameters.ClientAreaAnimation) tile.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        return tile;
    }

    /// <summary>The 3-time ring pulse of a starting aura (see <see cref="Halo"/>).</summary>
    public static Ellipse Pulse(double size, Brush color) => Halo(size, color);

    static readonly Brush WarmGlow = FrozenRadial(Color.FromArgb(0x59, 0xFF, 0xD3, 0x8A)); // #FFD38A at 35% in the middle

    static Brush FrozenRadial(Color c)
    {
        var b = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    /// <summary>
    /// One talent on the game's own passive tree, placed on a game-sized canvas (<paramref name="dpi"/>: device pixels
    /// per DIP): a soft warm glow inside a ring, green for the guide (with its order number) or blue for the AI. The
    /// next one is brighter, with a static glow; <paramref name="pulse"/> adds the 3-time ring when it just changed.
    /// Red asks for a refund ("×1" first) or a move ("→ II"); a thin ring marks a taken node on a weapon set's line, and
    /// a talent to take in one set has that set's ring around its own.
    /// </summary>
    public static FrameworkElement TreeRing(TreeGlow g, double dpi, bool pulse)
    {
        var size = 2 * g.Radius / dpi;
        var quiet = g.Kind == GlowKind.WeaponSet;
        var color = g.Kind switch
        {
            GlowKind.Guide => Guide, GlowKind.Ai => AiBlue, GlowKind.WeaponSet => ForSet(g.Set), _ => Refund,
        };
        var box = new Grid { Width = size + 16, Height = size + 16, IsHitTestVisible = false };
        box.Children.Add(new Ellipse
        {
            Width = size, Height = size, Fill = quiet || color == Refund ? null : WarmGlow, Stroke = color,
            StrokeThickness = g.Next || color == Refund ? 3 : 2, Opacity = g.Next || color == Refund ? 1 : 0.75,
            Effect = g.Next ? new DropShadowEffect { BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9, Color = ((SolidColorBrush)color).Color } : null,
        });
        if (pulse && SystemParameters.ClientAreaAnimation) box.Children.Add(Halo(size + 12, color));
        if (!quiet && g.Kind is GlowKind.Guide or GlowKind.Ai && g.Set > 0)
            box.Children.Add(new Ellipse { Width = size + 10, Height = size + 10, Stroke = ForSet(g.Set), StrokeThickness = 2 });
        var badge = g.Kind switch
        {
            GlowKind.Remove => "×" + g.Order?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            GlowKind.ChangeSet => "→ " + SetMark(g.Set),
            _ => g.Order?.ToString(System.Globalization.CultureInfo.InvariantCulture) + (!quiet && g.Set > 0 ? " " + SetMark(g.Set) : ""),
        };
        if (quiet) // which set, in small print beside the ring: its colour must not be the only sign
            box.Children.Add(new TextBlock
            {
                Text = SetMark(g.Set), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = color, Opacity = 0.9,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = new TranslateTransform(size * 0.36 + 7, size * 0.36 + 7), // just outside the ring, lower right
            });
        if (badge.Length > 0)
            box.Children.Add(new Border
            {
                Background = color, CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = badge, FontWeight = FontWeights.Bold, FontSize = 12, Foreground = BadgeInk },
            });
        AutomationProperties.SetName(box, g.Kind switch
        {
            GlowKind.Guide => $"Guide talent {g.Order}", GlowKind.Ai => "AI talent", GlowKind.Remove => $"Refund talent {g.Order}",
            GlowKind.ChangeSet => $"Move talent to weapon set {SetMark(g.Set)}", _ => $"Weapon set {SetMark(g.Set)}",
        });
        Canvas.SetLeft(box, g.X / dpi - box.Width / 2);
        Canvas.SetTop(box, g.Y / dpi - box.Height / 2);
        return box;
    }

    /// <summary>A weapon set's connection on the game's own tree: solid where taken, dashed for the way ahead.</summary>
    public static Line TreeLine(TreeGlowLine l, double dpi) => new()
    {
        X1 = l.X1 / dpi, Y1 = l.Y1 / dpi, X2 = l.X2 / dpi, Y2 = l.Y2 / dpi, Stroke = ForSet(l.Set), StrokeThickness = 3,
        StrokeDashArray = l.Planned ? [3, 2] : null, Opacity = 0.7, IsHitTestVisible = false,
    };

    /// <summary>"+N": auras that did not fit in the group.</summary>
    public static FrameworkElement Overflow(int n, double size)
    {
        var t = new TextBlock
        {
            Text = "+" + n, FontSize = size * 0.35, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, size * 0.3), Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 1, Color = Colors.Black },
        };
        AutomationProperties.SetName(t, $"{n} more auras");
        return t;
    }

    /// <summary>A pie slice from 12 o'clock, clockwise, over <paramref name="fraction"/> of the square (radius covers the corners).</summary>
    static Geometry Pie(double size, double fraction)
    {
        var c = new Point(size / 2, size / 2);
        var r = size; // past the corners: the face clips it to the square
        if (fraction >= 0.999) return new RectangleGeometry(new Rect(0, 0, size, size));
        var angle = fraction * 2 * Math.PI;
        var end = new Point(c.X + r * Math.Sin(angle), c.Y - r * Math.Cos(angle));
        var fig = new PathFigure { StartPoint = c, IsClosed = true };
        fig.Segments.Add(new LineSegment(new Point(c.X, c.Y - r), false));
        fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, false));
        var g = new PathGeometry([fig]);
        g.Freeze();
        return g;
    }

    static Brush Tint(Brush color, byte alpha = 0x55) =>
        color is SolidColorBrush s ? Frozen(Color.FromArgb(alpha, s.Color.R, s.Color.G, s.Color.B)) : color;

    /// <summary>
    /// The pulse when the next talent just changed: a ring that fades in and out three times around the (steadily
    /// glowing) tile. It animates a plain ring's opacity, not the blur effect, which the layered overlay would
    /// re-render in software every frame over the game; never endless; the caller skips it with Windows animations off.
    /// </summary>
    static Ellipse Halo(double size, Brush color)
    {
        var ring = new Ellipse { Width = size, Height = size, Stroke = color, StrokeThickness = 3, Opacity = 0, IsHitTestVisible = false };
        ring.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 0.9, TimeSpan.FromMilliseconds(600))
        {
            AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), EasingFunction = new SineEase(), FillBehavior = FillBehavior.Stop,
        });
        return ring;
    }
}
