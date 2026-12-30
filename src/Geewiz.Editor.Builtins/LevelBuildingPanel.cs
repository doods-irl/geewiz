using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Everything for building levels in one place: drawing new blocks, working on the selected one, cutting doors and windows, and painting its sides.</summary>
[Panel("Level Building", Id = Id, Zone = DockZone.Floating, Menu = "Window/Level Building", MenuOrder = 29, Width = 460, Height = 620)]
public sealed class LevelBuildingPanel : EditorPanel
{
    public const string Id = "geewiz.levelBuilding";

    static readonly NavItem[] Pages =
    [
        new("Draw", Tooltip: "Drag new blocks out on the ground, or click a floor plan's corners"),
        new("Shape", Tooltip: "The numbers the selected block is made from"),
        new("Edit", Tooltip: "Pull, cut and join its points, edges and faces"),
        new("Doors & Windows", Tooltip: "Click a wall to cut one through it"),
        new("Surfaces", Tooltip: "Paint faces with other materials, and place their textures"),
    ];

    readonly MemberEditor _members = new();
    [Persist] int _page;

    protected override void OnGui(Gui gui)
    {
        _page = Math.Clamp(_page, 0, Pages.Length - 1);
        using var content = gui.SideNav("level", ref _page, Pages);
        var page = Pages[_page].Label;
        gui.Heading(page);
        using var labels = gui.LabelsOnLeft(0.42f);
        if (page == "Draw") { LevelBuildingUI.Draw(gui, Editor, _members); return; }
        if (LevelBuildingUI.Selected(Editor) is not { } block)
        {
            gui.Paragraph("Select a block in the scene, or draw one.", TextTone.Muted);
            return;
        }
        gui.Text(block.Entity!.Name, TextTone.Muted);
        switch (page)
        {
            case "Shape": LevelBuildingUI.Shape(gui, Editor, block, _members); break;
            case "Edit": LevelBuildingUI.Edit(gui, Editor, block); break;
            case "Doors & Windows": LevelBuildingUI.Openings(gui); break;
            default: LevelBuildingUI.Surfaces(gui, Editor, block, _members); break;
        }
    }
}

/// <summary>The controls for building, shared by the Level Building panel and a block's Inspector.</summary>
public static class LevelBuildingUI
{
    static readonly string[] ModeNames = ["Object", "Points", "Edges", "Faces"];
    static readonly BlockShape[] Drawable = [.. Enum.GetValues<BlockShape>().Where(s => s != BlockShape.Plan)];
    static readonly string[] DrawableNames = [.. Drawable.Select(LevelCommands.NameOf)];
    static readonly Dictionary<string, InspectorMember> RecipeMembers = ReflectionInspector.Members(typeof(BlockRecipe)).ToDictionary(m => m.Name);
    static readonly Dictionary<string, InspectorMember> BlockMembers = ReflectionInspector.Members(typeof(LevelBlock)).ToDictionary(m => m.Name);
    static readonly Dictionary<string, InspectorMember> FaceMembers = ReflectionInspector.Members(typeof(BlockFace)).ToDictionary(m => m.Name);

    // What the buttons do it by. Per thread, as the tools' own settings are.
    [ThreadStatic] static Amounts? _amounts;
    [ThreadStatic] static bool _slideEnded;
    static Amounts By => _amounts ??= new();
    sealed class Amounts { public float Pull = 1, Border = 0.2f, Corner = 0.1f, Along = 0.5f; public bool Apart; }

    /// <summary>The block that is selected (or that a selected surface belongs to).</summary>
    public static LevelBlock? Selected(IEditorContext editor) =>
        editor.Selection.Active is Entity e ? e.Get<LevelBlock>() ?? (e.Get<LevelBlockSurface>() is not null ? e.Parent?.Get<LevelBlock>() : null) : null;

