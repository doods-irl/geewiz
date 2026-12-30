using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Building levels in the Scene view, the Level Building panel and the Inspector: choosing, dragging, cutting, painting, drawing, undo.</summary>
public class LevelToolsTests : IDisposable
{
    static readonly Vector2 Viewport = new(800, 600);
    static readonly Vector3 Eye = new(3, 4, 7);
    static readonly Matrix4x4 ViewProjection = Matrix4x4.CreateLookAt(Eye, new Vector3(0, 0.5f, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(60), Viewport.X / Viewport.Y, 0.1f, 200);

    readonly EditorContext _editor = new();
    Vector2 _last;

    public LevelToolsTests()
    {
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        foreach (var e in _editor.Scenes.Active.Roots.ToList()) _editor.Scenes.Active.Detach(e);
        Reset();
    }

    public void Dispose() => Reset();

    static void Reset()
    {
        LevelTools.Draw(LevelDrawing.Off);
        LevelTools.Mode = LevelMode.Object;
        LevelTools.Step = 0.25f;
        (LevelTools.DoorSize, LevelTools.WindowSize, LevelTools.Sill) = (new(1, 2.1f), new(1.2f, 1.2f), 0.9f);
        LevelTools.Recipe = BlockRecipe.For(BlockShape.Box);
    }

    LevelBlock Make(BlockShape shape, Vector3? size = null, Vector3 at = default)
    {
        var recipe = BlockRecipe.For(shape);
        if (size is { } s) recipe.Size = s;
        var block = LevelCommands.Create(_editor, recipe, at, 0).Get<LevelBlock>()!;
        Frame(default, false);          // (the Scene view sees what is selected)
        return block;
    }

    static Vector2 Screen(Vector3 world)
    {
        Assert.True(GizmoMath.TryProject(world, ViewProjection, Viewport, out var p));
        return p;
    }

    (FakeGui Gui, bool Held) Frame(Vector2 mouse, bool down, KeyModifiers modifiers = KeyModifiers.None, params string[] keys)
    {
        var gui = new FakeGui();
        foreach (var key in keys) gui.Keys.Add(key);
        var input = new ViewportInput(Hovered: true, Active: true, mouse, mouse - _last, down, false, false, 0, modifiers, false);
        _last = mouse;
        return (gui, LevelTools.Update(gui, _editor, [.. _editor.Selection.Objects.OfType<Entity>()], input, Viewport, Eye, ViewProjection, TransformTool.Move, TransformSpace.Global));
    }

    void Click(Vector3 world, KeyModifiers modifiers = KeyModifiers.None)
    {
        var at = Screen(world);
        Frame(at, false, modifiers);
        Frame(at, true, modifiers);
        Frame(at, false, modifiers);
    }

    void Drag(Vector2 from, Vector2 to, KeyModifiers modifiers = KeyModifiers.None)
    {
        Frame(from, false, modifiers);
        Frame(from, true, modifiers);
        for (var i = 1; i <= 4; i++) Frame(Vector2.Lerp(from, to, i / 4f), true, modifiers);
        Frame(to, false, modifiers);
    }

    static int Facing(BlockMesh mesh, Vector3 way) => mesh.Faces.FindIndex(f => Vector3.Dot(mesh.Normal(f), way) > 0.99f);

    FakeGui Panel(string page, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        gui.Pages["level"] = page;
        setup?.Invoke(gui);
        (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == LevelBuildingPanel.Id) ?? _editor.Panels.Open(LevelBuildingPanel.Id)).OnGui(gui);
        return gui;
    }

