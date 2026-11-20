using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Spline Mesh's Inspector: the tube's size and shape (radius, a profile along its length, sides, ends, twist, texture repeat),
/// what it needs (a Spline and a Mesh Renderer on the same object, whose shader and colour it takes), and how big the mesh is.
/// </summary>
public static class SplineMeshInspector
{
    static readonly string[] CapNames = Enum.GetNames<TubeCaps>();

    [ComponentInspector(typeof(SplineMesh))]
    public static void Draw(Gui gui, IEditorContext editor, SplineMesh tube, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(SplineMesh)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, tube, all[name], min: min, max: max);

        var entity = tube.Entity!;
        if (entity.Get<Spline>() is not { } spline)
        {
            gui.Callout("A tube follows a Spline on the same object.", TextTone.Warning);
            if (gui.Button("Add Spline##tube")) editor.Scenes.AddComponent(entity, new Spline());
        }
        if (entity.Get<MeshRenderer>() is null)
        {
            gui.Callout("A Mesh Renderer draws the tube, with its shader and colour.", TextTone.Warning);
            if (gui.Button("Add Mesh Renderer##tube")) editor.Scenes.AddComponent(entity, new MeshRenderer());
        }

        Field(nameof(SplineMesh.Radius), 0.001f, 10);
        gui.Tooltip("Metres, where the profile is 1");
        Field(nameof(SplineMesh.Profile));
        gui.Tooltip("Scales the radius from the start (left) to the end (right): thick shoulders, thin wrists, a bulging knuckle");

        var sides = tube.Sides;
        if (gui.Slider("Sides", ref sides, 3, 32)) Set(editor, tube, "Change Tube Sides", () => tube.Sides = sides, tube.Sides, sides, v => tube.Sides = v);
        gui.Tooltip("How many flat sides round the tube. 12 looks round; 3 is a triangular prism");
        var detail = tube.DetailPerSpan;
        if (gui.Slider("Detail", ref detail, 1, 32)) Set(editor, tube, "Change Tube Detail", () => tube.DetailPerSpan = detail, tube.DetailPerSpan, detail, v => tube.DetailPerSpan = v);
        gui.Tooltip("How many pieces each curve between two points is cut into. More is smoother when it bends a lot");

        var caps = (int)tube.Caps;
        if (gui.Segmented("Ends", ref caps, CapNames))
            Set(editor, tube, "Change Tube Ends", () => tube.Caps = (TubeCaps)caps, (int)tube.Caps, caps, v => tube.Caps = (TubeCaps)v);
        gui.Tooltip("None leaves it open (a pipe), Flat closes it with a disc, Round with a dome. A loop has no ends");
        Field(nameof(SplineMesh.Twist), -1440, 1440);
        gui.Tooltip("Turns the tube about its length, in degrees from end to end. Visible with stripes or a texture");
        Field(nameof(SplineMesh.TextureRepeat), 0, 50);
        gui.Tooltip("How many times a texture repeats per metre along the tube. 0: once along the whole tube");

        if (entity.Get<MeshRenderer>() is not null)
            gui.Paragraph("Shader, colour, shadows and outline are set on the Mesh Renderer. The tube's texture coordinates run round it (U) and along it (V).", TextTone.Muted);

        var mesh = tube.Mesh;
        var empty = mesh.Positions.Count <= 3;
        gui.Text(empty ? "Nothing to draw yet." : $"{mesh.Positions.Count:N0} vertices · {mesh.TriangleCount:N0} triangles" + (entity.Get<Spline>() is { Closed: true } ? " · a loop" : ""),
            empty ? TextTone.Warning : TextTone.Muted);
    }

    /// <summary>Changes an integer setting as one undo step (several drags in a row merge).</summary>
    static void Set(IEditorContext editor, SplineMesh tube, string name, Action apply, int before, int after, Action<int> assign)
    {
        apply();
        editor.Undo.Record(new UndoableAction(name, () => { assign(after); editor.Scenes.MarkDirty(); }, () => { assign(before); editor.Scenes.MarkDirty(); }));
        editor.Scenes.MarkDirty();
    }
}
