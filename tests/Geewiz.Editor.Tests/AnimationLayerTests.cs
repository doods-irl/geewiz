using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Animation layers and their masks, and clips fitted from one character's skeleton to another's.</summary>
[Collection("Prefabs")] // AnimatorControllers.ProjectRoot is shared
public sealed class AnimationLayerTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string? _models = Models.ProjectRoot;

    public AnimationLayerTests()
    {
        AnimatorControllers.ProjectRoot = Models.ProjectRoot = _dir.Path;
        AnimatorControllers.Clear();
    }

    public void Dispose()
    {
        AnimatorControllers.ProjectRoot = null;
        Models.ProjectRoot = _models;
        AnimatorControllers.Clear();
        _dir.Dispose();
    }

    const string Soldier = """
        animator Soldier
        param speed float
        param reload trigger
        param tired float

        state Idle
          clip Idle
        state Run
          clip Run
        transition Idle -> Run when speed > 0.5 fade 0
        transition Run -> Idle when speed <= 0.5 fade 0

        layer Arms
          mask upper body
          default Nothing
          state Nothing
            none
          state Aim
            clip Aim
          state Reload
            clip Reload
            once
            event 0.5 MagazineIn
          transition any -> Reload when reload fade 0.2
          transition Reload -> Nothing exit 1 fade 0.2

        layer Breath
          additive
          weight tired
          state Breathe
            clip Breathe
        """;

    (Scene Scene, Animator Animator, ScriptRunner Runner, EventListener Events) Setup(string? controller = Soldier, string model = HumanoidModel.Path)
    {
        if (controller is not null) File.WriteAllText(Path.Combine(_dir.Path, "Soldier.animator"), controller);
        var scene = new Scene { Name = "Layers" };
        var entity = new Entity { Name = "Soldier" };
        var (animator, events) = (new Animator { Controller = controller is null ? null : "Soldier.animator" }, new EventListener());
        entity.Add(new MeshRenderer { Model = model });
        entity.Add(animator);
        entity.Add(events);
        scene.Attach(entity, null);
        return (scene, animator, new ScriptRunner(scene), events);
    }

    static void Run(ScriptRunner runner, float seconds) { for (var t = 0f; t < seconds - 1e-4f; t += 1 / 60f) runner.Tick(1 / 60f); }

    static Quaternion Turn(Animator a, string bone) => a.Pose!.Rotation[a.Pose.Rig.IndexOf(bone)];
    static float Degrees(Quaternion a, Quaternion b) => float.RadiansToDegrees(2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1)));

    static Quaternion InClip(string clip, string bone, float phase)
    {
        var c = Models.Load(HumanoidModel.Path)!.Clip(clip)!;
        return c.Track(bone)!.RotationAt(phase * c.Duration);
    }

    // ---------------------------------------------------------------- layers

    [Fact]
    public void ReloadingWhileRunning_TheArmsReload_AndTheLegsKeepRunning()
    {
        var (_, animator, runner, events) = Setup();
        using var _r = runner;
        animator.SetFloat("speed", 3);
        Run(runner, 0.3f);
        Assert.Equal("Run", animator.CurrentState);
        Assert.Equal("Nothing", animator.StateOf("Arms"));
        Assert.Equal(["Arms", "Breath"], animator.LayerNames);
        // With nothing in the layer, the arms run too.
        Assert.True(Degrees(InClip("Run", "LeftUpperArm", animator.NormalizedTime), Turn(animator, "LeftUpperArm")) < 0.5f);

        animator.SetTrigger("reload");
        Run(runner, 0.8f);
        Assert.Equal("Run", animator.CurrentState);
        Assert.Equal("Reload", animator.StateOf("Arms"));
        Assert.False(animator.GetBool("reload")); // used up
        Assert.True(Degrees(InClip("Reload", "LeftUpperArm", animator.TimeOf("Arms")), Turn(animator, "LeftUpperArm")) < 0.5f);
        Assert.True(Degrees(InClip("Run", "LeftUpperLeg", animator.NormalizedTime), Turn(animator, "LeftUpperLeg")) < 0.5f);

        Run(runner, 1.4f);
        Assert.Equal("Nothing", animator.StateOf("Arms"));
        Assert.Contains("Step", events.Events); // the run's own feet
        Assert.Equal(["MagazineIn"], events.Events.Where(e => e != "Step")); // a layer's events are heard too
        Assert.True(Degrees(InClip("Run", "LeftUpperArm", animator.NormalizedTime), Turn(animator, "LeftUpperArm")) < 0.5f);
    }

    [Fact]
    public void ALayer_FadesIn_FromNothing_WithoutAJump()
    {
        var (_, animator, runner, _) = Setup();
        using var _r = runner;
        Run(runner, 0.2f);
        var last = Turn(animator, "RightUpperArm");
        animator.CrossFade("Aim", 0.4f); // found in the layer that has it
        var most = 0f;
        for (var i = 0; i < 40; i++)
        {
            runner.Tick(1 / 60f);
            most = MathF.Max(most, Degrees(last, Turn(animator, "RightUpperArm")));
            last = Turn(animator, "RightUpperArm");
        }
        Assert.Equal("Idle", animator.CurrentState);
        Assert.Equal("Aim", animator.StateOf("Arms"));
        Assert.True(Degrees(last, InClip("Aim", "RightUpperArm", 0)) < 0.1f);
        Assert.True(most < 6, $"jumped {most} degrees in a frame"); // 76 degrees over 24 frames
    }

    [Fact]
    public void ALayersWeight_ComesFromItsParameter_OrAScript_OverTime()
    {
        var (_, animator, runner, _) = Setup();
        using var _r = runner;
        Run(runner, 1.6f); // half a breath: the chest at its highest, 5 degrees
        Assert.Equal(0, animator.GetLayerWeight("Breath"));
        Assert.True(Degrees(Turn(animator, "Chest"), Quaternion.Identity) < 0.05f);
        animator.SetFloat("tired", 1);
        runner.Tick(1 / 60f);
        Assert.Equal(5, Degrees(Turn(animator, "Chest"), Quaternion.Identity), 0.2f);
        animator.SetFloat("tired", 0.5f);
        runner.Tick(1 / 60f);
        Assert.Equal(2.5f, Degrees(Turn(animator, "Chest"), Quaternion.Identity), 0.2f);

        animator.Play("Aim");
        animator.SetLayerWeight("Arms", 0, seconds: 0.5f);
        Run(runner, 0.25f);
        Assert.Equal(0.5f, animator.GetLayerWeight("Arms"), 0.04f);
        Run(runner, 0.3f);
        Assert.Equal(0, animator.GetLayerWeight("Arms"));
        Assert.True(Degrees(InClip("Idle", "RightUpperArm", animator.NormalizedTime), Turn(animator, "RightUpperArm")) < 0.1f);
        animator.SetLayerWeight("Nope", 1); // only warned about
        Assert.Null(animator.StateOf("Nope"));
    }

    [Fact]
    public void AnAdditiveLayer_AddsToWhateverIsPlaying_AndAHeldPoseAddsFromTheBindPose()
    {
        var (_, animator, runner, _) = Setup("""
            state Run
              clip Run
            layer Kick
              additive
              state Recoil
                clip Recoil
                speed 0
            layer Lean
              additive bind
              mask Spine
              state Held
                clip Aim
            """);
        using var _r = runner;
        animator.Play("Recoil", 0.05f / 0.3f);
        Run(runner, 0.2f);
        var arm = InClip("Run", "RightUpperArm", animator.NormalizedTime);
        Assert.Equal(12, Degrees(arm, Turn(animator, "RightUpperArm") * Quaternion.Conjugate(InClip("Aim", "RightUpperArm", 0))), 0.5f); // recoil, then the lean's arm
        Assert.Equal(3, Degrees(InClip("Run", "Spine", animator.NormalizedTime), Turn(animator, "Spine")), 0.1f);
        Assert.True(Degrees(InClip("Run", "LeftUpperLeg", animator.NormalizedTime), Turn(animator, "LeftUpperLeg")) < 0.1f);
    }

    [Fact]
    public void ATrigger_CanStartSomethingInTwoLayersAtOnce()
    {
        var (_, animator, runner, _) = Setup("""
            param hit trigger
            state Idle
              clip Idle
            state Run
              clip Run
            transition Idle -> Run when hit
            layer Arms
              mask arms
              state Nothing
                none
              state Aim
                clip Aim
              transition Nothing -> Aim when hit
            """);
        using var _r = runner;
        Run(runner, 0.1f);
        animator.SetTrigger("hit");
        Run(runner, 0.3f);
        Assert.Equal(("Run", "Aim", false), (animator.CurrentState, animator.StateOf("Arms"), animator.GetBool("hit")));
    }

    [Fact]
    public void SavingTheController_WhilePlaying_TakesUpTheChange_AndKeepsItsPlace()
    {
        var (_, animator, runner, _) = Setup();
        using var _r = runner;
        animator.SetFloat("speed", 3);
        animator.Play("Aim");
        Run(runner, 0.3f);
        Assert.Equal(10, animator.BonesIn("Arms")); // four of the back and head, three of each arm
        var file = Path.Combine(_dir.Path, "Soldier.animator");
        void Save(string text)
        {
            File.WriteAllText(file, text);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
            AnimatorControllers.Clear();
        }
        Save(Soldier.Replace("mask upper body", "mask left arm"));
        var phase = animator.NormalizedTime;
        runner.Tick(1 / 60f);
        Assert.Equal(("Run", "Aim", 3), (animator.CurrentState, animator.StateOf("Arms"), animator.BonesIn("Arms")));
        Assert.InRange(animator.NormalizedTime, phase, phase + 0.1f);
        // A mistake is said, and what was playing goes on.
        Save(Soldier.Replace("mask upper body", "mask"));
        Run(runner, 0.1f);
        Assert.Contains("has mistakes", animator.Problem);
        Assert.Equal("Run", animator.CurrentState);
    }

    [Fact]
    public void Stopping_StaysStopped()
    {
        var (_, animator, runner, _) = Setup();
        using var _r = runner;
        Run(runner, 0.2f);
        animator.Stop();
        Run(runner, 0.2f);
        Assert.False(animator.IsPlaying);
        Assert.Null(animator.StateOf("Arms"));
    }

    [Fact]
    public void ALongFrame_StepsOverTheEndOfALoop_AndItStillLeaves()
    {
        var (_, animator, runner, _) = Setup("state Aim\n  clip Aim\nstate Run\n  clip Run\ntransition Aim -> Run exit 0.95 fade 0\n");
        using var _r = runner;
        for (var i = 0; i < 9; i++) runner.Tick(0.1f); // at 0.9 of a second
        Assert.Equal("Aim", animator.CurrentState);
        runner.Tick(0.12f);                            // to 0.02 of the next time round
        runner.Tick(0.01f);
        Assert.Equal("Run", animator.CurrentState);
    }

    // ---------------------------------------------------------------- masks and the file

    [Fact]
    public void Masks_NamePartsOfABody_OrBones_WithStrengths()
    {
        var rig = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        string[] Covered(string mask) => [.. rig.Names.Where((_, i) => AnimationMask.Parse(mask, out var no)!.For(rig).Bones[i] > 0)];
        Assert.Equal(["RightUpperArm", "RightLowerArm", "RightHand"], Covered("right arm"));
        Assert.Equal(["Neck", "Head"], Covered("head"));
        Assert.Equal(rig.Count, Covered("upper body").Length + Covered("lower body").Length);
        Assert.Contains("Hips", Covered("lower body"));
        Assert.DoesNotContain("Head", Covered("Upper Body, -head"));
        Assert.DoesNotContain("LeftHand", Covered("-LeftHand"));
        Assert.Contains("Hips", Covered("-LeftHand")); // only taking out starts from everything

        var soft = AnimationMask.Parse("upper body, Spine 0.3, Chest 0.6, arms, \"Tail 1\"", out _)!.For(rig);
        Assert.Equal((0.3f, 0.6f, 1f), (soft.Bones[rig.IndexOf("Spine")], soft.Bones[rig.IndexOf("Neck")], soft.Bones[rig.IndexOf("LeftHand")]));
        Assert.Equal(["Tail 1"], soft.Missing);

        // Called by its part of the body, on a skeleton that names it otherwise.
        var other = ModelRig.Of(Models.Load(Other(OtherHumanoid.Wave))!);
        var hand = AnimationMask.Parse("Left Hand, right lower arm 0.5", out _)!.For(other);
        Assert.Empty(hand.Missing);
        Assert.Equal((1f, 0.5f, 0f), (hand.Bones[other.IndexOf("mixamorig:LeftHandIndex1")], hand.Bones[other.IndexOf("mixamorig:RightHand")], hand.Bones[other.IndexOf("mixamorig:LeftForeArm")]));
    }

    [Theory]
    [InlineData("state A\n  clip Idle\nlayer Top\n  mask upper body\n", "The layer Top needs at least one state", 3)]
    [InlineData("state A\n  none\n", "Only a state in a layer can play nothing", 2)]
    [InlineData("state A\n  clip Idle\nlayer Top\n  weight much\n  state B\n    none\n", "should be a number", 4)]
    [InlineData("param go trigger\nstate A\n  clip Idle\nlayer Top\n  weight go\n  state B\n    none\n", "go is a trigger", 5)]
    [InlineData("state A\n  clip Idle\nlayer Top\n  state B\n    none\n  transition B -> A when true\n", "Unknown state \"A\"", 6)]
    [InlineData("state A\n  clip Idle\nlayer Top\n  colour red\n  state B\n    none\n", "in a layer (it has: mask", 4)]
    public void MistakesInALayer_AreSaid_WithTheirLines(string text, string message, int line)
    {
        var controller = AnimatorController.Parse(text);
        Assert.Contains(controller.Diagnostics, d => d.IsError && d.Line == line && d.Message.Contains(message));
    }

    [Fact]
    public void AMaskNamingABoneTheModelLacks_IsSaid_AndAClipFromAFileKeepsItsName()
    {
        var (_, animator, runner, _) = Setup("state A\n  clip Idle # a comment\nlayer Top\n  mask Tail\n  state B\n    clip Assets/X.glb#Wave\n");
        runner.Dispose();
        Assert.Equal("The Top layer's mask: this model has no Tail.", animator.Check());
        Assert.Equal(["Idle", "Assets/X.glb#Wave"], animator.Loaded!.ClipReferences());
    }

    // ---------------------------------------------------------------- fitting clips to another skeleton

    string Other(params OtherHumanoid.Motion[] motions) => Path.GetRelativePath(_dir.Path, OtherHumanoid.Write(Path.Combine(_dir.Path, "Other.glb"), motions));

    static readonly (string From, string To, string OtherFrom, string OtherTo)[] Limbs =
    [
        ("LeftUpperArm", "LeftLowerArm", "LeftArm", "LeftForeArm"), ("LeftLowerArm", "LeftHand", "LeftForeArm", "LeftHand"),
        ("RightUpperArm", "RightLowerArm", "RightArm", "RightForeArm"), ("RightLowerArm", "RightHand", "RightForeArm", "RightHand"),
        ("LeftUpperLeg", "LeftLowerLeg", "LeftUpLeg", "LeftLeg"), ("LeftLowerLeg", "LeftFoot", "LeftLeg", "LeftFoot"),
        ("RightUpperLeg", "RightLowerLeg", "RightUpLeg", "RightLeg"), ("RightLowerLeg", "RightFoot", "RightLeg", "RightFoot"),
    ];

    [Fact]
    public void AFileOfOnlyAnimations_FromAnotherSkeleton_PlaysOnThisOne_LimbForLimb()
    {
        var file = Other(OtherHumanoid.Wave, OtherHumanoid.Stride);
        Assert.Equal(0, Models.Load(file)!.TriangleCount);
        var found = HumanoidBones.Find(ModelRig.Of(Models.Load(file)!));
        Assert.True(found.IsHumanoid);

        var rig = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        var (mixer, pose) = (new PoseMixer(rig), new ModelPose(rig));
        foreach (var motion in new[] { OtherHumanoid.Wave, OtherHumanoid.Stride })
        {
            var clip = Models.Load(file)!.Clip(motion.Name)!;
            Assert.True(clip.IsFittedTo(rig));
            foreach (var t in new[] { 0f, 0.2f, 0.5f, 0.8f, 1f })
            {
                mixer.Clear();
                mixer.Add(clip, t * clip.Duration, 1);
                mixer.Resolve(pose);
                var world = pose.World();
                Vector3 At(string bone) => world[rig.IndexOf(bone)].Translation;
                foreach (var limb in Limbs)
                {
                    var theirs = Vector3.Normalize(OtherHumanoid.Where(motion, t, limb.OtherTo) - OtherHumanoid.Where(motion, t, limb.OtherFrom));
                    var ours = Vector3.Normalize(At(limb.To) - At(limb.From));
                    // (It faces +Z and this one -Z: half a turn between them.)
                    Assert.True(Vector3.Distance(ours, new Vector3(-theirs.X, theirs.Y, -theirs.Z)) < 0.02f, $"{motion.Name} at {t}: {limb.From} points {ours}, theirs {theirs}");
                }
                for (var i = 0; i < rig.Count; i++) // nothing stretches
                    if (rig.Parent[i] >= 0 && i != rig.IndexOf("Hips")) Assert.Equal(rig.BindPosition[i], pose.Position[i]);
            }
        }
    }

    [Fact]
    public void TravelIsInProportionToTheLegs_AndRootMotionMovesTheObject()
    {
        var file = Other(OtherHumanoid.Stride);
        var (_, animator, runner, _) = Setup(null);
        using var _r = runner;
        (animator.Clip, animator.ApplyRootMotion) = (file, true); // just the file: its only clip
        Run(runner, 0.5f);
        Assert.Null(animator.Problem);
        // Half of 1.6 m on legs of 0.672 m, on legs of 0.8 m, the way this one faces.
        var moved = animator.Entity!.Transform.WorldPosition();
        Assert.Equal(-0.8f * 0.8f / 0.672f, moved.Z, 0.03f);
        Assert.Equal(0, moved.X, 0.001f);
    }

    [Fact]
    public void AStandingPose_KeepsTheFeetOnTheGround_AndTheBackBendsSmoothly()
    {
        var file = Other(new OtherHumanoid.Motion("Bow", 1, _ => new() { ["Spine"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f), ["Spine4"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f) }));
        var rig = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        var (mixer, pose) = (new PoseMixer(rig), new ModelPose(rig));
        mixer.Add(Models.Load(file)!.Clips[0], 0, 1);
        mixer.Resolve(pose);
        Assert.Equal(new ModelPose(rig).PositionOf(rig.IndexOf("LeftFoot")).Y, pose.PositionOf(rig.IndexOf("LeftFoot")).Y, 0.02f);

        // The other way round: a clip bending this one's two back bones, on the back of five.
        var bend = new AnimationClip("Bend", 1, [new BoneTrack("Chest") { RotationTimes = [0], Rotations = [Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.8f)] }]) { Source = rig.Model };
        var other = ModelRig.Of(Models.Load(file)!);
        var (otherMixer, otherPose) = (new PoseMixer(other), new ModelPose(other));
        otherMixer.Add(bend, 0, 1);
        otherMixer.Resolve(otherPose);
        foreach (var bone in new[] { "Spine1", "Spine2", "Spine3", "Spine4" })
        {
            var i = other.IndexOf("mixamorig:" + bone);
            Assert.Equal(float.RadiansToDegrees(0.2f), Degrees(other.BindRotation[i], otherPose.Rotation[i]), 0.5f); // a quarter each
        }
    }

    [Fact]
    public void TheSameSkeletonInAnotherFile_PlaysAsItIs_AndOneOnlyLargerKeepsItsOwnProportions()
    {
        var first = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        var twin = HumanoidModel.Create();
        Assert.False(first.Model.Clip("Run")!.IsFittedTo(ModelRig.Of(twin)));

        var tall = new Model("Tall", [.. twin.Parts.Select(p => p with { Local = p.Local with { Translation = p.Local.Translation * 1.5f } })], twin.Skins);
        var rig = ModelRig.Of(tall);
        var run = first.Model.Clip("Run")!;
        Assert.True(run.IsFittedTo(rig));
        var (mixer, pose) = (new PoseMixer(rig), new ModelPose(rig));
        mixer.Add(run, 0.2f, 1);
        mixer.Resolve(pose);
        Assert.True(Degrees(run.Track("LeftUpperLeg")!.RotationAt(0.2f), pose.Rotation[rig.IndexOf("LeftUpperLeg")]) < 1);
        Assert.Equal(run.Track("Hips")!.PositionAt(0.2f).Y * 1.5f, pose.Position[rig.IndexOf("Hips")].Y, 0.01f);
        Assert.Equal(rig.BindPosition[rig.IndexOf("Chest")], pose.Position[rig.IndexOf("Chest")]);
    }

    [Fact]
    public void ACorrectedBone_IsUsedAtOnce_AndSavedInTheFilesSettings()
    {
        var file = Other(OtherHumanoid.Wave);
        var model = Models.Load(file)!;
        var rig = ModelRig.Of(model);
        Assert.Equal("mixamorig:Head", rig.Names[HumanoidBones.Find(rig).Head]);
        var clip = model.Clips[0];
        var mine = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        var before = clip.BoundTo(mine);
        Models.SetBoneNames(model, new Dictionary<string, string> { ["Head"] = "mixamorig:HeadTop_End", ["LeftHand"] = "" });
        Assert.Equal("mixamorig:HeadTop_End", rig.Names[HumanoidBones.Find(rig).Head]);
        Assert.False(HumanoidBones.Find(rig).IsHumanoid); // no left hand
        Assert.NotSame(before, clip.BoundTo(mine));
        Assert.False(clip.IsFittedTo(mine));

        // Read back with the file, keeping its other settings.
        var settings = Models.BoneSettings(new Dictionary<string, string> { ["scale"] = "2", ["bone.Neck"] = "old" }, model.BoneNames);
        Assert.Equal(["bone.Head", "bone.LeftHand", "scale"], settings.Keys.Order(StringComparer.Ordinal));
        File.WriteAllText(Path.Combine(_dir.Path, file + ".meta"), System.Text.Json.JsonSerializer.Serialize(new { guid = "x", settings }));
        Models.Clear();
        Assert.Equal("mixamorig:HeadTop_End", Models.Load(file)!.BoneNames["Head"]);
    }

    [Fact]
    public void ACharacterModelledInCentimetres_IsTheRightSize_BeforeItIsAnimatedToo()
    {
        var person = HumanoidModel.Create();
        var body = person.Parts[^1].Mesh!;
        var large = new Mesh("Body", [.. body.Positions.Select(p => p * 100)], [.. body.Normals], [.. body.Indices], null, body.Skin);
        var skin = person.Skins[0] with { InverseBind = [.. person.Skins[0].InverseBind.Select(m => Matrix4x4.CreateScale(0.01f) * m)] };
        var model = new Model("Centimetres", [.. person.Parts.SkipLast(1), person.Parts[^1] with { Mesh = large }], [skin], person.Clips);
        var entity = new Entity { Name = "Person" };
        var animator = new Animator { Clip = "Walk" };
        Models.Provide("Centimetres.glb", model);
        entity.Add(new MeshRenderer { Model = "Centimetres.glb" });
        entity.Add(animator);
        Assert.Null(animator.Check()); // as selecting it does
        Assert.Equal(1.8f, BoundingBox.FromPoints(animator.MeshFor(model)!.Positions).Max.Y, 0.1f);
        Assert.True(animator.Preview("Walk", 0.2f));
        animator.StopPreview();
        Assert.Null(animator.Check());
        Assert.Equal(1.8f, BoundingBox.FromPoints(animator.MeshFor(model)!.Positions).Max.Y, 0.1f);
    }

    [Fact]
    public void HelperBones_ArentTakenForTheBody_AndSyntysNamesAreKnown()
    {
        string[] unreal = ["root", "ik_hand_root", "ik_hand_l", "ik_hand_r", "ik_foot_l", "pelvis", "spine_01", "spine_02", "neck_01", "head", "clavicle_l", "upperarm_twist_01_l", "upperarm_l", "lowerarm_l", "hand_l", "thigh_twist_01_l", "thigh_l", "calf_l", "foot_l", "ball_l"];
        var bones = HumanoidBones.Find(ModelRig.Of(new Model("Unreal", [.. unreal.Select(n => new ModelPart(n, null, Matrix4x4.Identity, -1, Vector4.One))])));
        Assert.Equal(("upperarm_l", "hand_l", "thigh_l", "foot_l"), (unreal[bones.LeftUpperArm], unreal[bones.LeftHand], unreal[bones.LeftUpperLeg], unreal[bones.LeftFoot]));
        string[] synty = ["Hips", "Spine_01", "Clavicle_L", "Shoulder_L", "Elbow_L", "Hand_L", "UpperLeg_L", "LowerLeg_L", "Ankle_L", "Ball_L"];
        bones = HumanoidBones.Find(ModelRig.Of(new Model("Synty", [.. synty.Select(n => new ModelPart(n, null, Matrix4x4.Identity, -1, Vector4.One))])));
        Assert.Equal(("Shoulder_L", "Elbow_L", "Ankle_L"), (synty[bones.LeftUpperArm], synty[bones.LeftLowerArm], synty[bones.LeftFoot]));
    }
}
