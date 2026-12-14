using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

/// <summary>The active ragdoll: its parts and joints made from a humanoid, standing under its own muscles, being shoved, stumbling, falling, lying and getting up.</summary>
[Collection("Ik")] // IKRig.Probe is shared, and the physics world is the process's
public class RagdollTests(ITestOutputHelper output)
{
    public sealed class StateListener : Script
    {
        public readonly List<RagdollState> Heard = [];
        void OnRagdollState(RagdollState state) => Heard.Add(state);
    }

    sealed class Stage : IDisposable
    {
        public Scene Scene = new() { Name = "Ragdoll" };
        public Entity Person = new() { Name = "Person" };
        public Animator Animator = new();
        public Ragdoll Ragdoll = new();
        public IKRig? Rig;
        public PhysicsWorld World;
        public float WalkSpeed;
        float _walked;

        public Stage(Action<Ragdoll>? setup = null, string? clip = null, Vector3? at = null, bool ik = false)
        {
            IKRig.Probe = null;
            var floor = new Entity { Name = "Floor" };
            floor.Transform.Position = new Vector3(0, -0.5f, 0);
            floor.Add(new Collider { Shape = ColliderShape.Box, Size = new Vector3(60, 1, 60) });
            Scene.Attach(floor, null);
            Person.Transform.Position = at ?? Vector3.Zero;
            Person.Add(new MeshRenderer { Model = HumanoidModel.Path });
            Animator.Clip = clip;
            Animator.PlayOnAwake = clip is not null;
            Person.Add(Animator);
            if (ik) Person.Add(Rig = new IKRig());
            setup?.Invoke(Ragdoll);
            Person.Add(Ragdoll);
            Scene.Attach(Person, null);
            World = new PhysicsWorld(Scene);
            Physics.World = World;
        }

        public void Run(float seconds)
        {
            var dt = 1f / 60f;
            for (var t = 0f; t < seconds - 1e-4f; t += dt)
            {
                if (WalkSpeed != 0 && Ragdoll.State == RagdollState.Standing) { _walked = MathF.Min(1, _walked + dt); Person.Transform.Position += new Vector3(0, 0, -WalkSpeed * _walked * dt); }
                Animator.UpdateAll(Scene, dt);
                World.Step(dt);
            }
        }

        public Vector3 Pelvis => Part("Pelvis");

