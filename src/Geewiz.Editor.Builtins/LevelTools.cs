using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>What the mouse works on in the Scene view while a block is selected.</summary>
public enum LevelMode { Object, Points, Edges, Faces, Door, Window }

/// <summary>What is being drawn in the Scene view, if anything: a block dragged out on the ground, or an outline clicked corner by corner.</summary>
public enum LevelDrawing { Off, Block, Outline }

/// <summary>Making blocks and changing them, each as one undo step.</summary>
public static class LevelCommands
{
    [MenuItem("GameObject/Level Building/Draw a Block", Order = 110)] static void DrawBlock(IEditorContext e) => Begin(e, LevelDrawing.Block);
    [MenuItem("GameObject/Level Building/Draw a Floor Plan", Order = 111)] static void DrawPlan(IEditorContext e) => Begin(e, LevelDrawing.Outline);
    [MenuItem("GameObject/Level Building/Box", Order = 112)] static void Box(IEditorContext e) => Create(e, BlockShape.Box);
    [MenuItem("GameObject/Level Building/Ramp", Order = 113)] static void Ramp(IEditorContext e) => Create(e, BlockShape.Ramp);
    [MenuItem("GameObject/Level Building/Stairs", Order = 114)] static void Stairs(IEditorContext e) => Create(e, BlockShape.Stairs);
    [MenuItem("GameObject/Level Building/Spiral Stairs", Order = 115)] static void SpiralStairs(IEditorContext e) => Create(e, BlockShape.SpiralStairs);
    [MenuItem("GameObject/Level Building/Cylinder", Order = 116)] static void Cylinder(IEditorContext e) => Create(e, BlockShape.Cylinder);
    [MenuItem("GameObject/Level Building/Cone", Order = 117)] static void Cone(IEditorContext e) => Create(e, BlockShape.Cone);
    [MenuItem("GameObject/Level Building/Pipe", Order = 118)] static void Pipe(IEditorContext e) => Create(e, BlockShape.Pipe);
    [MenuItem("GameObject/Level Building/Arch", Order = 119)] static void Arch(IEditorContext e) => Create(e, BlockShape.Arch);
    [MenuItem("GameObject/Level Building/Room", Order = 120)] static void Room(IEditorContext e) => Create(e, BlockShape.Room);
    [MenuItem("GameObject/Level Building/Join Selected Blocks", Order = 121)] static void JoinItem(IEditorContext e) => Join(e);

    static void Begin(IEditorContext editor, LevelDrawing drawing)
    {
        LevelTools.Draw(drawing);
        editor.Panels.Open(LevelBuildingPanel.Id);
    }

    public static Entity Create(IEditorContext editor, BlockShape shape) => Create(editor, BlockRecipe.For(shape), SceneViewPanel.Pivot, 0);

    /// <summary>A block with a renderer and a collider that follow its shape.</summary>
    public static Entity Create(IEditorContext editor, BlockRecipe recipe, Vector3 at, float turn) => Create(editor, NameOf(recipe.Shape), LevelBlock.From(recipe), at, new(0, turn, 0));

    static Entity Create(IEditorContext editor, string name, LevelBlock block, Vector3 at, Vector3 rotation, MeshRenderer? like = null) => editor.Scenes.CreateEntity(name, null, e =>
    {
        (e.Transform.Position, e.Transform.Rotation) = (at, rotation);
        e.Add(block);
        var renderer = like is null ? new MeshRenderer { Shader = "PBR" } : Like(like);
        if (like is null) renderer.Properties["Color"] = [0.72f, 0.72f, 0.74f, 1];
        e.Add(renderer);
        e.Add(Collider.MeshShape());
    });

    public static string NameOf(BlockShape shape) => shape == BlockShape.Plan ? "Floor Plan" : ReflectionInspector.Pretty(shape.ToString());

    static MeshRenderer Like(MeshRenderer renderer) => new()
    {
        Shader = renderer.Shader, Properties = renderer.Properties.ToDictionary(p => p.Key, p => p.Value.ToArray()), Textures = new(renderer.Textures),
        CastShadows = renderer.CastShadows, ReceiveShadows = renderer.ReceiveShadows, ReceiveDecals = renderer.ReceiveDecals,
    };

    /// <summary>Changes a copy of a block's shape and puts it in place, as one undo step. When <paramref name="change"/> says false, nothing happens.</summary>
    /// <param name="dragging">One of many small changes, as a slider makes: they are one undo step until something breaks it.</param>
    public static bool Edit(IEditorContext editor, LevelBlock block, string name, Func<BlockMesh, bool> change, bool dragging = false)
    {
        var after = block.Shape.Copy();
        if (!change(after)) return false;
        var (before, recipe) = (block.Shape, block.Recipe);
        void Back() { if (recipe is null) block.Shape = before; else block.Recipe = recipe; editor.Scenes.MarkDirty(); }
        void There() { block.Shape = after; editor.Scenes.MarkDirty(); }
        editor.Undo.Execute(dragging ? new DragEdit(name, block, There, Back) : new UndoableAction(name, There, Back));
        if (!dragging) editor.Undo.BreakMerge();
        return true;
    }

