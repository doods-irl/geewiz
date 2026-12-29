using Geewiz.Core;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspectors of decals, lines and trails.</summary>
public static class EffectInspectors
{
    static readonly Dictionary<string, InspectorMember> DecalMembers = MembersOf(typeof(Decal)), LineMembers = MembersOf(typeof(LineRenderer)), TrailMembers = MembersOf(typeof(TrailRenderer));
    static Dictionary<string, InspectorMember> MembersOf(Type type) => ReflectionInspector.Members(type).ToDictionary(m => m.Name);

    [ComponentInspector(typeof(Decal))]
    public static void Draw(Gui gui, IEditorContext editor, Decal decal, MemberEditor members)
    {
        void Field(string name, float? min = null, float? max = null, string? label = null, string? tip = null)
        {
            members.Draw(gui, editor, decal, DecalMembers[name], label, min, max);
            if (tip is not null) gui.Tooltip(tip);
        }
        ImageSlot(gui, editor, "Texture", decal.Texture, "None: a built-in picture", v => decal.Texture = v);
        if (string.IsNullOrEmpty(decal.Texture)) Field(nameof(Decal.Picture));
        else if (Textures.Load(decal.Texture) is { HasAlpha: false }) gui.Text("This image has no transparency, so the whole square shows.", TextTone.Muted);
        Field(nameof(Decal.Color));
        Field(nameof(Decal.Opacity), 0, 1);
        Field(nameof(Decal.Size), tip: "Width (X), depth it reaches through (Y) and length (Z), in metres. It points down its own Y");
        Field(nameof(Decal.Order), tip: "Where decals overlap, the higher one is on top");
        if (gui.Button("Snap to Surface##decal")) Snap(editor, decal);
        gui.Tooltip("Moves it onto the nearest surface the way it points, and turns it to lie flat there");
        if (gui.Section("Surface"))
        {
            Field(nameof(Decal.ColorAmount), 0, 1, tip: "0 leaves the surface's colour and changes only its bumps, shine and glow");
            ImageSlot(gui, editor, "Normal Map", decal.NormalMap, "None", v => decal.NormalMap = v);
            Field(nameof(Decal.NormalStrength), 0, 3);
            Field(nameof(Decal.ShineAmount), 0, 1, tip: "How much of the surface's own shine is replaced by the two settings below");
            if (decal.ShineAmount > 0)
            {
                Field(nameof(Decal.Smoothness), 0, 1);
                Field(nameof(Decal.Metallic), 0, 1);
            }
            Field(nameof(Decal.Glow), 0, 20, tip: "Its own light: above 1 glows with Bloom");
        }
        if (gui.Section("Where It Shows"))
        {
            Field(nameof(Decal.AngleFade), 0, 0.95f, tip: "How squarely a surface must face it: raise it to keep a mark on the floor from running up walls");
            Field(nameof(Decal.DrawDistance), 0, 1000, tip: "Fades out before this many metres from the camera (0: always drawn)");
        }
        if (gui.Section("Sheet of Pictures", defaultOpen: decal.Columns * decal.Rows > 1))
        {
            Field(nameof(Decal.Columns), 1, 16);
            Field(nameof(Decal.Rows), 1, 16);
            if (decal.Columns * decal.Rows > 1) Field(nameof(Decal.Frame), 0, decal.Columns * decal.Rows - 1);
        }
        if (gui.Section("Lifetime", defaultOpen: decal.Lifetime > 0))
        {
            Field(nameof(Decal.Lifetime), 0, 600, tip: "Seconds of play before the object is removed (0: it stays)");
            if (decal.Lifetime > 0) Field(nameof(Decal.FadeOut), 0, decal.Lifetime);
        }
    }

