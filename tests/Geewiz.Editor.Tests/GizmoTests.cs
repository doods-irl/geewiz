using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

public class TransformMathTests
{
    static float SameRotation(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(30, 45, 60)]
    [InlineData(-80, 170, -120)]
    [InlineData(89, -10, 5)]
    [InlineData(90, 30, 0)]   // gimbal: roll folds into yaw, but the rotation is the same
    [InlineData(-90, 0, 45)]
    public void ToEulerDegrees_ReproducesTheRotation(float x, float y, float z)
    {
        var transform = new Transform { Rotation = new Vector3(x, y, z) };
        var original = transform.RotationQuaternion();
        transform.Rotation = Transform.ToEulerDegrees(original);
        Assert.Equal(1f, SameRotation(original, transform.RotationQuaternion()), 4);
    }

    [Fact]
    public void ToEulerDegrees_GivesTheSameAnglesBackWhenUnambiguous()
    {
        var transform = new Transform { Rotation = new Vector3(20, -35, 50) };
        Assert.Equal(new Vector3(20, -35, 50), Transform.ToEulerDegrees(transform.RotationQuaternion()));
    }

    [Fact]
    public void WorldSetters_WorkUnderARotatedScaledParent()
    {
        var scene = new Scene();
        var parent = scene.Create("Parent");
        parent.Transform.Position = new Vector3(3, 1, -2);
        parent.Transform.Rotation = new Vector3(10, 70, -20);
        parent.Transform.Scale = new Vector3(2, 2, 2);
        var child = scene.Create("Child", parent);

        child.Transform.SetWorldPosition(new Vector3(-1, 4, 5));
        var position = child.Transform.WorldPosition();
        Assert.Equal(-1, position.X, 3);
        Assert.Equal(4, position.Y, 3);
        Assert.Equal(5, position.Z, 3);

        var target = Quaternion.CreateFromYawPitchRoll(0.4f, -0.3f, 1.1f);
        child.Transform.SetWorldRotation(target);
        Assert.Equal(1f, SameRotation(target, child.Transform.WorldRotation()), 4);
    }
}

public class GizmoMathTests
{
    [Fact]
    public void ClosestOnLine_FindsTheAxisParameterUnderTheRay()
    {
        var ray = new Ray(new Vector3(3, 5, 0), -Vector3.UnitY); // straight down at x = 3
        Assert.Equal(3, GizmoMath.ClosestOnLine(ray, Vector3.Zero, Vector3.UnitX), 4);
        Assert.True(float.IsNaN(GizmoMath.ClosestOnLine(new Ray(Vector3.Zero, Vector3.UnitX), Vector3.UnitY, Vector3.UnitX)));
    }

    [Fact]
    public void IntersectPlane_AndSignedAngle()
    {
        Assert.True(GizmoMath.IntersectPlane(new Ray(new Vector3(1, 5, 2), -Vector3.UnitY), Vector3.Zero, Vector3.UnitY, out var hit));
        Assert.Equal(new Vector3(1, 0, 2), hit);
        Assert.False(GizmoMath.IntersectPlane(new Ray(new Vector3(1, 5, 2), Vector3.UnitY), Vector3.Zero, Vector3.UnitY, out _)); // behind

        Assert.Equal(MathF.PI / 2, GizmoMath.SignedAngle(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), 4);
        Assert.Equal(-MathF.PI / 2, GizmoMath.SignedAngle(Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ), 4);
    }

    [Fact]
    public void ScreenHelpers()
    {
        Assert.Equal(5, GizmoMath.DistanceToSegment(new Vector2(5, 5), new Vector2(0, 0), new Vector2(10, 0)));
        Assert.Equal(5, GizmoMath.DistanceToSegment(new Vector2(-3, 4), new Vector2(0, 0), new Vector2(10, 0)));
        Vector2[] square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];
        Assert.True(GizmoMath.InsideConvex(new Vector2(5, 5), square));
        Assert.False(GizmoMath.InsideConvex(new Vector2(15, 5), square));
        Assert.Equal(15f, GizmoMath.Snap(14.2f, 15));

        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY);
        var vp = view * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100);
        Assert.True(GizmoMath.TryProject(Vector3.Zero, vp, new Vector2(200, 100), out var centre));
        Assert.Equal(new Vector2(100, 50), centre);
        Assert.False(GizmoMath.TryProject(new Vector3(0, 0, 10), vp, new Vector2(200, 100), out _)); // behind the camera
    }
}