    /// <summary>The same for a change that has been made already, by dragging.</summary>
    public static void Record(IEditorContext editor, LevelBlock block, string name, BlockMesh before, BlockRecipe? recipe)
    {
        var after = block.Shape.Copy();
        block.Shape = after;
        editor.Undo.Record(new UndoableAction(name, () => { block.Shape = after; editor.Scenes.MarkDirty(); },
            () => { if (recipe is null) block.Shape = before; else block.Recipe = recipe; editor.Scenes.MarkDirty(); }));
        editor.Undo.BreakMerge();
        editor.Scenes.MarkDirty();
    }

    /// <summary>Another material for a block: an object under it with a renderer to set up. Returns its number.</summary>
    public static int AddSurface(IEditorContext editor, LevelBlock block)
    {
        var number = block.Surfaces.Select(s => s.Number).Append(block.Shape.Faces.Select(f => f.Surface).DefaultIfEmpty().Max()).Max() + 1;
        var owner = block.Entity!;
        editor.Scenes.CreateEntity($"Surface {number}", owner, e =>
        {
            e.Add(new LevelBlockSurface { Number = number });
            var renderer = owner.Get<MeshRenderer>() is { } main ? Like(main) : new MeshRenderer { Shader = "PBR" };
            // A colour of its own, so that what is painted can be seen.
            var hue = number * 0.381966f % 1 * MathF.Tau;
            renderer.Properties["Color"] = [0.5f + 0.22f * MathF.Cos(hue), 0.5f + 0.22f * MathF.Cos(hue - 2.1f), 0.5f + 0.22f * MathF.Cos(hue + 2.1f), 1];
            e.Add(renderer);
        });
        editor.Selection.Select(owner);
        return number;
    }

    public static void Paint(IEditorContext editor, LevelBlock block, IEnumerable<int> faces, int surface)
    {
        var chosen = faces.ToList();
        if (chosen.Count > 0) Edit(editor, block, "Paint Faces", shape => { foreach (var f in chosen) shape.Faces[f].Surface = surface; return true; });
    }

    /// <summary>Takes faces out of a block into one of their own, in the same place.</summary>
    public static Entity? Detach(IEditorContext editor, LevelBlock block, IEnumerable<int> faces)
    {
        var chosen = faces.ToHashSet();
        if (chosen.Count == 0 || chosen.Count == block.Shape.Faces.Count || block.Entity is not { } entity) return null;
        using var group = editor.Undo.BeginGroup("Detach Faces");
        var part = block.Shape.Copy();
        part.Delete(Enumerable.Range(0, part.Faces.Count).Where(f => !chosen.Contains(f)));
        foreach (var face in part.Faces) face.Surface = 0;
        Edit(editor, block, "Detach Faces", shape => { shape.Delete(chosen); return true; });
        var made = Create(editor, entity.Name + " Part", new LevelBlock { Shape = part, TextureSize = block.TextureSize }, entity.Transform.WorldPosition(), entity.Transform.Rotation, entity.Get<MeshRenderer>());
        made.Transform.SetWorldRotation(entity.Transform.WorldRotation());
        made.Transform.Scale = entity.Transform.Scale;
        return made;
    }

    /// <summary>Makes one block of the selected ones: the last one selected takes in the rest (its material with them), and points that touch are joined.</summary>
    public static bool Join(IEditorContext editor)
    {
        var blocks = editor.Selection.Objects.OfType<Entity>().Select(e => e.Get<LevelBlock>()).OfType<LevelBlock>().ToList();
        if (blocks.Count < 2) return false;
        var into = blocks[^1];
        if (!Matrix4x4.Invert(into.Entity!.Transform.WorldMatrix(), out var toLocal)) return false;
        using var group = editor.Undo.BeginGroup("Join Blocks");
        Edit(editor, into, "Join Blocks", shape =>
        {
            foreach (var other in blocks.SkipLast(1))
            {
                var by = other.Entity!.Transform.WorldMatrix() * toLocal;
                var (at, mirrored) = (shape.Points.Count, by.GetDeterminant() < 0);
                shape.Points.AddRange(other.Shape.Points.Select(p => Vector3.Transform(p, by)));
                foreach (var face in other.Shape.Faces)
                {
                    var made = face.With([.. face.Points.Select(p => p + at)]);
                    made.Surface = 0;
                    if (made.Smooth > 0) made.Smooth += at;       // (not the same curve as one that was here)
                    if (mirrored) Array.Reverse(made.Points);
                    shape.Faces.Add(made);
                }
            }
            shape.WeldNear();
            return true;
        });
        editor.Scenes.Delete(blocks.SkipLast(1).Select(b => b.Entity!));
        editor.Selection.Select(into.Entity);
        return true;
    }
}

