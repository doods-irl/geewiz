using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class EventListener : Script
{
    public readonly List<string> Events = [];
    void OnAnimationEvent(string name) => Events.Add(name);
}

/// <summary>Skeletal animation from file to posed mesh: reading rigs and clips, blending, skinning, the Animator and its controller files.</summary>
public class AnimationTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string _path;

    public AnimationTests()
    {
        _path = TestGlb.Write(_dir.Path);
    }

    public void Dispose() => _dir.Dispose();

    Model Rig() => Models.Load(_path) ?? throw new InvalidOperationException(Models.ErrorOf(_path));

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 0.02f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    /// <summary>The strip's six vertices after posing with a clip at a time.</summary>
    Vector3[] Posed(string clip, float time)
    {
        var model = Rig();
        var rig = ModelRig.Of(model);
        var mixer = new PoseMixer(rig);
        var pose = new ModelPose(rig);
        mixer.Add(model.Clip(clip)!, time, 1);
        mixer.Resolve(pose);
        var skin = SkinnedModel.For(model);
        var mesh = skin.CreateMesh();
        skin.Skin(pose, mesh);
        return [.. mesh.Positions];
    }

    // ---------------------------------------------------------------- reading

    [Fact]
    public void BlendShapes_AreRead_Animated_AndSetByScripts()
    {
        var path = TestGlb.Write(_dir.Path, "Face.glb", morph: true);
        var model = Models.Load(path) ?? throw new InvalidOperationException(Models.ErrorOf(path));
        var lift = Assert.Single(model.Parts[3].Mesh!.Morphs);
        Assert.Equal("Lift", lift.Name);
        Assert.Equal(0.25f, lift.Default);                       // how much the file says the mesh starts with
        Assert.Equal(new Vector3(0, 0, 1), lift.Positions[5]);

        // The clip turns the shape from 0 to 1: halfway, the top vertices are half a metre forward, and the bottom ones stay put.
        var rig = ModelRig.Of(model);
        var (mixer, pose) = (new PoseMixer(rig), new ModelPose(rig));
        var skin = SkinnedModel.For(model);
        var mesh = skin.CreateMesh();
        Assert.Equal(0.25f, pose.Morph[3][0]);
        mixer.Add(model.Clip("Smile")!, 0.5f, 1);
        mixer.Resolve(pose);
        Assert.Equal(0.5f, pose.Morph[3][0], 3);
        skin.Skin(pose, mesh);
        Near(new Vector3(0.5f, 2, 0.5f), mesh.Positions[5]);
        Near(new Vector3(0.5f, 0, 0), mesh.Positions[1]);

        // A clip that doesn't touch the shape leaves it at the file's weight.
        mixer.Clear();
        mixer.Add(model.Clip("Still")!, 0.5f, 1);
        mixer.Resolve(pose);
        Assert.Equal(0.25f, pose.Morph[3][0], 3);

        // Scripts set it by name, over the animation, and on a model that isn't animating.
        var scene = new Scene { Name = "Face" };
        var entity = new Entity { Name = "Face" };
        entity.Add(new MeshRenderer { Model = path });
        var animator = new Animator { PlayOnAwake = false };
        entity.Add(animator);
        scene.Attach(entity, null);
        Animator.UpdateAll(scene, 1 / 60f);
        Assert.Equal(["Lift"], animator.MorphNames);
        animator.SetMorph("Lift", 1);
        Assert.Equal(1f, animator.GetMorph("Lift"));
        Near(new Vector3(0.5f, 2, 1), animator.MeshFor(animator.Model!)!.Positions[5]);
        Animator.UpdateAll(scene, 1 / 60f);
        Near(new Vector3(0.5f, 2, 1), animator.MeshFor(animator.Model!)!.Positions[5]);
        animator.ClearMorph("Lift");
        Animator.UpdateAll(scene, 1 / 60f);
        Assert.Equal(0.25f, animator.GetMorph("Lift"), 3);
    }

    [Fact]
    public void AGlb_ComesWithItsSkeleton_Weights_AndClips()
    {
        var model = Rig();
        Assert.Equal(["Armature", "Bone1", "Bone2", "Strip"], model.Parts.Select(p => p.Name));
        var skin = Assert.Single(model.Skins);
        Assert.Equal([1, 2], skin.Joints);
        Assert.Equal(-1f, skin.InverseBind[1].M42, 4);
        Assert.Equal(0, model.Parts[3].Skin);
        var mesh = model.Parts[3].Mesh!;
        Assert.NotNull(mesh.Skin);
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0], mesh.Skin!.Joints.Take(12)); // the bottom two vertices follow Bone1, the next follow Bone2
        Assert.Equal(["Bend", "Slide", "Cubic", "Pop", "Still"], model.Clips.Select(c => c.Name));
        Assert.Equal(1f, model.Clip("Bend")!.Duration);
        Assert.Equal(2f, model.Clip("Slide")!.Duration);
        Assert.Equal("Bone2", Assert.Single(model.Clip("Bend")!.Tracks).Bone);
        Assert.Same(model.Clip("bend"), model.Clip("Bend")); // names match without regard to case
    }

    [Fact]
    public void WithoutAnAnimation_TheModelShowsInItsBindPose()
    {
        var model = Rig();
        var bind = Posed("Still", 0);
        Assert.Equal(model.Combined.Positions.Count, bind.Length);
        for (var i = 0; i < bind.Length; i++) Near(model.Combined.Positions[i], bind[i], 0.001f);
    }

    // ---------------------------------------------------------------- posing and blending

    [Fact]
    public void ABentBone_CarriesItsVertices_AroundItself()
    {
        var bent = Posed("Bend", 1);
        Near(new Vector3(-0.5f, 0, 0), bent[0], 0.001f); // the bottom row follows Bone1, which doesn't move
        Near(new Vector3(0.5f, 0, 0), bent[1], 0.001f);
        Near(new Vector3(0, 0.5f, 0), bent[2], 0.001f); // (-0.5, 1) is half a metre to the left of Bone2: turned 90° it hangs half a metre below it
        Near(new Vector3(-1, 0.5f, 0), bent[4]);        // (-0.5, 2) is (-0.5, 1) from Bone2: turned 90° about Z it is (-1, -0.5) from it
        Near(new Vector3(-1, 1.5f, 0), bent[5]);        // and (0.5, 2) ends up a metre further along
    }

    [Fact]
    public void HalfwayThroughAClip_IsHalfwayRotated_AndSamplingFollowsTheTime()
    {
        var half = Posed("Bend", 0.5f);
        var angle = MathF.PI / 4;
        // The top-left vertex (-0.5, 2) is (-0.5, 1) from Bone2, turned by 45°.
        var expected = new Vector3(-0.5f * MathF.Cos(angle) - MathF.Sin(angle), -0.5f * MathF.Sin(angle) + MathF.Cos(angle) + 1, 0);
        Near(expected, half[4]);
        Near(Posed("Bend", 5)[4], Posed("Bend", 1)[4], 0.001f); // past the end it holds the last pose
    }

    [Fact]
    public void BlendingClips_MixesTheirPoses_ByWeight()
    {
        var model = Rig();
        var rig = ModelRig.Of(model);
        var mixer = new PoseMixer(rig);
        var pose = new ModelPose(rig);
        mixer.Add(model.Clip("Bend")!, 1, 0.5f);
        mixer.Add(model.Clip("Still")!, 0, 0.5f);
        mixer.Resolve(pose);
        var rotation = pose.Rotation[rig.IndexOf("Bone2")];
        Assert.Equal(MathF.PI / 4, 2 * MathF.Acos(Math.Clamp(rotation.W, -1, 1)), 0.02f); // half of 90°
        mixer.Clear();
        mixer.Resolve(pose);
        Assert.Equal(rig.BindRotation[rig.IndexOf("Bone2")], pose.Rotation[rig.IndexOf("Bone2")]); // nothing added: the bind pose
    }

    [Fact]
    public void Interpolation_FollowsTheFile_Linear_Cubic_AndStep()
    {
        var model = Rig();
        var slide = model.Clip("Slide")!.Tracks[0];
        Assert.Equal(1.5f, slide.PositionAt(1).X, 0.001f);
        var cubic = model.Clip("Cubic")!.Tracks[0];
        Assert.Equal(1f, cubic.PositionAt(0.5f).Y, 0.03f);                 // the middle of a flat-ended curve
        Assert.True(cubic.PositionAt(0.1f).Y < 0.1f * 2 * 0.6f);           // slower than a straight line at the start
        Assert.Equal(2f, cubic.PositionAt(1).Y, 0.001f);
        var pop = model.Clip("Pop")!.Tracks[0];
        Assert.Equal(0f, pop.PositionAt(0.49f).Y);                         // held until the next moment...
        Assert.Equal(1f, pop.PositionAt(0.5f).Y);                          // ...then it jumps
    }

    // ---------------------------------------------------------------- the component

    (Scene Scene, Entity Entity, Animator Animator) Scene(Action<Animator>? setup = null, params Component[] extra)
    {
        var scene = new Scene { Name = "Anim" };
        var entity = new Entity { Name = "Actor" };
        entity.Add(new MeshRenderer { Model = _path });
        var animator = new Animator();
        setup?.Invoke(animator);
        entity.Add(animator);
        foreach (var c in extra) entity.Add(c);
        scene.Attach(entity, null);
        return (scene, entity, animator);
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds - 1e-4f; t += 1 / 60f) runner.Tick(1 / 60f);
    }

    [Fact]
    public void AnAnimator_PlaysAClip_AndTheRendererDrawsThePosedMesh()
    {
        var (scene, entity, animator) = Scene(a => a.Clip = "Bend");
        var renderer = entity.Get<MeshRenderer>()!;
        var still = renderer.Mesh();
        using var runner = new ScriptRunner(scene);

        Run(runner, 1);
        var posed = renderer.Mesh();
        Assert.NotSame(still, posed);
        Assert.True(posed.Version > 0);
        Near(new Vector3(-1, 1.5f, 0), posed.Positions[5], 0.05f);
        Assert.Equal("Bend", animator.CurrentState);
        Assert.True(posed.Bounds.Max.Y < 2f);                    // the top has swung down and aside

        Run(runner, 0.5f);
        Assert.True(animator.IsPlaying);                           // it loops
        Assert.InRange(animator.NormalizedTime, 0.4f, 0.6f);
    }

    [Fact]
    public void Playing_ACoupleOfClips_FromScripts_WithFadesAndOnce()
    {
        var (scene, _, animator) = Scene(a => a.PlayOnAwake = false);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);
        Assert.Null(animator.CurrentState);                          // PlayOnAwake off: nothing plays

        animator.Play("Slide");
        Assert.Equal("Slide", animator.CurrentState);
        animator.CrossFade("Bend", 0.5f);
        Run(runner, 0.2f);
        Assert.True(animator.IsTransitioning);
        Run(runner, 0.5f);
        Assert.False(animator.IsTransitioning);
        Assert.Equal("Bend", animator.CurrentState);

        animator.Play("Nope"); // reported, and nothing changes
        Assert.Equal("Bend", animator.CurrentState);
        animator.Stop();
        Assert.Null(animator.CurrentState);
    }

    [Fact]
    public void RootMotion_MovesTheObject_AndKeepsTheBoneWhereItWas()
    {
        var (scene, entity, animator) = Scene(a => { a.Clip = "Slide"; a.ApplyRootMotion = true; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        Assert.Equal(1.5f, entity.Transform.WorldPosition().X, 0.1f);                  // half of the 3 metres in half the time
        Assert.Equal(0f, entity.Get<MeshRenderer>()!.Mesh().Positions[0].X + 0.5f, 0.05f); // the mesh stays under the object

        Run(runner, 1);
        Assert.Equal(3f, entity.Transform.WorldPosition().X, 0.15f);

        var (scene2, entity2, _) = Scene(a => { a.Clip = "Slide"; a.ApplyRootMotion = false; });
        using var runner2 = new ScriptRunner(scene2);
        Run(runner2, 1);
        Assert.Equal(0f, entity2.Transform.WorldPosition().X, 0.001f);                 // without it, the object stays and the mesh moves
        Assert.Equal(2.0f, entity2.Get<MeshRenderer>()!.Mesh().Positions[1].X, 0.1f); // (0.5 + 1.5 along)
    }

    [Fact]
    public void ARootMotionLoop_DoesntJumpBack_WhereTheClipWraps()
    {
        var (scene, entity, _) = Scene(a => { a.Clip = "Slide"; a.ApplyRootMotion = true; });
        using var runner = new ScriptRunner(scene);
        Run(runner, 3);
        Assert.InRange(entity.Transform.WorldPosition().X, 4.2f, 4.8f); // 1.5 loops of 3 metres: the wrap added the rest of the loop, not a jump back
    }

    [Fact]
    public void TheAnimator_AndItsSettings_Save()
    {
        var (scene, _, _) = Scene(a => { a.Controller = "Assets/A.animator"; a.Clip = "Bend"; a.Loop = false; a.Speed = 2; a.PlayOnAwake = false; a.ApplyRootMotion = true; });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Animator>()!;
        Assert.Equal(("Assets/A.animator", "Bend", false, 2f, false, true), (loaded.Controller, loaded.Clip, loaded.Loop, loaded.Speed, loaded.PlayOnAwake, loaded.ApplyRootMotion));
        Assert.DoesNotContain("currentState", SceneFile.Serialize(scene), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WithoutAModel_TheAnimatorSaysWhy_AndDoesNothing()
    {
        var scene = new Scene { Name = "Empty" };
        var entity = new Entity { Name = "Plain" };
        entity.Add(new Animator { Clip = "Bend" });
        scene.Attach(entity, null);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        Assert.Contains("MeshRenderer", entity.Get<Animator>()!.Problem);
        Assert.Null(entity.Get<Animator>()!.CurrentState);
    }

    [Fact]
    public void ThePreview_PosesTheModelWithoutPlaying_AndPutsItBack()
    {
        var (_, entity, animator) = Scene();
        var renderer = entity.Get<MeshRenderer>()!;
        Assert.True(animator.Preview("Bend", 1));
        Near(new Vector3(-1, 1.5f, 0), renderer.Mesh().Positions[5], 0.05f);
        Assert.Contains(animator.BoneLines(), line => Vector3.Distance(line.From, line.To) > 0.5f);
        animator.StopPreview();
        Assert.Same(Rig().Combined, renderer.Mesh());
        Assert.False(animator.Preview("Nothing", 0));
    }
}

public class AnimatorControllerFileTests
{
    [Fact]
    public void TheTemplate_AndAGoodFile_AreRead()
    {
        var template = AnimatorController.Parse(AnimatorController.Template, "New");
        Assert.True(template.IsValid, string.Join("\n", template.Diagnostics));
        Assert.Equal("Idle", template.Default);
        Assert.Equal(["Idle", "Move", "Jump"], template.States.Select(s => s.Name));

        var move = template.State("Move")!;
        Assert.Equal("speed", move.BlendParameter);
        Assert.Equal([(0f, "Idle"), (1f, "Walk")], move.Blend.Select(b => (b.Threshold, b.Clip)));
        Assert.False(template.State("Jump")!.Loop);

        var any = template.Transitions.Single(t => t.From == "any");
        Assert.Equal(0.1f, any.Fade);
        Assert.Equal([template.ParamIndex("jump")], any.Triggers);                    // the trigger it mentions is used up when it happens
        Assert.Equal(0.95f, template.Transitions.Single(t => t.From == "Jump").ExitTime);
        Assert.Empty(template.Transitions.Single(t => t.From == "Idle").Triggers);
    }

    [Fact]
    public void ParametersStatesAndEvents_AllHaveTheirSyntax()
    {
        var controller = AnimatorController.Parse("""
            param speed float = 1.5
            param count int = 2
            param grounded bool = true
            param fire trigger
            state "Run" # no: names are plain words
            """, "X");
        Assert.False(controller.IsValid);

        var good = AnimatorController.Parse("""
            param speed float = 1.5
            param count int = 2
            param grounded bool = true
            param fire trigger
            state Run
              clip "Armature|Run"
              speed 2
              event 0.25 Footstep   // a comment
              event 0.75 "Foot Step"
            transition Run -> Run when grounded and speed > 1 exit 0.5
            """, "X");
        Assert.True(good.IsValid, string.Join("\n", good.Diagnostics));
        Assert.Equal([1.5, 2.0, true, false], good.NewValues());
        var run = good.State("Run")!;
        Assert.Equal("Armature|Run", run.Clip);
        Assert.Equal(2f, run.Speed);
        Assert.Equal([(0.25f, "Footstep"), (0.75f, "Foot Step")], run.Events.Select(e => (e.Time, e.Name)));
        Assert.Equal("grounded and speed > 1", good.Transitions[0].When!.Text);
        Assert.Equal(0.5f, good.Transitions[0].ExitTime);
    }

    [Fact]
    public void Mistakes_AreReportedWithTheirLines()
    {
        var controller = AnimatorController.Parse("""
            param speed float
            param speed float
            param mood sad
            state A
            state B
              clip Walk
              blend nope
            transition A -> Nowhere when speed > 1
            transition B -> A
            transition B -> A when slow > 1
            transition B -> A when speed > 1 fade quickly
            default Missing
            """, "Bad");
        Assert.False(controller.IsValid);
        string Has(string part) => controller.Diagnostics.Single(d => d.Message.Contains(part)).ToString();
        Assert.StartsWith("line 2:", Has("already a parameter"));
        Assert.StartsWith("line 3:", Has("float|int|bool|trigger"));
        Assert.StartsWith("line 4:", Has("A needs a clip"));
        Assert.StartsWith("line 7:", Has("Unknown parameter \"nope\""));
        Assert.StartsWith("line 8:", Has("Unknown state \"Nowhere\""));
        Assert.StartsWith("line 9:", Has("needs a condition"));
        Assert.StartsWith("line 10:", Has("Unknown name \"slow\""));
        Assert.StartsWith("line 11:", Has("fade should be a number"));
        Assert.Contains(controller.Diagnostics, d => d.Message.Contains("default state \"Missing\""));
    }
}

[Collection("Prefabs")] // AnimatorControllers.ProjectRoot is shared
public class AnimatorStateMachineTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string _model;

    public AnimatorStateMachineTests()
    {
        _model = TestGlb.Write(_dir.Path);
        AnimatorControllers.ProjectRoot = _dir.Path;
        AnimatorControllers.Clear();
    }

    public void Dispose()
    {
        AnimatorControllers.ProjectRoot = null;
        AnimatorControllers.Clear();
        _dir.Dispose();
    }

    const string Machine = """
        param speed float
        param go trigger
        default Rest

        state Rest
          clip Still
        state Bending
          clip Bend
          once
          event 0.5 Halfway
        state Mix
          blend speed
            0 Still
            1 Slide

        transition Rest -> Bending when go fade 0
        transition Bending -> Rest exit 1 fade 0.1
        transition Rest -> Mix when speed > 0.5 fade 0.1
        transition Mix -> Rest when speed <= 0.5 fade 0.1
        """;

    (Scene Scene, Animator Animator, EventListener Events) Setup(string controller = Machine)
    {
        File.WriteAllText(Path.Combine(_dir.Path, "Actor.animator"), controller);
        var scene = new Scene { Name = "Machine" };
        var entity = new Entity { Name = "Actor" };
        entity.Add(new MeshRenderer { Model = _model });
        var animator = new Animator { Controller = "Actor.animator" };
        var events = new EventListener();
        entity.Add(animator);
        entity.Add(events);
        scene.Attach(entity, null);
        return (scene, animator, events);
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds - 1e-4f; t += 1 / 60f) runner.Tick(1 / 60f);
    }

    [Fact]
    public void ABlendOfTwoParameters_PlaysAndFollowsBoth()
    {
        var (scene, animator, _) = Setup("""
            param x float
            param y float
            state Move
              blend x y
                0 0 Still
                1 0 Slide
                0 1 Bend
            """);
        using var runner = new ScriptRunner(scene);
        Vector3[] Pose(float x, float y)
        {
            animator.SetFloat("x", x);
            animator.SetFloat("y", y);
            Run(runner, 1 / 60f);
            return [.. animator.Entity!.Get<MeshRenderer>()!.Mesh().Positions];
        }
        Run(runner, .5f);
        var (still, slide, bend) = (Pose(0, 0), Pose(1, 0), Pose(0, 1));
        Assert.NotEqual(still, slide);
        Assert.NotEqual(still, bend);
        Assert.NotEqual(slide, bend);
        Assert.NotEqual(slide, Pose(.6f, .6f));
    }

    [Fact]
    public void ItStartsInTheDefaultState_AndATriggerStartsATransition_AndIsUsedUp()
    {
        var (scene, animator, events) = Setup();
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);
        Assert.Equal("Rest", animator.CurrentState);

        animator.SetTrigger("go");
        Run(runner, 1 / 60f);
        Assert.Equal("Bending", animator.CurrentState);
        Assert.False(animator.GetBool("go"));              // the transition used the trigger up

        Run(runner, 0.3f);                                 // not yet half way (the state is a second long)
        Assert.Empty(events.Events);
        Run(runner, 0.3f);
        Assert.Equal(["Halfway"], events.Events);          // once, when it passed 0.5
        Run(runner, 0.2f);
        Assert.Single(events.Events);
        Assert.Equal("Bending", animator.CurrentState);
    }

    [Fact]
    public void AFinishedOneShot_LeavesAtItsExitTime_AndFadesBack()
    {
        var (scene, animator, _) = Setup();
        using var runner = new ScriptRunner(scene);
        animator.SetTrigger("go");
        Run(runner, 1.02f);
        Assert.True(animator.IsTransitioning);
        Assert.Equal("Rest", animator.CurrentState);        // fading back to Rest
        Run(runner, 0.2f);
        Assert.False(animator.IsTransitioning);
        Assert.Equal("Rest", animator.CurrentState);
    }

    [Fact]
    public void AFloatParameter_MovesBetweenStates_AndMixesABlend()
    {
        var (scene, animator, _) = Setup();
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        animator.SetFloat("speed", 0.6f);
        Run(runner, 0.3f);
        Assert.Equal("Mix", animator.CurrentState);

        // Frozen half way through, at speed 0.5 the mix is half Still and half Slide (Slide at its middle: 1.5 m along).
        animator.SetFloat("speed", 0.5f);
        animator.Play("Mix", 0.5f);
        animator.Speed = 0;
        var renderer = scene.All().Single().Get<MeshRenderer>()!;
        Run(runner, 0.1f);
        Assert.Equal(-0.5f + 0.75f, renderer.Mesh().Positions[0].X, 0.05f);
        animator.SetFloat("speed", 1);
        Run(runner, 0.1f);
        Assert.Equal(-0.5f + 1.5f, renderer.Mesh().Positions[0].X, 0.05f);
        animator.SetFloat("speed", 0);
        Run(runner, 0.1f);
        Assert.Equal(-0.5f, renderer.Mesh().Positions[0].X, 0.05f);
    }

    [Fact]
    public void ABrokenController_IsSaid_NotPlayed()
    {
        var (scene, animator, _) = Setup("state A\n  clip Nope\ntransition A -> B when x\n");
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        Assert.Contains("mistakes", animator.Problem);
        Assert.Null(animator.CurrentState);
    }

    [Fact]
    public void AMissingController_OrClip_IsReported()
    {
        var scene = new Scene { Name = "Missing" };
        var entity = new Entity { Name = "Actor" };
        entity.Add(new MeshRenderer { Model = _model });
        entity.Add(new Animator { Controller = "Gone.animator" });
        scene.Attach(entity, null);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        Assert.Contains("no controller file", entity.Get<Animator>()!.Problem);

        var (scene2, animator, _) = Setup("state A\n  clip Nope\n");
        using var runner2 = new ScriptRunner(scene2);
        Run(runner2, 0.1f);
        Assert.Equal("A", animator.CurrentState); // plays nothing, but the machine runs (the missing clip is warned about, once)
    }
}