    /// <summary>The surface a decal at <paramref name="from"/> pointing along <paramref name="direction"/> would land on, and which way it faces; null if there is none within 100 m.</summary>
    public static (Vector3 Point, Vector3 Normal)? SurfaceFrom(Scene scene, Vector3 from, Vector3 direction, Entity? except = null)
    {
        direction = Vector3.Normalize(direction);
        if (NatureTools.Surface(scene, new Ray(from, direction), except) is not { } point || Vector3.Distance(from, point) > 100) return null;
        // Its slope, from two more rays a centimetre to each side.
        var side = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var other = Vector3.Cross(direction, side);
        const float step = 0.01f;
        if (NatureTools.Surface(scene, new Ray(from + side * step, direction), except) is not { } a || NatureTools.Surface(scene, new Ray(from + other * step, direction), except) is not { } b) return (point, -direction);
        var normal = Vector3.Cross(a - point, b - point);
        if (normal.LengthSquared() < 1e-14f || Vector3.Distance(a, point) > 0.1f || Vector3.Distance(b, point) > 0.1f) return (point, -direction);   // (over an edge)
        normal = Vector3.Normalize(normal);
        return (point, Vector3.Dot(normal, direction) > 0 ? -normal : normal);
    }

    /// <summary>Puts the decal on the nearest surface the way it points, lying flat, as one undo step.</summary>
    static void Snap(IEditorContext editor, Decal decal)
    {
        if (decal.Entity is not { Scene: { } scene } entity) return;
        var up = entity.Transform.Up();
        var from = entity.Transform.WorldPosition() + up * MathF.Max(decal.Size.Y, 0.5f);
        if (SurfaceFrom(scene, from, -up, entity) is not { } hit)
        {
            Log.Warning("There is no surface in front of the decal, so it wasn't moved.");
            return;
        }
        var (position, rotation) = (entity.Transform.Position, entity.Transform.Rotation);
        editor.Undo.Execute("Snap Decal to Surface",
            () =>
            {
                entity.Transform.SetWorldPosition(hit.Point);
                entity.Transform.SetWorldRotation(Decal.Facing(hit.Normal, entity.Transform.Forward()));
                editor.Scenes.MarkDirty();
            },
            () => { (entity.Transform.Position, entity.Transform.Rotation) = (position, rotation); editor.Scenes.MarkDirty(); });
    }

    [ComponentInspector(typeof(LineRenderer))]
    public static void Draw(Gui gui, IEditorContext editor, LineRenderer line, MemberEditor members)
    {
        void Field(string name, float? min = null, float? max = null, string? tip = null)
        {
            members.Draw(gui, editor, line, LineMembers[name], min: min, max: max);
            if (tip is not null) gui.Tooltip(tip);
        }
        Field(nameof(LineRenderer.End), tip: "Set: the line runs from this object to that one, wherever they go");
        if (line.EndId is not null) Field(nameof(LineRenderer.Sag), -5, 5, "How far the middle hangs down, like a cable");
        else if (line.Entity?.Get<Spline>() is { Enabled: true }) gui.Text("Follows the Spline on this object: edit its points in the Scene view.", TextTone.Muted);
        else
        {
            Field(nameof(LineRenderer.Points));
            Field(nameof(LineRenderer.LocalSpace), tip: "The points move with the object. Off: they are places in the world");
            Field(nameof(LineRenderer.Loop));
            Field(nameof(LineRenderer.Smooth));
            if (line.Entity is { } entity && gui.Button("Edit in the Scene View##line"))
            {
                // A Spline has handles there already, so the line's points become one's.
                var spline = new Spline { Points = [.. line.Points], Closed = line.Loop };
                editor.Undo.Execute("Edit Line as Spline", () => { entity.Add(spline); editor.Scenes.MarkDirty(); }, () => { entity.Components.Remove(spline); editor.Scenes.MarkDirty(); });
            }
            gui.Tooltip("Adds a Spline with these points to the object: drag them in the Scene view, and the line follows the curve");
        }
        Look(gui, editor, line, members, LineMembers);
    }

    [ComponentInspector(typeof(TrailRenderer))]
    public static void Draw(Gui gui, IEditorContext editor, TrailRenderer trail, MemberEditor members)
    {
        void Field(string name, float? min = null, float? max = null, string? tip = null)
        {
            members.Draw(gui, editor, trail, TrailMembers[name], min: min, max: max);
            if (tip is not null) gui.Tooltip(tip);
        }
        gui.Text("Move the object in the Scene view to see its trail.", TextTone.Muted);
        Field(nameof(TrailRenderer.Time), 0.05f, 30, "How long each part of the trail stays, in seconds");
        Field(nameof(TrailRenderer.MinDistance), 0.01f, 5, "A new point is left each time it has moved this far: smaller follows curves more closely");
        Field(nameof(TrailRenderer.Emitting));
        Field(nameof(TrailRenderer.DestroyWhenFinished), tip: "Remove the object once Emitting is off and the last of the trail has gone");
        Look(gui, editor, trail, members, TrailMembers);
    }