    [Fact]
    public void ClickingChooses_AndShiftAddsMore()
    {
        var block = Make(BlockShape.Box, new(2));
        LevelTools.Mode = LevelMode.Faces;
        Click(new(0.3f, 2, 0.3f));
        Assert.Equal([Facing(block.Shape, Vector3.UnitY)], LevelTools.SelectedFaces);
        Click(new(-0.4f, 0.5f, 1), KeyModifiers.Shift);
        Assert.Equal(2, LevelTools.SelectedFaces.Count);
        Assert.True(LevelTools.Busy);

        LevelTools.Mode = LevelMode.Edges;
        Click(new(0.3f, 2, 1));
        var edge = Assert.Single(LevelTools.SelectedEdges);
        Assert.Equal(new Vector3(0, 2, 1), (block.Shape.Points[edge.A] + block.Shape.Points[edge.B]) / 2);

        LevelTools.Mode = LevelMode.Points;
        Click(new(1, 2, 1));
        Assert.Equal(new Vector3(1, 2, 1), block.Shape.Points[Assert.Single(LevelTools.SelectedPoints)]);

        // Escape: first the choice, then the mode.
        Frame(default, false, keys: "Escape");
        Assert.Empty(LevelTools.SelectedPoints);
        Frame(default, false, keys: "Escape");
        Assert.Equal(LevelMode.Object, LevelTools.Mode);
        Assert.False(LevelTools.Busy);
        Assert.NotNull(block.Recipe);
    }

    [Fact]
    public void DraggingAnArrow_MovesTheFace_OnTheGrid_AsOneUndoStep()
    {
        var block = Make(BlockShape.Box, new(2));
        LevelTools.Mode = LevelMode.Faces;
        LevelTools.SelectFaces([Facing(block.Shape, Vector3.UnitY)]);
        var before = _editor.Undo.UndoEntries.Count;
        var middle = new Vector3(0, 2, 0);
        Drag(Screen(middle + Vector3.UnitY * 0.7f), Screen(middle + Vector3.UnitY * 1.68f));
        var top = block.Shape.Points.Max(p => p.Y);
        Assert.True(top > 2.4f, $"The top is at {top}");
        Assert.Equal(0, MathF.Abs(top / 0.25f - MathF.Round(top / 0.25f)), 0.001f);
        Assert.Equal(6, block.Shape.Faces.Count);
        Assert.Null(block.Recipe);
        Assert.Equal(before + 1, _editor.Undo.UndoEntries.Count);

        _editor.Undo.Undo();
        Assert.Equal(2, block.Shape.Points.Max(p => p.Y), 0.0001f);
        Assert.NotNull(block.Recipe);
        _editor.Undo.Redo();
        Assert.Equal(top, block.Shape.Points.Max(p => p.Y), 0.0001f);
    }

    [Fact]
    public void ShiftDragging_PullsOutNewSides()
    {
        var block = Make(BlockShape.Box, new(2));
        LevelTools.Mode = LevelMode.Faces;
        LevelTools.SelectFaces([Facing(block.Shape, Vector3.UnitY)]);
        Drag(Screen(new(0, 2.7f, 0)), Screen(new(0, 3.7f, 0)), KeyModifiers.Shift);
        Assert.Equal(10, block.Shape.Faces.Count);
        Assert.True(block.Shape.IsClosed);
        Assert.True(block.Shape.Volume > 8.5f);
        _editor.Undo.Undo();
        Assert.Equal(6, block.Shape.Faces.Count);

        // Held but not moved: nothing is made.
        var count = _editor.Undo.UndoEntries.Count;
        LevelTools.SelectFaces([Facing(block.Shape, Vector3.UnitY)]);
        Drag(Screen(new(0, 2.7f, 0)), Screen(new(0, 2.7f, 0)), KeyModifiers.Shift);
        Assert.Equal(6, block.Shape.Faces.Count);
        Assert.Equal(count, _editor.Undo.UndoEntries.Count);
    }

    [Fact]
    public void ATurnedAndScaledBlock_IsWorkedOnWhereItIsSeen()
    {
        var block = Make(BlockShape.Box, new(1));
        var transform = block.Entity!.Transform;
        (transform.Rotation, transform.Scale, transform.Position) = (new(0, 30, 0), new(2, 2, 2), new(0.5f, 0, 0));
        LevelTools.Mode = LevelMode.Faces;
        Click(new(0.5f, 2, 0));
        Assert.Equal([Facing(block.Shape, Vector3.UnitY)], LevelTools.SelectedFaces);
        Drag(Screen(new(0.5f, 2.7f, 0)), Screen(new(0.5f, 3.7f, 0)));
        var top = block.Shape.Points.Max(p => p.Y);
        Assert.InRange(top, 1.2f, 1.8f);                                    // half of a metre or so in the world
        Assert.Equal(4, block.Shape.Points.Count(p => p.Y < 0.001f));

        LevelBuildingUI.ApplyScale(_editor, block);
        Assert.Equal(Vector3.One, transform.Scale);
        Assert.Equal(top * 2, block.Shape.Points.Max(p => p.Y), 0.001f);
        Assert.True(block.Shape.Volume > 0);
        _editor.Undo.Undo();
        Assert.Equal(new Vector3(2), transform.Scale);
        Assert.Equal(top, block.Shape.Points.Max(p => p.Y), 0.001f);
    }