    [ComponentInspector(typeof(LevelBlock))]
    public static void Inspector(Gui gui, IEditorContext editor, LevelBlock block, MemberEditor members)
    {
        if (block.Entity?.Get<MeshRenderer>() is null)
        {
            gui.Callout("A Mesh Renderer draws the block.", TextTone.Warning);
            if (gui.Button("Add Mesh Renderer##block")) editor.Scenes.AddComponent(block.Entity!, new MeshRenderer { Shader = "PBR" });
        }
        Shape(gui, editor, block, members);
        gui.Separator();
        Edit(gui, editor, block);
        if (gui.Section("Doors and Windows##block", defaultOpen: false)) Openings(gui, grid: false);
        if (gui.Section("Surfaces##block")) Surfaces(gui, editor, block, members);
    }

    [ComponentInspector(typeof(LevelBlockSurface))]
    public static void Inspector(Gui gui, IEditorContext editor, LevelBlockSurface surface, MemberEditor members)
    {
        if (surface.Entity?.Parent?.Get<LevelBlock>() is not { } block) { gui.Callout("This belongs under a Level Block, whose faces it draws.", TextTone.Warning); return; }
        gui.Text($"Draws {Count(block.Shape.Faces.Count(f => f.Surface == surface.Number), "face")} of {block.Entity!.Name}", TextTone.Muted);
        if (gui.Button("Select the Block##surface")) editor.Selection.Select(block.Entity);
    }

    static string Count(int n, string what) => $"{n:N0} {what}{(n == 1 ? "" : "s")}";

    // ---------------------------------------------------------------- drawing

    public static void Draw(Gui gui, IEditorContext editor, MemberEditor members)
    {
        var drawing = LevelTools.Drawing;
        if (gui.RadioButton("Off##draw", drawing == LevelDrawing.Off)) LevelTools.Draw(LevelDrawing.Off);
        gui.SameLine();
        if (gui.RadioButton("Blocks##draw", drawing == LevelDrawing.Block)) LevelTools.Draw(LevelDrawing.Block);
        gui.Tooltip("Drag out a block's footprint in the Scene view");
        gui.SameLine();
        if (gui.RadioButton("Floor plan##draw", drawing == LevelDrawing.Outline)) LevelTools.Draw(LevelDrawing.Outline);
        gui.Tooltip("Click the corners of a building in the Scene view, one after another");
        Grid(gui);
        gui.Paragraph(drawing switch
        {
            LevelDrawing.Block => "In the Scene view, drag from one corner to the other. Stairs and ramps go up the way you drag. Escape stops.",
            LevelDrawing.Outline => "In the Scene view, click each corner. Click the first one again (or press Enter) to finish, Backspace to take one back.",
            _ => "Choose what to draw. The right mouse button and WASD still move the view.",
        }, TextTone.Muted);
        if (drawing == LevelDrawing.Off)
        {
            gui.Heading("Or add one ready-made");
            for (var i = 0; i < Drawable.Length; i++)
            {
                if (i % 3 != 0) gui.SameLine();
                if (gui.Button(DrawableNames[i] + "##make")) LevelCommands.Create(editor, Drawable[i]);
            }
            return;
        }
        var recipe = LevelTools.Recipe;
        if (drawing == LevelDrawing.Block)
        {
            var shape = Array.IndexOf(Drawable, recipe.Shape);
            if (gui.Dropdown("Shape", ref shape, DrawableNames) && shape >= 0) LevelTools.Recipe = recipe = BlockRecipe.For(Drawable[shape]);
        }
        var height = recipe.Size.Y;
        if (gui.Slider("Height", ref height, 0.05f, 20)) recipe.Size = recipe.Size with { Y = MathF.Max(height, 0.01f) };
        var steps = recipe.Steps;
        if (recipe.Shape is BlockShape.Stairs or BlockShape.SpiralStairs && gui.Slider("Steps", ref steps, 1, 60)) recipe.Steps = steps;
        var sides = recipe.Sides;
        if (recipe.Shape is BlockShape.Cylinder or BlockShape.Cone or BlockShape.Pipe or BlockShape.Arch && gui.Slider("Sides", ref sides, 3, 64)) recipe.Sides = sides;
        bool walls = recipe.Walls, floor = recipe.Floor, ceiling = recipe.Ceiling;
        if (recipe.Shape == BlockShape.Plan && gui.Toggle("Only the walls", ref walls)) recipe.Walls = walls;
        var hollow = recipe.Shape == BlockShape.Room || recipe.Shape == BlockShape.Plan && recipe.Walls;
        var thick = recipe.Thickness;
        if ((hollow || recipe.Shape is BlockShape.Pipe or BlockShape.Arch or BlockShape.SpiralStairs) && gui.Slider(recipe.Shape == BlockShape.SpiralStairs ? "Middle" : "Wall thickness", ref thick, 0.02f, 2)) recipe.Thickness = thick;
        if (hollow && gui.Toggle("Floor", ref floor)) recipe.Floor = floor;
        if (hollow && gui.Toggle("Ceiling", ref ceiling)) recipe.Ceiling = ceiling;
    }

