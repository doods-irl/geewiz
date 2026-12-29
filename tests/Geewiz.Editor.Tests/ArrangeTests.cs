using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>Resting objects on surfaces, lining them up, spacing them, corner to corner, and saved views.</summary>
public sealed class ArrangeTests
{
    readonly EditorContext _editor = new();
    static readonly Vector2 Screen = new(800, 600);
    static readonly Vector3 Eye = new(6, 8, 12);
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(Eye, Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 800f / 600, 0.1f, 200);

    public ArrangeTests()
    {
        new ExtensionHost(_editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        _editor.Scenes.Delete(_editor.Scenes.Active.Roots.ToList());
        Box("Floor", new(0, -0.5f, 0), new(20, 1, 20));
    }

    Entity Box(string name, Vector3 at, Vector3 size, Vector3 turn = default)
    {
        var box = _editor.Scenes.CreateEntity(name, null, e => e.Add(new MeshRenderer { Shape = PrimitiveShape.Cube }));
        (box.Transform.Position, box.Transform.Scale, box.Transform.Rotation) = (at, size, turn);
        return box;
    }

    static void Near(Vector3 expected, Vector3 actual, float by = 0.01f) => Assert.True(Vector3.Distance(expected, actual) < by, $"expected {expected}, was {actual}");
    static Vector2 On(Vector3 point) { Assert.True(GizmoMath.TryProject(point, View, Screen, out var at)); return at; }

    [Fact]
    public void Drop_RestsOnWhatIsUnder_AndComesUpFromUnderground()
    {
        Box("Table", new(5, 0.5f, 0), new(2, 1, 2));
        var (high, over, under) = (Box("High", new(0, 7, 0), new(1, 2, 1)), Box("Over", new(5, 4, 0), Vector3.One), Box("Under", new(-5, -3, 0), Vector3.One));
        var hat = _editor.Scenes.CreateEntity("Foot", high, e => e.Add(new MeshRenderer { Shape = PrimitiveShape.Cube }));
        hat.Transform.Position = new(0, -1, 0);                           // what is inside it counts: it reaches two below the middle... and isn't what it lands on
        var lowest = Arrange.Bounds(high).Min.Y;
        Arrange.Drop(_editor, [high, over, under], tilt: false);
        Near(new(0, 7 - lowest, 0), high.Transform.Position);
        Near(new(5, 1.5f, 0), over.Transform.Position);
        Near(new(-5, 0.5f, 0), under.Transform.Position);
        _editor.Undo.Undo();
        Near(new(0, 7, 0), high.Transform.Position);
        Near(new(-5, -3, 0), under.Transform.Position);
    }

    [Fact]
    public void Drop_CanTiltToTheSlope()
    {
        Box("Ramp", new(0, 1, 0), new(8, 0.2f, 8), new(0, 0, 30));
        var crate = Box("Crate", new(0, 6, 0), Vector3.One);
        Arrange.Drop(_editor, [crate], tilt: true);
        var up = Vector3.Transform(Vector3.UnitY, crate.Transform.WorldRotation());
        Near(new(-0.5f, 0.866f, 0), up);
        Assert.Equal(1.1f + 0.5f * 1, Vector3.Dot(crate.Transform.Position - new Vector3(0, 1, 0), up) + 1, 2);     // half of it off the ramp's face
    }

    [Fact]
    public void LineUpAndSpace_GoByTheEdges()
    {
        var (a, b, c) = (Box("A", new(0, 0.5f, 0), Vector3.One), Box("B", new(1.2f, 1, 1), new(2, 2, 2)), Box("C", new(9, 0.5f, 2), Vector3.One));
        Arrange.LineUp(_editor, [a, b, c], 2, LineUpBy.Least);
        Assert.Equal([1.5f, 1.5f, 1.5f], new[] { a, b, c }.Select(e => MathF.Round(Arrange.Bounds(e).Min.Z, 3)));
        Arrange.SpaceEvenly(_editor, [c, a, b]);
        var (left, right) = (Arrange.Bounds(b).Min.X - Arrange.Bounds(a).Max.X, Arrange.Bounds(c).Min.X - Arrange.Bounds(b).Max.X);
        Assert.Equal(left, right, 3);
        Assert.Equal(3, left, 3);
        Assert.Equal((0f, 9f), (a.Transform.Position.X, c.Transform.Position.X));
    }

    [Fact]
    public void TheWhiteDot_RestsWhatIsDraggedOnWhatIsUnderThePointer()
    {
        Box("Table", new(3, 0.5f, 0), new(2, 1, 2));
        var crate = Box("Crate", Vector3.UnitY * 0.5f, Vector3.One);
        _editor.Selection.Select(crate);
        var gizmo = new TransformGizmo();
        void Mouse(Vector2 at, bool down) => gizmo.Update(new FakeGui(), _editor, new ViewportInput { Hovered = true, MousePosition = at, LeftDown = down }, Screen, Eye, View, TransformTool.Move, TransformSpace.Global);
        Mouse(On(crate.Transform.Position), false);
        Assert.Equal(TransformGizmo.Handle.Surface, gizmo.Hovered);
        Mouse(On(crate.Transform.Position), true);
        Mouse(On(new(3.2f, 1, 0.3f)), true);
        Near(new(3.2f, 1.5f, 0.3f), crate.Transform.Position, 0.03f);
        Mouse(On(new(4, 0.5f, 0.2f)), true);                            // the table's side: against it, not in it
        Assert.Equal(4.5f, crate.Transform.Position.X, 2);
        Mouse(On(new(-3, 0, 2)), true);
        Mouse(On(new(-3, 0, 2)), false);
        Near(new(-3, 0.5f, 2), crate.Transform.Position, 0.03f);
        _editor.Undo.Undo();
        Near(new(0, 0.5f, 0), crate.Transform.Position);
    }

    [Fact]
    public void HoldingV_PutsOneCornerOnAnother()
    {
        var post = Box("Post", new(4, 1, 0), new(1, 2, 1));
        var crate = Box("Crate", new(0, 0.5f, 0), Vector3.One);
        _editor.Selection.Select(crate);
        var gizmo = new TransformGizmo();
        var gui = new FakeGui();
        gui.Held.Add("V");
        void Mouse(Vector2 at, bool down) => gizmo.Update(gui, _editor, new ViewportInput { Hovered = true, MousePosition = at, LeftDown = down }, Screen, Eye, View, TransformTool.Move, TransformSpace.Global);
        var (from, to) = (new Vector3(0.5f, 1, 0.5f), new Vector3(3.5f, 2, 0.5f));
        Mouse(On(from) + new Vector2(3, 2), false);
        Assert.Equal(TransformGizmo.Handle.Corner, gizmo.Hovered);
        Mouse(On(from), true);
        Mouse(On(to) + new Vector2(5, 4), true);
        Mouse(On(to) + new Vector2(5, 4), false);
        Near(new Vector3(0, 0.5f, 0) + to - from, crate.Transform.Position, 0.001f);
        Near(new(4, 1, 0), post.Transform.Position);
    }
}