    [Fact]
    public void Doors_AreCutWhereYouClick_AndNotWhereTheyDontFit()
    {
        var block = Make(BlockShape.Box, new(4, 3, 0.25f));
        LevelTools.Mode = LevelMode.Door;
        Click(new(0.1f, 1, 0.125f));
        Assert.True(block.Shape.IsClosed);
        Assert.Equal(4 * 3 * 0.25f - 1 * 2.1f * 0.25f, block.Shape.Volume, 0.001f);
        var volume = block.Shape.Volume;

        Click(new(1.95f, 1, 0.125f));                                        // half off the wall's end
        Assert.Equal(volume, block.Shape.Volume);
        _editor.Undo.Undo();
        Assert.Equal(3, block.Shape.Volume, 0.001f);

        LevelTools.Mode = LevelMode.Window;
        Click(new(-1, 1.5f, 0.125f));
        Assert.Equal(3 - 1.2f * 1.2f * 0.25f, block.Shape.Volume, 0.001f);
        Assert.True(block.Shape.IsClosed);
    }

    [Fact]
    public void ADraggedBlock_IsAsBigAsTheDrag_AndStairsGoUpTheWayYouDrag()
    {
        LevelTools.Draw(LevelDrawing.Block);
        Assert.True(LevelTools.Busy);
        Drag(Screen(new(-1, 0, 1)), Screen(new(2, 0, -1)));
        var box = Assert.IsType<Entity>(_editor.Selection.Active);
        Assert.Equal(new Vector3(0.5f, 0, 0), box.Transform.Position);
        Assert.Equal((3, 2), (box.Get<LevelBlock>()!.Recipe!.Size.X, box.Get<LevelBlock>()!.Recipe!.Size.Z));
        Assert.NotNull(box.Get<Collider>());
        Assert.NotNull(box.Get<MeshRenderer>()!.Mesh());
        Assert.Equal(LevelDrawing.Block, LevelTools.Drawing);                 // (ready for the next one)
        _editor.Undo.Undo();
        Assert.Empty(_editor.Scenes.Active.Roots);

        LevelTools.Recipe = BlockRecipe.For(BlockShape.Stairs);
        foreach (var way in new[] { new Vector3(4, 0, 1), new(-4, 0, 1), new(1, 0, 4), new(1, 0, -4) })
        {
            var stairs = LevelTools.Place(_editor, default, way);
            var world = stairs.Transform.WorldMatrix();
            var points = stairs.Get<LevelBlock>()!.Shape.Points.Select(p => Vector3.Transform(p, world)).ToList();
            var high = points.Where(p => p.Y > points.Max(q => q.Y) - 0.01f).Aggregate(Vector3.Zero, (sum, p) => sum + p);
            var low = points.Aggregate(Vector3.Zero, (sum, p) => sum + p) / points.Count;
            var main = MathF.Abs(way.X) > MathF.Abs(way.Z) ? Vector3.UnitX * MathF.Sign(way.X) : Vector3.UnitZ * MathF.Sign(way.Z);
            Assert.True(Vector3.Dot(high / points.Count(p => p.Y > points.Max(q => q.Y) - 0.01f) - low, main) > 0.3f, $"Dragged {way}, the top is the wrong way");
            Assert.Equal((MathF.Min(0, way.X), MathF.Max(0, way.X)), (MathF.Round(points.Min(p => p.X), 3) + 0f, MathF.Round(points.Max(p => p.X), 3)));
            Assert.Equal((MathF.Min(0, way.Z), MathF.Max(0, way.Z)), (MathF.Round(points.Min(p => p.Z), 3) + 0f, MathF.Round(points.Max(p => p.Z), 3)));
        }
    }

