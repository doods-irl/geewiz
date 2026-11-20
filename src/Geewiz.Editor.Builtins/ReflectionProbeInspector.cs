using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>A shiny object near a probe, and how much of the probe it reflects.</summary>
public readonly record struct ProbeObject(Vector3 Position, float Weight, string Name);

/// <summary>A probe's box and what is in and around it, for the Inspector's drawing.</summary>
public sealed record ProbePlan(Vector3 Center, Vector3 Size, float Blend, IReadOnlyList<(Vector3 Center, Vector3 Size)> Others, IReadOnlyList<ProbeObject> Objects)
{
    /// <summary>Objects well inside the box, those fading at its edge, and those outside.</summary>
    public (int Inside, int Fading, int Outside) Counts =>
        (Objects.Count(o => o.Weight >= 1), Objects.Count(o => o.Weight is > 0 and < 1), Objects.Count(o => o.Weight <= 0));
}

/// <summary>Maps world points into one of the two panes (from above, or from the side) of the probe drawing.</summary>
public readonly record struct ProbeFrame(Vector2 Offset, float Scale, Vector2 Middle, bool Side)
{
    /// <summary>A world point in the pane: from above x runs right and z down; from the side x runs right and y up.</summary>
    public Vector2 ToPane(Vector3 world)
    {
        var flat = Side ? new Vector2(world.X, -world.Y) : new Vector2(world.X, world.Z);
        return Offset + (flat - Middle) * Scale;
    }
}

/// <summary>The pure parts of the Reflection Probe Inspector: the plan, the drawing's frame, the six capture views, memory and cost.</summary>
public static class ProbeDiagrams
{
    /// <summary>The probe's box, the other probes' boxes, and every shiny (PBR) object within reach, with how much each reflects this probe. Reads only.</summary>
    public static ProbePlan Plan(ReflectionProbe probe, Scene scene)
    {
        var center = probe.Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var others = new List<(Vector3, Vector3)>();
        foreach (var other in scene.All().Where(e => e.IsActiveInHierarchy()).SelectMany(e => e.Components.OfType<ReflectionProbe>()))
            if (other != probe && other.Enabled && other.Entity is { } entity) others.Add((entity.Transform.WorldPosition(), Vector3.Abs(other.Size)));

        var objects = new List<ProbeObject>();
        var reach = Vector3.Abs(probe.Size) * 1.75f + new Vector3(2);
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true } renderer) continue;
            if (!SceneRenderer.ShaderOf(renderer).UsesReflections) continue;
            var position = entity.Transform.WorldPosition();
            var offset = Vector3.Abs(position - center);
            if (offset.X > reach.X / 2 || offset.Y > reach.Y / 2 || offset.Z > reach.Z / 2) continue;
            objects.Add(new ProbeObject(position, probe.InfluenceAt(position), entity.Name));
            if (objects.Count >= 300) break;
        }
        return new ProbePlan(center, Vector3.Abs(probe.Size), probe.BlendDistance, others, objects);
    }

    /// <summary>The frame that fits the probe's box, with room round it, into a pane of <paramref name="pane"/> pixels at <paramref name="offset"/>.</summary>
    public static ProbeFrame Frame(ProbePlan plan, Vector2 offset, Vector2 pane, bool side, float margin = 14)
    {
        var extent = side ? new Vector2(plan.Size.X, plan.Size.Y) : new Vector2(plan.Size.X, plan.Size.Z);
        extent = Vector2.Max(extent * 1.5f, new Vector2(1));
        var scale = MathF.Min((pane.X - margin * 2) / extent.X, (pane.Y - margin * 2) / extent.Y);
        var middle = side ? new Vector2(plan.Center.X, -plan.Center.Y) : new Vector2(plan.Center.X, plan.Center.Z);
        return new ProbeFrame(offset + pane / 2, MathF.Max(scale, 1e-3f), middle, side);
    }

    /// <summary>The inner box where the probe is at full strength: the box less the blend distance on every side (empty when the blend is too big for the box).</summary>
    public static (Vector3 Center, Vector3 Size) FullStrength(ProbePlan plan) =>
        (plan.Center, Vector3.Max(plan.Size - new Vector3(plan.Blend * 2), Vector3.Zero));

    /// <summary>A dot's colour by how much it reflects the probe: green (fully), amber (fading), grey (not at all).</summary>
    public static Vector4 WeightColor(float weight) =>
        weight >= 1 ? new Vector4(0.4f, 0.9f, 0.5f, 1)
        : weight > 0 ? Vector4.Lerp(new Vector4(0.95f, 0.65f, 0.25f, 1), new Vector4(0.8f, 0.85f, 0.3f, 1), weight)
        : new Vector4(0.6f, 0.6f, 0.65f, 0.8f);

    /// <summary>What the six faces are called, in the order <see cref="FaceViews"/> returns them.</summary>
    public static readonly string[] FaceNames = ["Left", "Front", "Right", "Back", "Up", "Down"];

    /// <summary>The six views a probe captures, as a person would see them: left, front (towards -Z), right, back, up, down. A 90 degree square view each.</summary>
    public static Matrix4x4[] FaceViews(Vector3 position, float farClip)
    {
        (Vector3 Look, Vector3 Up)[] faces =
        [
            (-Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitY), (Vector3.UnitX, Vector3.UnitY),
            (Vector3.UnitZ, Vector3.UnitY), (Vector3.UnitY, -Vector3.UnitZ), (-Vector3.UnitY, Vector3.UnitZ),
        ];
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, 0.05f, MathF.Max(farClip, 1));
        return [.. faces.Select(f => Matrix4x4.CreateLookAt(position, position + f.Look, f.Up) * projection)];
    }

    /// <summary>"3 shiny objects reflect it fully, 1 is fading at the box's edge, 5 are outside it."</summary>
    public static string CountsText(ProbePlan plan)
    {
        var (inside, fading, outside) = plan.Counts;
        static string Objects(int n) => n == 1 ? "1 shiny object" : $"{n} shiny objects";
        return $"{Objects(inside)} reflect{(inside == 1 ? "s" : "")} it fully; {fading} fading at the box's edge; {outside} outside it.";
    }

    /// <summary>GPU memory a probe's cube takes: six faces of half-float RGBA, and the mip chain's third.</summary>
    public static long Bytes(ProbeResolution resolution)
    {
        long side = (int)resolution;
        return side * side * 6 * 8 * 4 / 3;
    }

    public static string MemoryText(ProbeResolution resolution)
    {
        var bytes = Bytes(resolution);
        return bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.#} MB of video memory" : $"{bytes / 1024.0:0} KB of video memory";
    }

    /// <summary>Whether the blend is wider than half the smallest side of the box, so no spot reaches full strength.</summary>
    public static bool BlendTooWide(ReflectionProbe probe)
    {
        var size = Vector3.Abs(probe.Size);
        return probe.BlendDistance * 2 > MathF.Min(size.X, MathF.Min(size.Y, size.Z)) + 1e-4f;
    }
}