        public float Tilt(string name)
        {
            var def = Ragdoll.Definition!;
            var i = def.Parts.FindIndex(p => p.Name == name);
            var piece = Ragdoll.Pieces.ElementAt(i);
            var up = Vector3.Transform(Vector3.Transform(def.Up, Quaternion.Inverse(def.Parts[i].BindRotation)), piece.Rotation);
            return float.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(up, Vector3.UnitY), -1f, 1f)));
        }

        public Vector3 Part(string name)
        {
            var def = Ragdoll.Definition!;
            var i = def.Parts.FindIndex(p => p.Name == name);
            return Ragdoll.Pieces.ElementAt(i).Position;
        }

        public void Dispose()
        {
            Physics.World = null;
            World.Dispose();
        }
    }

    // ---------------------------------------------------------------- the parts

    [Fact]
    public void AHumanoid_IsMadeIntoSeventeenParts_JoinedAsATree_WithSensibleSizesAndJoints()
    {
        var rig = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        var bones = HumanoidBones.Find(rig);
        Assert.True(RagdollDefinition.CanBuild(bones));
        var def = RagdollDefinition.Build(rig, bones);
        Assert.Equal(17, def.Parts.Count);
        Assert.Equal(-1, def.Parts[0].Parent);                                                      // the pelvis first, the root
        Assert.Equal("Pelvis", def.Parts[0].Name);
        for (var i = 1; i < def.Parts.Count; i++) Assert.InRange(def.Parts[i].Parent, 0, i - 1);     // parents before children
        Assert.Equal(1f, def.Parts.Sum(p => p.MassShare), 0.1f);
        Assert.InRange(def.Size, 0.5f, 2f);
        // The directions of the character: up, to its right, and forwards (it faces -Z).
        Assert.True(Vector3.Dot(def.Up, Vector3.UnitY) > 0.95f);
        Assert.True(Vector3.Dot(def.Forward, -Vector3.UnitZ) > 0.9f, $"{def.Forward}");
        // Knees fold back, elbows forward, and a hinge has an axis along the side.
        var knee = def.Parts.Single(p => p.Name == "Left Lower Leg");
        var elbow = def.Parts.Single(p => p.Name == "Left Lower Arm");
        Assert.Equal(RagdollJointKind.Hinge, knee.Joint);
        Assert.True(knee.LowerLimit < -1.5f && knee.UpperLimit < 0.2f);
        Assert.True(elbow.UpperLimit > 1.5f && elbow.LowerLimit > -0.2f);
        Assert.True(MathF.Abs(Vector3.Dot(knee.HingeAxis, def.Side)) > 0.99f);
        Assert.Equal(RagdollJointKind.Swing, def.Parts.Single(p => p.Name == "Left Upper Leg").Joint);
        Assert.All(def.Parts.Where(p => p.Shape == RagdollShape.Capsule), p => Assert.True(p.Radius > 0.01f && p.HalfCylinder > 0));
        // A rig missing the pelvis has nothing to hang the rest from.
        Assert.False(RagdollDefinition.CanBuild(new HumanoidBones()));
    }

    // ---------------------------------------------------------------- the body, under muscle

    [Fact]
    public void ItStandsOnItsOwnMuscles_AndTheSkinFollowsTheBody()
    {
        using var s = new Stage();
        s.Run(0.5f);
        Assert.True(s.Ragdoll.Active);
        var stand = s.Pelvis.Y;
        s.Run(2.5f);
        output.WriteLine($"pelvis {stand:0.000} -> {s.Pelvis.Y:0.000}, lean {s.Ragdoll.Lean:0.0}, displaced {s.Ragdoll.Displacement:0.000}, state {s.Ragdoll.State}");
        Assert.Equal(RagdollState.Standing, s.Ragdoll.State);
        Assert.InRange(s.Pelvis.Y, 0.8f, 1.05f);                                                    // the hips stay at hip height
        Assert.True(s.Ragdoll.Lean < 8, $"{s.Ragdoll.Lean}");
        // The skin shows the body: the animator's pose has the hips where the physics has them.
        var hips = s.Animator.Pose!.World()[s.Ragdoll.Definition!.Parts[0].Bone].Translation;
        Assert.True(Vector3.Distance(hips, s.Pelvis) < 0.05f, $"{hips} vs {s.Pelvis}");
    }

    [Fact]
    public void WithoutAPhysicsWorld_ItDoesNothing_AndLeavesTheAnimationAlone()
    {
        var scene = new Scene();
        var person = new Entity();
        person.Add(new MeshRenderer { Model = HumanoidModel.Path });
        var animator = new Animator { Clip = "Walk" };
        var ragdoll = new Ragdoll();
        person.Add(animator);
        person.Add(ragdoll);
        scene.Attach(person, null);
        Physics.World = null;
        for (var i = 0; i < 20; i++) Animator.UpdateAll(scene, 1 / 60f);
        Assert.False(ragdoll.Active);
        Assert.Equal(RagdollState.Standing, ragdoll.State);
    }

    [Fact]
    public void ABigHit_KnocksItDown_ItLiesStill_AndStaysDownUntilToldToStand()
    {
        using var s = new Stage(r => r.GetUp = false);
        s.Run(1);
        var states = new List<RagdollState> { s.Ragdoll.State };
        s.Ragdoll.Hit(s.Part("Chest"), new Vector3(0, 40, -420));                                  // 6 m/s on a 70 kg body
        for (var i = 0; i < 360; i++)
        {
            s.Run(1f / 60);
            if (s.Ragdoll.State != states[^1]) states.Add(s.Ragdoll.State);
        }
        output.WriteLine(string.Join(" > ", states) + $", pelvis {s.Pelvis}");
        Assert.Contains(RagdollState.Falling, states);
        Assert.Equal(RagdollState.Lying, s.Ragdoll.State);
        Assert.True(s.Pelvis.Y < 0.4f, $"{s.Pelvis.Y}");
        Assert.True(s.Pelvis.Z < -0.3f, "it went the way it was hit");
        var body = s.Ragdoll.Pieces.Select(p => p.Position).ToList();
        Assert.All(body, p => Assert.False(float.IsNaN(p.X) || float.IsNaN(p.Y)));
        s.Run(3);
        Assert.Equal(RagdollState.Lying, s.Ragdoll.State);                                         // GetUp is off
        // The Object follows the body that fell.
        Assert.True(Vector3.Distance(new Vector3(s.Person.Transform.WorldPosition().X, 0, s.Person.Transform.WorldPosition().Z), new Vector3(s.Pelvis.X, 0, s.Pelvis.Z)) < 0.9f);
        // And the skin is lying down too.
        var head = s.Animator.Pose!.World()[s.Ragdoll.Definition!.Parts.Single(p => p.Name == "Head").Bone].Translation;
        Assert.True(Vector3.Transform(head, s.Person.Transform.WorldMatrix()).Y < 0.5f);
    }

    [Fact]
    public void ALittleShove_IsAbsorbed_ItStumblesAtMostAndStandsAgain()
    {
        using var s = new Stage();
        s.Run(1);
        var states = new List<RagdollState> { s.Ragdoll.State };
        s.Ragdoll.Hit(s.Part("Chest"), new Vector3(0, 0, -60));                                    // under 1 m/s
        for (var i = 0; i < 300; i++)
        {
            s.Run(1f / 60);
            if (s.Ragdoll.State != states[^1]) states.Add(s.Ragdoll.State);
        }
        output.WriteLine(string.Join(" > ", states) + $", pelvis {s.Pelvis}, lean {s.Ragdoll.Lean}");
        Assert.Equal(RagdollState.Standing, s.Ragdoll.State);
        Assert.DoesNotContain(RagdollState.Falling, states);
        Assert.InRange(s.Pelvis.Y, 0.8f, 1.05f);
    }

    [Fact]
    public void ACollapsedCharacter_GetsBackUp_WhenItsTimeComes()
    {
        using var s = new Stage(r => r.GetUpDelay = 1);
        s.Run(1);
        s.Ragdoll.Collapse();
        var states = new List<RagdollState> { s.Ragdoll.State };
        for (var i = 0; i < 60 * 12; i++)
        {
            s.Run(1f / 60);
            if (s.Ragdoll.State != states[^1]) states.Add(s.Ragdoll.State);
        }
        output.WriteLine(string.Join(" > ", states) + $", pelvis {s.Pelvis}, lean {s.Ragdoll.Lean}");
        Assert.Contains(RagdollState.Lying, states);
        Assert.Contains(RagdollState.GettingUp, states);
        Assert.Equal(RagdollState.Standing, s.Ragdoll.State);
        Assert.InRange(s.Pelvis.Y, 0.75f, 1.1f);
    }

    [Fact]
    public void Limp_ItsKneesAndElbowsOnlyBendTheirOwnWay()
    {
        using var s = new Stage(r => { r.Strength = 0; r.Hold = 0; r.React = false; }, at: new Vector3(0, 1.2f, 0));
        s.Run(3);
        var def = s.Ragdoll.Definition!;
        var pieces = s.Ragdoll.Pieces.ToList();
        float Bend(string upper, string lower)
        {
            var (u, l) = (def.Parts.FindIndex(p => p.Name == upper), def.Parts.FindIndex(p => p.Name == lower));
            // How far the lower part has turned away from the upper one, about the side axis (positive turns a hanging shin forwards).
            var relative = Quaternion.Normalize(Quaternion.Inverse(pieces[u].Rotation) * pieces[l].Rotation)
                         * Quaternion.Inverse(Quaternion.Normalize(Quaternion.Inverse(def.Parts[u].BindRotation) * def.Parts[l].BindRotation));
            var axis = Vector3.Transform(def.Side, Quaternion.Inverse(def.Parts[u].BindRotation));
            var twist = new Quaternion(Vector3.Dot(new Vector3(relative.X, relative.Y, relative.Z), axis) * axis, relative.W);
            twist = Quaternion.Normalize(twist);
            var angle = 2 * MathF.Atan2(Vector3.Dot(new Vector3(twist.X, twist.Y, twist.Z), axis), twist.W);
            return float.RadiansToDegrees(angle);
        }
        var knees = new[] { Bend("Left Upper Leg", "Left Lower Leg"), Bend("Right Upper Leg", "Right Lower Leg") };
        var elbows = new[] { Bend("Left Upper Arm", "Left Lower Arm"), Bend("Right Upper Arm", "Right Lower Arm") };
        output.WriteLine($"knees {knees[0]:0} {knees[1]:0}, elbows {elbows[0]:0} {elbows[1]:0}");
        Assert.All(knees, k => Assert.InRange(k, -155f, 12f));
        Assert.All(elbows, e => Assert.InRange(e, -12f, 155f));
    }

    [Fact]
    public void AWalkingCharacter_WithFootIk_StaysOnItsFeet_AndItsLegsKeepMoving()
    {
        using var s = new Stage(clip: "Walk", ik: true) { WalkSpeed = 1.3f };
        s.Run(1);
        var feet = new List<float>();
        for (var i = 0; i < 240; i++)
        {
            s.Run(1f / 60);
            feet.Add(s.Part("Left Foot").Y);
        }
        output.WriteLine($"state {s.Ragdoll.State}, pelvis {s.Pelvis.Y:0.000}, lean {s.Ragdoll.Lean:0.0}, left foot {feet.Min():0.000}..{feet.Max():0.000}");
        Assert.True(s.Ragdoll.State is RagdollState.Standing or RagdollState.Stumbling, $"{s.Ragdoll.State}");   // lagging a little behind a brisk walk is allowed
        Assert.InRange(s.Pelvis.Y, 0.75f, 1.05f);
        Assert.True(feet.Max() - feet.Min() > 0.03f, "the walk lifts the foot");
    }

    [Fact]
    public void WithItsMusclesOff_ACharacterCollapses_AndWithThemOnItDoesNot()
    {
        using var weak = new Stage(r => r.Strength = 0);
        weak.Run(4);
        Assert.NotEqual(RagdollState.Standing, weak.Ragdoll.State);
        Assert.True(weak.Pelvis.Y < 0.5f, $"{weak.Pelvis.Y}");
        using var strong = new Stage();
        strong.Run(4);
        Assert.True(strong.Pelvis.Y > 0.8f);
    }

    [Fact]
    public void AHeavyCrateThrownAtIt_KnocksItOver_AndTheCrateIsPushedAside()
    {
        using var s = new Stage(r => r.GetUp = false);
        var crate = new Entity { Name = "Crate" };
        crate.Transform.Position = new Vector3(0, 1.2f, 5);
        crate.Add(new Collider { Shape = ColliderShape.Box, Size = new Vector3(0.6f, 0.6f, 0.6f) });
        var body = new Rigidbody { Mass = 60, Velocity = new Vector3(0, 0, -12) };
        crate.Add(body);
        s.Scene.Attach(crate, null);
        s.Run(1);
        body.Velocity = new Vector3(0, 0.2f, -12);
        var states = new List<RagdollState> { s.Ragdoll.State };
        for (var i = 0; i < 360; i++)
        {
            s.Run(1f / 60);
            if (s.Ragdoll.State != states[^1]) states.Add(s.Ragdoll.State);
        }
        output.WriteLine(string.Join(" > ", states) + $", pelvis {s.Pelvis}, crate {crate.Transform.WorldPosition()}");
        Assert.Contains(RagdollState.Falling, states);
        Assert.True(s.Pelvis.Y < 0.4f);
        Assert.True(s.Pelvis.Z < -0.3f, "knocked backwards, away from where the crate came from");
    }

    [Fact]
    public void AHandCanGrabAPoint_AndHoldsOnUntilItLetsGo()
    {
        using var s = new Stage(r => { r.Strength = 0.1f; r.Hold = 0.3f; r.React = false; });
        s.Run(1);
        var hand = s.Ragdoll.HandPosition(true)!.Value;
        var point = hand + new Vector3(0, 0.15f, 0.1f);
        var grip = s.Ragdoll.Grab(true, point);
        Assert.NotNull(grip);
        s.Run(3);
        var held = s.Ragdoll.HandPosition(true)!.Value;
        Assert.True(Vector3.Distance(held, point) < 0.15f, $"hand {held} point {point}");
        grip!.Dispose();
        s.Run(0.5f);
        Assert.False(float.IsNaN(s.Ragdoll.HandPosition(true)!.Value.X));
    }

    [Fact]
    public void SwitchingItOff_OrRemovingTheObject_TakesTheBodyOutOfTheWorld()
    {
        using var s = new Stage();
        s.Run(0.5f);
        Assert.True(s.Ragdoll.Active);
        s.Ragdoll.Enabled = false;
        s.Run(0.2f);
        Assert.False(s.Ragdoll.Active);
        s.Ragdoll.Enabled = true;
        s.Run(0.2f);
        Assert.True(s.Ragdoll.Active);
        s.Person.Active = false;
        s.Run(0.2f);
        Assert.False(s.Ragdoll.Active);
    }

    [Fact]
    public void TheSettings_AreSavedWithTheScene_AndComeBack()
    {
        var scene = new Scene { Name = "Save" };
        var person = new Entity { Name = "P" };
        person.Add(new MeshRenderer { Model = HumanoidModel.Path });
        person.Add(new Animator());
        person.Add(new Ragdoll { Mass = 82, Strength = 0.7f, Stiffness = 6, GetUp = false, FallSpeed = 5, ArmStrength = 0.4f });
        scene.Attach(person, null);
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene));
        var ragdoll = loaded.All().First(e => e.Name == "P").Get<Ragdoll>()!;
        Assert.Equal(82, ragdoll.Mass);
        Assert.Equal(0.7f, ragdoll.Strength);
        Assert.Equal(6, ragdoll.Stiffness);
        Assert.False(ragdoll.GetUp);
        Assert.Equal(5, ragdoll.FallSpeed);
        Assert.Equal(0.4f, ragdoll.ArmStrength);
    }

    [Fact]
    public void ARayAimedAtTheBody_HitsTheCharacter_AndItsOwnPartsDoNotBlockItsFeet()
    {
        using var s = new Stage(ik: true);
        s.Run(1);
        var chest = s.Part("Chest");
        Assert.True(Physics.Raycast(chest + new Vector3(0, 0, 4), -Vector3.UnitZ, out var hit, 10));
        Assert.Same(s.Person, hit.Entity);
        Assert.InRange(hit.Point.Y, 1.0f, 1.6f);
        // The floor is still what the feet find under the character (its own body is ignored by its own rig).
        Assert.True(Physics.Raycast(new Vector3(0, 3, 0), -Vector3.UnitY, out var ground, 10, ignore: s.Person));
        Assert.Equal("Floor", ground.Entity.Name);
        // A hit that is a ray then a Hit call knocks a standing character about.
        s.Ragdoll.Hit(hit.Point, new Vector3(0, 0, -400));
        s.Run(3);
        Assert.NotEqual(RagdollState.Standing, s.Ragdoll.State);
    }

    [Fact]
    public void AScriptHears_OnRagdollState_WhenItsStateChanges()
    {
        var listener = new StateListener();
        using var s = new Stage();
        s.Person.Add(listener);
        s.Run(0.5f);
        s.Ragdoll.Collapse();
        s.Run(2);
        Assert.Contains(RagdollState.Falling, listener.Heard);
    }

    [Fact]
    public void TheInspector_ShowsTheMusclesAndBalance_AndWarnsWhenThereIsNoAnimator()
    {
        var editor = new EditorContext();
        var bare = editor.Scenes.CreateEntity("Bare", setup: e => e.Add(new Ragdoll()));
        var warn = new FakeGui();
        RagdollInspector.Draw(warn, editor, bare.Get<Ragdoll>()!, new MemberEditor());
        Assert.Contains(warn.Drawn, d => d.Contains("Animator"));

        var person = editor.Scenes.CreateEntity("Person", setup: e => { e.Add(new MeshRenderer { Model = HumanoidModel.Path }); e.Add(new Animator()); e.Add(new Ragdoll()); });
        var gui = new FakeGui();
        RagdollInspector.Draw(gui, editor, person.Get<Ragdoll>()!, new MemberEditor());
        Assert.Contains(gui.Drawn, d => d.Contains("17 parts"));
        foreach (var name in new[] { "Mass", "Strength", "Stiffness", "Leg Strength", "Hold", "Fall Speed", "Get Up" })
            Assert.Contains(name, gui.Drawn);
    }
}