    [Fact]
    public void AFloorPlan_IsClickedCornerByCorner()
    {
        LevelTools.Draw(LevelDrawing.Outline);
        LevelTools.Recipe.Walls = false;
        LevelTools.Recipe.Size = new(1, 2, 1);
        foreach (var corner in new Vector3[] { new(-2, 0, -2), new(2, 0, -2), new(2, 0, 0), new(0, 0, 0), new(0, 0, 2), new(-2, 0, 2), new(1, 0, 2) }) Click(corner);
        Frame(Screen(default), false, keys: "Backspace");                     // the last one was a slip
        Click(new(-2, 0, -2));
        var plan = Assert.IsType<Entity>(_editor.Selection.Active);
        var block = plan.Get<LevelBlock>()!;
        Assert.Equal(12 * 2, block.Shape.Volume, 0.01f);
        Assert.True(block.Shape.IsClosed);
        var world = plan.Transform.WorldMatrix();
        Assert.Contains(block.Shape.Points, p => Vector3.Distance(Vector3.Transform(p, world), new(2, 0, 0)) < 0.01f);

        Frame(default, false, keys: "Escape");
        Assert.Equal(LevelDrawing.Off, LevelTools.Drawing);
    }

    [Fact]
    public void PaintedFaces_AreDrawnByTheirOwnRenderer_AndPickingFindsTheBlock()
    {
        var block = Make(BlockShape.Box, new(2));
        var entity = block.Entity!;
        LevelTools.Mode = LevelMode.Faces;
        var top = Facing(block.Shape, Vector3.UnitY);
        LevelTools.SelectFaces([top]);
        Panel("Surfaces", g => g.Click.Add("Paint with a New One"));

        var surface = Assert.Single(block.Surfaces);
        Assert.Equal(surface.Number, block.Shape.Faces[top].Surface);
        Assert.Equal(2, surface.Entity!.Get<MeshRenderer>()!.Mesh()!.TriangleCount);
        Assert.Equal(10, entity.Get<MeshRenderer>()!.Mesh()!.TriangleCount);
        Assert.Equal(12, block.Whole.TriangleCount);
        Assert.Same(entity, _editor.Selection.Active);
        Assert.Same(entity, SceneRenderer.Pick(_editor.Scenes.Active, new Ray(new(0, 9, 0), -Vector3.UnitY)));

        // Saved, loaded and copied as it is.
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(_editor.Scenes.Active)).Roots.Single();
        Assert.Equal(2, loaded.Children.Single().Get<MeshRenderer>()!.Mesh()!.TriangleCount);
        var copy = _editor.Scenes.Duplicate([entity]).Single().Get<LevelBlock>()!;
        copy.Shape.Extrude([0], 1);
        Assert.Equal(6, block.Shape.Faces.Count);
        _editor.Undo.Undo();

        _editor.Undo.Undo();                                                 // the surface and the paint were one step
        Assert.Empty(block.Surfaces);
        Assert.Equal(12, entity.Get<MeshRenderer>()!.Mesh()!.TriangleCount);

