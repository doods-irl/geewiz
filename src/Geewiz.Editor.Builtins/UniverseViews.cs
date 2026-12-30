using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Reusable drawings of a body hierarchy (what orbits what): a collapsible tree with a colour icon, orbit size and period on every row, and a top-down orbit
/// diagram of one system. Pure drawing and hit-testing through <see cref="Gui"/>, so they work in any panel and are tested with <c>FakeGui</c>.
/// </summary>
public static class UniverseViews
{
    const float RowHeight = 26, Indent = 18;
    static readonly Vector4 Text = new(.92f, .93f, .95f, 1), Muted = new(.6f, .62f, .68f, 1), Accent = new(.36f, .64f, 1f, 1), Guide = new(.45f, .48f, .55f, .55f);

    /// <summary>The bodies shown under a parent (rings are a feature of their planet, shown in its card, not a row).</summary>
    public static IEnumerable<CelestialBody> ChildrenOf(CelestialBody body) => body.Children.Where(c => c.Kind != CelestialKind.Rings);

    /// <summary>The path from the star down to a body: Sun, Saturn, Titan.</summary>
    public static List<CelestialBody> PathTo(CelestialBody body)
    {
        var path = new List<CelestialBody>();
        for (var b = body; b is not null; b = b.Parent) path.Insert(0, b);
        return path;
    }

    /// <summary>The colour a body is shown in.</summary>
    public static Vector4 ColorOf(CelestialBody body)
    {
        var look = BodyLook.For(body);
        if (look.Style == 4) return new Vector4(1f, .72f, .25f, 1);
        if (look.Style == 1) return new Vector4(.22f, .5f, .95f, 1);   // Earth's surface colour is deep ocean, which would read as black on a dark panel
        var c = look.ColorA;
        return new Vector4(MathF.Min(c.X * 1.15f, 1), MathF.Min(c.Y * 1.15f, 1), MathF.Min(c.Z * 1.15f, 1), 1);
    }

    /// <summary>How big a body's icon is: planets by the log of their radius, so a moon is smaller than Earth and Jupiter bigger.</summary>
    static float IconRadius(CelestialBody body) => body.Kind == CelestialKind.Star ? 9 : Math.Clamp(1.6f + 1.5f * MathF.Log10(MathF.Max((float)body.RadiusKm, 10)), 3, 10);

    // ---------------------------------------------------------------- text

    /// <summary>"0.39 AU" for planets, "384,400 km" for moons.</summary>
    public static string Distance(CelestialBody body, UniverseSnapshot snapshot)
    {
        if (body.Parent is null) return "";
        var km = Vector3d.Distance(snapshot.Position(body), snapshot.Position(body.Parent));
        return body.Parent.Kind == CelestialKind.Star ? $"{km / Astro.AstronomicalUnit:0.00} AU" : $"{km:N0} km";
    }

    /// <summary>"88 d" or "11.9 y".</summary>
    public static string Period(CelestialBody body) =>
        body.Orbit is { } orbit && double.IsFinite(orbit.PeriodDays) && orbit.PeriodDays > 0
            ? orbit.PeriodDays < 360 ? $"{orbit.PeriodDays:0.#} d" : $"{orbit.PeriodDays / 365.25:0.#} y"
            : "";

    public static string Describe(CelestialKind kind) => kind switch
    {
        CelestialKind.Star => "Star",
        CelestialKind.TerrestrialPlanet => "Rocky planet",
        CelestialKind.GasGiant => "Gas giant",
        CelestialKind.IceGiant => "Ice giant",
        CelestialKind.DwarfPlanet => "Dwarf planet",
        CelestialKind.Moon => "Moon",
        _ => kind.ToString(),
    };

    // ---------------------------------------------------------------- the tree