/// <summary>Drives the real gizmo frame by frame with synthetic mouse input, like a user dragging a handle.</summary>
public class GizmoDragTests
{
    static readonly Vector2 Viewport = new(800, 600);

    sealed class Rig
    {
        public readonly EditorContext Editor = new();
        public readonly TransformGizmo Gizmo = new();
        public readonly OrbitCamera Camera = OrbitCamera.Default;
        public Matrix4x4 ViewProjection => Camera.ViewProjection(Viewport.X / Viewport.Y);

        public Entity Add(string name, Vector3 position)
        {
            var entity = Editor.Scenes.CreateEntity(name, setup: e =>
            {
                e.Transform.Position = position;
                e.Add<MeshRenderer>();
            });
            Editor.Undo.Clear(); // only the gizmo's undo entries matter here
            return entity;
        }

        public Vector2 Screen(Vector3 world)
        {
            Assert.True(GizmoMath.TryProject(world, ViewProjection, Viewport, out var p));
            return p;
        }

        public float HandleLength(Vector3 pivot) => TransformGizmo.HandleWorldLength(pivot, Camera.Position, ViewProjection, Viewport);

        /// <summary>One frame: mouse at <paramref name="at"/>, left button held or not.</summary>
        public bool Frame(Vector2 at, bool down, TransformTool tool, Vector2 previous = default, KeyModifiers modifiers = KeyModifiers.None) =>
            Gizmo.Update(new FakeGui(), Editor,
                new ViewportInput(true, down, at, previous == default ? default : at - previous, down, false, false, 0, modifiers, false),
                Viewport, Camera.Position, ViewProjection, tool, TransformSpace.Global);

        /// <summary>Hover, press, drag in steps, release.</summary>
        public void Drag(Vector2 from, Vector2 to, TransformTool tool, KeyModifiers modifiers = KeyModifiers.None)
        {
            Assert.True(Frame(from, false, tool), "the handle should be under the mouse");
            Frame(from, true, tool, modifiers: modifiers);
            var previous = from;
            for (var i = 1; i <= 10; i++)
            {
                var at = Vector2.Lerp(from, to, i / 10f);
                Frame(at, true, tool, previous, modifiers);
                previous = at;
            }
            Frame(to, false, tool);
        }
    }

    [Fact]
    public void DraggingTheXArrow_MovesAlongXOnly_AsOneUndoStep()
    {
        var rig = new Rig();
        var cube = rig.Add("Cube", Vector3.Zero);
        var length = rig.HandleLength(Vector3.Zero);
        var start = rig.Screen(Vector3.UnitX * length * 0.6f);
        var end = rig.Screen(Vector3.UnitX * (length * 0.6f + 2));

        rig.Drag(start, end, TransformTool.Move);

        Assert.Equal(2, cube.Transform.Position.X, 1);
        Assert.Equal(0, cube.Transform.Position.Y, 4);
        Assert.Equal(0, cube.Transform.Position.Z, 4);
        Assert.Equal("Move Cube", Assert.Single(rig.Editor.Undo.UndoEntries).Name);

        rig.Editor.Undo.Undo();
        Assert.Equal(Vector3.Zero, cube.Transform.Position);
    }

    [Fact]
    public void Snapping_MovesInWholeUnits()
    {
        var rig = new Rig();
        var cube = rig.Add("Cube", Vector3.Zero);
        var length = rig.HandleLength(Vector3.Zero);
        rig.Drag(rig.Screen(Vector3.UnitX * length * 0.6f), rig.Screen(Vector3.UnitX * (length * 0.6f + 1.3f)), TransformTool.Move, KeyModifiers.Primary);
        Assert.Equal(1f, cube.Transform.Position.X);
    }

    [Fact]
    public void DraggingTheYRing_RotatesAroundY()
    {
        var rig = new Rig();
        var cube = rig.Add("Cube", Vector3.Zero);
        var r = rig.HandleLength(Vector3.Zero);
        var (u, v) = GizmoMath.Perpendiculars(Vector3.UnitY);

        // From 45° round the ring (a point only the Y ring passes through) to 135°, snapping to 15°.
        rig.Drag(rig.Screen(RingPoint(u, v, r, 45)), rig.Screen(RingPoint(u, v, r, 135)), TransformTool.Rotate, KeyModifiers.Primary);

        Assert.Equal(90, MathF.Abs(cube.Transform.Rotation.Y), 1);
        Assert.Equal(0, cube.Transform.Rotation.X, 2);
        Assert.Equal(0, cube.Transform.Rotation.Z, 2);
        Assert.Equal("Rotate Cube", Assert.Single(rig.Editor.Undo.UndoEntries).Name);
    }

