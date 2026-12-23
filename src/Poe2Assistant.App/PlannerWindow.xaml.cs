using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Poe2Assistant.Core;
using Poe2Assistant.Core.BuildMath;
using Poe2Assistant.Core.Planner;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.App;

/// <summary>What the Planner asks the app to do.</summary>
public sealed record PlannerHooks(
    Func<Task<IReadOnlyList<string>>> Scan,
    Func<string?> PobCode,
    Action<bool> SetCollecting,
    Func<string, Task> CheckUpgrade,
    Func<Task> AskClaude,
    Action<BuildProfile> SaveProfile,
    Func<Task> AskLocal);

/// <summary>
/// Planning out of game: scan every source, tick the checklist, see the passive route, export it to PoB, collect gear
/// copied with Ctrl+C. It reads and writes nothing in the game.
/// </summary>
public partial class PlannerWindow : Window
{
    static readonly Brush Gold = Frozen(0xd4, 0xa7, 0x3a), Blue = Frozen(0x3a, 0xa0, 0xff), Grey = Frozen(0x55, 0x58, 0x60),
        EdgeGrey = Frozen(0x33, 0x36, 0x3d), Green = Frozen(0x5b, 0xd9, 0x8a), Red = Frozen(0xf0, 0x6b, 0x5a);

    readonly AssistantEngine _engine;
    readonly GearCollector _gear;
    readonly PlannerHooks _hooks;
    string? _checklistKey, _routeKey, _gearKey;
    IReadOnlyList<int> _route = [];
    RouteView? _view;
    bool _fitted;
    string? _drawnBuild; // the build the picture was fitted to
    Point? _dragFrom;
    DateTime _saidAt = DateTime.MinValue;

    public PlannerWindow(AssistantEngine engine, GearCollector gear, PlannerHooks hooks)
    {
        InitializeComponent();
        WireTreeZoom();
        Themes.Attach(this);
        _engine = engine;
        _gear = gear;
        _hooks = hooks;
        Closed += (_, _) => hooks.SetCollecting(false);
    }

    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    public void Render(OverlayState s, bool collecting)
    {
        // a button's own message stays readable for 10 s before the live status takes the line back
        if (ScanButton.IsEnabled && ClaudeButton.IsEnabled && DateTime.Now - _saidAt > TimeSpan.FromSeconds(10))
            Status.Text = s.Notices.LastOrDefault() is { } n ? $"{s.AiStatus} · {n}" : s.AiStatus;
        RenderChecklist();
        RenderRoute(s.Tracker);
        RenderGear(collecting);
        RenderMath();
        var review = ReportText.Build(s, _engine.Session);
        if (review != ReviewText.Text) ReviewText.Text = review;
    }

    // ---- checklist ----