    /// <summary>
    /// The hierarchy as rows: an arrow to fold, a colour icon, the name and, on the right, how far it is from what it orbits and how long a lap takes. The body
    /// the scene is anchored to carries an accent ring. Returns the row clicked this frame (null if none); folds and unfolds itself in <paramref name="open"/>.
    /// </summary>
    /// <param name="selected">The highlighted body.</param>
    /// <param name="anchor">The body the scene is on or looking at (marked).</param>
    public static string? DrawTree(Gui gui, UniverseModel universe, UniverseSnapshot snapshot, HashSet<string> open, string? selected, string? anchor)
    {
        string? clicked = null;
        var width = Math.Max(gui.AvailableSize.X, 200);
        foreach (var root in universe.Roots) Row(root, 0, [], true);
        return clicked;

        void Row(CelestialBody body, int depth, List<bool> lastAbove, bool last)
        {
            var children = ChildrenOf(body).ToList();
            var isOpen = children.Count > 0 && open.Contains(body.Id);
            var row = gui.CanvasButton("body." + body.Id, RowHeight, selected == body.Id);
            var pointer = gui.CanvasPointer;
            var x = 12 + depth * Indent;
            if (row && clicked is null)
            {
                if (children.Count > 0 && pointer is { } p && p.X < x + 12)
                {
                    if (!open.Remove(body.Id)) open.Add(body.Id);   // the arrow: fold or unfold
                    isOpen = open.Contains(body.Id);
                }
                else clicked = body.Id;                              // the row: select
            }

            // Guide lines joining the row to what it orbits.
            for (var level = 0; level < depth; level++)
            {
                var lineX = 12 + level * Indent + 2;
                var isOwnLevel = level == depth - 1;
                if (isOwnLevel)
                {
                    gui.OverlayLine(new Vector2(lineX, 0), new Vector2(lineX, last ? RowHeight / 2 : RowHeight), Guide, 1);
                    gui.OverlayLine(new Vector2(lineX, RowHeight / 2), new Vector2(x - 5, RowHeight / 2), Guide, 1);
                }
                else if (!lastAbove[level + 1]) gui.OverlayLine(new Vector2(lineX, 0), new Vector2(lineX, RowHeight), Guide, 1);
            }

            var centre = new Vector2(x + 4, RowHeight / 2);
            if (children.Count > 0)
            {
                var a = new Vector2(x - 6, RowHeight / 2);
                if (isOpen) gui.OverlayTriangle(a + new Vector2(-3, -2), a + new Vector2(3, -2), a + new Vector2(0, 3), Muted);
                else gui.OverlayTriangle(a + new Vector2(-2, -3.5f), a + new Vector2(-2, 3.5f), a + new Vector2(3, 0), Muted);
            }
            var iconX = x + 12;
            var radius = IconRadius(body);
            var iconCentre = new Vector2(iconX, RowHeight / 2);
            gui.OverlayCircle(iconCentre, radius, ColorOf(body), filled: true);
            if (body.Children.Any(c => c.Kind == CelestialKind.Rings)) gui.OverlayCircle(iconCentre, radius + 3.5f, ColorOf(body) with { W = .7f }, false, 1.2f);
            if (anchor == body.Id) gui.OverlayCircle(iconCentre, radius + 3, Accent, false, 1.6f);

            var nameX = iconX + 14;
            gui.OverlayText(new Vector2(nameX, 5), body.Name, anchor == body.Id ? Accent : Text, 14);
            if (children.Count > 0 && !isOpen)
            {
                var count = $"{children.Count} {(children.Count == 1 ? "moon" : body.Kind == CelestialKind.Star ? "planets" : "moons")}";
                gui.OverlayText(new Vector2(nameX + gui.MeasureText(body.Name, 14).X + 8, 7), count, Muted, 12);
            }
            var info = body.Parent is null ? $"{body.RadiusKm:N0} km" : $"{Distance(body, snapshot)}   {Period(body)}";
            gui.OverlayText(new Vector2(width - gui.MeasureText(info, 12).X - 8, 7), info, Muted, 12);

            if (!isOpen) return;
            for (var i = 0; i < children.Count; i++)
            {
                var below = new List<bool>(lastAbove) { last };
                if (depth == 0) below = [true];
                Row(children[i], depth + 1, below, i == children.Count - 1);
            }
        }
    }

