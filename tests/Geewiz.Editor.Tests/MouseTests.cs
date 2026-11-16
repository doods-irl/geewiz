using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class MouseRecorder : Script
{
    public readonly List<string> Events = [];
    void OnMouseEnter() => Events.Add("enter");
    void OnMouseExit() => Events.Add("exit");
    void OnMouseDown() => Events.Add("down");
    void OnMouseDrag() => Events.Add("drag");
    void OnMouseUp() => Events.Add("up");
    void OnMouseUpAsButton() => Events.Add("button");
    void OnMouseClick() => Events.Add("click");
    void OnMouseOver() => Overs++;
    public int Overs;
}

/// <summary>Screen and camera conversions (no physics).</summary>
public class ScreenTests
{
    static Camera CameraAt(Vector3 position, float fov = 60)
    {
        var entity = new Entity { Name = "Camera" };
        entity.Transform.Position = position;
        var camera = new Camera { FieldOfView = fov };
        entity.Add(camera);
        new Scene().Attach(entity, null);
        return camera;
    }

    [Fact]
    public void ScreenPointToRay_ThroughTheMiddle_LooksForward_AndTheEdgesSpanTheFieldOfView()
    {
        Screen.SetGameView(Vector2.Zero, new Vector2(800, 600), new Vector2(800, 600));
        var camera = CameraAt(new Vector3(0, 1, 5));

        var middle = camera.ScreenPointToRay(new Vector2(400, 300));
        Assert.Equal(0, Vector3.Distance(middle.Direction, -Vector3.UnitZ), 3);
        Assert.Equal(5, middle.Origin.Z, 0); // starts at the near plane, by the camera

        var top = camera.ScreenPointToRay(new Vector2(400, 0)); // pixels go down the screen
        Assert.Equal(30, float.RadiansToDegrees(MathF.Atan2(top.Direction.Y, -top.Direction.Z)), 1);
    }

    [Fact]
    public void WorldToScreenPoint_UndoesScreenToWorldPoint()
    {
        Screen.SetGameView(Vector2.Zero, new Vector2(400, 300), new Vector2(1280, 720));
        var camera = CameraAt(new Vector3(2, 3, 10));
        camera.Entity!.Transform.Rotation = new Vector3(-15, 20, 0);

        var world = camera.ScreenToWorldPoint(new Vector2(300, 500), 7);
        var screen = camera.WorldToScreenPoint(world);
        Assert.Equal(300, screen.X, 1);
        Assert.Equal(500, screen.Y, 1);
        Assert.True(screen.Z > 6 && screen.Z < 7.5f, screen.ToString()); // in front, about that far
        Assert.True(camera.WorldToScreenPoint(camera.Entity.Transform.Position - camera.Entity.Transform.Forward() * 3).Z < 0); // behind
    }

    [Fact]
    public void WindowPositions_BecomeGamePixels_FromTheGameViewsCorner()
    {
        // The game is drawn 400 × 225 at (100, 50) in the editor window, with 1600 × 900 pixels.
        Screen.SetGameView(new Vector2(100, 50), new Vector2(400, 225), new Vector2(1600, 900));
        Assert.Equal((new Vector2(800, 450), true), Screen.FromWindow(new Vector2(300, 162.5f)));
        Assert.False(Screen.FromWindow(new Vector2(90, 60)).Inside);
        Assert.Equal(new Vector2(40, 0), Screen.FromWindowDelta(new Vector2(10, 0)));
    }

    [Fact]
    public void MouseButtons_PressAndRelease_ForOneFrameEach()
    {
        Input.Reset();
        Input.Update([], Vector2.Zero, left: false, right: false, middle: false);
        Input.Update([], Vector2.Zero, left: false, right: true, middle: false);
        Assert.True(Input.MousePressed(1));
        Assert.True(Input.MouseDown(1));
        Input.Update([], Vector2.Zero, left: false, right: true, middle: false);
        Assert.False(Input.MousePressed(1));
        Input.Update([], Vector2.Zero, left: false, right: false, middle: false);
        Assert.True(Input.MouseReleased(1));
        Assert.False(Input.MouseReleased(0));
        Input.Reset();
    }
}

/// <summary>Mouse raycasts and OnMouse events: in the physics class, as they use the shared physics world.</summary>
public partial class PhysicsTests
{
    static Scene MouseScene(out MouseRecorder recorder, out Entity box)
    {
        Screen.SetGameView(Vector2.Zero, new Vector2(800, 600), new Vector2(800, 600));
        var scene = NewScene();
        Add(scene, "Camera", new Vector3(0, 0, 10), new Camera());
        recorder = new MouseRecorder();
        box = Add(scene, "Box", Vector3.Zero, Collider.Box(), recorder);
        return scene;
    }

    static void Mouse(ScriptRunner runner, Vector2 at, bool left = false, bool over = true)
    {
        var frame = new InputFrame { MousePosition = at, MouseOverGame = over };
        if (left) frame.Values[InputControls.MouseLeft] = 1;
        Input.Update(frame);
        runner.Tick(1 / 60f);
    }

    [Fact]
    public void MouseRaycast_FindsTheColliderUnderTheMouse()
    {
        var scene = MouseScene(out _, out var box);
        using var runner = new ScriptRunner(scene);
        Mouse(runner, new Vector2(400, 300));

        Assert.True(Physics.MouseRaycast(out var hit));
        Assert.Same(box, hit.Entity);
        Assert.Equal(0.5f, hit.Point.Z, 2); // the box's front face
        Assert.True(Physics.Raycast(Camera.Main!.ScreenPointToRay(new Vector2(400, 300)), out _));

        Mouse(runner, new Vector2(10, 10));
        Assert.False(Physics.MouseRaycast(out _));
        Mouse(runner, new Vector2(400, 300), over: false); // elsewhere in the editor
        Assert.False(Physics.MouseRaycast(out _));
        Input.Reset();
    }

    [Fact]
    public void OnMouseEvents_FollowTheMouse_LikeUnity()
    {
        var scene = MouseScene(out var recorder, out _);
        using var runner = new ScriptRunner(scene);
        var middle = new Vector2(400, 300);

        Mouse(runner, new Vector2(10, 10));
        Mouse(runner, middle);                  // enter
        Mouse(runner, middle, left: true);      // down
        Mouse(runner, middle, left: true);      // drag
        Mouse(runner, new Vector2(10, 10), left: true); // still dragging, off the box: exit, drag
        Mouse(runner, new Vector2(10, 10));     // up, but not over the box: no click
        Mouse(runner, middle);                  // enter
        Mouse(runner, middle, left: true);      // down
        Mouse(runner, middle);                  // up over it: a click

        Assert.Equal(["enter", "down", "drag", "exit", "drag", "up", "enter", "down", "up", "button", "click"], recorder.Events);
        Assert.Equal(6, recorder.Overs); // every frame over the box
        Input.Reset();
    }

    [Fact]
    public void OnMouseEvents_AreBlocked_ByGameUI()
    {
        var scene = MouseScene(out var recorder, out _);
        var canvas = Add(scene, "Canvas", Vector3.Zero, new Canvas());
        var button = new Entity { Name = "Button" };
        button.Add(new UIButton { Anchor = UIAnchor.Center, Size = new Vector2(300, 300) });
        scene.Attach(button, canvas);
        using var runner = new ScriptRunner(scene);

        UISystem.HandlePointer(scene, Screen.Size, new Vector2(400, 300), down: false);
        Mouse(runner, new Vector2(400, 300));
        Assert.Empty(recorder.Events);
        Input.Reset();
    }
}