/// <summary>The Animator's Inspector, placing a rigged model, and the .animator file type.</summary>
[Collection("Prefabs")] // AnimatorControllers.ProjectRoot is shared
/// <summary>Blends of clips laid out on a plane: walking and strafing.</summary>
public class PlaneBlendTests
{
    static AnimatorState Moves(string more = "") => AnimatorController.Parse($"""
        param side float
        param ahead float
        state Move
          blend side ahead
            0 0 Idle
            0 1 Walk
            0 4 Run
            1 0 Right
            -1 0 Left
            0 -1 Back
            {more}
        """, "M").State("Move")!;

    [Fact]
    public void EachClipPlaysAloneAtItsPlace_AndTheSharesAddUp()
    {
        var state = Moves();
        for (var i = 0; i < state.Blend.Count; i++)
        {
            var weights = state.Mix(state.Blend[i].Threshold, state.Blend[i].Second);
            Assert.Equal(1, weights[i], 3);
        }
        for (var x = -5f; x <= 5; x += .37f)
            for (var y = -5f; y <= 5; y += .41f)
            {
                var weights = state.Mix(x, y);
                Assert.Equal(1, weights.Sum(), 3);
                Assert.All(weights, w => Assert.InRange(w, 0, 1));
            }
    }

    [Fact]
    public void BetweenClips_ItMixesTheOnesAround_WithNoJumps()
    {
        var state = Moves();
        float[] At(float x, float y) => state.Mix(x, y);
        // Halfway from a walk to a run, going straight ahead: nothing else plays.
        var ahead = At(0, 2.5f);
        Assert.Equal((.5f, .5f), (MathF.Round(ahead[1], 2), MathF.Round(ahead[2], 2)));
        // Diagonally: as much of each way, left and right alike.
        var (right, left) = (At(.7f, .7f), At(-.7f, .7f));
        Assert.Equal(right[1], right[3], 2);
        Assert.Equal(right[3], left[4], 3);
        Assert.Equal(0, right[4], 3);
        // A small step in the parameters is a small change in the mix, all the way round.
        float[]? before = null;
        for (var turn = 0f; turn < 6.4f; turn += .02f)
        {
            var now = At(MathF.Sin(turn) * 1.5f, MathF.Cos(turn) * 1.5f);
            if (before is not null) Assert.True(now.Zip(before, (a, b) => MathF.Abs(a - b)).Max() < .06f);
            before = now;
        }
    }

