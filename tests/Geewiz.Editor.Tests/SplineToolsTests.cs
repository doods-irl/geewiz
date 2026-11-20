using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Editing a spline in the Scene view and its Inspector: dragging points and arrows, adding, deleting, undo.</summary>
public class SplineToolsTests : IDisposable
{
    static readonly Vector2 Viewport = new(800, 600);
    static readonly Vector3 Eye = new(0, 6, 12);
    static readonly Matrix4x4 ViewProjection = Matrix4x4.CreateLookAt(Eye, new Vector3(0, 0, -3), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(60), 800f / 600f, 0.1f, 200);

    readonly EditorContext _editor = new();
    readonly Entity _entity;
    readonly Spline _spline;

    public SplineToolsTests()
    {
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        _entity = _editor.Scenes.CreateEntity("Rail", setup: e => e.Add(new Spline { Points = [Vector3.Zero, new(0, 0, -5), new(5, 0, -10)] }));
        _spline = _entity.Get<Spline>()!;
        SplineTools.Edit(null);
        SplineTools.Active = false;
    }

    public void Dispose()
    {
        SplineTools.Edit(null);
        SplineTools.Active = false;
    }

    Vector2 Screen(Vector3 world)
    {
        Assert.True(GizmoMath.TryProject(world, ViewProjection, Viewport, out var p));
        return p;
    }

    /// <summary>One frame of the Scene view with the mouse here, button down or not.</summary>
    FakeGui Frame(Vector2 mouse, bool down, KeyModifiers modifiers = KeyModifiers.None, params string[] keys)
    {
        var gui = new FakeGui();
        foreach (var key in keys) gui.Keys.Add(key);
        var input = new ViewportInput(Hovered: true, Active: true, mouse, Vector2.Zero, down, false, false, 0, modifiers, false);
        SplineTools.Update(gui, _editor, [_entity], input, Viewport, Eye, ViewProjection);
        return gui;
    }

    void Edit()
    {
        SplineTools.Active = true;
        SplineTools.Edit(_spline);
    }

    void Drag(Vector2 from, Vector2 to, KeyModifiers modifiers = KeyModifiers.None)
    {
        Frame(from, false);
        Frame(from, true, modifiers);
        Frame((from + to) / 2, true, modifiers);
        Frame(to, true, modifiers);
        Frame(to, false);
    }

    // ---------------------------------------------------------------- moving points

    [Fact]
    public void DraggingAPoint_MovesItInTheViewsPlane_AndSelectsIt()
    {
        Edit();
        var start = _spline.Points[1];
        var from = Screen(start);

        Drag(from, from + new Vector2(60, -40));

        Assert.Equal(1, SplineTools.SelectedPoint);
        var moved = _spline.Points[1];
        Assert.NotEqual(start, moved);
        // It stays in the plane facing the camera through where it was: same distance along the view direction.
        var toward = Vector3.Normalize(new Vector3(0, 0, -3) - Eye);
        Assert.Equal(Vector3.Dot(start - Eye, toward), Vector3.Dot(moved - Eye, toward), 1);
        Assert.True(Vector2.Distance(Screen(moved), from + new Vector2(60, -40)) < 1.5f); // it follows the mouse
    }

    [Fact]
    public void AWholeDrag_IsOneUndoStep()
    {
        Edit();
        var before = _spline.Points.ToArray();
        var from = Screen(_spline.Points[1]);
        Drag(from, from + new Vector2(50, 30));
        var after = _spline.Points.ToArray();
        Assert.NotEqual(before, after);

        _editor.Undo.Undo();
        Assert.Equal(before, _spline.Points.ToArray());
        _editor.Undo.Redo();
        Assert.Equal(after, _spline.Points.ToArray());
    }

    [Fact]
    public void WhileNotEditing_PointsAreLeftAlone()
    {
        var before = _spline.Points.ToArray();
        var from = Screen(_spline.Points[1]);
        Drag(from, from + new Vector2(50, 30));
        Assert.Equal(before, _spline.Points.ToArray());
    }