    void RenderChecklist()
    {
        var c = _engine.Checklist;
        var items = c?.Items ?? [];
        var key = string.Join('\u001f', items.Select(i => $"{i.Kind}{i.Done}{i.Text}")) + c?.SaveError;
        if (key == _checklistKey) return; // rebuilt only on change, so a click isn't lost to a redraw
        _checklistKey = key;

        ChecklistHint.Text = items.Count == 0
            ? "No to-dos yet. Press Scan: the local AI reviews your build, and its passive picks, gear priorities and next steps land here."
            : "Tick what you've done. While you play, the overlay shows the first unticked to-do. Passive picks tick themselves once a new PoB code (or GGG) shows them taken."
              + (c?.SaveError is { } err ? $"\nCouldn't save the checklist: {err}" : "");
        // Keep the user's place: the scroll position, and keyboard focus on the row at the same position (a ticked
        // to-do moves to the bottom, so that row is the next one).
        var scroller = ScrollerOf(ChecklistList);
        var offset = scroller?.VerticalOffset ?? 0;
        var focusAt = ChecklistList.IsKeyboardFocusWithin
            ? ChecklistList.Items.OfType<CheckBox>().ToList().FindIndex(b => b.IsKeyboardFocusWithin) : -1;

        ChecklistList.Items.Clear();
        foreach (var item in items)
        {
            var tag = item.Kind switch { ChecklistKind.Passive => "Passive", ChecklistKind.Gear => "Gear", _ => "Step" };
            var box = new CheckBox
            {
                IsChecked = item.Done,
                Margin = new Thickness(0, 3, 0, 3),
                Content = new TextBlock { Text = $"[{tag}] {item.Text}{(item.Tier == "claude" ? "  (Claude)" : "")}", TextWrapping = TextWrapping.Wrap },
            };
            // Checked/Unchecked, not Click: a screen reader's toggle never raises Click.
            box.Checked += (_, _) => Tick(c!, item, true);
            box.Unchecked += (_, _) => Tick(c!, item, false);
            ChecklistList.Items.Add(box);
        }

        if (scroller is null && focusAt < 0) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            scroller?.ScrollToVerticalOffset(offset);
            if (focusAt >= 0 && ChecklistList.Items.Count > 0 && ChecklistList.Items[Math.Min(focusAt, ChecklistList.Items.Count - 1)] is CheckBox b)
                b.Focus();
        });
    }

    void Tick(Checklist c, ChecklistItem item, bool done)
    {
        c.SetDone(item, done);
        Dispatcher.BeginInvoke(RenderChecklist); // redraw now (not at the next 1 s tick), after this event is done
    }

    static ScrollViewer? ScrollerOf(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (ScrollerOf(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    // ---- build math ----

    static readonly (string Label, double? Value)[] RefHits =
        [("Auto (by focus)", null), ("20% of life+ES", 0.2), ("30% of life+ES", 0.3), ("40% of life+ES", 0.4), ("60% of life+ES", 0.6)];
    bool _fillingProfile;
    BuildProfile? _filled;
    string? _mathKey;

    void FillProfile()
    {
        _fillingProfile = true;
        var p = _engine.Profile;
        Fill(MitigationBox, p.Mitigation); Fill(DamageBox, p.DamageType); Fill(BuildTypeBox, p.BuildType);
        Fill(CritBox, p.Crit); Fill(FocusBox, p.Focus); Fill(PriorityBox, p.Priority);
        if (RefHitBox.Items.Count == 0) foreach (var r in RefHits) RefHitBox.Items.Add(r.Label);
        RefHitBox.SelectedIndex = Math.Max(0, Array.FindIndex(RefHits, r => r.Value == p.ReferenceHitPct));
        _fillingProfile = false;
    }

    static void Fill<T>(ComboBox box, T value) where T : struct, Enum
    {
        if (box.Items.Count == 0) foreach (var v in Enum.GetValues<T>()) box.Items.Add(v);
        box.SelectedItem = value;
    }

    void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingProfile || RefHitBox.SelectedIndex < 0) return;
        var p = new BuildProfile((Mitigation)MitigationBox.SelectedItem, (DamageType)DamageBox.SelectedItem, (BuildType)BuildTypeBox.SelectedItem,
            (CritChoice)CritBox.SelectedItem, (Focus)FocusBox.SelectedItem, (Priority)PriorityBox.SelectedItem, RefHits[RefHitBox.SelectedIndex].Value);
        if (p != _engine.Profile) _hooks.SaveProfile(p);
    }

    void RenderMath()
    {
        if (_engine.Profile != _filled) { FillProfile(); _filled = _engine.Profile; } // only on change (e.g. a character switch)
        var r = _engine.BuildReport;
        var trends = _engine.History?.Trends() ?? "";
        var key = (r is null ? "" : $"{r.Profile}{r.Gains.Count}{r.Nodes.Count}{r.BestLine}{string.Join(',', r.Survival)}{string.Join(',', r.Damage)}") + trends;
        if (key == _mathKey) return;
        _mathKey = key;
        MathText.Text = (r is null ? "Load a PoB code (Scan, or paste it in Settings) to see survival and damage maths for this character.\n" : MathReportText(r))
            + (trends.Length > 0 ? "\n" + trends : "\nTrends appear after a few interval scans (every 5 minutes by default).");
    }

    static string MathReportText(MathReport r)
    {
        var p = r.Profile;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Using: {p.Mitigation} · {p.DamageType} · {p.BuildType} · crit {(p.Crit ? "yes" : "no")} · {p.Focus} · {p.Priority} · reference hit {p.ReferenceHitPct * 100:0}% of life+ES");
        if (p.Detected.Count > 0) sb.AppendLine("Detected (Auto): " + string.Join("; ", p.Detected));
        sb.AppendLine().AppendLine("SURVIVAL");
        foreach (var l in r.Survival) sb.AppendLine($"  {l.Label,-28} {l.Value}");
        sb.AppendLine().AppendLine("DAMAGE");
        foreach (var l in r.Damage) sb.AppendLine($"  {l.Label,-28} {l.Value}");
        sb.AppendLine().AppendLine("WHAT HELPS MOST (estimate, weighted by your priority)");
        foreach (var g in r.Gains)
            sb.AppendLine($"  {g.Change,-34} DPS {g.DamagePct,6:+0.0;-0.0;0}%   EHP {g.SurvivalPct,6:+0.0;-0.0;0}%{(g.Note.Length > 0 ? "   " + g.Note : "")}");
        if (r.Nodes.Count > 0)
        {
            sb.AppendLine().AppendLine("REACHABLE PASSIVES, BEST PER POINT");
            foreach (var n in r.Nodes.Take(12))
                sb.AppendLine($"  {n.Name,-34} {n.PointCost} pt   DPS {n.DamagePct,6:+0.0;-0.0;0}%   EHP {n.SurvivalPct,6:+0.0;-0.0;0}%");
        }
        if (r.Missing.Count > 0) sb.AppendLine().AppendLine("Not in the PoB code, so left out: " + string.Join("; ", r.Missing));
        return sb.ToString();
    }

    // ---- passive route ----

    void RenderRoute(TalentTracker? tracker)
    {
        var b = _engine.Build;
        var t = _engine.Tree;
        var picks = _engine.Checklist?.Items.Where(i => i is { Kind: ChecklistKind.Passive, Done: false, NodeId: not null })
            .Select(i => i.NodeId!.Value).ToList() ?? [];
        var p = _engine.Progress;
        var key = $"{b?.Fingerprint}|{t is null}|{string.Join(',', picks)}|{p?.Stage}|{string.Join(',', p?.Path ?? [])}|{string.Join(',', p?.OffGuide ?? [])}|{tracker?.Key()}"
            + $"|{string.Join(',', p?.Path.Select(id => p.WeaponSets.GetValueOrDefault(id)) ?? [])}|{string.Join(',', b?.WeaponSets.Values.Distinct().Order().Select(b.WeaponLineName) ?? [])}";
        if (key == _routeKey) return;
        _routeKey = key;
        TrackerHost.Content = Auras.Group(tracker, pulse: true, tile: 40);
        TreeCanvas.Children.Clear();
        WeaponSetLegend.Children.Clear();
        _route = [];
        _view = null; // nothing drawn: a double-click has nothing to fit

        if (b is null) { RouteText.Text = "No build yet: copy your PoB export and press Scan to see your passive tree."; return; }
        if (t is null) { RouteText.Text = "The passive tree data isn't available, so there's no picture. It downloads by itself when the internet is back."; return; }

        var (route, unreachable) = t.Route(b.AllocatedNodes, b.AscendancyName, picks);
        _route = route;
        // a ticked pick redraws the route but keeps where the player zoomed; a new build opens on its focus again
        if (b.Fingerprint != _drawnBuild) _fitted = false;
        _drawnBuild = b.Fingerprint;
        Draw(RouteView.Of(t, b.AllocatedNodes, route, pad: 300, whole: true, ascendancy: b.AscendancyName,
            guidePath: p?.Path, guideLater: p?.Unreached.ToHashSet(), offGuide: p is { Related: true } ? p.OffGuide.ToHashSet() : null), tracker);
        ShowWeaponSets(b);
        string Name(int id) => t.Nodes.GetValueOrDefault(id)?.Name ?? id.ToString();
        var lines = new List<string>();
        if (p is { Stage: { } stage })
            lines.Add(p.Path.Count == 0
                ? $"Guide · {stage}: {(p.Taken >= p.Total ? "every talent of this stage is taken." : "its next talent isn't connected to your tree yet.")}"
                : $"Guide · {stage}, {p.Path.Count} to take in this order: " + string.Join(" · ", p.Path.Select((id, i) => $"{i + 1}. {Name(id)}"))
                  );
        if (p is { Remove.Count: > 0 }) lines.Add($"Refund, in this order: {string.Join(" · ", p.Remove.Select((id, i) => $"×{i + 1} {Name(id)}"))}");
        if (p is { SetChanges.Count: > 0 })
            lines.Add($"Move to another weapon set: {string.Join(" · ", p.SetChanges.Select(c => $"{Name(c.Key)} → {Auras.SetMark(c.Value)}"))}");
        if (p is { Stage: not null, Related: false }) lines.Add("This guide shares no talent with your build, so it can't say what to refund. Is it the right guide?");
        else if (p?.OffGuide.Except(p.Remove).ToList() is { Count: > 0 } wait)
            lines.Add($"Not in this stage, but keep for now (a later stage or a talent you need hangs on them): {string.Join(", ", wait.Select(Name))}");
        if (_engine.Guide is null) lines.Add("No guide: load one in Settings → Build guide to see what it says to take and refund.");
        var guided = p?.Path.ToHashSet() ?? [];
        var aiOwn = route.Distinct().Where(id => !guided.Contains(id)).ToList(); // numbered as on the tree
        lines.Add(route.Count == 0
            ? "AI: no talent picks yet. Press Ask local AI."
            : aiOwn.Count == 0 ? "AI agrees with the guide: its picks are all on the guide's path."
            : $"AI suggests, {aiOwn.Count} points beyond the guide, in this order: " + string.Join(" · ", aiOwn.Select((id, i) => $"{i + 1}. {Name(id)}"))
              + (unreachable.Count > 0 ? $"\nCan't reach from your tree: {string.Join(", ", unreachable.Select(Name))}" : ""));
        RouteText.Text = string.Join("\n", lines);
    }

    /// <summary>The legend's weapon sets: each line's colour, its weapon and skills, and how many points it holds.</summary>
    void ShowWeaponSets(BuildSnapshot b)
    {
        foreach (var set in b.WeaponSets.GroupBy(s => s.Value).OrderBy(s => s.Key))
        {
            var text = new TextBlock { Margin = new Thickness(0, 0, 12, 0) };
            text.Inlines.Add(new System.Windows.Documents.Run("━◯ ") { Foreground = Auras.ForSet(set.Key), FontWeight = FontWeights.Bold });
            text.Inlines.Add($"set {Auras.SetMark(set.Key)}: {b.WeaponLineName(set.Key)} ({set.Count()} points)");
            WeaponSetLegend.Children.Add(text);
        }
    }

    void Draw(RouteView v, TalentTracker? tracker)
    {
        if (v.Nodes.Count == 0) return;
        _view = v;
        TreeCanvas.Width = Math.Max(v.Width, 1);
        TreeCanvas.Height = Math.Max(v.Height, 1);
        var byId = v.Nodes.ToDictionary(n => n.Id);
        const double k = 1; // tree units: the zoom makes them readable
        var remove = (tracker?.Remove ?? []).Select((n, i) => (n.Id, At: i + 1)).Where(x => x.Id is not null).ToDictionary(x => x.Id!.Value, x => x.At);
        var move = (tracker?.Changes ?? []).Where(n => n.Id is not null).ToDictionary(n => n.Id!.Value, n => n.Set);
        var sets = new Dictionary<int, int>(tracker?.TakenSets ?? new Dictionary<int, int>()); // taken, and the guide's next few
        foreach (var n in tracker?.Next ?? []) if (n is { Id: { } id, Set: > 0 }) sets[id] = n.Set;
        var tracks = (tracker?.Lines ?? []).Where(l => l.Set > 0).ToDictionary(l => (Math.Min(l.A, l.B), Math.Max(l.A, l.B)));
        bool Apart(int x, int y) => sets.GetValueOrDefault(x) is > 0 and var i && sets.GetValueOrDefault(y) is > 0 and var j && i != j; // two sets never connect
        foreach (var (a, b) in v.Edges)
        {
            var (na, nb) = (byId[a], byId[b]);
            var lit = Lit(na.State) && Lit(nb.State);
            var track = tracks.GetValueOrDefault((Math.Min(a, b), Math.Max(a, b)));
            TreeCanvas.Children.Add(new Line
            {
                X1 = na.X - v.Left, Y1 = na.Y - v.Top, X2 = nb.X - v.Left, Y2 = nb.Y - v.Top,
                Stroke = track is not null ? Auras.ForSet(track.Set) : !lit || Apart(a, b) ? EdgeGrey : na.State == NodeState.GuideNext || nb.State == NodeState.GuideNext ? Green
                    : na.State == NodeState.Route || nb.State == NodeState.Route ? Blue : Gold,
                StrokeThickness = (track is not null ? 20 : lit ? 14 : 8) * k,
                StrokeDashArray = track is { Planned: true } ? [2, 1] : null,
            });
        }
        foreach (var n in v.Nodes.OrderBy(n => n.State)) // route last, on top
        {
            var size = k * n.Kind switch
            {
                NodeKind.Keystone => 110, NodeKind.Notable => 80, NodeKind.JewelSocket => 70,
                NodeKind.ClassStart or NodeKind.AscendancyStart => 90, _ => 46,
            };
            if (sets.TryGetValue(n.Id, out var set))
            {
                var ring = new Ellipse { Width = size + 44, Height = size + 44, Stroke = Auras.ForSet(set), StrokeThickness = 10 * k, IsHitTestVisible = false };
                Canvas.SetLeft(ring, n.X - v.Left - size / 2.0 - 22);
                Canvas.SetTop(ring, n.Y - v.Top - size / 2.0 - 22);
                TreeCanvas.Children.Add(ring);
                var mark = new TextBlock { Text = Auras.SetMark(set), FontSize = 70 * k, FontWeight = FontWeights.Bold, Foreground = Auras.ForSet(set), IsHitTestVisible = false };
                Canvas.SetLeft(mark, n.X - v.Left + size / 2.0 + 10);
                Canvas.SetTop(mark, n.Y - v.Top + size / 2.0 - 20);
                TreeCanvas.Children.Add(mark);
            }
            if (remove.ContainsKey(n.Id) || move.ContainsKey(n.Id))
            {
                var ring = new Ellipse { Width = size + 90, Height = size + 90, Stroke = Red, StrokeThickness = 18 * k, IsHitTestVisible = false };
                Canvas.SetLeft(ring, n.X - v.Left - size / 2.0 - 45);
                Canvas.SetTop(ring, n.Y - v.Top - size / 2.0 - 45);
                TreeCanvas.Children.Add(ring);
            }
            var fix = remove.TryGetValue(n.Id, out var nth) ? $"×{nth}" : move.TryGetValue(n.Id, out var to) ? $"→ {Auras.SetMark(to)}" : null;
            var dot = new Ellipse
            {
                Width = size, Height = size,
                Fill = n.State switch
                {
                    NodeState.GuideNext => Green, NodeState.Route => Blue, NodeState.Allocated or NodeState.OffGuide => Gold, _ => Grey,
                },
                // a ring says who wants it: red, refund or move it (dashed: not the guide's, but keep it for now); green, the guide's later this stage
                Stroke = fix is not null || n.State == NodeState.OffGuide ? Red : n.State == NodeState.GuideLater ? Green : null,
                StrokeDashArray = fix is null && n.State == NodeState.OffGuide ? [1, 0.7] : null,
                StrokeThickness = 16 * k,
                ToolTip = n.Name, // the full card is built when it opens: thousands of nodes, few pointed at
                Cursor = Cursors.Arrow,
            };
            dot.ToolTipOpening += (_, _) => { if (dot.ToolTip is string) dot.ToolTip = NodeTip(n, fix, sets.GetValueOrDefault(n.Id)); };
            ToolTipService.SetInitialShowDelay(dot, 150);
            AutomationProperties.SetName(dot, n.Name + (set > 0 ? $", weapon set {Auras.SetMark(set)}" : "")
                + (nth > 0 ? $", refund number {nth}" : move.TryGetValue(n.Id, out var goes) ? $", move to weapon set {Auras.SetMark(goes)}" : ""));
            Canvas.SetLeft(dot, n.X - v.Left - size / 2.0);
            Canvas.SetTop(dot, n.Y - v.Top - size / 2.0);
            TreeCanvas.Children.Add(dot);
            if (n.State == NodeState.GuideNext && n.Order == 1)
                dot.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0x5b, 0xd9, 0x8a), BlurRadius = 60, ShadowDepth = 0 };
            if (n.Order == 0 && fix is null) continue;
            var label = new TextBlock
            {
                Text = fix ?? (n.State == NodeState.Route ? $"AI {n.Order}" : n.Order.ToString()), FontSize = 110 * k, FontWeight = FontWeights.Bold,
                Foreground = fix is not null ? Red : n.State == NodeState.Route ? Blue : Brushes.White, IsHitTestVisible = false,
            };
            // guide numbers sit above-right, AI labels below-right, so neighbouring picks of the two don't overlap
            Canvas.SetLeft(label, n.X - v.Left + size / 2.0);
            Canvas.SetTop(label, n.State == NodeState.Route ? n.Y - v.Top + size / 2.0 : n.Y - v.Top - size / 2.0 - 110 * k);
            TreeCanvas.Children.Add(label);
        }
        if (!_fitted) FitFocus(); // no-op until the tab has a size; SizeChanged fits it then
    }

    static bool Lit(NodeState s) => s is NodeState.Allocated or NodeState.OffGuide or NodeState.Route or NodeState.GuideNext;

    /// <summary>What pointing at a node shows: its name, kind, every stat line and whether it is taken.</summary>
    static ToolTip NodeTip(ViewNode n, string? fix, int set)
    {
        var panel = new StackPanel { MaxWidth = 360 };
        panel.Children.Add(new TextBlock { Text = n.Name, FontWeight = FontWeights.Bold, FontSize = 14 });
        var kind = n.Kind switch
        {
            NodeKind.Keystone => "Keystone", NodeKind.Notable => "Notable", NodeKind.JewelSocket => "Jewel socket",
            NodeKind.Attribute => "Attribute", NodeKind.ClassStart => "Class start", NodeKind.AscendancyStart => "Ascendancy start", _ => "Passive",
        };
        panel.Children.Add(new TextBlock { Text = n.Ascendancy is { } a ? $"{kind} · {a}" : kind, Opacity = 0.7 });
        foreach (var stat in n.Stats ?? [])
            panel.Children.Add(new TextBlock { Text = stat, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 6, 0, 0), FontWeight = FontWeights.SemiBold,
            Text = (set > 0 ? $"Weapon set {Auras.SetMark(set)} · " : "") + (fix is not null ? fix[0] == '×' ? $"Refund, number {fix[1..]}: the guide doesn't use it" : $"Move to weapon set {fix[2..]}" : n.State switch
            {
                NodeState.Allocated => "Allocated", NodeState.OffGuide => "Allocated, not in this guide stage: keep it for now",
                NodeState.GuideNext => $"Guide: take {(n.Order == 1 ? "next" : $"as number {n.Order}")}", NodeState.GuideLater => "Guide: later this stage",
                NodeState.Route => $"AI suggests, step {n.Order}", _ => "Not allocated",
            }),
        });
        return new ToolTip { Content = panel };
    }

    // ---- zoom and pan: wheel zooms at the pointer, drag moves, double-click fits the whole tree ----

    void WireTreeZoom()
    {
        TreeHost.SizeChanged += (_, _) => { if (!_fitted) FitFocus(); };
        TreeHost.MouseWheel += (_, e) =>
        {
            var at = e.GetPosition(TreeHost);
            var f = e.Delta > 0 ? 1.25 : 1 / 1.25;
            var m = TreeZoom.Matrix;
            if (m.M11 * f is < 0.005 or > 4) return; // between "the whole tree is a dot" and "one node fills the window"
            m.ScaleAt(f, f, at.X, at.Y);
            TreeZoom.Matrix = m;
            e.Handled = true;
        };
        TreeHost.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && _view is { } v) { FitTo(v.Left, v.Top, v.Width, v.Height); return; }
            _dragFrom = e.GetPosition(TreeHost);
            TreeHost.CaptureMouse();
        };
        TreeHost.MouseMove += (_, e) =>
        {
            if (_dragFrom is not { } from) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _dragFrom = null; return; } // released outside the window
            var now = e.GetPosition(TreeHost);
            var m = TreeZoom.Matrix;
            m.Translate(now.X - from.X, now.Y - from.Y);
            TreeZoom.Matrix = m;
            _dragFrom = now;
        };
        TreeHost.MouseLeftButtonUp += (_, _) => { _dragFrom = null; TreeHost.ReleaseMouseCapture(); };
        TreeHost.LostMouseCapture += (_, _) => _dragFrom = null; // Alt+Tab mid-drag
    }

    /// <summary>Opens on the route (or the build), with at least a cluster's worth of tree around it.</summary>
    void FitFocus()
    {
        if (_view is not { } v) return;
        const double least = 2400;
        var (x, y, w, h) = v.Focus;
        FitTo(x + w / 2 - Math.Max(w + 600, least) / 2, y + h / 2 - Math.Max(h + 600, least) / 2, Math.Max(w + 600, least), Math.Max(h + 600, least));
    }

    void FitTo(double x, double y, double w, double h)
    {
        if (_view is not { } v || TreeHost.ActualWidth < 10 || TreeHost.ActualHeight < 10) return;
        var s = Math.Min(TreeHost.ActualWidth / w, TreeHost.ActualHeight / h);
        var m = Matrix.Identity;
        m.Scale(s, s);
        m.Translate(TreeHost.ActualWidth / 2 - s * (x + w / 2 - v.Left), TreeHost.ActualHeight / 2 - s * (y + h / 2 - v.Top));
        TreeZoom.Matrix = m;
        _fitted = true;
    }

    // ---- gear ----

    void RenderGear(bool collecting)
    {
        var api = _engine.Api;
        var key = $"{collecting}|{_gear.Items.Count}|{api?.Items.Count}|{_engine.Build?.Fingerprint}";
        if (key == _gearKey) return;
        _gearKey = key;
        CollectButton.IsChecked = collecting;
        GearHint.Text = collecting
            ? $"Collecting: in game, hover each item (stash, inventory, vendor) and press Ctrl+C. {_gear.Items.Count} collected."
            : "Turn on Collect gear, then in game hover each item and press Ctrl+C. A stash screenshot only shows icons; the copied text has every mod.";
        var selected = GearList.SelectedIndex;
        GearList.Items.Clear();
        foreach (var c in _gear.Items)
            GearList.Items.Add(new ListBoxItem
            {
                Content = $"{c.Item.Rarity} {c.Item.Name}{(c.Item.BaseType.Length > 0 && c.Item.BaseType != c.Item.Name ? " · " + c.Item.BaseType : "")} ({c.Item.ItemClass}, {c.Item.Mods.Count} mods)",
                ToolTip = c.Text,
            });
        if (selected >= 0 && selected < GearList.Items.Count) GearList.SelectedIndex = selected;

        var equipped = api is { Items.Count: > 0 } ? ("GGG", api.Items) : _engine.Build is { Items.Count: > 0 } b ? ("PoB", b.Items) : default;
        EquippedText.Text = equipped.Item2 is { } items
            ? $"Equipped ({equipped.Item1}): " + string.Join(" · ", items.Select(i => $"{i.Slot}: {ItemName(i.Text)}"))
            : "Equipped gear shows here from your PoB code, or from GGG once GGG approves your client_id and you sign in (Settings).";
    }

    void Say(string text) { Status.Text = text; _saidAt = DateTime.Now; }

    static string ItemName(string text) => text.Split('\n').Skip(1).FirstOrDefault()?.Trim() is { Length: > 0 } n ? n : "?";

    // ---- buttons ----

    async void Scan_Click(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        Status.Text = "Scanning…";
        try { Sources.Text = string.Join("\n", await _hooks.Scan()); }
        finally { ScanButton.IsEnabled = true; }
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_hooks.PobCode() is not { } code) { Say("No PoB code yet: copy your build's export in PoB and press Scan."); return; }
        if (_route.Count == 0) { Say("Nothing to add: the checklist has no passive picks left to route."); return; }
        try
        {
            Clipboard.SetText(PobCode.AddPassives(code, _route));
            Say($"Copied a PoB code with {_route.Count} more passives. In PoB: Import/Export Build → Import from code → paste (it opens as a new build).");
        }
        catch (PobCodeException ex) { Say(ex.Message); }
        catch (ExternalException) { Say("The clipboard is busy, press Export again."); }
    }

    async void Claude_Click(object sender, RoutedEventArgs e)
    {
        ClaudeButton.IsEnabled = false;
        Status.Text = "Claude is reviewing the build…";
        try { await _hooks.AskClaude(); }
        finally { ClaudeButton.IsEnabled = true; }
    }

    async void AskLocal_Click(object sender, RoutedEventArgs e)
    {
        AskLocalButton.IsEnabled = false;
        Say("The local AI is choosing talents…");
        try { await _hooks.AskLocal(); Say(_engine.Snapshot(DateTimeOffset.Now).AiStatus); }
        finally { AskLocalButton.IsEnabled = true; }
    }

    void Collect_Changed(object sender, RoutedEventArgs e) => _hooks.SetCollecting(CollectButton.IsChecked == true);

    async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (GearList.SelectedIndex is var i && (i < 0 || i >= _gear.Items.Count)) { Say("Select a collected item first."); return; }
        CheckButton.IsEnabled = false;
        try { await _hooks.CheckUpgrade(_gear.Items[i].Text); }
        finally { CheckButton.IsEnabled = true; }
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        _gear.Clear();
        _gearKey = null;
    }
}