    [Fact]
    public void MistakesAreFoundWithTheirLines()
    {
        static string Why(string body) => string.Join("\n", AnimatorController.Parse("param x float\nparam y float\nstate A\n" + body, "M").Diagnostics);
        Assert.Contains("line 4: error: Unknown parameter \"z\"", Why("blend x z\n0 0 Idle"));
        Assert.Contains("line 5: error: A line of this blend", Why("blend x y\n0 1"));
        Assert.Contains("line 6: error: Two clips", Why("blend x y\n0 1 Walk\n0 1 Run"));
        Assert.Equal("", Why("blend x y\n0 0 \"Idle 2\"\n1 0 Walk.fbx#Walk"));
    }
}

public sealed class AnimatorInspectorTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly Host.EditorContext _editor = new();
    readonly string _root, _model;
    readonly List<string> _opened = [];

    public AnimatorInspectorTests()
    {
        new Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(Builtins.SceneViewPanel).Assembly, "Geewiz Standard Panels");
        _root = Host.ProjectSession.Create("Anim", _dir.Path, asArchive: false);
        _editor.Project.Session = Host.ProjectSession.Open(_root, Path.Combine(_dir.Path, "cache"));
        _editor.Project.OpenBuiltIn = (file, _, _) => _opened.Add(file);
        AnimatorControllers.ProjectRoot = _root;
        AnimatorControllers.Clear();
        _model = TestGlb.Write(_dir.Path);
    }

    public void Dispose()
    {
        AnimatorControllers.ProjectRoot = null;
        AnimatorControllers.Clear();
        _dir.Dispose();
    }

    (Entity Entity, Animator Animator) Select(string? controller = null, bool model = true)
    {
        var entity = _editor.Scenes.CreateEntity("Actor", null, e =>
        {
            if (model) e.Add(new MeshRenderer { Model = _model });
            e.Add(new Animator { Controller = controller });
        });
        _editor.Selection.Select(entity);
        return (entity, entity.Get<Animator>()!);
    }

    FakeGui Draw(Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        (_editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? _editor.Panels.Open("geewiz.inspector")).OnGui(gui);
        return gui;
    }

    [Fact]
    public void TheClipDropdown_ListsTheModelsClips_AndTheChoiceIsUndoable()
    {
        var (_, animator) = Select();
        var gui = Draw();
        Assert.Equal(["None", "Bend", "Slide", "Cubic", "Pop", "Still"], gui.DropdownOptions["Clip"]);
        Assert.Contains(gui.Drawn, d => d == "Preview");                                           // a preview section while editing

        Draw(g => g.DropdownChoice["Clip"] = 2);
        Assert.Equal("Slide", animator.Clip);
        _editor.Undo.Undo();
        Assert.Null(animator.Clip);
    }

    [Fact]
    public void PreviewingAClip_PosesTheModel_AndStopPutsItBack()
    {
        var (entity, animator) = Select();
        var renderer = entity.Get<MeshRenderer>()!;
        var bind = Models.Load(_model)!.Combined.Positions;
        Draw(g => g.DropdownChoice["Preview Clip"] = 1);                                          // Slide, at time 0
        Assert.True(renderer.Mesh().Version > 0);                                                 // it's the posed copy now
        animator.Preview("Bend", 1);
        Assert.NotEqual(bind[5], renderer.Mesh().Positions[5]);
        Draw(g => g.Click.Add("Stop Preview"));
        for (var i = 0; i < bind.Count; i++) Assert.True(Vector3.Distance(bind[i], renderer.Mesh().Positions[i]) < 0.001f);
    }

    [Fact]
    public void WithoutAModel_OrWithABadController_TheInspectorSaysWhat()
    {
        Select(model: false);
        Assert.Contains(Draw().Callouts, c => c.Text.Contains("MeshRenderer"));

        File.WriteAllText(Path.Combine(_root, "Bad.animator"), "state A\n  clip X\ntransition A -> B when x\n");
        AnimatorControllers.Clear();
        var (_, animator) = Select("Bad.animator");
        _editor.Selection.Select(animator.Entity!);
        var gui = Draw();
        Assert.Contains("mistake", gui.Slots["Controller"].Options.Detail);
        Assert.Contains(gui.Drawn, d => d.StartsWith("Bad.animator, line 3: ") && d.Contains("Unknown state \"B\""));
    }

    [Fact]
    public void AGoodController_ShowsItsSize_ReplacesTheClipDropdown_AndNewControllerMakesOne()
    {
        File.WriteAllText(Path.Combine(_root, "Good.animator"), AnimatorController.Template);
        AnimatorControllers.Clear();
        var (_, animator) = Select("Good.animator");
        var gui = Draw();
        Assert.Contains("3 states · 2 parameters", gui.Slots["Controller"].Options.Detail);
        Assert.DoesNotContain("Clip", gui.DropdownOptions.Keys);                                   // the controller decides what plays

        var (_, fresh) = Select();
        Draw(g => g.Click.Add("New Controller"));
        Assert.Equal("Assets/Animation/New Animator.animator", fresh.Controller);
        Assert.True(AnimatorControllers.Find(fresh.Controller)!.IsValid);
        Assert.Equal([Path.Combine(_root, fresh.Controller!)], _opened);
    }

    [Fact]
    public void AnAnimationFile_IsDroppedIn_ItsClipChosen_AndUndone()
    {
        var previous = Models.ProjectRoot;
        Models.ProjectRoot = _root;
        try
        {
            OtherHumanoid.Write(Path.Combine(_root, "Assets", "Moves.glb"), OtherHumanoid.Wave, OtherHumanoid.Stride);
            OtherHumanoid.Write(Path.Combine(_root, "Assets", "One.glb"), OtherHumanoid.Wave);
            var entity = _editor.Scenes.CreateEntity("Person", null, e => { e.Add(new MeshRenderer { Model = HumanoidModel.Path }); e.Add(new Animator { Clip = "Walk" }); });
            _editor.Selection.Select(entity);
            var animator = entity.Get<Animator>()!;
            Assert.DoesNotContain(Draw().DropdownOptions.Keys, k => k == "Clip in File");

            Draw(g => g.SlotResults["Animation File"] = new SlotResult("Assets/One.glb"));
            Assert.Equal("Assets/One.glb", animator.Clip);                                         // its only clip needs no name
            Assert.Contains("fitted from another skeleton", Draw().Slots["Animation File"].Options.Detail);
            Draw(g => g.SlotResults["Animation File"] = new SlotResult("Assets/Moves.glb"));
            Assert.Equal("Assets/Moves.glb#Wave", animator.Clip);
            var gui = Draw(g => g.DropdownChoice["Clip in File"] = 1);
            Assert.Equal(["Wave", "Stride"], gui.DropdownOptions["Clip in File"]);
            Assert.Equal("Assets/Moves.glb#Stride", animator.Clip);
            Assert.Contains("Stride (Moves.glb)", Draw().DropdownOptions["Preview Clip"]);
            Assert.True(animator.Preview("Assets/Moves.glb#Stride", 0.5f));
            _editor.Undo.Undo();
            Assert.Equal("Assets/Moves.glb#Wave", animator.Clip);

            Assert.Null(Builtins.PrefabCommands.PlaceModel(_editor, "Assets/One.glb"));            // nothing in it to place
        }
        finally { Models.ProjectRoot = previous; }
    }

    [Fact]
    public void Layers_AreListed_AndABoneIsPutRight_SavedWithTheModel_AndUndone()
    {
        File.WriteAllText(Path.Combine(_root, "Assets", "Two.animator"), "state A\n  clip Bend\nlayer Top\n  mask Bone2\n  state B\n    clip Still\n");
        var (_, animator) = Select("Assets/Two.animator");
        var gui = Draw();
        Assert.Contains("Top: Bone2", gui.Drawn);
        Assert.Contains(gui.Drawn, d => d.StartsWith("Layers (1)"));

        gui = Draw(g => g.DropdownChoice["Left hand"] = 4);
        Assert.Equal(["Not found", "None", "Armature", "Bone1", "Bone2"], gui.DropdownOptions["Left hand"]);
        Assert.Equal("Bone2", animator.Model!.BoneNames["LeftHand"]);
        Assert.Equal(2, HumanoidBones.Find(ModelRig.Of(animator.Model)).LeftHand);
        Assert.Contains("\"bone.LeftHand\": \"Bone2\"", File.ReadAllText(_model + ".meta"));
        _editor.Undo.Undo();
        Assert.Empty(animator.Model.BoneNames);
        Assert.DoesNotContain("bone.", File.ReadAllText(_model + ".meta"));
    }

    [Fact]
    public void ARiggedModel_IsPlacedAsOneObject_WithAnAnimator_AndTheFileTypeHasItsIcon()
    {
        var placed = Builtins.PrefabCommands.PlaceModel(_editor, _model)!;
        Assert.Empty(placed.Children);
        Assert.Equal("Bend", placed.Get<Animator>()!.Clip);
        Assert.Null(placed.Get<MeshRenderer>()!.ModelPart);
        Assert.Equal("ANI", Builtins.Icons.For("Assets/Animation/Player.animator").Badge);
        Assert.True(new Builtins.ProjectItem("Assets/Animation/Player.animator").IsText);
        var made = Builtins.ProjectFiles.NewAnimator(Path.Combine(_root, "Assets", "Animation"));
        Assert.True(AnimatorController.Parse(File.ReadAllText(made), "x").IsValid);
        Assert.Contains("animator New_Animator", File.ReadAllText(made));
    }
}