/// <summary>What a probe sees: its six faces, drawn by the real renderer from the probe's position, on request and refreshed about once a second.</summary>
public static class ProbeCapturePreview
{
    public const int Pixels = 128;
    public const long RefreshMilliseconds = 1000;

    sealed class State(IGraphics graphics)
    {
        public readonly IGraphics Graphics = graphics;
        public readonly RenderTexture[] Faces = Enumerable.Range(0, 6).Select(_ => graphics.CreateRenderTexture()).ToArray();
        public int Signature;
        public ReflectionProbe? Owner;
        public long Ticks = long.MinValue;
        public int Redraws;
    }

    [ThreadStatic] static State? _state;

    /// <summary>How many times the faces were drawn (for tests and diagnostics).</summary>
    public static int Redraws => _state?.Redraws ?? 0;

    public static void Draw(Gui gui, IEditorContext editor, ReflectionProbe probe)
    {
        State state;
        try
        {
            if (_state is not { } existing || !ReferenceEquals(existing.Graphics, editor.Graphics))
            {
                if (_state is { } old) foreach (var face in old.Faces) face.Dispose();
                _state = new State(editor.Graphics);
            }
            state = _state;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { return; }

        var now = Stopwatch.GetTimestamp();
        var due = state.Owner != probe || state.Signature != probe.Signature || Stopwatch.GetElapsedTime(state.Ticks, now).TotalMilliseconds >= RefreshMilliseconds;
        if (due && probe.Entity is { } entity && entity.Scene is { } scene)
        {
            var views = ProbeDiagrams.FaceViews(entity.Transform.WorldPosition(), probe.FarClip);
            for (var i = 0; i < 6; i++)
            {
                var view = new SceneView(views[i], new Vector4(0.03f, 0.03f, 0.035f, 1), Sky: true, Fog: true, PostProcessing: false);
                var matrix = views[i];
                state.Faces[i].Render(Pixels, Pixels, context => SceneRenderer.RenderPreview(context, scene, view with { ViewProjection = matrix, Eye = null, EyeViewProjection = null }));
            }
            (state.Owner, state.Signature, state.Ticks) = (probe, probe.Signature, now);
            state.Redraws++;
        }

        var cell = MathF.Max(40, (gui.AvailableWidth - 24) / 3);
        for (var i = 0; i < 6; i++)
        {
            gui.Viewport($"##probeFace{i}", state.Faces[i], new Vector2(cell, cell), aspect: 1);
            gui.OverlayText(new Vector2(6, 4), ProbeDiagrams.FaceNames[i], new Vector4(1, 1, 1, 0.7f), 12);
            if (i % 3 != 2) gui.SameLine();
        }
    }
}

/// <summary>
/// The Reflection Probe's Inspector: a plan of its box from above and from the side, with the shiny objects in and around it coloured by how much
/// they reflect it; its capture settings as choices with their cost; and, on request, the six views it actually sees.
/// </summary>
public static class ReflectionProbeInspector
{
    [ComponentInspector(typeof(ReflectionProbe))]
    public static void Draw(Gui gui, IEditorContext editor, ReflectionProbe probe, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(ReflectionProbe)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto) =>
            members.Draw(gui, editor, probe, all[name], min: min, max: max, style: style);