    static readonly float[] Steps = [0, 0.05f, 0.1f, 0.25f, 0.5f, 1];
    static readonly string[] StepNames = ["Off", "5 cm", "10 cm", "25 cm", "50 cm", "1 m"];

    static void Grid(Gui gui)
    {
        var step = Enumerable.Range(0, Steps.Length).MinBy(i => MathF.Abs(Steps[i] - LevelTools.Step));
        if (gui.Dropdown("Snap to", ref step, StepNames)) LevelTools.Step = Steps[step];
        gui.Tooltip("Drawing and dragging go by this grid. Hold Cmd/Ctrl while dragging to let go of it");
    }

    // ---------------------------------------------------------------- the numbers it is made from

    public static void Shape(Gui gui, IEditorContext editor, LevelBlock block, MemberEditor members)
    {
        if (block.Recipe is { } recipe)
        {
            void Field(string name, string label, float? min = null, float? max = null) => members.Draw(gui, editor, recipe, RecipeMembers[name], label, min, max);
            gui.Text(LevelCommands.NameOf(recipe.Shape));
            if (recipe.Shape == BlockShape.Plan)
            {
                var height = recipe.Size;
                if (gui.Slider("Height", ref height.Y, 0.1f, 20)) SetHeight(editor, recipe, height);
                if (gui.ItemDeactivatedAfterEdit) editor.Undo.BreakMerge();
                Field(nameof(BlockRecipe.Walls), "Only the walls");
            }
            else Field(nameof(BlockRecipe.Size), "Size");
            if (recipe.Shape is BlockShape.Stairs or BlockShape.SpiralStairs) Field(nameof(BlockRecipe.Steps), "Steps", 1, 60);
            if (recipe.Shape is BlockShape.Cylinder or BlockShape.Cone or BlockShape.Pipe or BlockShape.Arch or BlockShape.SpiralStairs) Field(nameof(BlockRecipe.Sides), "Sides", 3, 64);
            if (recipe.Shape == BlockShape.SpiralStairs) Field(nameof(BlockRecipe.Turn), "Turn", 30, 1080);
            var hollow = recipe.Shape == BlockShape.Room || recipe.Shape == BlockShape.Plan && recipe.Walls;
            if (hollow || recipe.Shape is BlockShape.Pipe or BlockShape.Arch or BlockShape.SpiralStairs) Field(nameof(BlockRecipe.Thickness), recipe.Shape == BlockShape.SpiralStairs ? "Middle" : "Wall thickness", 0.02f, 2);
            if (hollow) { Field(nameof(BlockRecipe.Floor), "Floor"); Field(nameof(BlockRecipe.Ceiling), "Ceiling"); }
            gui.Paragraph("Set these first: once you work on the block by hand it keeps its shape, and they go.", TextTone.Muted);
        }
        var shape = block.Shape;
        gui.Text($"{Count(shape.Faces.Count, "face")} · {Count(shape.Edges().Count, "edge")} · {Count(shape.Points.Count, "point")}", TextTone.Muted);
        if (!shape.IsClosed) gui.Text("It has open edges: you can see into it.", TextTone.Muted);
        var scale = block.Entity!.Transform.Scale;
        if (Vector3.Distance(scale, Vector3.One) > 1e-4f)
        {
            gui.Paragraph("The object is scaled, so textures stretch and sizes aren't in metres.", TextTone.Warning);
            if (gui.Button("Put the Scale into the Shape##block")) ApplyScale(editor, block);
        }
        if (gui.Button("Origin to Its Foot##block")) CentreOrigin(editor, block);
        gui.Tooltip("Moves the object's own middle under the shape, without the shape moving");
    }