/// <summary>FBX files: the same rig and motions as the glTF, written as an ASCII .fbx, must come out the same.</summary>
public class FbxAnimationTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string _path;

    public FbxAnimationTests() => _path = TestFbx.Write(_dir.Path);

    public void Dispose() => _dir.Dispose();

    Model Rig() => Models.Load(_path) ?? throw new InvalidOperationException(Models.ErrorOf(_path));

    [Fact]
    public void AMeshBoundAwayFromTheMiddle_KeepsItsBindMatrices()
    {
        // Transform holds what takes the mesh to each bone, for a character that stood 4 m to one side when it was bound.
        var text = File.ReadAllText(_path);
        var from = 0;
        foreach (var down in new[] { 0, -1 })
        {
            from = text.IndexOf(" Transform: *16", from, StringComparison.Ordinal);
            from = text.IndexOf("0,0,0,1 }", from, StringComparison.Ordinal);
            text = text[..from] + $"4,{down},0,1 }}" + text[(from + "0,0,0,1 }".Length)..];
        }
        var path = Path.Combine(_dir.Path, "Aside.fbx");
        File.WriteAllText(path, text);
        var skin = Assert.Single(Models.Load(path)!.Skins);
        Assert.Equal(new Vector3(4, 0, 0), skin.InverseBind[0].Translation);
        Assert.Equal(new Vector3(4, -1, 0), skin.InverseBind[1].Translation);
    }

    Vector3[] Posed(string clip, float time)
    {
        var model = Rig();
        var rig = ModelRig.Of(model);
        var mixer = new PoseMixer(rig);
        var pose = new ModelPose(rig);
        mixer.Add(model.Clip(clip)!, time, 1);
        mixer.Resolve(pose);
        var skin = SkinnedModel.For(model);
        var mesh = skin.CreateMesh();
        skin.Skin(pose, mesh);
        return [.. mesh.Positions];
    }

    static void Contains(Vector3[] points, Vector3 expected) =>
        Assert.True(points.Any(p => Vector3.Distance(p, expected) < 0.03f), $"no vertex near {expected}: {string.Join(" ", points)}");

    [Fact]
    public void AnFbx_ComesWithItsSkeleton_Weights_AndClips()
    {
        var model = Rig();
        var skin = Assert.Single(model.Skins);
        Assert.Equal(["Bone1", "Bone2"], skin.Joints.Select(j => model.Parts[j].Name));
        Assert.Equal(-1f, skin.InverseBind[1].M42, 4);                    // Bone2's inverse bind lowers things by its metre
        Assert.Equal(0, model.Parts.Single(p => p.Name == "Strip").Skin);
        var mesh = model.Parts.Single(p => p.Name == "Strip").Mesh!;
        Assert.NotNull(mesh.Skin);
        Assert.All(Enumerable.Range(0, mesh.Positions.Count), v => Assert.Equal(1f, mesh.Skin!.Weights[v * 4], 3));
        Assert.Equal(["Bend", "Slide"], model.Clips.Select(c => c.Name));
        Assert.Equal(1f, model.Clip("Bend")!.Duration, 3);
        Assert.Equal(2f, model.Clip("Slide")!.Duration, 3);
        Assert.Equal(["Bone2"], model.Clip("Bend")!.Tracks.Select(t => t.Bone));
    }

    [Fact]
    public void TheBindPose_IsTheMeshAsFiled_AndTheMotionsMatchTheGltfOnes()
    {
        var bind = Posed("Slide", 0);
        Contains(bind, new Vector3(-0.5f, 0, 0));
        Contains(bind, new Vector3(0.5f, 2, 0));

        var bent = Posed("Bend", 1);
        Contains(bent, new Vector3(-0.5f, 0, 0));      // the bottom row follows Bone1
        Contains(bent, new Vector3(0, 0.5f, 0));       // (-0.5, 1): half a metre left of Bone2, turned 90° about it
        Contains(bent, new Vector3(-1, 0.5f, 0));      // (-0.5, 2)
        Contains(bent, new Vector3(-1, 1.5f, 0));      // (0.5, 2)

        var slid = Posed("Slide", 2);
        Contains(slid, new Vector3(2.5f, 0, 0));       // the whole strip moved 3 m along X with Bone1 (both bones follow it)
        Contains(slid, new Vector3(3.5f, 2, 0));
    }

    [Fact]
    public void AnAnimatorPlaysAnFbxClip_LikeAnyOther()
    {
        var scene = new Scene { Name = "Fbx" };
        var entity = new Entity { Name = "Actor" };
        entity.Add(new MeshRenderer { Model = _path });
        entity.Add(new Animator { Clip = "Slide" });
        scene.Attach(entity, null);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 60; i++) runner.Tick(1 / 60f);
        Assert.True(entity.Get<MeshRenderer>()!.Mesh().Bounds.Max.X > 1.5f); // about 1.5 m along after a second, plus half the strip's width
    }
}