    // ---------------------------------------------------------------- the orbit diagram

    /// <summary>The system drawn for a selected body: itself if it has moons or planets, otherwise what it orbits.</summary>
    public static CelestialBody SystemOf(CelestialBody body) => ChildrenOf(body).Any() ? body : body.Parent ?? body;

    /// <summary>
    /// A top-down diagram of a system at the scene's date: the centre body, a circle for each orbit (spaced on a log scale so the inner ones aren't crushed), and a dot
    /// for each body where it is now (seen from the ecliptic's north). Click a dot to select it. Returns the body clicked this frame.
    /// </summary>
    public static string? DrawOrbits(Gui gui, UniverseModel universe, UniverseSnapshot snapshot, CelestialBody system, string? selected, string? anchor, float height = 210)
    {
        var children = ChildrenOf(system).ToList();
        var size = new Vector2(Math.Max(gui.AvailableSize.X, 120), height);
        var button = gui.CanvasButton("orbits." + system.Id, height, false); // the whole diagram is one clickable canvas; dots are found from the pointer
        var middle = size * .5f;
        var radiusMax = MathF.Min(size.X, size.Y) * .5f - 22;
        var systemPosition = snapshot.Position(system);
        var offsets = children.Select(c => EclipticOffset(snapshot.Position(c) - systemPosition)).ToList();
        var distances = offsets.Select(o => MathF.Max((float)o.Length, 1f)).ToList();
        float low = distances.Count == 0 ? 1 : distances.Min(), high = distances.Count == 0 ? 1 : distances.Max();
        var inner = 26f;
        float Scale(float d) => high / low < 1.05f ? (inner + radiusMax) * .5f : inner + (radiusMax - inner) * MathF.Log(d / low) / MathF.Log(high / low);

        gui.OverlayCircle(middle, IconRadius(system) + 3, ColorOf(system), filled: true);
        gui.OverlayText(middle + new Vector2(-gui.MeasureText(system.Name, 12).X * .5f, IconRadius(system) + 6), system.Name, Muted, 12);

        var dots = new List<(CelestialBody Body, Vector2 At)>();
        for (var i = 0; i < children.Count; i++)
        {
            var body = children[i];
            var r = Scale(distances[i]);
            gui.OverlayCircle(middle, r, Guide with { W = .35f }, false, 1);
            var angle = MathF.Atan2((float)offsets[i].Y, (float)offsets[i].X);
            var at = middle + new Vector2(MathF.Cos(angle), -MathF.Sin(angle)) * r;
            dots.Add((body, at));
        }

        var pointer = gui.CanvasPointer;
        CelestialBody? hovered = null;
        if (pointer is { } mouse)
        {
            var best = 14f;
            foreach (var (body, at) in dots)
                if (Vector2.Distance(mouse, at) < best) { best = Vector2.Distance(mouse, at); hovered = body; }
        }
        foreach (var (body, at) in dots)
        {
            var isSelected = selected == body.Id;
            var dotRadius = MathF.Max(IconRadius(body) * .8f, 3);
            gui.OverlayCircle(at, dotRadius, ColorOf(body), filled: true);
            if (isSelected || hovered == body) gui.OverlayCircle(at, dotRadius + 3, isSelected ? Accent : Text, false, 1.4f);
            if (anchor == body.Id) gui.OverlayCircle(at, dotRadius + 6, Accent with { W = .6f }, false, 1);
            if (dots.Count <= 12 || isSelected || hovered == body)
                gui.OverlayText(at + new Vector2(dotRadius + 4, -7), body.Name, isSelected ? Accent : Muted, 12);
        }
        return button && hovered is not null ? hovered.Id : null;
    }

    /// <summary>A position relative to a centre as seen from the ecliptic's north (x towards the March equinox), in km.</summary>
    public static Vector3d EclipticOffset(Vector3d icrf) => icrf.RotateX(-Astro.ObliquityJ2000 * Astro.DegToRad);
}