/// <summary>A change made bit by bit by dragging a slider: the bits are one undo step.</summary>
sealed class DragEdit(string name, object of, Action change, Action back) : IUndoableAction
{
    readonly object _of = of;
    Action _change = change;

    public string Name => name;
    public void Do() => _change();
    public void Undo() => back();

    public bool TryMerge(IUndoableAction next)
    {
        if (next is not DragEdit more || more.Name != Name || !ReferenceEquals(more._of, _of)) return false;
        _change = more._change;
        return true;
    }
}

/// <summary>
/// Building in the Scene view. With a block selected and a mode chosen, click corners, edges or faces (Shift or Cmd/Ctrl for more) and drag the handles; hold Shift while dragging to pull new sides out. In Door and Window
/// a click cuts one. While drawing, drag a block out on the ground or click an outline's corners.
/// </summary>
public static class LevelTools
{
    // Per thread: the editor draws on one thread, and tests on many at once.
    [ThreadStatic] static State? _state;
    static State Now => _state ??= new();

    sealed class State
    {
        public LevelMode Mode;
        public LevelDrawing Drawing;
        public LevelBlock? Block;
        public BlockMesh? Shape;
        public HashSet<int> Points = [], Faces = [];
        public HashSet<BlockEdge> Edges = [];
        public float Step = 0.25f;
        public Vector2 Door = new(1, 2.1f), Window = new(1.2f, 1.2f);
        public float Sill = 0.9f;
        public BlockRecipe Recipe = BlockRecipe.For(BlockShape.Box);
        public readonly TransformGizmo Gizmo = new();
        public readonly Entity Stand = new() { Name = "Handles" };
        public Drag? Drag;
        public bool WasDown;
        public float Moved;
        public Vector3? From;
        public List<Vector3> Corners = [];
    }

    sealed record Drag(BlockMesh Before, BlockRecipe? Recipe, Vector3[] Start, int[] Points, Matrix4x4 Placed, bool Pulled);

    static readonly Vector4 Line = new(0.12f, 0.12f, 0.14f, 0.85f), Behind = new(0.12f, 0.12f, 0.14f, 0.22f), Chosen = new(1, 0.6f, 0.12f, 1), Hover = new(1, 0.85f, 0.35f, 1),
        Good = new(0.35f, 0.9f, 0.45f, 1), Bad = new(0.95f, 0.35f, 0.3f, 1);
    const float PointPick = 11, EdgePick = 9, Click = 4;

    /// <summary>What is worked on: the whole object, or its points, edges or faces.</summary>
    public static LevelMode Mode { get => Now.Mode; set { Now.Mode = value; if (value != LevelMode.Object) Now.Drawing = LevelDrawing.Off; ClearSelection(); } }
    public static LevelDrawing Drawing => Now.Drawing;

    /// <summary>What blocks are drawn as, and how high.</summary>
    public static BlockRecipe Recipe { get => Now.Recipe; set => Now.Recipe = value; }

    /// <summary>The grid that things snap to, in metres (0: none).</summary>
    public static float Step { get => Now.Step; set => Now.Step = MathF.Max(value, 0); }
    public static Vector2 DoorSize { get => Now.Door; set => Now.Door = value; }
    public static Vector2 WindowSize { get => Now.Window; set => Now.Window = value; }

    /// <summary>How far a window is above the bottom of its wall.</summary>
    public static float Sill { get => Now.Sill; set => Now.Sill = value; }

    /// <summary>The Scene view's mouse is for building: a click doesn't select objects, and the object's own handles are away.</summary>
    public static bool Busy => Now.Drawing != LevelDrawing.Off || Now.Block is not null && Now.Mode != LevelMode.Object;

    public static IReadOnlyCollection<int> SelectedPoints => Now.Points;
    public static IReadOnlyCollection<int> SelectedFaces => Now.Faces;
    public static IReadOnlyCollection<BlockEdge> SelectedEdges => Now.Edges;

    public static void SelectFaces(IEnumerable<int> faces) => Now.Faces = [.. faces];
    public static void SelectEdges(IEnumerable<BlockEdge> edges) => Now.Edges = [.. edges];
    public static void SelectPoints(IEnumerable<int> points) => Now.Points = [.. points];
    public static void ClearSelection() { Now.Points.Clear(); Now.Edges.Clear(); Now.Faces.Clear(); }