/// <summary>The sample project's tentacle (Assets/Models/Tentacle.glb with Assets/Animation/Tentacle.animator), run for real.</summary>
[Collection("Prefabs")] // the project roots are shared
public class SampleAnimationTests : IDisposable
{
    static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));

    public SampleAnimationTests()
    {
        AnimatorControllers.ProjectRoot = Models.ProjectRoot = Root;
        AnimatorControllers.Clear();
    }

    public void Dispose()
    {
        AnimatorControllers.ProjectRoot = Models.ProjectRoot = null;
        AnimatorControllers.Clear();
    }

    [Fact]
    public void TheModelHasABoneChainAndThreeClips_AndTheControllerOnlyNamesClipsItHas()
    {
        var model = Models.Load("Assets/Models/Tentacle.glb")!;
        Assert.Equal(["Root", "Seg1", "Seg2", "Tip"], model.Skins[0].Joints.Select(j => model.Parts[j].Name));
        Assert.Equal(["Idle", "Wave", "Curl"], model.Clips.Select(c => c.Name));
        var controller = AnimatorControllers.Find("Assets/Animation/Tentacle.animator")!;
        Assert.True(controller.IsValid, string.Join("\n", controller.Diagnostics));
        foreach (var clip in controller.States.Select(s => s.Clip).Where(c => c is not null)) Assert.NotNull(model.Clip(clip!));
        SceneFile.Deserialize(File.ReadAllText(Path.Combine(Root, "Assets/Scenes/Animation Demo.scene")));
    }

    [Fact]
    public void ExcitingItWaves_CurlingPlaysOnceAndReturns_AndTheMeshMoves()
    {
        var scene = SceneFile.Deserialize(File.ReadAllText(Path.Combine(Root, "Assets/Scenes/Animation Demo.scene")));
        var tentacle = scene.All().Single(e => e.Name == "Tentacle");
        var events = new EventListener();
        tentacle.Add(events);
        foreach (var missing in tentacle.Components.OfType<MissingScript>().ToList()) tentacle.Remove(missing); // the game script isn't compiled here
        var animator = tentacle.Get<Animator>()!;
        using var runner = new ScriptRunner(scene);
        void Run(float seconds) { for (var t = 0f; t < seconds; t += 1 / 60f) runner.Tick(1 / 60f); }

        Run(0.5f);
        Assert.Equal("Idle", animator.CurrentState);
        animator.SetBool("excited", true);
        Run(0.6f);
        Assert.Equal("Excited", animator.CurrentState);
        var waving = tentacle.Get<MeshRenderer>()!.Mesh().Bounds;
        Assert.True(Math.Abs(waving.Max.X) + Math.Abs(waving.Min.X) > 0.9f); // swaying well to the sides

        animator.SetBool("excited", false);
        animator.SetTrigger("curl");
        Run(0.2f);
        Assert.Equal("Curling", animator.CurrentState);
        Run(1.0f);
        Assert.Contains("Squeeze", events.Events);
        Run(1.6f);
        Assert.Equal("Idle", animator.CurrentState);
    }
}