    static void SetHeight(IEditorContext editor, BlockRecipe recipe, Vector3 size)
    {
        var (before, after) = (recipe.Size, size with { Y = MathF.Max(size.Y, 0.01f) });
        editor.Undo.Execute(new DragEdit("Set Height", recipe, () => { recipe.Size = after; editor.Scenes.MarkDirty(); }, () => { recipe.Size = before; editor.Scenes.MarkDirty(); }));
    }

    /// <summary>Makes the shape as big as the object's scale showed it, and the scale 1.</summary>
    public static void ApplyScale(IEditorContext editor, LevelBlock block)
    {
        var transform = block.Entity!.Transform;
        var scale = transform.Scale;
        using var group = editor.Undo.BeginGroup("Put Scale into Shape");
        LevelCommands.Edit(editor, block, "Scale Shape", s =>
        {
            s.Transform(Enumerable.Range(0, s.Points.Count), Matrix4x4.CreateScale(scale));
            if (scale.X * scale.Y * scale.Z < 0) s.Flip(Enumerable.Range(0, s.Faces.Count));
            return true;
        });
        editor.Undo.Execute(new UndoableAction("Reset Scale", () => transform.Scale = Vector3.One, () => transform.Scale = scale));
    }

    public static void CentreOrigin(IEditorContext editor, LevelBlock block)
    {
        var bounds = BoundingBox.FromPoints(block.Shape.Points);
        var by = bounds.Center with { Y = bounds.Min.Y };
        if (by.Length() < 1e-5f) return;
        var transform = block.Entity!.Transform;
        var (before, after) = (transform.Position, transform.Position + Vector3.Transform(by * transform.Scale, transform.RotationQuaternion()));
        using var group = editor.Undo.BeginGroup("Origin to Foot");
        LevelCommands.Edit(editor, block, "Move Shape", s => { s.Transform(Enumerable.Range(0, s.Points.Count), Matrix4x4.CreateTranslation(-by)); return true; });
        editor.Undo.Execute(new UndoableAction("Move Origin", () => transform.Position = after, () => transform.Position = before));
    }

    // ---------------------------------------------------------------- working on it

