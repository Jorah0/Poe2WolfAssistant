using Poe2Assistant.Core;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Ggg;
using Poe2Assistant.Core.Planner;
using Poe2Assistant.Core.Pob;
using Poe2Assistant.Core.Session;
using Poe2Assistant.Core.Settings;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public class PlannerTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    static readonly string Code = TestCodes.Encode(TestCodes.Fixture("pob-witch.xml"));

    static PassiveTree Load(string name) { using var f = File.OpenRead(Path.Combine("Fixtures", name)); return PassiveTree.Load(f); }

    static Advice Advice(string tier, NodePick[] picks, string[] steps, string[] gear) =>
        new("summary", picks, steps, gear, tier, T0, 0m);

    static string TempFile() => Path.Combine(Path.GetTempPath(), "poe2a-" + Guid.NewGuid().ToString("N"), "c.json");

    // --- PoB code writer ---

    [Fact]
    public void AddPassives_allocates_nodes_in_the_active_spec_and_keeps_the_rest()
    {
        var code = PobCode.AddPassives(Code, [5, 6, 4]);
        var b = PobCode.Decode(code);
        Assert.Equal(new HashSet<int> { 54447, 4, 16, 30, 11578, 5, 6 }, b.AllocatedNodes);
        var before = PobCode.Decode(Code);
        Assert.Equal(before.Items, b.Items);
        Assert.Equal(before.Level, b.Level);
        Assert.Equal(before.AscendancyName, b.AscendancyName);
        Assert.Equal(new[] { 1, 2, 3 }, PobCode.DecodeStages(code)[0].Nodes); // the other spec is untouched
    }

    [Fact]
    public void AddPassives_output_is_url_safe()
    {
        var code = PobCode.AddPassives(Code, [5]);
        Assert.DoesNotContain('+', code);
        Assert.DoesNotContain('/', code);
    }

    [Fact]
    public void AddPassives_rejects_a_bad_code()
    {
        Assert.Throws<PobCodeException>(() => PobCode.AddPassives("not a code!", [5]));
    }

    // --- Node positions (PoB-PoE2 PassiveTree.lua: x = gx + sin(a)*r, y = gy - cos(a)*r) ---

    [Fact]
    public void Load_places_nodes_on_their_group_orbit()
    {
        var t = Load("tree-pos.json");
        Assert.Equal((100.0, 200.0), t.Nodes[1].Pos);
        var (x2, y2) = t.Nodes[2].Pos!.Value;
        Assert.Equal(182, x2, 6);
        Assert.Equal(200, y2, 6);
        var (x3, y3) = t.Nodes[3].Pos!.Value;
        Assert.Equal(100, x3, 6);
        Assert.Equal(282, y3, 6);
    }

    [Fact]
    public void Load_leaves_nodes_without_a_usable_group_unplaced()
    {
        var t = Load("tree-pos.json");
        Assert.Null(t.Nodes[4].Pos);
        Assert.Null(t.Nodes[5].Pos);
        Assert.All(Load("tree-mini.json").Nodes.Values, n => Assert.Null(n.Pos)); // no groups at all still loads
    }

    // --- Route to the picks, in order ---

    [Fact]
    public void Route_walks_to_each_pick_in_order_without_repeating_nodes()
    {
        var (route, unreachable) = Load("tree-mini.json").Route(new HashSet<int> { 1, 2 }, "Blood Mage", [5, 6, 3]);
        Assert.Equal(new[] { 3, 4, 5, 6 }, route);
        Assert.Empty(unreachable);
    }

    [Fact]
    public void Route_reports_picks_it_cannot_reach()
    {
        var (route, unreachable) = Load("tree-mini.json").Route(new HashSet<int> { 1, 2 }, "Blood Mage", [10, 7, 6, 999]);
        Assert.Equal(new[] { 6 }, route);
        Assert.Equal(new[] { 10, 7, 999 }, unreachable);
    }

    // --- The route picture: zoomed to the route, allocated lit, route numbered ---

    [Fact]
    public void RouteView_frames_the_route_and_marks_node_states()
    {
        var v = RouteView.Of(Load("tree-pos.json"), new HashSet<int> { 1 }, [2], pad: 100);
        Assert.Equal((82.0, 100.0, 200.0, 200.0), (v.Left, v.Top, v.Width, v.Height));
        Assert.Equal(NodeState.Allocated, v.Nodes.Single(n => n.Id == 1).State);
        Assert.Equal((NodeState.Route, 1), v.Nodes.Single(n => n.Id == 2) is var r ? (r.State, r.Order) : default);
        Assert.Equal(NodeState.Open, v.Nodes.Single(n => n.Id == 3).State);
        Assert.Equal(new[] { (1, 2), (2, 3) }, v.Edges.Order());
    }

    [Fact]
    public void Whole_tree_view_shows_every_placed_node_and_keeps_the_route_as_its_focus()
    {
        var v = RouteView.Of(Load("tree-pos.json"), new HashSet<int> { 1 }, [2], pad: 0, whole: true);
        Assert.Equal(new[] { 1, 2, 3 }, v.Nodes.Select(n => n.Id).Order()); // 4 and 5 have no place on the tree
        Assert.Equal((100.0, 200.0), (v.Left, v.Top));
        Assert.Equal(82, v.Width, 6);
        Assert.Equal(82, v.Height, 6);
        Assert.Equal((182.0, 200.0, 0.0, 0.0), (Math.Round(v.Focus.X, 6), Math.Round(v.Focus.Y, 6), v.Focus.W, v.Focus.H));
        Assert.Equal(new[] { (1, 2), (2, 3) }, v.Edges.Order());
    }

    [Fact]
    public void Guide_path_is_numbered_in_its_own_order_and_wins_over_the_ai_route()
    {
        var v = RouteView.Of(Load("tree-pos.json"), new HashSet<int> { 1 }, [3, 2], pad: 0, guidePath: [2]);
        Assert.Equal((NodeState.GuideNext, 1), v.Nodes.Single(n => n.Id == 2) is var g ? (g.State, g.Order) : default);
        Assert.Equal((NodeState.Route, 1), v.Nodes.Single(n => n.Id == 3) is var r ? (r.State, r.Order) : default);
        // an AI pick the guide also takes is the guide's: the AI's own numbers don't skip over it
        var both = RouteView.Of(Load("tree-pos.json"), new HashSet<int> { 1 }, [2, 3], pad: 0, guidePath: [2]);
        Assert.Equal((NodeState.Route, 1), both.Nodes.Single(n => n.Id == 3) is var r2 ? (r2.State, r2.Order) : default);
    }

    [Fact]
    public void Rest_of_the_stage_and_off_guide_nodes_are_marked_and_the_guide_is_the_focus()
    {
        var v = RouteView.Of(Load("tree-pos.json"), new HashSet<int> { 1, 3 }, [], pad: 0, whole: true,
            guideLater: new HashSet<int> { 2 }, offGuide: new HashSet<int> { 3 });
        Assert.Equal(NodeState.Allocated, v.Nodes.Single(n => n.Id == 1).State);
        Assert.Equal(NodeState.GuideLater, v.Nodes.Single(n => n.Id == 2).State);
        Assert.Equal(NodeState.OffGuide, v.Nodes.Single(n => n.Id == 3).State);
        var only = RouteView.Of(Load("tree-pos.json"), new HashSet<int> { 1, 3 }, [], pad: 0, guidePath: [2]);
        Assert.Equal((182.0, 200.0), (Math.Round(only.Focus.X, 6), Math.Round(only.Focus.Y, 6))); // node 2, not the build
    }

    [Fact]
    public void RouteView_without_a_route_frames_the_build_and_without_positions_is_empty()
    {
        var v = RouteView.Of(Load("tree-pos.json"), new HashSet<int> { 1, 3 }, [], pad: 0);
        Assert.Equal(100, v.Left, 6);
        Assert.Equal(200, v.Top, 6);
        Assert.Equal(0, v.Width, 6);
        Assert.Equal(82, v.Height, 6);
        Assert.Empty(RouteView.Of(Load("tree-mini.json"), new HashSet<int> { 1 }, [5]).Nodes);
    }

    // --- Checklist ---

    [Fact]
    public void Merge_adds_picks_gear_and_steps_once()
    {
        var c = new Checklist();
        var a = Advice("local", [new NodePick(5, "Heart of Flame", "fire", 3)], ["Cap cold res"], ["Boots with movement speed"]);
        c.Merge(a);
        c.Merge(a);
        Assert.Equal(3, c.Items.Count);
        Assert.Equal(ChecklistKind.Passive, c.Items[0].Kind);
        Assert.Equal(5, c.Items[0].NodeId);
        Assert.Contains("Heart of Flame", c.Items[0].Text);
        Assert.Equal(ChecklistKind.Step, c.Items.Single(i => i.Text == "Cap cold res").Kind);
        Assert.Equal(ChecklistKind.Gear, c.Items.Single(i => i.Text == "Boots with movement speed").Kind);
    }

    [Fact]
    public void Newer_advice_replaces_only_unticked_items_of_the_same_tier()
    {
        var c = new Checklist();
        c.Merge(Advice("local", [], ["Old step", "Done step"], []));
        c.Merge(Advice("claude", [], ["Claude step"], []));
        c.SetDone(c.Items.Single(i => i.Text == "Done step"), true);
        c.Merge(Advice("local", [], ["New step"], []));
        Assert.Equal(new[] { "Done step", "Claude step", "New step" }, c.Items.Select(i => i.Text).OrderBy(t => t == "Done step" ? 0 : t == "Claude step" ? 1 : 2));
        Assert.DoesNotContain(c.Items, i => i.Text == "Old step");
    }

    [Fact]
    public void Next_is_the_first_unticked_item_and_null_when_all_are_done()
    {
        var c = new Checklist();
        c.Merge(Advice("local", [], ["One", "Two"], []));
        Assert.Equal("One", c.Next()!.Text);
        c.SetDone(c.Items[0], true);
        Assert.Equal("Two", c.Next()!.Text);
        c.SetDone(c.Items.Single(i => i.Text == "Two"), true);
        Assert.Null(c.Next());
    }

    [Fact]
    public void AutoTick_marks_allocated_passives_done()
    {
        var c = new Checklist();
        c.Merge(Advice("local", [new NodePick(5, "Heart of Flame", "x", 3), new NodePick(6, "CI", "x", 1)], [], []));
        Assert.True(c.AutoTick(new HashSet<int> { 1, 6 }));
        Assert.False(c.Items.Single(i => i.NodeId == 5).Done);
        Assert.True(c.Items.Single(i => i.NodeId == 6).Done);
        Assert.False(c.AutoTick(new HashSet<int> { 1, 6 })); // nothing new
    }

    [Fact]
    public void Done_items_are_capped_oldest_first()
    {
        var c = new Checklist();
        for (var i = 0; i < Checklist.MaxDone + 5; i++)
        {
            c.Merge(Advice("local", [], ["Step " + i], []));
            c.SetDone(c.Items.Single(x => x.Text == "Step " + i), true);
        }
        Assert.Equal(Checklist.MaxDone, c.Items.Count(i => i.Done));
        Assert.DoesNotContain(c.Items, i => i.Text == "Step 0");
    }

    [Fact]
    public void Checklist_saves_on_change_and_loads_back()
    {
        var path = TempFile();
        var c = Checklist.Load(path);
        c.Merge(Advice("local", [new NodePick(5, "Heart of Flame", "x", 3)], ["Cap cold res"], []));
        c.SetDone(c.Items[1], true);
        var back = Checklist.Load(path);
        Assert.Equal(c.Items, back.Items);
    }

    [Fact]
    public void A_missing_or_broken_checklist_file_loads_empty()
    {
        var path = TempFile();
        Assert.Empty(Checklist.Load(path).Items);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");
        Assert.Empty(Checklist.Load(path).Items);
    }

    [Fact]
    public void PathFor_makes_a_safe_file_name_per_character()
    {
        Assert.Equal(Path.Combine("dir", "Kaelis.json"), Checklist.PathFor("dir", "Kaelis"));
        Assert.Equal(Path.Combine("dir", "_default.json"), Checklist.PathFor("dir", "  "));
        Assert.DoesNotContain("..", Checklist.PathFor("dir", "../x:y"));
        Assert.Equal("dir", Path.GetDirectoryName(Checklist.PathFor("dir", "a/b\\c")));
    }

    // --- Gear collection (Ctrl+C on hovered items) ---

    [Fact]
    public void GearCollector_keeps_each_copied_item_once_and_ignores_other_text()
    {
        var g = new GearCollector();
        var item = TestCodes.Fixture("item-rare-body.txt");
        Assert.True(g.Add(item));
        Assert.False(g.Add(item.Replace("\n", "\r\n")));
        Assert.False(g.Add("hello"));
        Assert.Single(g.Items);
        Assert.Equal(ItemName(item), g.Items[0].Item.Name);
    }

    static string ItemName(string text) => Poe2Assistant.Core.Items.ItemText.Parse(text)!.Name;

    // --- Engine: the checklist follows the advice and the overlay shows its next step ---

    sealed class PickAdvisor : IAdvisor
    {
        public string Tier => "local";
        public Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct) => Task.FromResult(
            new Advice("s", [new NodePick(4, "Small C", "int", 1)], ["Swap to a fire wand"], [], Tier, T0, 0m));
    }

    static Task<(PassiveTree, string?)> MiniTree(string version, CancellationToken ct) =>
        Task.FromResult((Load("tree-mini.json"), (string?)null));

    [Fact]
    public async Task Engine_merges_advice_into_the_checklist_and_shows_the_next_step()
    {
        var e = new AssistantEngine(new PickAdvisor(), null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis")
            { Checklist = new Checklist() };
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        // Node 4 is already allocated in the witch build, so its pick is ticked by itself.
        Assert.True(e.Checklist!.Items.Single(i => i.NodeId == 4).Done);
        Assert.Equal("To do: Swap to a fire wand", e.Snapshot(T0).NextStep);
    }

    // --- Ticking the shown to-do from in game (a hotkey the app listens for; nothing is sent to the game) ---

    [Fact]
    public async Task TickNext_ticks_the_shown_todo_and_the_overlay_moves_on()
    {
        var e = new AssistantEngine(new PickAdvisor(), null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis")
            { Checklist = new Checklist() };
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        Assert.Equal("Done: Swap to a fire wand", e.TickNext());
        Assert.True(e.Checklist!.Items.Single(i => i.Text == "Swap to a fire wand").Done);
        var s = e.Snapshot(T0);
        Assert.Null(s.NextStep);
        Assert.Contains("Done: Swap to a fire wand", s.Notices); // the overlay confirms it
        Assert.Equal("Nothing left on the checklist", e.TickNext());
    }

    [Fact]
    public void TickNext_without_a_checklist_says_so()
    {
        var e = new AssistantEngine(new PickAdvisor(), null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis");
        Assert.Equal("Nothing left on the checklist", e.TickNext());
    }

    [Fact]
    public void Done_hotkey_has_a_default_and_reaches_older_settings_files()
    {
        Assert.Equal("Alt+Shift+D", new Poe2Assistant.Core.Settings.AppSettings().Hotkeys["Done"]);
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "Hotkeys": { "Hide": "Alt+Shift+H" } }""");
        Assert.Equal("Alt+Shift+D", Poe2Assistant.Core.Settings.AppSettings.Load(path).Hotkeys["Done"]);
    }

    // --- Themes ---

    [Fact]
    public void Theme_resolves_system_and_unknown_names()
    {
        Assert.Equal("Night", ThemeNames.Resolve("System", windowsUsesLight: false));
        Assert.Equal("Light", ThemeNames.Resolve("System", windowsUsesLight: true));
        Assert.Equal("Ember", ThemeNames.Resolve("ember", windowsUsesLight: true));
        Assert.Equal("Light", ThemeNames.Resolve("no such theme", windowsUsesLight: false));
        Assert.Equal("Light", ThemeNames.Resolve(null, windowsUsesLight: true));
        Assert.Equal(new[] { "System", "Light", "Night", "Ember", "Midnight" }, ThemeNames.All);
        Assert.Equal("System", new Poe2Assistant.Core.Settings.AppSettings().Theme);
    }

    [Fact]
    public void NextStep_is_part_of_the_overlay_redraw_key()
    {
        var s = new OverlayState("h", [], [], [], null, "idle", [], null, null, 0m);
        Assert.NotEqual(s.DrawnKey(), (s with { NextStep = "To do: x" }).DrawnKey());
    }

    // --- Review fixes: advice never wipes a list it has nothing for; ticks land on the right item ---

    [Fact]
    public void Merge_keeps_a_category_the_new_advice_leaves_empty()
    {
        var c = new Checklist();
        c.Merge(Advice("local", [new NodePick(5, "Heart of Flame", "x", 3)], ["Cap cold res"], ["Find a +2 wand"]));
        c.Merge(Advice("local", [], ["Kill the boss"], []));
        Assert.Contains(c.Items, i => i.NodeId == 5);
        Assert.Contains(c.Items, i => i.Text == "Find a +2 wand");
        Assert.DoesNotContain(c.Items, i => i.Text == "Cap cold res"); // the steps were replaced
        Assert.Contains(c.Items, i => i.Text == "Kill the boss");
    }

    sealed class ClaudeFake : IAdvisor
    {
        public string Tier => "claude";
        public Task<Advice> AdviseAsync(AdviceRequest r, CancellationToken ct) => Task.FromResult(
            new Advice("s", [], [r.Kind == AdviceKind.Question ? "Answer step" : "Report step"], [], Tier, T0, 0m));
    }

    [Fact]
    public async Task A_question_to_Claude_leaves_the_checklist_alone()
    {
        var e = new AssistantEngine(new PickAdvisor(), new ClaudeFake(), MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis")
            { Checklist = new Checklist() };
        await e.RequestClaudeAsync(null, default);
        await e.RequestClaudeAsync("why is my life low?", default);
        Assert.Contains(e.Checklist!.Items, i => i.Text == "Report step" && !i.Done);
        Assert.DoesNotContain(e.Checklist.Items, i => i.Text == "Answer step");
    }

    [Fact]
    public void A_fresh_build_without_a_ticked_passive_unticks_it()
    {
        var c = new Checklist();
        c.Merge(Advice("local", [new NodePick(5, "Heart of Flame", "x", 3)], [], []));
        c.AutoTick(new HashSet<int> { 5 });
        Assert.False(c.AutoTick(new HashSet<int> { 1 })); // advice refreshes never untick
        Assert.True(c.Items.Single().Done);
        Assert.True(c.AutoTick(new HashSet<int> { 1 }, untick: true)); // a new build that respecced it away
        Assert.False(c.Items.Single().Done);
    }

    [Fact]
    public async Task The_live_character_unticks_a_passive_it_no_longer_has()
    {
        var e = new AssistantEngine(new PickAdvisor(), null, MiniTree, new SessionTracker(T0, "Kaelis"), "Kaelis")
            { Checklist = new Checklist() };
        await e.OnPobCodeAsync(Code, T0, default);
        await e.WhenIdle();
        Assert.True(e.Checklist!.Items.Single(i => i.NodeId == 4).Done);
        e.OnApiCharacter(new ApiCharacter("Kaelis", "Witch", 10, new HashSet<int> { 1 }, []), T0.AddMinutes(1));
        Assert.False(e.Checklist.Items.Single(i => i.NodeId == 4).Done);
    }

    [Fact]
    public void Ticking_past_the_cap_keeps_the_item_just_ticked()
    {
        var c = new Checklist();
        c.Merge(Advice("local", [], ["First"], []));
        for (var i = 0; i < Checklist.MaxDone; i++)
        {
            c.Merge(Advice("claude", [], ["Step " + i], []));
            c.SetDone(c.Items.Single(x => x.Text == "Step " + i), true);
        }
        c.SetDone(c.Items.Single(x => x.Text == "First"), true);
        Assert.True(c.Items.Single(x => x.Text == "First").Done);
        Assert.Equal(Checklist.MaxDone, c.Items.Count(i => i.Done));
        Assert.DoesNotContain(c.Items, i => i.Text == "Step 0"); // the oldest tick went
    }

    [Fact]
    public void SetDone_finds_the_item_from_an_older_copy()
    {
        var c = new Checklist();
        c.Merge(Advice("local", [], ["One", "Two"], []));
        var two = c.Items[1];
        c.SetDone(two, true);
        c.SetDone(two, false); // the window still holds the unticked copy
        Assert.False(c.Items.Single(i => i.Text == "Two").Done);
        Assert.Equal(2, c.Items.Count);
    }
}