        DrawPlan(gui, probe);

        Field(nameof(ReflectionProbe.Size));
        var smallest = MathF.Min(probe.Size.X, MathF.Min(probe.Size.Y, probe.Size.Z)) / 2;
        Field(nameof(ReflectionProbe.BlendDistance), 0, MathF.Max(0.5f, MathF.Min(20, smallest)));
        if (ProbeDiagrams.BlendTooWide(probe))
            gui.Callout("The blend is wider than half the box, so no spot inside gets the probe at full strength (the lighter inner box in the plan has vanished).", TextTone.Warning);

        members.DrawToggleSegments(gui, editor, probe, all[nameof(ReflectionProbe.BoxProjection)], "Reflections", "As if far away", "Lined up with the box");

        gui.Separator();
        Field(nameof(ReflectionProbe.Resolution), style: FieldStyle.Segmented);
        gui.Text(ProbeDiagrams.MemoryText(probe.Resolution), TextTone.Muted);
        Field(nameof(ReflectionProbe.Intensity), 0, 4);
        Field(nameof(ReflectionProbe.Refresh), style: FieldStyle.Segmented);
        if (probe.Refresh == ProbeRefresh.Timed) Field(nameof(ReflectionProbe.Interval), 0.1f, 30);
        Field(nameof(ReflectionProbe.FarClip), 1, 1000);

        if (gui.Section("What It Sees", defaultOpen: false))
        {
            ProbeCapturePreview.Draw(gui, editor, probe);
        }

        var count = ReflectionProbe.In(editor.Scenes.Active).Count;
        if (probe.Entity is { } entity && ReflectionProbe.In(editor.Scenes.Active).IndexOf(probe) < 0 && probe.Enabled && entity.IsActiveInHierarchy())
            gui.Callout($"Only {ReflectionProbe.Maximum} probes are used at once; this one isn't.", TextTone.Warning);
        else if (count > 0) gui.Text($"{count} probe{(count == 1 ? "" : "s")} in this scene (up to {ReflectionProbe.Maximum} are used).", TextTone.Muted);
    }

    static readonly Vector4 Accent = new(0.3f, 0.65f, 1f, 1);

    /// <summary>The probe's box from above and from the side: the whole box faint, the full-strength core stronger, other probes' boxes thin, and the shiny objects as dots.</summary>
    static void DrawPlan(Gui gui, ReflectionProbe probe)
    {
        if (probe.Entity is not { Scene: { } scene }) return;
        var plan = ProbeDiagrams.Plan(probe, scene);
        var box = gui.Canvas("##probePlan", 150);
        var pane = new Vector2((box.X - 6) / 2, box.Y);
        for (var side = 0; side < 2; side++)
        {
            var frame = ProbeDiagrams.Frame(plan, new Vector2(side * (pane.X + 6), 0), pane, side == 1);
            DrawPane(gui, plan, frame);
            gui.OverlayText(new Vector2(side * (pane.X + 6) + 6, 4), side == 1 ? "Side" : "Top", new Vector4(1, 1, 1, 0.5f), 11);
        }

        if (plan.Objects.Count == 0)
            gui.Callout("No shiny (PBR) object is in reach of the box, so nothing reflects this probe yet. Put the probe in the room and size its box over the objects that should reflect it.", TextTone.Warning);
        else
            gui.Paragraph(ProbeDiagrams.CountsText(plan), TextTone.Muted);
    }

    static void DrawPane(Gui gui, ProbePlan plan, ProbeFrame frame)
    {
        void Box(Vector3 center, Vector3 size, Vector4 fill, Vector4 line, float thickness)
        {
            var half = size / 2;
            var a = frame.ToPane(center - half);
            var b = frame.ToPane(center + half);
            var min = Vector2.Min(a, b);
            var max = Vector2.Max(a, b);
            if (fill.W > 0) gui.OverlayRect(min, max, fill, 1);
            if (line.W > 0) gui.OverlayRect(min, max, line, 1, thickness);
        }

        foreach (var (center, size) in plan.Others) Box(center, size, Vector4.Zero, new Vector4(1, 1, 1, 0.25f), 1);
        Box(plan.Center, plan.Size, Accent * new Vector4(1, 1, 1, 0.16f), Accent, 1.5f);
        var core = ProbeDiagrams.FullStrength(plan);
        if (core.Size.X > 0 && core.Size.Y > 0 && core.Size.Z > 0) Box(core.Center, core.Size, Accent * new Vector4(1, 1, 1, 0.22f), Vector4.Zero, 0);

        var middle = frame.ToPane(plan.Center);
        gui.OverlayLine(middle - new Vector2(4, 0), middle + new Vector2(4, 0), Accent, 1.5f);
        gui.OverlayLine(middle - new Vector2(0, 4), middle + new Vector2(0, 4), Accent, 1.5f);
        foreach (var o in plan.Objects)
            gui.OverlayCircle(frame.ToPane(o.Position), 3.2f, ProbeDiagrams.WeightColor(o.Weight), filled: o.Weight > 0, thickness: 1.3f);
    }
}