    public static void Edit(Gui gui, IEditorContext editor, LevelBlock block)
    {
        var mode = LevelTools.Mode <= LevelMode.Faces ? (int)LevelTools.Mode : -1;
        if (gui.Segmented("##levelmode", ref mode, ModeNames) && mode >= 0) LevelTools.Mode = (LevelMode)mode;
        Grid(gui);
        var by = By;
        var shape = block.Shape;
        void Do(string name, Func<BlockMesh, bool> change) => LevelCommands.Edit(editor, block, name, change);

        switch (LevelTools.Mode)
        {
            case LevelMode.Faces:
            {
                var faces = LevelTools.SelectedFaces.Where(f => f < shape.Faces.Count).ToList();
                gui.Text(faces.Count == 0 ? "Click a face. Shift+click for more." : $"{Count(faces.Count, "face")} selected", TextTone.Muted);
                using (gui.Disabled(faces.Count == 0))
                {
                    gui.Slider("Distance", ref by.Pull, -5, 5);
                    gui.Toggle("Each on its own", ref by.Apart);
                    if (gui.Button("Pull Out##level")) Do("Pull Out", s => { s.Extrude(faces, by.Pull, !by.Apart); return true; });
                    gui.Tooltip("Pulls the faces out with new sides behind them (below 0: pushes them in). Or hold Shift and drag the blue arrow");
                    gui.Slider("Border", ref by.Border, 0.01f, 2);
                    if (gui.Button("Inset##level")) Do("Inset", s => { s.Inset(faces, by.Border); return true; });
                    gui.Tooltip("Makes the face smaller, with a border round it: for frames, ledges and panels");
                    gui.SameLine();
                    if (gui.Button("Cut in Pieces##level")) Do("Cut in Pieces", s => { LevelTools.SelectFaces(s.Subdivide(faces)); return true; });
                    gui.SameLine();
                    if (gui.Button("Turn Over##level")) Do("Turn Over", s => { s.Flip(faces); return true; });
                    gui.Tooltip("Looks the other way: a box turned over whole is a room seen from inside");
                    if (gui.Button("Detach##level") && LevelCommands.Detach(editor, block, faces) is not null) LevelTools.ClearSelection();
                    gui.Tooltip("Into a block of its own, in the same place");
                    gui.SameLine();
                    if (gui.Button("Delete##level")) LevelTools.DeleteSelected(editor, block);
                }
                using (gui.Disabled(faces.Count < 2))
                {
                    gui.SameLine();
                    if (gui.Button("Make One Face##level")) Do("Make One Face", s => { if (s.Merge(faces) is not { } made) return false; LevelTools.SelectFaces([made]); return true; });
                }
                using (gui.Disabled(faces.Count != 2 || shape.Faces[faces[0]].Points.Length != shape.Faces[faces[^1]].Points.Length))
                {
                    if (gui.Button("Join with a Tunnel##level")) Do("Tunnel", s => { if (!s.BridgeFaces(faces[0], faces[1])) return false; LevelTools.ClearSelection(); return true; });
                    gui.Tooltip("Two faces with as many corners as each other: through the block between them, or across the gap");
                }
                using (gui.Disabled(faces.Count == 0))
                {
                    if (gui.Button("Select Flat Piece##level")) LevelTools.SelectFaces(faces.SelectMany(shape.Coplanar));
                    gui.Tooltip("Everything next to it that lies in the same plane");
                    gui.SameLine();
                    if (gui.Button("Select Joined##level")) LevelTools.SelectFaces(faces.SelectMany(shape.Island));
                }
                gui.SameLine();
                if (gui.Button("Select All##level")) LevelTools.SelectFaces(Enumerable.Range(0, shape.Faces.Count));
                break;
            }
            case LevelMode.Edges:
            {
                var edges = LevelTools.SelectedEdges.ToList();
                gui.Text(edges.Count == 0 ? "Click an edge. Shift+click for more." : $"{Count(edges.Count, "edge")} selected", TextTone.Muted);
                using (gui.Disabled(edges.Count == 0))
                {
                    gui.Slider("Width", ref by.Corner, 0.01f, 1);
                    if (gui.Button("Cut Corner Off##level")) Do("Cut Corner Off", s => { if (s.Bevel(edges, by.Corner).Count == 0) return false; LevelTools.ClearSelection(); return true; });
                    gui.Tooltip("Replaces a sharp edge with a slanted face (a bevel). Do it again to its edges for a rounder one");
                    gui.Slider("Along", ref by.Along, 0.05f, 0.95f);
                    if (gui.Button("Cut All Round##level")) Do("Cut All Round", s => { LevelTools.SelectEdges(s.CutLoop(edges[0], by.Along)); return true; });
                    gui.Tooltip("Cuts across this edge and right round the block, that far along it");
                    gui.SameLine();
                    if (gui.Button("Split##level")) Do("Split Edge", s => { foreach (var e in edges) s.SplitEdge(e, 0.5f); LevelTools.ClearSelection(); return true; });
                    gui.Tooltip("Puts a point in the middle");
                    gui.SameLine();
                    if (gui.Button("Fill Hole##level")) Do("Fill Hole", s => s.Fill(edges[0]) is not null);
                    gui.Tooltip("Closes the hole this open edge is part of");
                    if (gui.Button("Remove##level")) LevelTools.DeleteSelected(editor, block);
                    gui.Tooltip("Makes one face of the two beside it");
                }
                gui.SameLine();
                using (gui.Disabled(edges.Count < 2))
                {
                    if (gui.Button("Connect##level")) Do("Connect Edges", s => { if (s.ConnectEdges(edges) is not { Count: > 0 } made) return false; LevelTools.SelectEdges(made); return true; });
                    gui.Tooltip("Cuts the face between them, from the middle of one to the middle of the other");
                    gui.SameLine();
                    if (gui.Button("Bridge##level")) Do("Bridge Edges", s => { if (s.BridgeEdges(edges[0], edges[1]) is null) return false; LevelTools.ClearSelection(); return true; });
                    gui.Tooltip("A new face between two open edges");
                }
                break;
            }
            case LevelMode.Points:
            {
                var points = LevelTools.SelectedPoints.Where(p => p < shape.Points.Count).ToList();
                gui.Text(points.Count == 0 ? "Click a corner. Shift+click for more." : $"{Count(points.Count, "point")} selected", TextTone.Muted);
                using (gui.Disabled(points.Count < 2))
                {
                    if (gui.Button("Make One Point##level")) Do("Make One Point", s => { if (s.Weld(points) is not { } made) return false; LevelTools.SelectPoints([made]); return true; });
                    gui.SameLine();
                    if (gui.Button("Connect##level")) Do("Connect Points", s => s.Connect(points[0], points[1]) is not null);
                    gui.Tooltip("Cuts the face they are both on in two, from one to the other");
                }
                gui.SameLine();
                using (gui.Disabled(points.Count == 0)) if (gui.Button("Remove##level")) LevelTools.DeleteSelected(editor, block);
                using (gui.Disabled(points.Count == 0 || LevelTools.Step <= 0)) if (gui.Button("Put on the Grid##level")) Do("Put on the Grid", s => { s.Snap(points, LevelTools.Step); return true; });
                gui.SameLine();
                if (gui.Button("Join Touching##level")) Do("Join Touching Points", s => s.WeldNear() > 0);
                gui.Tooltip("Makes one of every two points in the same place");
                break;
            }
            default:
                gui.Paragraph(LevelTools.Mode == LevelMode.Object ? "Choose what to work on, then click it in the Scene view and drag the handles." : "Cutting doors and windows. Choose something here to go back to shaping.", TextTone.Muted);
                break;
        }
    }