    [Fact]
    public void DraggingAnArrow_MovesThePointAlongThatAxisOnly()
    {
        Edit();
        SplineTools.SelectedPoint = 1;
        var start = _spline.Points[1];
        // Find the red arrow's tip on screen by asking for its direction: a bit along +X from the point.
        var origin = Screen(start);
        var tip = Screen(start + Vector3.UnitX * 1.5f);
        var along = Vector2.Normalize(tip - origin);
        var grab = origin + along * 30; // somewhere on the arrow

        Drag(grab, grab + along * 40);

        var moved = _spline.Points[1];
        Assert.True(moved.X > start.X + 0.1f);
        Assert.Equal(start.Y, moved.Y, 3);
        Assert.Equal(start.Z, moved.Z, 3);
    }

    [Fact]
    public void Shift_SnapsTheMove()
    {
        Edit();
        SplineTools.SelectedPoint = 1;
        var start = _spline.Points[1];
        var origin = Screen(start);
        var along = Vector2.Normalize(Screen(start + Vector3.UnitX) - origin);
        var grab = origin + along * 30;

        Drag(grab, grab + along * 37, KeyModifiers.Shift);

        var moved = _spline.Points[1].X - start.X;
        Assert.True(MathF.Abs(moved / 0.25f - MathF.Round(moved / 0.25f)) < 1e-3f, $"{moved} isn't a multiple of 0.25");
    }

    [Fact]
    public void ThePointsMoveWithTheObject_SoDragsWorkInWorldSpace()
    {
        _entity.Transform.Position = new Vector3(2, 0, 0);
        Edit();
        var from = Screen(_spline.WorldPoint(1));
        Drag(from, from + new Vector2(40, 0));
        Assert.True(_spline.WorldPoint(1).X > 2.1f);
        Assert.True(MathF.Abs(_spline.Points[1].X) < MathF.Abs(_spline.WorldPoint(1).X));  // saved in the object's own space
    }

    // ---------------------------------------------------------------- adding and deleting

    [Fact]
    public void CtrlClickOnTheCurve_AddsAPointThere_AndIsUndoable()
    {
        Edit();
        var spot = Screen(_spline.Evaluate(0.3f)) + new Vector2(3, 2); // a little off the line is still on it

        Frame(spot, false);
        Frame(spot, true, KeyModifiers.Primary);
        Frame(spot, false);

        Assert.Equal(4, _spline.Points.Count);
        Assert.Equal(SplineTools.SelectedPoint, 1);
        Assert.True(_spline.Points[1].Z is < 0 and > -5);
        _editor.Undo.Undo();
        Assert.Equal(3, _spline.Points.Count);
    }

    [Fact]
    public void CtrlClickAwayFromTheCurve_AddsAPointOnTheEnd_OnTheGround()
    {
        Edit();
        _spline.Points[2] = new Vector3(5, 1, -10); // the last point is a metre up
        var spot = new Vector2(150, 480);

        Frame(spot, false);
        Frame(spot, true, KeyModifiers.Primary);
        Frame(spot, false);

        Assert.Equal(4, _spline.Points.Count);
        var added = _spline.Points[3];
        Assert.Equal(1, added.Y, 3);                                             // at the last point's height
        Assert.True(Vector2.Distance(Screen(added), spot) < 1.5f);              // under the mouse
        Assert.Equal(3, SplineTools.SelectedPoint);
    }

    [Fact]
    public void Delete_RemovesTheSelectedPoint_ButNeverTheLastTwo()
    {
        Edit();
        SplineTools.SelectedPoint = 1;
        Frame(new Vector2(10, 10), false, keys: "Delete");
        Assert.Equal(2, _spline.Points.Count);
        Assert.Equal(new Vector3(5, 0, -10), _spline.Points[1]);

        Frame(new Vector2(10, 10), false, keys: "Delete");
        Assert.Equal(2, _spline.Points.Count);

        _editor.Undo.Undo();
        Assert.Equal(3, _spline.Points.Count);
    }

    [Fact]
    public void ThePointsAreDrawn_WhetherOrNotEditing()
    {
        var off = Frame(new Vector2(10, 10), false);
        Assert.True(off.OverlayRects >= 6);                   // a square and its outline for each of the three points
        Assert.Equal(0, off.OverlayShapes);
        Edit();
        SplineTools.SelectedPoint = 1;
        var on = Frame(new Vector2(10, 10), false);
        Assert.True(on.OverlayShapes >= 6);                   // the selected point's three arrows, each a line and a head
    }