    /// <summary>Starts drawing in the Scene view (or stops).</summary>
    public static void Draw(LevelDrawing drawing)
    {
        var now = Now;
        (now.Drawing, now.From) = (drawing, null);
        now.Corners.Clear();
        if (drawing == LevelDrawing.Off) return;
        now.Mode = LevelMode.Object;
        if (drawing == LevelDrawing.Outline && now.Recipe.Shape != BlockShape.Plan) now.Recipe = BlockRecipe.For(BlockShape.Plan);
        if (drawing == LevelDrawing.Block && now.Recipe.Shape == BlockShape.Plan) now.Recipe = BlockRecipe.For(BlockShape.Box);
    }

    /// <summary>The points that what is selected is made of.</summary>
    public static int[] PointsOf(BlockMesh shape) => Now.Mode switch
    {
        LevelMode.Points => [.. Now.Points.Where(p => p < shape.Points.Count)],
        LevelMode.Edges => [.. Now.Edges.SelectMany(e => new[] { e.A, e.B }).Distinct().Where(p => p < shape.Points.Count)],
        LevelMode.Faces => [.. Now.Faces.Where(f => f < shape.Faces.Count).SelectMany(f => shape.Faces[f].Points).Distinct()],
        _ => [],
    };

    /// <summary>Draws what is being built over the view, and works it with the mouse. Returns true while it has the mouse, so that the view doesn't also turn.</summary>
    public static bool Update(Gui gui, IEditorContext editor, IReadOnlyList<Entity> selected, ViewportInput input, Vector2 size, Vector3 eye, Matrix4x4 viewProjection, TransformTool tool, TransformSpace space)
    {
        var now = Now;
        var (pressed, released) = (input.LeftDown && !now.WasDown, !input.LeftDown && now.WasDown);
        now.WasDown = input.LeftDown;
        if (pressed) now.Moved = 0;
        now.Moved += input.MouseDelta.Length();
        var clicked = released && now.Moved <= Click && input.Hovered;
        var ray = SceneRenderer.ScreenRay(input.MousePosition, size, viewProjection);

        if (now.Drawing != LevelDrawing.Off) return DrawNew(gui, editor, input, ray, pressed, released, clicked, size, viewProjection);

        var block = selected.Count > 0 ? selected[^1].Get<LevelBlock>() ?? (selected[^1].Get<LevelBlockSurface>() is not null ? selected[^1].Parent?.Get<LevelBlock>() : null) : null;
        if (block is not { Enabled: true }) block = null;
        if (block != now.Block)
        {
            if (now.Drag is not null && now.Block is { } left) Finish(editor, left);
            now.Gizmo.Cancel();
            now.Block = block;
            ClearSelection();
        }
        if (block is null || now.Mode == LevelMode.Object) return false;
        var world = block.Entity!.Transform.WorldMatrix();
        if (!Matrix4x4.Invert(world, out var toLocal)) return false;
        var shape = block.Shape;
        // Undo, or a script, may have put another shape there.
        if (shape != now.Shape) Forget(shape);
        now.Shape = shape;
        if (input.Hovered && gui.KeyPressed("Escape")) { if (PointsOf(shape).Length > 0) ClearSelection(); else { Mode = LevelMode.Object; return false; } }

        var screen = new Vector2?[shape.Points.Count];
        for (var i = 0; i < screen.Length; i++) screen[i] = GizmoMath.TryProject(Vector3.Transform(shape.Points[i], world), viewProjection, size, out var p) ? p : null;
        var local = ray.Transform(toLocal);
        var eyeLocal = Vector3.Transform(eye, toLocal);
        var facing = shape.Faces.Select(f => Vector3.Dot(shape.Normal(f), eyeLocal - shape.Centre(f)) > 0).ToArray();
        var edges = shape.Edges();

        if (now.Mode is LevelMode.Door or LevelMode.Window)
        {
            Outline(gui, screen, edges, facing);
            return Opening(gui, editor, block, input, local, world, clicked, size, viewProjection);
        }

        var (point, edge, face) = (-1, default(BlockEdge?), -1);
        if (input.Hovered && now.Gizmo.Hovered == TransformGizmo.Handle.None && !now.Gizmo.IsDragging)
        {
            // Something on the near side goes before something behind it, however close that is.
            var near = float.MaxValue;
            if (now.Mode == LevelMode.Points)
            {
                var seen = shape.Faces.Where((_, f) => facing[f]).SelectMany(f => f.Points).ToHashSet();
                for (var i = 0; i < screen.Length; i++)
                    if (screen[i] is { } p && Vector2.Distance(p, input.MousePosition) is var d && d < PointPick && d + (seen.Contains(i) ? 0 : 100) is var score && score < near) (near, point) = (score, i);
            }
            else if (now.Mode == LevelMode.Edges)
            {
                foreach (var (e, beside) in edges)
                    if (screen[e.A] is { } a && screen[e.B] is { } b && GizmoMath.DistanceToSegment(input.MousePosition, a, b) is var d && d < EdgePick && d + (beside.Exists(f => facing[f]) ? 0 : 100) is var score && score < near) (near, edge) = (score, e);
            }
            else if (shape.Raycast(local) is { } hit) face = hit.Face;
        }

        Outline(gui, screen, edges, facing);
        void Fill(int f, Vector4 color)
        {
            foreach (var (of, a, b, c) in shape.Triangles()) if (of == f && screen[a] is { } pa && screen[b] is { } pb && screen[c] is { } pc) gui.OverlayTriangle(pa, pb, pc, color);
        }
        if (now.Mode == LevelMode.Faces)
        {
            if (face >= 0) Fill(face, Hover with { W = 0.18f });
            foreach (var f in now.Faces)
            {
                Fill(f, Chosen with { W = facing[f] ? 0.35f : 0.12f });
                foreach (var e in shape.EdgesOf(shape.Faces[f])) if (screen[e.A] is { } a && screen[e.B] is { } b) gui.OverlayLine(a, b, Chosen, 2);
            }
        }
        if (now.Mode == LevelMode.Edges)
        {
            if (edge is { } e && screen[e.A] is { } ha && screen[e.B] is { } hb) gui.OverlayLine(ha, hb, Hover, 3);
            foreach (var on in now.Edges) if (screen[on.A] is { } a && screen[on.B] is { } b) gui.OverlayLine(a, b, Chosen, 3.5f);
        }
        if (now.Mode == LevelMode.Points)
            for (var i = 0; i < screen.Length; i++)
                if (screen[i] is { } p)
                {
                    var on = now.Points.Contains(i);
                    var radius = new Vector2(on || i == point ? 5 : 3.5f);
                    gui.OverlayRect(p - radius - Vector2.One, p + radius + Vector2.One, new(0, 0, 0, 0.6f), 2);
                    gui.OverlayRect(p - radius, p + radius, on ? Chosen : i == point ? Hover : Vector4.One, 1.5f);
                }

        // Last, so the handles are drawn over everything. What they do shows in the next picture.
        var held = Handles(gui, editor, block, input, size, eye, viewProjection, tool, space, world, toLocal);
        if (clicked && !held)
        {
            var more = (input.Modifiers & (KeyModifiers.Shift | KeyModifiers.Primary)) != 0;
            if (point >= 0) Choose(now.Points, point, more);
            else if (edge is { } e) Choose(now.Edges, e, more);
            else if (face >= 0) Choose(now.Faces, face, more);
            else if (!more)
            {
                // Beside the block: go on with another one, or let go of what is selected.
                if (SceneRenderer.Pick(editor.Scenes.Active, ray) is { } other && other != block.Entity && other.Get<LevelBlock>() is not null) editor.Selection.Select(other);
                else ClearSelection();
            }
        }
        if (input.Hovered && now.Drag is null && (gui.KeyPressed("Delete") || gui.KeyPressed("Backspace") && input.Modifiers == KeyModifiers.None)) DeleteSelected(editor, block);
        return held;
    }