    // ---------------------------------------------------------------- doors and windows

    public static void Openings(Gui gui, bool grid = true)
    {
        foreach (var (mode, name) in new[] { (LevelMode.Door, "Door"), (LevelMode.Window, "Window") })
        {
            if (gui.RadioButton($"{name}##cut", LevelTools.Mode == mode)) LevelTools.Mode = LevelTools.Mode == mode ? LevelMode.Object : mode;
            gui.SameLine();
        }
        if (gui.RadioButton("Off##cut", LevelTools.Mode is not (LevelMode.Door or LevelMode.Window))) LevelTools.Mode = LevelMode.Object;
        gui.Paragraph("Point at a wall in the Scene view: green shows where it goes, and a click cuts it right through.", TextTone.Muted);
        if (grid) Grid(gui);
        var (door, window, sill) = (LevelTools.DoorSize, LevelTools.WindowSize, LevelTools.Sill);
        if (LevelTools.Mode != LevelMode.Window)
        {
            if (gui.Slider("Door width", ref door.X, 0.4f, 6) | gui.Slider("Door height", ref door.Y, 0.5f, 6)) LevelTools.DoorSize = door;
        }
        if (LevelTools.Mode != LevelMode.Door)
        {
            if (gui.Slider("Window width", ref window.X, 0.2f, 8) | gui.Slider("Window height", ref window.Y, 0.2f, 6)) LevelTools.WindowSize = window;
            if (gui.Slider("Above the floor", ref sill, 0.05f, 5)) LevelTools.Sill = sill;
        }
    }