    [Fact]
    public void RotatingSeveralObjects_TurnsThemAroundTheirCentre()
    {
        var rig = new Rig();
        var a = rig.Add("A", new Vector3(-1, 0, 0));
        var b = rig.Add("B", new Vector3(1, 0, 0));
        rig.Editor.Selection.Select([a, b]);
        var r = rig.HandleLength(Vector3.Zero);
        var (u, v) = GizmoMath.Perpendiculars(Vector3.UnitY);

        rig.Drag(rig.Screen(RingPoint(u, v, r, 45)), rig.Screen(RingPoint(u, v, r, 224)), TransformTool.Rotate, KeyModifiers.Primary); // ~half a turn, snapped to 180°

        Assert.Equal(1, a.Transform.Position.X, 2);
        Assert.Equal(-1, b.Transform.Position.X, 2);
        Assert.Equal("Rotate 2 Objects", Assert.Single(rig.Editor.Undo.UndoEntries).Name);
    }

    static Vector3 RingPoint(Vector3 u, Vector3 v, float radius, float degrees)
    {
        var angle = float.DegreesToRadians(degrees);
        return (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius;
    }

    [Fact]
    public void DraggingTheCentreBox_ScalesUniformly()
    {
        var rig = new Rig();
        var cube = rig.Add("Cube", Vector3.Zero);
        var centre = rig.Screen(Vector3.Zero);
        rig.Drag(centre, centre + new Vector2(TransformGizmo.HandleLength, 0), TransformTool.Scale, KeyModifiers.Primary);

        Assert.Equal(new Vector3(2), cube.Transform.Scale);
    }

    [Fact]
    public void ClickingAHandleWithoutMoving_RecordsNothing_AndAwayFromHandlesTheGizmoStaysOutOfTheWay()
    {
        var rig = new Rig();
        rig.Add("Cube", Vector3.Zero);
        var length = rig.HandleLength(Vector3.Zero);
        var onHandle = rig.Screen(Vector3.UnitX * length * 0.6f);
        rig.Drag(onHandle, onHandle, TransformTool.Move);
        Assert.Empty(rig.Editor.Undo.UndoEntries);

        Assert.False(rig.Frame(new Vector2(5, 5), false, TransformTool.Move)); // empty corner: orbit and picking work as usual
    }

    [Fact]
    public void SceneView_DrawsTheGizmoForTheSelection()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var view = editor.Panels.Open("geewiz.scene");

        var empty = new FakeGui();
        view.OnGui(empty);
        editor.Scenes.CreateEntity("Cube", setup: e => e.Add<MeshRenderer>());
        var selected = new FakeGui();
        view.OnGui(selected);

        Assert.True(selected.OverlayShapes >= empty.OverlayShapes + 6); // three arrows and three plane handles (on top of the icons)
    }

    [Fact]
    public void Icons_ShowCamerasAndLights_AndClickingOneSelectsIt()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var view = editor.Panels.Open("geewiz.scene");
        var scene = editor.Scenes.Active;
        var lamp = editor.Scenes.CreateEntity("Lamp", setup: e => e.Add(new Light { Kind = LightType.Point }));
        lamp.Transform.Position = OrbitCamera.Default.Target;
        var cube = editor.Scenes.CreateEntity("Cube", setup: e => e.Add<MeshRenderer>()); // right behind the lamp
        cube.Transform.Position = OrbitCamera.Default.Target;

        var size = new Vector2(400, 300);
        var icons = SceneIcons.Place(scene, OrbitCamera.Default.ViewProjection(size.X / size.Y), size);
        var lampIcon = Assert.Single(icons, i => i.Entity == lamp);
        Assert.Equal(SceneIcons.Kind.Point, lampIcon.Kind);
        Assert.Equal(size / 2, lampIcon.Screen, new Vector2Comparer(0.5f)); // the orbit camera looks at it
        Assert.Contains(icons, i => i.Kind == SceneIcons.Kind.Camera);
        Assert.DoesNotContain(icons, i => i.Entity == cube); // meshes are clicked directly
        Assert.Null(SceneIcons.Pick(icons, size / 2 + new Vector2(40, 0)));