    /// <summary>Drops what is selected that the shape no longer has.</summary>
    static void Forget(BlockMesh shape)
    {
        Now.Points.RemoveWhere(p => p >= shape.Points.Count);
        Now.Faces.RemoveWhere(f => f >= shape.Faces.Count);
        var edges = Now.Edges.Count > 0 ? shape.Edges() : null;
        Now.Edges.RemoveWhere(e => !edges!.ContainsKey(e));
    }

    static void Choose<T>(HashSet<T> set, T item, bool more)
    {
        if (more) { if (!set.Remove(item)) set.Add(item); return; }
        set.Clear();
        set.Add(item);
    }

    static void Outline(Gui gui, Vector2?[] screen, Dictionary<BlockEdge, List<int>> edges, bool[] facing)
    {
        foreach (var (edge, beside) in edges)
            if (screen[edge.A] is { } a && screen[edge.B] is { } b) gui.OverlayLine(a, b, beside.Exists(f => facing[f]) ? Line : Behind, 1.2f);
    }

    // ---------------------------------------------------------------- the handles

    /// <summary>An object that isn't in the scene stands where the selection is, for the usual handles to work; what they do to it is done to the points.</summary>
    static IReadOnlyList<Entity> Stands(BlockMesh shape, Matrix4x4 world, TransformSpace space)
    {
        var now = Now;
        var points = PointsOf(shape);
        if (points.Length == 0) return [];
        if (now.Drag is not null || now.Gizmo.IsDragging) return [now.Stand];
        now.Stand.Transform.Position = Vector3.Transform(points.Aggregate(Vector3.Zero, (sum, p) => sum + shape.Points[p]) / points.Length, world);
        now.Stand.Transform.Scale = Vector3.One;
        var turn = now.Block!.Entity!.Transform.WorldRotation();
        // A face's own axes: Z straight out of it.
        if (now.Mode == LevelMode.Faces && now.Faces.Count > 0 && now.Faces.Min() is var first && first < shape.Faces.Count)
        {
            var (right, up) = shape.Directions(shape.Faces[first]);
            var out_ = Vector3.Cross(right, up);
            turn = Quaternion.Normalize(turn * Quaternion.CreateFromRotationMatrix(new(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, out_.X, out_.Y, out_.Z, 0, 0, 0, 0, 1)));
        }
        now.Stand.Transform.SetWorldRotation(turn);
        return [now.Stand];
    }