        // Without its surface object, a face is drawn by the block, not lost.
        block.Shape.Faces[0].Surface = 7;
        block.Shape.Changed();
        Assert.Equal(12, entity.Get<MeshRenderer>()!.Mesh()!.TriangleCount);
    }

    [Fact]
    public void ARecipe_IsSavedAsItsNumbers_AndAShapeWorkedOnAsPoints()
    {
        var block = Make(BlockShape.Stairs);
        var text = SceneFile.Serialize(_editor.Scenes.Active);
        Assert.Contains("\"recipe\"", text);
        Assert.DoesNotContain("\"shape\": {", text);
        block.Recipe!.Steps = 5;
        Assert.Equal(5, SceneFile.Deserialize(SceneFile.Serialize(_editor.Scenes.Active)).Roots.Single().Get<LevelBlock>()!.Recipe!.Steps);

        LevelCommands.Edit(_editor, block, "Pull", s => { s.Extrude([0], 0.5f); return true; });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(_editor.Scenes.Active)).Roots.Single().Get<LevelBlock>()!;
        Assert.Null(loaded.Recipe);
        Assert.Equal(block.Shape.Points, loaded.Shape.Points);
        Assert.Equal(block.Shape.Faces.Select(f => f.Points.Length), loaded.Shape.Faces.Select(f => f.Points.Length));
    }

    [Fact]
    public void EveryButton_DoesSomething_AndIsUndoneInOneStep()
    {
        (LevelMode Mode, string Button, Action<BlockMesh> Select)[] all =
        [
            (LevelMode.Faces, "Pull Out", _ => LevelTools.SelectFaces([0])),
            (LevelMode.Faces, "Inset", _ => LevelTools.SelectFaces([0])),
            (LevelMode.Faces, "Cut in Pieces", _ => LevelTools.SelectFaces([0])),
            (LevelMode.Faces, "Turn Over", _ => LevelTools.SelectFaces([0])),
            (LevelMode.Faces, "Detach", _ => LevelTools.SelectFaces([0])),
            (LevelMode.Faces, "Delete", _ => LevelTools.SelectFaces([0])),
            (LevelMode.Faces, "Join with a Tunnel", m => LevelTools.SelectFaces([Facing(m, Vector3.UnitX), Facing(m, -Vector3.UnitX)])),
            (LevelMode.Edges, "Cut Corner Off", m => LevelTools.SelectEdges([m.Edges().Keys.First()])),
            (LevelMode.Edges, "Cut All Round", m => LevelTools.SelectEdges([m.Edges().Keys.First()])),
            (LevelMode.Edges, "Split", m => LevelTools.SelectEdges([m.Edges().Keys.First()])),
            (LevelMode.Edges, "Remove", m => LevelTools.SelectEdges([m.Edges().Keys.First()])),
            (LevelMode.Edges, "Connect", m => LevelTools.SelectEdges([m.EdgesOf(m.Faces[0])[0], m.EdgesOf(m.Faces[0])[2]])),
            (LevelMode.Points, "Make One Point", m => LevelTools.SelectPoints(m.Faces[0].Points[..2])),
            (LevelMode.Points, "Connect", m => LevelTools.SelectPoints([m.Faces[0].Points[0], m.Faces[0].Points[2]])),
            (LevelMode.Points, "Remove", _ => LevelTools.SelectPoints([0])),
        ];
        foreach (var (mode, button, select) in all)
        {
            var block = Make(BlockShape.Box, new(2));
            string Saved() => SceneFile.Serialize(_editor.Scenes.Active);
            var before = Saved();
            LevelTools.Mode = mode;
            select(block.Shape);
            var steps = _editor.Undo.UndoEntries.Count;
            Panel("Edit", g => g.Click.Add(button));
            Assert.True(Saved() != before, $"{button} did nothing");
            Assert.Equal(steps + 1, _editor.Undo.UndoEntries.Count);
            _editor.Undo.Undo();
            Assert.True(Saved() == before, $"{button} wasn't undone");
            Frame(default, false);                                            // the view draws whatever is left of the choice
            LevelTools.Mode = LevelMode.Object;
            _editor.Scenes.Delete([block.Entity!]);
        }
    }

    [Fact]
    public void ThePanelsPages_AndTheInspector_DrawForEveryShape_WithDistinctIds()
    {
        foreach (var shape in Enum.GetValues<BlockShape>())
        {
            var block = Make(shape);
            foreach (var mode in Enum.GetValues<LevelMode>())
            {
                LevelTools.Mode = mode;
                Frame(Screen(new(0, 0.5f, 0)), false);
                if (mode == LevelMode.Faces) LevelTools.SelectFaces([0, 1]);
                if (mode == LevelMode.Edges) LevelTools.SelectEdges(block.Shape.Edges().Keys.Take(2));
                if (mode == LevelMode.Points) LevelTools.SelectPoints([0, 1]);
                Frame(Screen(new(0, 0.5f, 0)), false);
                foreach (var page in new[] { "Draw", "Shape", "Edit", "Doors & Windows", "Surfaces" }) Distinct(Panel(page), $"{shape} {mode} {page}");
                var gui = new FakeGui();
                LevelBuildingUI.Inspector(gui, _editor, block, new MemberEditor());
                Distinct(gui, $"{shape} {mode} Inspector");
            }
            LevelTools.Mode = LevelMode.Object;
            _editor.Scenes.Delete([block.Entity!]);
        }
        foreach (var drawing in Enum.GetValues<LevelDrawing>()) { LevelTools.Draw(drawing); Distinct(Panel("Draw"), $"{drawing}"); }

        static void Distinct(FakeGui gui, string where)
        {
            var clashes = gui.ItemIds.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.True(clashes.Count == 0, $"{where} draws more than one widget with the ID: {string.Join(", ", clashes)}");
        }
    }

    [Fact]
    public void DraggingATextureSlider_IsOneUndoStep()
    {
        var block = Make(BlockShape.Box, new(2));
        LevelTools.Mode = LevelMode.Faces;
        LevelTools.SelectFaces([0]);
        var steps = _editor.Undo.UndoEntries.Count;
        foreach (var turn in new[] { 10f, 20, 30 }) Panel("Surfaces", g => g.NumberEdits["Turn"] = turn);
        Assert.Equal(30, block.Shape.Faces[0].TextureTurn);
        Assert.Equal(steps + 1, _editor.Undo.UndoEntries.Count);
        _editor.Undo.Undo();
        Assert.Equal(0, block.Shape.Faces[0].TextureTurn);
        Assert.NotNull(block.Recipe);
    }

    [Fact]
    public void Joining_MakesOneBlock_InTheSamePlace()
    {
        var a = Make(BlockShape.Box, new(2));
        var b = Make(BlockShape.Box, new(1), new(4, 0, 0));
        b.Entity!.Transform.Rotation = new(0, 45, 0);
        _editor.Selection.Select([a.Entity!, b.Entity]);
        Assert.True(LevelCommands.Join(_editor));
        Assert.Same(b.Entity, Assert.Single(_editor.Scenes.Active.Roots));
        Assert.Equal(9, b.Shape.Volume, 0.001f);
        var world = b.Entity.Transform.WorldMatrix();
        Assert.Contains(b.Shape.Points, p => Vector3.Distance(Vector3.Transform(p, world), new(-1, 2, -1)) < 0.001f);
        _editor.Undo.Undo();
        Assert.Equal(2, _editor.Scenes.Active.Roots.Count);
        Assert.Equal(1, b.Shape.Volume, 0.001f);
    }

    [Fact]
    public void ADoorCutWhilePlaying_CanBeGoneThrough()
    {
        var wall = LevelBlock.From(new BlockRecipe { Shape = BlockShape.Box, Size = new(4, 3, 0.3f) });
        var front = Facing(wall.Shape, Vector3.UnitZ);
        var scene = new Scene();
        var entity = new Entity { Name = "Wall" };
        entity.Add(wall);
        entity.Add(Collider.MeshShape());
        scene.Attach(entity, null);
        using var world = new PhysicsWorld(scene);
        world.Step(1f / 60);
        Assert.True(world.Raycast(new(0, 1, 5), -Vector3.UnitZ, 10, false, out _));
        Assert.True(wall.Shape.CutOpening(front, new(0, 1.05f), new(1, 2.1f)));
        world.Step(1f / 60);                                                 // cut while the game runs: what is solid follows
        Assert.False(world.Raycast(new(0, 1, 5), -Vector3.UnitZ, 10, false, out _));
        Assert.True(world.Raycast(new(1.5f, 1, 5), -Vector3.UnitZ, 10, false, out _));
    }

    [Fact]
    public void TheMenus_MakeBlocks()
    {
        foreach (var shape in Enum.GetValues<BlockShape>())
        {
            var made = LevelCommands.Create(_editor, shape);
            Assert.True(made.Get<LevelBlock>()!.Shape.IsClosed, $"{shape} is open");
            Assert.Equal(LevelCommands.NameOf(shape), made.Name);
        }
    }
}