    [Fact]
    public void NothingHappens_WithoutASplineSelected()
    {
        Edit();
        var gui = new FakeGui();
        var input = new ViewportInput(true, true, Screen(_spline.Points[1]), Vector2.Zero, true, false, false, 0, KeyModifiers.None, false);
        var used = SplineTools.Update(gui, _editor, [], input, Viewport, Eye, ViewProjection);
        Assert.False(used);
        Assert.False(SplineTools.IsEditing(_spline));
    }

    [Fact]
    public void FindingTheNearestPlaceOnTheCurve_GivesItsPositionAndDistance()
    {
        var target = _spline.Evaluate(0.7f);
        var found = SplineTools.NearestOnCurve(_spline, Screen(target) + new Vector2(0, 4), ViewProjection, Viewport);
        Assert.NotNull(found);
        Assert.Equal(0.7f, found.Value.T, 1);
        Assert.InRange(found.Value.Distance, 0, 8);
    }

    // ---------------------------------------------------------------- the Inspectors

    FakeGui Inspect(Action<FakeGui>? setup = null)
    {
        _editor.Selection.Select([_entity]);
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = _editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void TheEditSpline_Toggle_TurnsEditingOnAndOff()
    {
        Inspect(g => g.FlipToggles.Add("Edit Spline"));
        Assert.True(SplineTools.Active);
        Assert.True(SplineTools.IsEditing(_spline));

        Inspect(g => g.FlipToggles.Add("Edit Spline"));
        Assert.False(SplineTools.Active);
    }

    [Fact]
    public void TheInspector_ShowsEveryPoint_AndTheLength()
    {
        var gui = Inspect();
        Assert.Contains("Point 0", gui.Drawn);
        Assert.Contains("Point 2", gui.Drawn);
        Assert.Contains(gui.Drawn, t => t.Contains("3 points") && t.Contains(" m long"));
    }

    [Fact]
    public void TheInspectorButtons_ReverseAndAddPoints_UndoablyAndOffer_ATube()
    {
        Inspect(g => g.Click.Add("Reverse"));
        Assert.Equal(new Vector3(5, 0, -10), _spline.Points[0]);
        _editor.Undo.Undo();
        Assert.Equal(Vector3.Zero, _spline.Points[0]);

        Inspect(g => g.Click.Add("Add Point"));
        Assert.Equal(4, _spline.Points.Count);
        Assert.Equal(new Vector3(10, 0, -15), _spline.Points[3]); // on in the way it was heading

        Assert.Null(_entity.Get<SplineMesh>());
        Inspect(g => g.Click.Add("Draw as Tube"));
        Assert.NotNull(_entity.Get<SplineMesh>());
        Assert.NotNull(_entity.Get<MeshRenderer>());
    }

    [Fact]
    public void TheTubeInspector_NamesWhatItNeeds_AndSaysHowBigTheMeshIs()
    {
        var tubeEntity = _editor.Scenes.CreateEntity("Bare", setup: e => e.Add(new SplineMesh()));
        _editor.Selection.Select([tubeEntity]);
        var gui = new FakeGui();
        gui.Click.Add("Add Spline");
        var panel = _editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        Assert.NotNull(tubeEntity.Get<Spline>());

        var again = new FakeGui();
        panel.OnGui(again);
        Assert.Contains(again.Drawn, t => t.Contains("vertices") && t.Contains("triangles"));
    }

    [Fact]
    public void TheMenuItems_MakeASplineOrATube_ReadyToEdit()
    {
        var spline = HierarchyPanelAccess.Spline(_editor, tube: false);
        Assert.NotNull(spline.Get<Spline>());
        Assert.Null(spline.Get<SplineMesh>());
        Assert.True(SplineTools.IsEditing(spline.Get<Spline>()!));

        var tube = HierarchyPanelAccess.Spline(_editor, tube: true);
        Assert.NotNull(tube.Get<SplineMesh>());
        Assert.NotNull(tube.Get<MeshRenderer>());
    }
}

/// <summary>The scene-creation helper the GameObject menu calls.</summary>
static class HierarchyPanelAccess
{
    public static Entity Spline(EditorContext editor, bool tube) => SceneCommands.CreateSpline(editor, tube);
}