    static bool Handles(Gui gui, IEditorContext editor, LevelBlock block, ViewportInput input, Vector2 size, Vector3 eye, Matrix4x4 viewProjection, TransformTool tool, TransformSpace space, Matrix4x4 world, Matrix4x4 toLocal)
    {
        var now = Now;
        var shape = block.Shape;
        var stands = Stands(shape, world, space);
        if (stands.Count == 0) return false;
        (now.Gizmo.MoveStep, now.Gizmo.AlwaysSnap) = (now.Step > 0 ? now.Step : TransformGizmo.MoveSnap, now.Step > 0 && tool == TransformTool.Move);
        var was = now.Gizmo.IsDragging;
        var placed = now.Stand.Transform.WorldMatrix();
        var held = now.Gizmo.Update(gui, editor, input, size, eye, viewProjection, tool, space, stands);
        if (!was && now.Gizmo.IsDragging)
        {
            var (before, recipe) = (shape, block.Recipe);
            var after = shape.Copy();
            var pull = input.Modifiers.HasFlag(KeyModifiers.Shift);
            if (pull && now.Mode == LevelMode.Faces) after.Extrude(now.Faces, 0);
            else if (pull && now.Mode == LevelMode.Edges)
            {
                if (after.ExtrudeEdges(now.Edges, Vector3.Zero) is { Count: > 0 } made) now.Edges = [.. made];
                else pull = false;
            }
            else pull = false;
            block.Shape = after;
            var points = PointsOf(after);
            now.Drag = new(before, recipe, [.. points.Select(p => Vector3.Transform(after.Points[p], world))], points, placed, pull);
        }
        if (now.Drag is { } drag && Matrix4x4.Invert(drag.Placed, out var back))
        {
            var by = back * now.Stand.Transform.WorldMatrix();
            for (var i = 0; i < drag.Points.Length; i++) block.Shape.Points[drag.Points[i]] = Vector3.Transform(Vector3.Transform(drag.Start[i], by), toLocal);
            block.Shape.Changed();
            if (!now.Gizmo.IsDragging) Finish(editor, block);
        }
        return held;
    }

    static void Finish(IEditorContext editor, LevelBlock block)
    {
        if (Now.Drag is not { } drag) return;
        Now.Drag = null;
        var still = !drag.Points.Where((p, i) => p >= block.Shape.Points.Count || Vector3.DistanceSquared(Vector3.Transform(block.Shape.Points[p], block.Entity!.Transform.WorldMatrix()), drag.Start[i]) > 1e-10f).Any();
        if (still)
        {
            // Nothing moved: no new sides as thin as nothing, and no undo step.
            if (drag.Recipe is null) block.Shape = drag.Before; else block.Recipe = drag.Recipe;
            Forget(block.Shape);
            return;
        }
        LevelCommands.Record(editor, block, drag.Pulled ? "Pull Out" : "Move " + Now.Mode, drag.Before, drag.Recipe);
        Now.Shape = block.Shape;
    }

