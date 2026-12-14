using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Components that now use the code libraries.</summary>
public class ComponentUpgradeTests
{
    static Terrain NewTerrain() => new() { Resolution = 65, Size = new Vector3(64, 20, 64) };

    static float[] Heights(Terrain t) => [.. Enumerable.Range(0, 65 * 65).Select(i => t.HeightAtGrid(i % 65, i / 65))];

    [Fact]
    public void Terrain_Generate_GivesEachSeedItsOwnWorld_AndTheSameSeedTheSameOne()
    {
        var a = NewTerrain(); a.Generate(1);
        var again = NewTerrain(); again.Generate(1);
        var b = NewTerrain(); b.Generate(2);
        Assert.Equal(Heights(a), Heights(again));
        Assert.NotEqual(Heights(a), Heights(b));
        var shifted = b.HeightAtGrid(10, 10) == a.HeightAtGrid(11, 10) && b.HeightAtGrid(20, 20) == a.HeightAtGrid(21, 20);
        Assert.False(shifted, "a new seed must not be the old world slid sideways");
        Assert.True(Heights(a).Max() - Heights(a).Min() > 2f); // it makes hills
    }

    [Fact]
    public void Terrain_Erode_IsRepeatable_AndSoftensTheSlopes()
    {
        var t = NewTerrain(); t.Generate(5, scale: 4, octaves: 6, amplitude: .8f);
        var before = Heights(t);
        float Steepest(float[] h) { float s = 0; for (var i = 0; i < 65 * 65 - 1; i++) if ((i + 1) % 65 != 0) s = MathF.Max(s, MathF.Abs(h[i + 1] - h[i])); return s; }
        var a = NewTerrain(); a.Generate(5, scale: 4, octaves: 6, amplitude: .8f); a.Erode(30000, seed: 2, thermalPasses: 8, talus: .5f);
        var b = NewTerrain(); b.Generate(5, scale: 4, octaves: 6, amplitude: .8f); b.Erode(30000, seed: 2, thermalPasses: 8, talus: .5f);
        Assert.Equal(Heights(a), Heights(b));
        Assert.NotEqual(before, Heights(a));
        Assert.True(Steepest(Heights(a)) < Steepest(before), "erosion should relax the steepest slope");
        Assert.All(Heights(a), h => Assert.InRange(h, 0f, 20.01f));
    }

    [Fact]
    public void Camera_Shake_ShudderThenSettlesToTheSteadyView()
    {
        var scene = new Scene(); // (Time is shared by every test, so this only advances it, never resets it)
        var entity = new Entity { Name = "Camera" };
        entity.Transform.Position = new Vector3(0, 2, 5);
        var camera = new Camera();
        entity.Add(camera);
        scene.Attach(entity, null);
        var steady = camera.View();

        camera.AddShake(.8f);
        var worst = 0f;
        for (var i = 0; i < 12; i++)
        {
            Time.Advance(1 / 60f);
            worst = MathF.Max(worst, MathF.Abs((camera.View() - steady).M41) + MathF.Abs((camera.View() - steady).M42) + MathF.Abs((camera.View() - steady).M12));
        }
        Assert.True(worst > .01f, "the view moved");
        for (var i = 0; i < 120; i++) { Time.Advance(1 / 60f); camera.View(); }
        Assert.Equal(steady, camera.View());                        // settled exactly: nothing left of the shake
        var (eyeView, eye) = camera.EyeView();
        Assert.Equal(new Vector3(0, 2, 5), eye);
        Assert.NotEqual(default, eyeView);
    }

    static Scene Platform()
    {
        var scene = new Scene { Name = "Ledge" };
        var floor = new Entity { Name = "Floor" };
        floor.Transform.Position = new Vector3(0, -.5f, 0);
        floor.Transform.Scale = new Vector3(6, 1, 10);   // a ledge: x from -3 to 3
        floor.Add(Collider.Box());
        scene.Attach(floor, null);
        return scene;
    }

    [Fact]
    public void CharacterController_CoyoteTime_AllowsALateJump_ButOnlyOnceAndOnlyBriefly()
    {
        var scene = Platform();
        var entity = new Entity { Name = "Player" };
        entity.Transform.Position = new Vector3(0, .95f, 0);
        var controller = new CharacterController();
        entity.Add(controller);
        scene.Attach(entity, null);
        using var runner = new ScriptRunner(scene);

        void Step(Vector3 velocity, float seconds) { for (var t = 0f; t < seconds - 1e-5f; t += 1f / 60) { runner.Tick(1f / 60); controller.SimpleMove(velocity); } }
        Step(Vector3.Zero, 1);
        Assert.True(controller.IsGrounded);

        // Walk off the edge; just after leaving the ground a jump still works...
        var framesUntilAirborne = 0;
        while (controller.IsGrounded && framesUntilAirborne++ < 600) Step(new Vector3(3, 0, 0), 1f / 60);
        Assert.False(controller.IsGrounded);
        Step(new Vector3(3, 0, 0), .04f);
        Assert.True(controller.Jump(5), "a jump a few frames after the edge is still allowed");
        Assert.False(controller.Jump(5), "but only one");

        // ...and a jump half a second after leaving it is not.
        var late = new Entity { Name = "Late" };
        late.Transform.Position = new Vector3(0, .95f, 0);
        var lateController = new CharacterController();
        late.Add(lateController);
        scene.Attach(late, null);
        for (var i = 0; i < 60; i++) { runner.Tick(1f / 60); lateController.SimpleMove(Vector3.Zero); }
        var guard = 0;
        while (lateController.IsGrounded && guard++ < 600) { runner.Tick(1f / 60); lateController.SimpleMove(new Vector3(3, 0, 0)); }
        for (var i = 0; i < 30; i++) { runner.Tick(1f / 60); lateController.SimpleMove(new Vector3(3, 0, 0)); }
        Assert.False(lateController.Jump(5));

        lateController.CoyoteTime = 0;
        Assert.False(lateController.Jump(5));
    }

    [Fact]
    public void GridGenerator_Hash_StaysStableAndEvenlySpread()
    {
        var cell = new GridCell(3, -4);
        Assert.Equal(GridGenerator.Hash(7, cell, 0), GridGenerator.Hash(7, cell, 0));
        Assert.NotEqual(GridGenerator.Hash(7, cell, 0), GridGenerator.Hash(7, cell, 1));
        var values = Enumerable.Range(0, 4000).Select(i => GridGenerator.Hash(1, new GridCell(i % 63, i / 63), 2)).ToArray();
        Assert.InRange(values.Average(), .46, .54);
        Assert.InRange(values.Count(v => v < .25) / 4000.0, .22, .28);
    }
}