        // A click on the icon picks the lamp, not the cube behind it.
        editor.Selection.Clear();
        view.OnGui(new FakeGui { ViewportInput = new ViewportInput(true, true, size / 2, default, true, false, false, 0, KeyModifiers.None, false) });
        view.OnGui(new FakeGui { ViewportInput = new ViewportInput(true, false, size / 2, default, false, false, false, 0, KeyModifiers.None, false) });
        Assert.Equal([lamp], editor.Selection.Objects);
    }

    sealed class Vector2Comparer(float tolerance) : IEqualityComparer<Vector2>
    {
        public bool Equals(Vector2 a, Vector2 b) => Vector2.Distance(a, b) <= tolerance;
        public int GetHashCode(Vector2 v) => 0;
    }
}

public class TransformSpaceTests
{
    [Fact]
    public void GlobalView_ShowsAndSetsWorldValues_UnderAMovedScaledParent()
    {
        var scene = new Scene();
        var parent = scene.Create("Parent");
        parent.Transform.Position = new Vector3(10, 0, 0);
        parent.Transform.Scale = new Vector3(2);
        var child = scene.Create("Child", parent);
        child.Transform.Position = new Vector3(1, 0, 0);

        var world = WorldTransformView.Of(child.Transform);
        Assert.Same(world, WorldTransformView.Of(child.Transform));
        Assert.Equal(new Vector3(12, 0, 0), world.Position);
        Assert.Equal(new Vector3(2), world.Scale);

        world.Position = new Vector3(0, 4, 0);
        Assert.Equal(new Vector3(-5, 2, 0), child.Transform.Position); // local = (world - parent) / parent scale
        world.Scale = new Vector3(1);
        Assert.Equal(new Vector3(0.5f), child.Transform.Scale);
    }

    [Fact]
    public void Inspector_TransformTabsSwitchBetweenLocalAndGlobal()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var parent = editor.Scenes.CreateEntity("Parent", setup: e => e.Transform.Position = new Vector3(5, 0, 0));
        editor.Scenes.CreateEntity("Child", parent);
        var inspector = editor.Panels.Open("geewiz.inspector");

        var local = new FakeGui();
        inspector.OnGui(local);
        Assert.Contains("Local", local.TabLabels);
        Assert.Contains("Global", local.TabLabels);

        inspector.OnGui(new FakeGui { SelectTab = 1 }); // click Global
        Assert.Equal(TransformSpaceView.Global, (TransformSpaceView)typeof(InspectorPanel)
            .GetField("_transformSpace", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(inspector)!);
    }
}

/// <summary>What a selected camera sees, in the corner of the Scene view.</summary>
public class CameraPreviewTests
{
    static (EditorContext Editor, EditorPanel View) Open()
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        return (editor, editor.Panels.Open("geewiz.scene"));
    }

    [Fact]
    public void ASelectedCamera_ShowsItsPicture_OtherSelectionsDoNot()
    {
        var (editor, view) = Open();
        var camera = editor.Scenes.CreateEntity("Cam", setup: e => e.Add<Camera>());
        var cube = editor.Scenes.CreateEntity("Cube", setup: e => e.Add<MeshRenderer>());

        editor.Selection.Select(camera);
        var withCamera = new FakeGui();
        view.OnGui(withCamera);
        Assert.Equal(1, withCamera.OverlayImages);

        editor.Selection.Select(cube);
        var withCube = new FakeGui();
        view.OnGui(withCube);
        Assert.Equal(0, withCube.OverlayImages);

        editor.Selection.Clear();
        var none = new FakeGui();
        view.OnGui(none);
        Assert.Equal(0, none.OverlayImages);
    }

    [Fact]
    public void ASwitchedOffCamera_ShowsNothing_AndThePreviewCanBeTurnedOff()
    {
        var (editor, view) = Open();
        var camera = editor.Scenes.CreateEntity("Cam", setup: e => e.Add<Camera>());
        editor.Selection.Select(camera);
        camera.Get<Camera>()!.Enabled = false;
        var off = new FakeGui();
        view.OnGui(off);
        Assert.Equal(0, off.OverlayImages);

        camera.Get<Camera>()!.Enabled = true;
        var hidden = new FakeGui { ShownPopups = { "sceneShow" } };   // the switch is in the View menu
        view.OnGui(hidden); // the toggle's FakeGui never changes values, so just prove it's offered
        Assert.Contains(hidden.Drawn, d => d.EndsWith("Camera preview"));
    }
}