    /// <summary>Deletes the selected faces, or takes away the selected edges by making one face of the two beside each, or joins the faces round each selected point.</summary>
    public static void DeleteSelected(IEditorContext editor, LevelBlock block)
    {
        var now = Now;
        if (now.Mode == LevelMode.Faces && now.Faces.Count > 0) LevelCommands.Edit(editor, block, "Delete Faces", s => { s.Delete(now.Faces); return true; });
        else if (now.Mode == LevelMode.Edges && now.Edges.Count > 0)
            LevelCommands.Edit(editor, block, "Remove Edges", s =>
            {
                // By where they are: taking one away renumbers the rest.
                var places = now.Edges.Select(e => (s.Points[e.A], s.Points[e.B])).ToList();
                var any = false;
                foreach (var (a, b) in places)
                    if (s.Edges().FirstOrDefault(e => e.Value.Count == 2 && (s.Points[e.Key.A] == a && s.Points[e.Key.B] == b || s.Points[e.Key.A] == b && s.Points[e.Key.B] == a)).Value is { } beside) any |= s.Merge(beside) is not null;
                return any;
            });
        else if (now.Mode == LevelMode.Points && now.Points.Count > 0)
            LevelCommands.Edit(editor, block, "Remove Points", s =>
            {
                var places = now.Points.Select(p => s.Points[p]).ToList();
                var any = false;
                foreach (var place in places)
                    if (s.Points.IndexOf(place) is >= 0 and var p) any |= s.Merge(Enumerable.Range(0, s.Faces.Count).Where(f => s.Faces[f].Points.Contains(p))) is not null;
                return any;
            });
        else return;
        ClearSelection();
    }

    // ---------------------------------------------------------------- doors and windows

