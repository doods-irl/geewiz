using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>A character made as GameObject > 3D Object > Character makes it, walking into physics objects.</summary>
public class CharacterPushTests
{
    static (Scene Scene, CharacterController Controller) World()
    {
        var editor = new EditorContext();
        var character = SceneCommands.CreateCharacter(editor);
        character.Transform.Position = new Vector3(0, 0.95f, 0);
        var scene = editor.Scenes.Active;
        Put(scene, "Floor", new Vector3(0, -0.5f, 0), new Vector3(100, 1, 100));
        return (scene, character.Get<CharacterController>()!);
    }

    static Entity Put(Scene scene, string name, Vector3 at, Vector3 size, float? mass = null, bool kinematic = false)
    {
        var entity = new Entity { Name = name };
        (entity.Transform.Position, entity.Transform.Scale) = (at, size);
        entity.Add(Collider.Box());
        if (mass is { } kilograms) entity.Add(new Rigidbody { Mass = kilograms, IsKinematic = kinematic });
        scene.Attach(entity, null);
        return entity;
    }

    static Entity Crate(Scene scene, float x, float y = 0.4f, float mass = 10, bool kinematic = false) =>
        Put(scene, "Crate", new Vector3(x, y, 0), new Vector3(0.8f), mass, kinematic);

    static void Walk(ScriptRunner runner, CharacterController controller, Vector3 velocity, float seconds, Action? each = null, int fps = 60)
    {
        for (var i = 0; i < seconds * fps; i++)
        {
            runner.Tick(1f / fps);
            controller.SimpleMove(velocity);
            each?.Invoke();
        }
    }

    [Theory]
    [InlineData(true)]      // with the capsule Collider and Rigidbody the menu gives it
    [InlineData(false)]     // only the controller
    public void TriggersNoticeACharacter_OnceIn_AndOnceOut(bool withCollider)
    {
        var (scene, controller) = World();
        var player = controller.Entity!;
        if (!withCollider) foreach (var part in player.Components.Where(c => c is Collider or Rigidbody).ToList()) player.Remove(part);
        var zone = Put(scene, "Zone", new(4, 1, 0), new(2));
        zone.Get<Collider>()!.IsTrigger = true;
        var log = new List<string>();
        zone.Add(new Notices { Log = log });
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, new(4, 0, 0), .5f);
        Assert.Empty(log);
        Walk(runner, controller, new(4, 0, 0), .5f);
        Assert.Equal([$"in {player.Name}"], log);
        Walk(runner, controller, Vector3.Zero, .5f);        // standing in it
        Assert.Single(log);
        Walk(runner, controller, new(4, 0, 0), 1);
        Assert.Equal([$"in {player.Name}", $"out {player.Name}"], log);
    }

    sealed class Notices : Script
    {
        public List<string> Log = [];
        void OnTriggerEnter(Entity other) => Log.Add($"in {other.Name}");
        void OnTriggerExit(Entity other) => Log.Add($"out {other.Name}");
    }

    static Vector3 At(Entity entity) => entity.Transform.WorldPosition();

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void WalkingIntoACrate_PushesItAlongTheGround_NoFasterThanTheWalk(int fps)
    {
        var (scene, controller) = World();
        var crate = Crate(scene, 2);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f, fps: fps);
        float highest = 0, fastest = 0;
        Walk(runner, controller, new Vector3(3, 0, 0), 3, () =>
        {
            highest = MathF.Max(highest, At(crate).Y);
            fastest = MathF.Max(fastest, crate.Get<Rigidbody>()!.Velocity.Length());
        }, fps);
        Assert.True(At(crate).X > 6, $"the crate is at {At(crate)}, the character at {At(controller.Entity!)}");
        Assert.InRange(highest, 0.35f, 0.45f);
        Assert.InRange(fastest, 1, 3.3f);
        Assert.True(At(controller.Entity!).X < At(crate).X - 0.7f); // behind it, not in it
        Assert.InRange(controller.Feet.Y, 0, 0.06f);
    }

    [Fact]
    public void WalkingIntoAStackOfThree_GetsThroughIt_WithoutThrowingAnyUp()
    {
        var (scene, controller) = World();
        var crates = Enumerable.Range(0, 3).Select(i => Crate(scene, 2, 0.4f + i * 0.8f)).ToList();
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        var highest = 0f;
        Walk(runner, controller, new Vector3(3, 0, 0), 4, () => highest = MathF.Max(highest, crates.Max(c => At(c).Y)));
        Assert.True(At(controller.Entity!).X > 4, $"the character is at {At(controller.Entity!)}, crates at {string.Join(", ", crates.Select(At))}");
        Assert.All(crates, c => Assert.True(At(c).X > 2.5f, $"{At(c)}"));
        Assert.True(highest < 2.25f, $"up to {highest}"); // the top one started at 2
    }

    [Fact]
    public void HeavierThings_MoveSlower_AndTooHeavyOnesStay()
    {
        float Pushed(float mass, float? strength = null)
        {
            var (scene, controller) = World();
            if (strength is { } s) controller.PushStrength = s;
            var crate = Crate(scene, 2, mass: mass);
            using var runner = new ScriptRunner(scene);
            Walk(runner, controller, Vector3.Zero, 0.5f);
            Walk(runner, controller, new Vector3(3, 0, 0), 2);
            return At(crate).X - 2;
        }
        var (light, heavy, tooHeavy) = (Pushed(10), Pushed(70), Pushed(500));
        Assert.True(light > heavy + 0.3f && heavy > 0.3f, $"{light}, {heavy}");
        Assert.InRange(tooHeavy, -0.01f, 0.05f);
        Assert.True(Pushed(500, 5000) > 0.5f);
        Assert.InRange(Pushed(10, 0), -0.01f, 0.05f); // 0 is off
    }

    [Fact]
    public void AVeryLightThing_IsNotLaunched_EvenByABigMove()
    {
        var (scene, controller) = World();
        var box = Crate(scene, 1.5f, mass: 0.05f);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        controller.Move(new Vector3(20, 0, 0)); // 1200 m/s, if it were a speed
        var velocity = box.Get<Rigidbody>()!.Velocity;
        Assert.InRange(velocity.X, 1, CharacterController.FastestPush + 0.01f);
        Assert.InRange(velocity.Y, -0.5f, 0.01f);
    }

    [Fact]
    public void KinematicThings_AndWhatItStandsOn_AreNotPushed()
    {
        var (scene, controller) = World();
        var held = Crate(scene, 2, kinematic: true);
        var plank = Put(scene, "Plank", new Vector3(-10, 0.25f, 0), new Vector3(6, 0.5f, 3), 5);
        using var runner = new ScriptRunner(scene);
        Walk(runner, controller, Vector3.Zero, 0.5f);
        Walk(runner, controller, new Vector3(3, 0, 0), 1.5f);
        Assert.Equal("Crate", controller.WallEntity?.Name);
        Assert.Equal(2, At(held).X, 3);

        controller.Entity!.Transform.SetWorldPosition(new Vector3(-12, 1.45f, 0));
        Walk(runner, controller, Vector3.Zero, 0.5f);
        Assert.Equal("Plank", controller.GroundEntity?.Name);
        Walk(runner, controller, new Vector3(3, 0, 0), 1);
        Assert.Equal("Plank", controller.GroundEntity?.Name);
        Assert.InRange(At(plank).X, -10.05f, -9.95f);
    }
}