    // ---------------------------------------------------------------- surfaces

    public static void Surfaces(Gui gui, IEditorContext editor, LevelBlock block, MemberEditor members)
    {
        var shape = block.Shape;
        var faces = LevelTools.Mode == LevelMode.Faces ? LevelTools.SelectedFaces.Where(f => f < shape.Faces.Count).ToList() : [];
        members.Draw(gui, editor, block, BlockMembers[nameof(LevelBlock.TextureSize)]);
        gui.Tooltip("How many metres one picture of a texture covers");
        gui.Text(faces.Count == 0 ? "Select faces to paint them (Edit: Faces)." : $"Paint {Count(faces.Count, "face")} with:", TextTone.Muted);
        void Row(int number, string name, Entity shown)
        {
            using var id = gui.Id(number);
            using (gui.Disabled(faces.Count == 0)) if (gui.Button($"{name}##paint")) LevelCommands.Paint(editor, block, faces, number);
            gui.SameLine();
            gui.Text(Count(shape.Faces.Count(f => f.Surface == number), "face"), TextTone.Muted);
            if (number == 0) return;
            gui.SameLine();
            if (gui.Button("Material##open")) editor.Selection.Select(shown);
            gui.Tooltip("Selects it, to choose its shader, colour and textures");
        }
        Row(0, "The Block's Own", block.Entity!);
        foreach (var surface in block.Surfaces.OrderBy(s => s.Number).ToList()) Row(surface.Number, surface.Entity!.Name, surface.Entity);
        if (gui.Button(faces.Count > 0 ? "Paint with a New One##level" : "Add a Surface##level"))
        {
            using var group = editor.Undo.BeginGroup("Add Surface");
            var made = LevelCommands.AddSurface(editor, block);
            LevelCommands.Paint(editor, block, faces, made);
        }
        if (faces.Count == 0) return;

        gui.Separator();
        void Set(string name, Action<BlockFace> set, bool dragging = false) => LevelCommands.Edit(editor, block, name, s => { foreach (var f in faces) set(s.Faces[f]); return true; }, dragging);
        bool Slide(string label, ref float value, float min, float max)
        {
            var changed = gui.Slider(label, ref value, min, max);
            _slideEnded |= gui.ItemDeactivatedAfterEdit;
            return changed;
        }
        _slideEnded = false;
        var first = shape.Faces[faces[0]];
        var (offset, turn, size) = (first.TextureOffset, first.TextureTurn, first.TextureSize > 0 ? first.TextureSize : block.TextureSize);
        if (Slide("Slide across", ref offset.X, -4, 4) | Slide("Slide up", ref offset.Y, -4, 4)) Set("Slide Texture", f => f.TextureOffset = offset, dragging: true);
        if (Slide("Turn", ref turn, -180, 180)) Set("Turn Texture", f => f.TextureTurn = turn, dragging: true);
        if (Slide("Metres across", ref size, 0.1f, 20)) Set("Size Texture", f => f.TextureSize = size, dragging: true);
        if (_slideEnded) editor.Undo.BreakMerge();
        if (gui.Button("Texture as the Rest##level")) Set("Reset Texture", f => (f.TextureOffset, f.TextureTurn, f.TextureSize) = (default, 0, 0));
        gui.SameLine();
        if (gui.Button("Smooth##level")) { var number = shape.Faces.Max(f => f.Smooth) + 1; Set("Smooth", f => f.Smooth = number); }
        gui.Tooltip("Shades these faces as one curved surface");
        gui.SameLine();
        if (gui.Button("Flat##level")) Set("Flat", f => f.Smooth = 0);
    }
}