    static bool Opening(Gui gui, IEditorContext editor, LevelBlock block, ViewportInput input, Ray ray, Matrix4x4 world, bool clicked, Vector2 size, Matrix4x4 viewProjection)
    {
        var (now, shape) = (Now, block.Shape);
        if (!input.Hovered || shape.Raycast(ray, inside: false) is not { } hit) return false;
        var face = shape.Faces[hit.Face];
        if (MathF.Abs(shape.Normal(face).Y) > 0.3f) return false;
        var (right, up) = shape.Directions(face);
        var place = ray.At(hit.Distance);
        var across = Vector3.Dot(place, right);
        if (now.Step > 0) across = GizmoMath.Snap(across, now.Step);
        var bottom = face.Points.Min(p => Vector3.Dot(shape.Points[p], up));
        var door = now.Mode == LevelMode.Door;
        var opening = door ? now.Door : now.Window;
        var middle = new Vector2(across, bottom + (door ? 0 : now.Sill) + opening.Y / 2);
        var fits = shape.CanCutOpening(hit.Face, middle, opening);
        var plane = shape.Normal(face) * Vector3.Dot(shape.Centre(face), shape.Normal(face));
        var corners = new List<Vector2>();
        foreach (var (x, y) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
            if (GizmoMath.TryProject(Vector3.Transform(plane + right * (middle.X + x * opening.X / 2) + up * (middle.Y + y * opening.Y / 2), world), viewProjection, size, out var p)) corners.Add(p);
        if (corners.Count == 4)
        {
            gui.OverlayQuad(corners[0], corners[1], corners[2], corners[3], (fits ? Good : Bad) with { W = 0.22f });
            gui.OverlayPolyline([.. corners], fits ? Good : Bad, closed: true, thickness: 2);
        }
        gui.OverlayText(input.MousePosition + new Vector2(16, 12), fits ? $"{opening.X:0.##} × {opening.Y:0.##} m" : "Doesn't fit here", fits ? Good : Bad);
        if (clicked && fits) LevelCommands.Edit(editor, block, door ? "Cut Door" : "Cut Window", s => s.CutOpening(hit.Face, middle, opening));
        return false;       // (a drag still turns the view)
    }

    // ---------------------------------------------------------------- drawing new blocks

    static Vector3 Snapped(Vector3 p) => Now.Step > 0 ? new(GizmoMath.Snap(p.X, Now.Step), GizmoMath.Snap(p.Y, Now.Step), GizmoMath.Snap(p.Z, Now.Step)) : p;

    /// <summary>Where the mouse is: on whatever is there, or on the ground; once something is begun, on its level.</summary>
    static Vector3? Under(Scene scene, Ray ray, float? level)
    {
        if (level is null && SceneRenderer.PickDistance(scene, ray) is { } distance && distance < 500) return Snapped(ray.At(distance));
        return GizmoMath.IntersectPlane(ray, new(0, level ?? 0, 0), Vector3.UnitY, out var hit) && Vector3.Distance(hit, ray.Origin) < 1000 ? Snapped(hit) with { Y = level ?? 0 } : null;
    }

    static bool DrawNew(Gui gui, IEditorContext editor, ViewportInput input, Ray ray, bool pressed, bool released, bool clicked, Vector2 size, Matrix4x4 viewProjection)
    {
        var now = Now;
        if (gui.KeyPressed("Escape"))
        {
            // First what is begun, then drawing at all.
            if (now.From is null && now.Corners.Count == 0) { Draw(LevelDrawing.Off); return false; }
            now.From = null;
            now.Corners.Clear();
        }
        void Path(IEnumerable<Vector3> points, bool closed, Vector4 color)
        {
            var on = new List<Vector2>();
            foreach (var p in points) if (GizmoMath.TryProject(p, viewProjection, size, out var s)) on.Add(s);
            if (on.Count > 1) gui.OverlayPolyline([.. on], color, closed, 2.5f);
        }
        void Mark(Vector3 at, Vector4 color) { if (GizmoMath.TryProject(at, viewProjection, size, out var s)) gui.OverlayCircle(s, 5, color, filled: true); }
        var label = input.MousePosition + new Vector2(16, 12);
        var level = now.Drawing == LevelDrawing.Block ? now.From?.Y : now.Corners.Count > 0 ? now.Corners[0].Y : null;
        var mouse = input.Hovered || now.From is not null ? Under(editor.Scenes.Active, ray, level) : null;

        if (now.Drawing == LevelDrawing.Block)
        {
            if (pressed && input.Hovered && mouse is { } start) now.From = start;
            if (now.From is not { } from) { if (mouse is { } at) Mark(at, Hover); return false; }
            if (mouse is { } to)
            {
                var flat = Vector3.Abs(to - from);
                var height = new Vector3(0, now.Recipe.Size.Y, 0);
                Vector3[] foot = [from, new(to.X, from.Y, from.Z), to, new(from.X, from.Y, to.Z)];
                Path(foot, true, Chosen);
                Path(foot.Select(p => p + height), true, Chosen);
                foreach (var p in foot) Path([p, p + height], false, Chosen);
                gui.OverlayText(label, $"{flat.X:0.##} × {flat.Z:0.##} m, {height.Y:0.##} high", Chosen);
                if (released)
                {
                    if (flat.X > 0.01f && flat.Z > 0.01f) Place(editor, from, to);
                    now.From = null;
                }
            }
            else if (released) now.From = null;
            return true;
        }

        for (var i = 0; i < now.Corners.Count; i++) Mark(now.Corners[i], i == 0 ? Good : Chosen);
        Path(now.Corners, false, Chosen);
        if (now.Corners.Count > 0 && gui.KeyPressed("Backspace")) now.Corners.RemoveAt(now.Corners.Count - 1);
        if (now.Corners.Count > 2 && gui.KeyPressed("Enter")) { FinishOutline(editor); return false; }
        if (mouse is not { } corner) return false;
        var closing = now.Corners.Count > 2 && (corner == now.Corners[0] || GizmoMath.TryProject(now.Corners[0], viewProjection, size, out var first) && Vector2.Distance(first, input.MousePosition) < PointPick);
        Mark(closing ? now.Corners[0] : corner, closing ? Good : Hover);
        if (now.Corners.Count > 0)
        {
            Path([now.Corners[^1], closing ? now.Corners[0] : corner], false, closing ? Good : Hover);
            gui.OverlayText(label, closing ? "Click to finish" : $"{Vector3.Distance(now.Corners[^1], corner):0.##} m", closing ? Good : Hover);
        }
        if (clicked)
        {
            if (closing) FinishOutline(editor);
            else if (!now.Corners.Contains(corner)) now.Corners.Add(corner);
        }
        return false;
    }

    /// <summary>Makes the block being drawn between two corners on the ground. Stairs and ramps go up the way it was dragged.</summary>
    public static Entity Place(IEditorContext editor, Vector3 from, Vector3 to)
    {
        var recipe = Now.Recipe.Copy();
        var (way, flat) = (to - from, Vector3.Abs(to - from));
        var turn = 0f;
        if (recipe.Shape is BlockShape.Ramp or BlockShape.Stairs) turn = flat.X > flat.Z ? way.X > 0 ? -90 : 90 : way.Z > 0 ? 180 : 0;
        else if (recipe.Shape == BlockShape.Arch && flat.Z > flat.X) turn = 90;
        var side = MathF.Abs(turn) == 90;
        recipe.Size = new(side ? flat.Z : flat.X, recipe.Size.Y, side ? flat.X : flat.Z);
        return LevelCommands.Create(editor, recipe, ((from + to) / 2) with { Y = from.Y }, turn);
    }

    /// <summary>Makes a block of the outline clicked so far.</summary>
    public static Entity? FinishOutline(IEditorContext editor)
    {
        var corners = Now.Corners;
        if (corners.Count < 3) return null;
        var middle = new Vector3((corners.Min(c => c.X) + corners.Max(c => c.X)) / 2, corners[0].Y, (corners.Min(c => c.Z) + corners.Max(c => c.Z)) / 2);
        if (Now.Step > 0) middle = Snapped(middle) with { Y = middle.Y };
        var recipe = Now.Recipe.Copy();
        recipe.Outline = [.. corners.Select(c => new Vector2(c.X - middle.X, c.Z - middle.Z))];
        corners.Clear();
        return LevelCommands.Create(editor, recipe, middle, 0);
    }
}
