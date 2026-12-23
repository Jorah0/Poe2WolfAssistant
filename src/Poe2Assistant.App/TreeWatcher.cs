using Poe2Assistant.Core;
using Poe2Assistant.Core.Auras.Screen;
using Poe2Assistant.Core.Ocr;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.App;

/// <summary>What one read of the tree gave: the rings to draw, whether the next pick changed (pulse), a line for the player.</summary>
sealed record TreeRead(IReadOnlyList<TreeGlow> Glows, bool PulseNext, string? Notice, IReadOnlyList<TreeGlowLine>? Lines = null);

/// <summary>
/// The glow on the game's own passive tree. GGG allows one screen read per manual key press, so the tree is read
/// only when the player presses the "Tree" hotkey: that one frame gives the header (is the tree open?), the bright
/// allocated nodes (B1 fit, <see cref="TreeRegistration.Fit"/>) and the tooltip next to the cursor (B2 check).
/// Pixels and the cursor position only; nothing is sent to the game.
/// </summary>
sealed class TreeWatcher
{
    const int BoxW = 900, BoxH = 300, BoxGap = 20;
    TreeFit? _fit;
    bool _fitFromHovers, _toldNoOcr;
    readonly List<((double X, double Y) Tree, (double X, double Y) Screen)> _hovers = [];
    string? _pulseKey;

    // ponytail: unverified guess (allocated nodes are drawn bright and warm); tune on the owner's tree screenshots.
    static bool Bright(byte b, byte g, byte r) => r > 200 && g > 170 && b > 100;

    /// <summary>
    /// Reads one frame of the game window. <paramref name="cursor"/> is in frame pixels (null when off the game).
    /// <paramref name="allocated"/> are the build's node ids (PoB/GGG); ascendancy nodes are left out of the fit.
    /// </summary>
    public async Task<TreeRead> ReadAsync(Frame frame, (int X, int Y)? cursor, OcrRegion header, PassiveTree tree,
        IEnumerable<int> allocated, TalentTracker? tracker)
    {
        // crop first: the sampler reuses the frame's buffer on its next capture
        var head = frame.Crop(header);
        var box = cursor is { } c && c.X >= 0 && c.Y >= 0 && c.X < frame.Width && c.Y < frame.Height
            ? frame.Crop(TooltipBox(c, frame.Width, frame.Height)) : null;
        var spots = await Task.Run(() => NodeSpots.Find(frame, Bright, 4, 40).Select(s => (s.X, s.Y)).ToList());

        string title;
        try { title = await ScreenOcr.ReadAsync(head); }
        catch (InvalidOperationException) // no OCR language: only the tree glow stops, every other aura keeps working
        {
            var notice = _toldNoOcr ? null : "Tree highlight: can't read the screen: add English OCR in Windows Settings";
            _toldNoOcr = true;
            return new([], false, notice);
        }
        if (!title.Contains("passive", StringComparison.OrdinalIgnoreCase))
        {
            (_fit, _fitFromHovers) = (null, false);
            _hovers.Clear();
            return new([], false, "Tree highlight: open the passive tree, then press again");
        }

        var main = allocated.Select(id => tree.Nodes.GetValueOrDefault(id)).OfType<PassiveNode>()
            .Where(n => n is { Ascendancy: null, Pos: not null }).Select(n => n.Pos!.Value).ToList();
        var b1 = TreeRegistration.Fit(spots, main, _fit);

        (double X, double Y)? at = null;
        List<(double X, double Y)> named = [];
        if (cursor is { } cur && box is not null && FirstLine(await ScreenOcr.ReadAsync(box)) is { Length: > 0 } name)
        {
            at = (cur.X, cur.Y);
            named = tree.Nodes.Values.Where(n => n is { Ascendancy: null, Pos: not null }
                && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)).Select(n => n.Pos!.Value).ToList();
        }
        var (fit, fromHovers) = TreeRegistration.Hover(b1, _fitFromHovers ? _fit : null, named, at);
        if (fit is null && _fitFromHovers) _hovers.Clear(); // the hovered node no longer agrees with the hover-made fit
        if (fit is null && at is { } p && named.Count == 1) // without a fit only a unique name places the node
        {
            _hovers.Add((named[0], p));
            if (_hovers.Count > 2) _hovers.RemoveAt(0);
            if (_hovers.Count == 2 && TreeRegistration.FromHovers(_hovers[0], _hovers[1]) is { } h) (fit, fromHovers) = (h, true);
        }
        (_fit, _fitFromHovers) = (fit, fromHovers);

        if (fit is null) return new([], false, "Tree highlight: can't place the tree yet: hover a notable and press again");
        if (tracker is null) return new([], false, "Tree highlight: no talents to show (load a build and a guide)");
        var key = tracker.PulseKey();
        var pulse = key != _pulseKey;
        _pulseKey = key;
        var ascendancy = tracker.Next.Append(tracker.AiPick).Concat(tracker.Remove).Concat(tracker.Changes)
            .Any(t => t?.Id is { } id && tree.Nodes.GetValueOrDefault(id)?.Ascendancy is not null);
        return new(TreeGlows.For(tracker, tree, fit), pulse, ascendancy ? "Ascendancy advice: see the Planner" : null, TreeGlows.LinesFor(tracker, tree, fit));
    }

    /// <summary>The box a node tooltip opens in: right of and from just above the cursor, or to its left at the window's edge.</summary>
    static OcrRegion TooltipBox((int X, int Y) c, int w, int h)
    {
        var left = c.X + BoxGap + BoxW <= w ? c.X + BoxGap : c.X - BoxGap - BoxW;
        left = Math.Clamp(left, 0, Math.Max(0, w - BoxW));
        var top = Math.Clamp(c.Y - BoxGap, 0, Math.Max(0, h - BoxH));
        return new OcrRegion(left / (double)w, top / (double)h, Math.Min(BoxW, w) / (double)w, Math.Min(BoxH, h) / (double)h);
    }

    static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();
}