    static void Look(Gui gui, IEditorContext editor, RibbonRenderer ribbon, MemberEditor members, Dictionary<string, InspectorMember> all)
    {
        void Field(string name, float? min = null, float? max = null, string? label = null, object? whenNull = null, string? tip = null)
        {
            members.Draw(gui, editor, ribbon, all[name], label, min, max, whenNull: whenNull);
            if (tip is not null) gui.Tooltip(tip);
        }
        if (gui.Section("Shape"))
        {
            Field(nameof(RibbonRenderer.Width), 0, 5);
            Field(nameof(RibbonRenderer.WidthAlong), 0, 2, "Width Along It", ribbon.EffectiveWidthAlong(), ribbon is TrailRenderer ? "From the object back to the tail" : "From the start to the end");
            Field(nameof(RibbonRenderer.Facing), tip: "Camera: its flat side always faces the camera. Up: it lies flat along the object's own up, like a strip on the ground");
        }
        if (gui.Section("Look"))
        {
            Field(nameof(RibbonRenderer.Color));
            Field(nameof(RibbonRenderer.ColorAlong), label: "Color Along It", whenNull: ribbon.EffectiveColorAlong(), tip: "Multiplies the colour; its alpha is the opacity");
            ImageSlot(gui, editor, "Texture", ribbon.Texture, "None: a plain strip", v => ribbon.Texture = v);
            if (!string.IsNullOrEmpty(ribbon.Texture))
            {
                Field(nameof(RibbonRenderer.Picture), label: "Image Lies");
                if (ribbon.Picture == RibbonPicture.Tile) Field(nameof(RibbonRenderer.TileLength), 0.05f, 20);
                Field(nameof(RibbonRenderer.ScrollSpeed), -10, 10, tip: "Images a second");
            }
            Field(nameof(RibbonRenderer.Softness), 0, 1);
            Field(nameof(RibbonRenderer.Blend));
            Field(nameof(RibbonRenderer.Intensity), 0, 20, tip: "Above 1 glows with Bloom");
            Field(nameof(RibbonRenderer.Lit), tip: "Darkens with the scene's light. Off: it keeps its colours at night");
        }
    }

    /// <summary>A slot for an image, dropped or chosen, as one undo step.</summary>
    internal static void ImageSlot(Gui gui, IEditorContext editor, string label, string? path, string empty, Action<string?> set)
    {
        var result = gui.Slot(label, string.IsNullOrEmpty(path) ? null : Path.GetFileName(path), AssetSlots.Image(editor, path, empty));
        if (result.Chosen is { } file) Change(file);
        else if (result.Cleared) Change(null);
        if (result.Reveal) AssetSlots.Reveal(editor, path);
        void Change(string? to) => editor.Undo.Execute(to is null ? $"Clear {label}" : $"Set {label}",
            () => { set(to); editor.Scenes.MarkDirty(); }, () => { set(path); editor.Scenes.MarkDirty(); });
    }
}

/// <summary>Lets the selected objects' trails run in the Scene view while you edit, so dragging one shows what it leaves (not in Play mode, where the game runs them).</summary>
public static class TrailPreview
{
    static readonly HashSet<TrailRenderer> Showing = new(ReferenceEqualityComparer.Instance);
    static long _last = System.Diagnostics.Stopwatch.GetTimestamp();

    public static void Tick(IEnumerable<Entity> selected, bool playing, float? seconds = null)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = seconds ?? Math.Min((float)System.Diagnostics.Stopwatch.GetElapsedTime(_last, now).TotalSeconds, 0.1f);
        _last = now;
        var wanted = playing ? [] : selected.SelectMany(e => e.SelfAndDescendants()).Where(e => e.IsActiveInHierarchy())
            .SelectMany(e => e.Components.OfType<TrailRenderer>()).Where(t => t.Enabled).ToList();
        foreach (var gone in Showing.Where(t => !wanted.Contains(t)).ToList())
        {
            if (!playing) gone.Clear();
            Showing.Remove(gone);
        }
        foreach (var trail in wanted)
        {
            if (Showing.Add(trail)) trail.Clear();
            trail.Step(dt);
        }
    }
}
