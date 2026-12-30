using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Clips made in the editor: their files, the curves between keys, posing by hand, and the built-in person's moves.</summary>
[Collection("Prefabs")]
public sealed class ClipEditingTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly Host.EditorContext _editor = new();
    readonly Entity _person;
    readonly Animator _animator;
    readonly ClipFile _file;
    readonly AnimationEditing _editing;
    readonly ModelRig _rig;

    public ClipEditingTests()
    {
        var root = Host.ProjectSession.Create("Clips", _dir.Path, asArchive: false);
        _editor.Project.Session = Host.ProjectSession.Open(root, Path.Combine(_dir.Path, "cache"));
        Models.ProjectRoot = root;
        ClipFiles.Clear();
        _person = _editor.Scenes.CreateEntity("Person", null, e => { e.Add(new MeshRenderer { Model = HumanoidModel.Path }); e.Add(new Animator()); });
        _animator = _person.Get<Animator>()!;
        _file = new ClipFile { Skeleton = HumanoidModel.Path, Duration = 2 };
        Assert.True(ClipFiles.Save(_file, "Assets/Animation/T.anim", out _));
        _editing = new AnimationEditing(_editor);
        _editing.Open(_animator, _file, null);
        _rig = _editing.Rig!;
    }

    public void Dispose()
    {
        _editing.Close();
        Models.ProjectRoot = null;
        ClipFiles.Clear();
        _dir.Dispose();
    }

    static float Degrees(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(a, b)), 0, 1)) * 180 / MathF.PI;
    static Quaternion About(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
    static ClipKey Key(float time, float degrees, ClipEase ease = ClipEase.Flowing) => new() { Time = time, Turn = About(Vector3.UnitX, degrees), Ease = ease };
    int Bone(string name) => _rig.IndexOf(name);
    string OnDisk => File.ReadAllText(Path.Combine(Models.ProjectRoot!, "Assets/Animation/T.anim"));

    [Fact]
    public void AClipFile_ReadsBackWhatItWrote_AndSaysWhatIsWrongWithABrokenOne()
    {
        var file = new ClipFile { Duration = 1.5f, Loops = false, Skeleton = "Assets/M/A \"b\".fbx", Events = [new(.5f, "Step")] };
        file.Bones.Add(new() { Bone = "Hips", Moves = true, Keys = [new() { Time = 0, Place = new(0, 1, 0) }, new() { Time = 1, Place = new(.25f, 2, -3), Turn = About(Vector3.UnitY, 40), Ease = ClipEase.Hold }] });
        var back = ClipFile.Read(file.Write());
        Assert.Equal(file.Write(), back.Write());
        Assert.Equal((1.5f, false, "Assets/M/A \"b\".fbx"), (back.Duration, back.Loops, back.Skeleton));
        Assert.Equal(ClipEase.Hold, back.Bones[0].Keys[1].Ease);
        Assert.Equal(40, Degrees(Quaternion.Identity, back.Bones[0].Keys[1].Turn), .05f);
        foreach (var bad in new[] { "", "[]", "{}", "{\"duration\": 1, \"bones\": [{\"bone\": \"A\", \"keys\": [{\"at\": 0, \"turn\": [1, 2]}]}]}", "{\"duration\": \"x\", \"bones\": []}" })
            Assert.Throws<InvalidDataException>(() => ClipFile.Read(bad));
    }

    [Fact]
    public void BetweenKeys_EachEaseGoesItsOwnWay_AndThePlayedClipFollows()
    {
        float At(ClipFile f, float t) { var q = f.At(f.Bones[0], t).Turn; return 2 * MathF.Atan2(q.X, q.W) * 180 / MathF.PI; }
        ClipFile With(ClipEase ease, bool loops = false) => new() { Duration = 2, Loops = loops, Bones = [new() { Bone = "A", Keys = [Key(0, 0, ease), Key(1, 40, ease), Key(2, 80, ease)] }] };
        Assert.Equal(10, At(With(ClipEase.Even), .25f), .1f);
        Assert.Equal(0, At(With(ClipEase.Hold), .99f), .01f);
        Assert.Equal(40, At(With(ClipEase.Hold), 1.5f), .01f);
        Assert.Equal(40 * .15625f, At(With(ClipEase.Settling), .25f), .2f);
        Assert.Equal(10, At(With(ClipEase.Flowing), .25f), .3f);                 // evenly spaced keys in a line: straight through

        // Flowing doesn't stop at a key, and in a loop doesn't stop at the ends either.
        var round = new ClipFile { Duration = 1, Bones = [new() { Bone = "A", Keys = [Key(0, 0), Key(.25f, 30), Key(.5f, 0), Key(.75f, -30)] }] };
        Assert.InRange(At(round, .01f) - At(round, .99f), 1.5f, 5);
        Assert.Equal(0, At(round, 1), .01f);
        Assert.Equal(At(round, .875f), -At(round, .125f), .01f);
        foreach (var file in new[] { round, With(ClipEase.Settling), With(ClipEase.Hold), With(ClipEase.Flowing, loops: true) })
            for (var t = 0f; t < file.Duration; t += .013f)
                if (file.Bones[0].Keys[0].Ease != ClipEase.Hold || t % 1 < .99f) Assert.True(Degrees(file.Clip.Track("A")!.RotationAt(t), file.At(file.Bones[0], t).Turn) < .6f, $"{t}");
    }

    [Fact]
    public void AFootMovedByHand_BendsTheLeg_IsAKey_AndIsUndoneAsOneStep()
    {
        _editing.Seek(.5f);
        var from = _editing.PoseNow()!;
        var to = from.PositionOf(Bone("LeftFoot")) + new Vector3(0, .3f, -.2f);
        for (var i = 1; i <= 5; i++) AnimationTools.MoveBone(_editing, from, Bone("LeftFoot"), Vector3.Lerp(from.PositionOf(Bone("LeftFoot")), to, i / 5f));
        _editing.Commit();
        Assert.Equal(["LeftUpperLeg", "LeftLowerLeg", "LeftFoot"], _file.Bones.Select(b => b.Bone));
        Assert.All(_file.Bones, b => Assert.Equal(.5f, Assert.Single(b.Keys).Time));
        var now = _editing.PoseNow()!;
        Assert.True(Vector3.Distance(to, now.PositionOf(Bone("LeftFoot"))) < .002f);
        Assert.True(Degrees(from.WorldRotationOf(Bone("LeftFoot")), now.WorldRotationOf(Bone("LeftFoot"))) < .1f);     // the foot stays level
        Assert.True(now.PositionOf(Bone("LeftLowerLeg")).Z < -.1f);                                                    // and the knee goes forward
        Assert.Contains("LeftLowerLeg", OnDisk);
        // The character shows it.
        Assert.True(Vector3.Distance(to, _animator.Pose!.PositionOf(Bone("LeftFoot"))) < .002f);

        Assert.True(_editor.Undo.Undo());
        Assert.Empty(_file.Bones);
        Assert.DoesNotContain("LeftLowerLeg", OnDisk);
        Assert.True(_editor.Undo.Redo());
        Assert.Equal(3, _file.Bones.Count);
    }

    [Fact]
    public void LoweringTheHips_LeavesTheFeetWhereTheyStand_UnlessToldNotTo()
    {
        var from = _editing.PoseNow()!;
        var (feet, down) = (new[] { "LeftFoot", "RightFoot" }, from.PositionOf(Bone("Hips")) - new Vector3(0, .25f, 0));
        AnimationTools.MoveBone(_editing, from, Bone("Hips"), down);
        var now = _editing.PoseNow()!;
        Assert.True(Vector3.Distance(down, now.PositionOf(Bone("Hips"))) < .001f);
        foreach (var foot in feet) Assert.True(Vector3.Distance(from.PositionOf(Bone(foot)), now.PositionOf(Bone(foot))) < .003f, foot);
        Assert.True(_file.Bone("Hips")!.Moves);
        _editing.Commit();

        _editing.PlantFeet = false;
        AnimationTools.MoveBone(_editing, _editing.PoseNow()!, Bone("Hips"), down - new Vector3(0, .1f, 0));
        Assert.Equal(from.PositionOf(Bone("LeftFoot")).Y - .1f, _editing.PoseNow()!.PositionOf(Bone("LeftFoot")).Y, .003f);
    }

    [Fact]
    public void Keys_MoveStretchRepeatAndGo_AndAKeyDraggedOntoAnotherTakesItsPlace()
    {
        _editing.Change("Set Up", f => f.Bones.Add(new() { Bone = "Head", Keys = [Key(0, 0), Key(.5f, 10), Key(1, 20)] }));
        _editing.Commit();
        var keys = _file.Bones[0].Keys;
        _editing.StretchKeys(keys.ToDictionary(k => k, k => k.Time), 2);
        _editing.Commit();
        Assert.Equal([0, 1, 2], keys.Select(k => k.Time));
        _editing.Keys.Add(keys[1]);
        _editing.MoveKeys(new Dictionary<ClipKey, float> { [keys[1]] = 1 }, 1);
        _editing.Commit();
        Assert.Equal([0f, 2f], keys.Select(k => k.Time));
        Assert.Equal(10, Degrees(Quaternion.Identity, keys[1].Turn), .1f);
        _editing.Seek(.5f);
        _editing.Keys.Clear();
        _editing.Keys.Add(keys[0]);
        _editing.RepeatKeys();
        Assert.Equal([0, .5f, 2], keys.Select(k => k.Time));
        _editing.DeleteKeys();
        Assert.Equal([0f, 2f], keys.Select(k => k.Time));
        _editing.SetDuration(1, stretch: true);
        _editing.Commit();
        Assert.Equal((1f, 1f), (_file.Duration, keys[^1].Time));
        for (var i = 0; i < 6; i++) Assert.True(_editor.Undo.Undo());
        Assert.Empty(_file.Bones);
    }

    [Fact]
    public void ACopiedPose_PastesFlipped_AndFlippingTwiceIsTheSamePose()
    {
        var walk = _animator.ClipNamed("Walk")!;
        var pose = AnimationEditing.PoseAt(_rig, walk, .2f);
        var flipped = AnimationEditing.PoseAt(_rig, walk, .2f);
        PoseMirror.Flip(flipped);
        foreach (var (a, b) in new[] { ("LeftFoot", "RightFoot"), ("RightHand", "LeftHand"), ("Head", "Head") })
            Assert.True(Vector3.Distance(pose.PositionOf(Bone(a)) * new Vector3(-1, 1, 1), flipped.PositionOf(Bone(b))) < .002f, a);
        PoseMirror.Flip(flipped);
        for (var i = 0; i < 19; i++) Assert.True(Vector3.Distance(pose.PositionOf(i), flipped.PositionOf(i)) < .002f);

        _editing.Keep("Pose", pose, Enumerable.Range(0, 19));
        _editing.CopyPose();
        _editing.Seek(1);
        _editing.PastePose(flipped: true);
        Assert.Equal(pose.PositionOf(Bone("LeftFoot")).Z, _editing.PoseNow()!.PositionOf(Bone("RightFoot")).Z, .002f);

        // The names of other tools' skeletons pair up as well.
        var parts = new[] { "root", "arm_l", "arm_r", "mixamorig:LeftLeg", "mixamorig:RightLeg", "Bip L Foot", "Bip R Foot", "control" }.Select(n => new ModelPart(n, null, Matrix4x4.Identity, -1, Vector4.One)).ToList();
        Assert.Equal([0, 2, 1, 4, 3, 6, 5, 7], PoseMirror.Partners(ModelRig.Of(new Model("M", parts))));
    }

    [Fact]
    public void ACopyOfARecordedClip_HasFewKeys_AndMovesTheSame()
    {
        foreach (var name in new[] { "Walk", "Run", "Vault", "Swim" })
        {
            var clip = _animator.ClipNamed(name)!;
            var copy = ClipFile.From(clip, _rig, HumanoidModel.Path);
            Assert.Equal(name != "Vault", copy.Loops);
            Assert.Equal(clip.Events, copy.Events);
            var had = clip.Tracks.Sum(t => t.Rotations.Length);
            Assert.True(copy.Bones.Sum(b => b.Keys.Count) < had / 2, $"{name}: {copy.Bones.Sum(b => b.Keys.Count)} of {had}");
            for (var t = 0f; t < clip.Duration; t += .031f)
            {
                var (a, b) = (AnimationEditing.PoseAt(_rig, clip, t), AnimationEditing.PoseAt(_rig, copy.Clip, t));
                for (var i = 0; i < 19; i++) Assert.True(Vector3.Distance(a.PositionOf(i), b.PositionOf(i)) < .04f, $"{name} at {t}: {_rig.Names[i]} off by {Vector3.Distance(a.PositionOf(i), b.PositionOf(i))}");
            }
        }
    }

    [Fact]
    public void AnAnimatorPlaysAClipFile_AloneAndInAController_AndItsEventsAreHeard()
    {
        _editing.Change("Nod", f => { f.Bones.Add(new() { Bone = "Head", Keys = [Key(0, 0), Key(1, -30), Key(2, 0)] }); f.Events.Add(new(1.2f, "Nodded")); });
        _editing.Commit();
        _editing.Close();
        _animator.Clip = "Assets/Animation/T.anim";
        Assert.Null(_animator.Check());
        Assert.Contains("Assets/Animation/T.anim", _animator.ClipNames());
        var (scene, person) = (_editor.Scenes.Active, _person);
        var heard = new ClipEars();
        person.Add(heard);
        using (var runner = new ScriptRunner(scene))
        {
            for (var i = 0; i < 60; i++) runner.Tick(1 / 60f);
            Assert.Equal(30, Degrees(Quaternion.Identity, person.Get<Animator>()!.Pose!.Rotation[Bone("Head")]), 1);
            Assert.Empty(heard.Heard);
            for (var i = 0; i < 30; i++) runner.Tick(1 / 60f);
            Assert.Equal(["Nodded"], heard.Heard);
        }
        var controller = AnimatorController.Parse("animator A\ndefault S\nstate S\n  clip \"Assets/Animation/T.anim\"\n", "A", "A.animator");
        Assert.True(controller.IsValid);
        Assert.Equal(["Assets/Animation/T.anim"], controller.ClipReferences());
    }

    [Fact]
    public void ThePanel_ShowsClips_CopiesABuiltInOne_AndPlaysIt()
    {
        var host = new Host.Extensions.ExtensionHost(_editor);
        host.LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        _editing.Close();
        _animator.Clip = "Walk";
        _editor.Selection.Select(_person);
        var panel = (AnimationPanel)_editor.Panels.Open(AnimationPanel.Id);
        var gui = new FakeGui();
        panel.OnGui(gui);
        Assert.Contains("Copy to Edit", gui.Drawn);
        gui = new FakeGui();
        gui.Click.Add("Copy to Edit");
        panel.OnGui(gui);
        gui = new FakeGui();
        panel.OnGui(gui);
        var editing = panel.Editing;
        Assert.Equal("Assets/Animation/Walk.anim", editing.File?.Path);
        Assert.True(editing.CanPose);
        Assert.Equal("Walk", _animator.Clip);       // it goes on playing what it did
        Assert.Contains("Use It", gui.Drawn);
        panel.OnClose();
        Assert.Null(AnimationEditing.Current);
    }

    // ---------------------------------------------------------------- the built-in moves

    [Fact]
    public void WalkingAndRunning_KeepTheFootOnTheGround_WhereItWasPut()
    {
        foreach (var (name, pace, slack) in new[] { ("Walk", 1.4f, .03f), ("Jog", 3.5f, .05f), ("Run", 6.5f, .07f) })
        {
            var clip = _animator.ClipNamed(name)!;
            Vector3? put = null;
            var (stood, slid) = (0, 0f);
            for (var i = 0; i < 60; i++)
            {
                var t = i / 60f * clip.Duration;
                var pose = AnimationEditing.PoseAt(_rig, clip, t);
                var toe = pose.PositionOf(Bone("LeftToes")) with { X = 0 };
                foreach (var foot in new[] { "LeftToes", "RightToes" }) Assert.True(pose.PositionOf(Bone(foot)).Y > -.06f, $"{name}: {foot} {pose.PositionOf(Bone(foot)).Y} under the ground at {t}");
                if (toe.Y > .05f) { put = null; continue; }
                var ground = toe.Z - pace * t;                 // the body goes to -Z at its pace, so what stands still goes back
                put ??= new(0, 0, ground);
                stood++;
                slid = MathF.Max(slid, MathF.Abs(ground - put.Value.Z));
            }
            Assert.True(stood > 8, $"{name}: {stood}");
            Assert.True(slid < slack, $"{name} slid {slid}");
        }
    }

    [Fact]
    public void EveryMoveOfACharacterMovement_HasAStateWithAClip_AndLoopsMeet()
    {
        var controller = AnimatorControllers.Find(HumanoidMoves.Controller)!;
        Assert.True(controller.IsValid, string.Join("\n", controller.Diagnostics));
        foreach (var state in Enum.GetValues<MoveState>()) Assert.True(controller.ParamIndex(state.ToString()) >= 0, $"{state}");
        foreach (var clip in controller.ClipReferences()) Assert.NotNull(_animator.ClipNamed(clip));
        foreach (var state in controller.States.Where(s => s.Loop))
            foreach (var clip in (state.Clip is { } one ? [one] : state.Blend.Select(b => b.Clip)).Select(c => _animator.ClipNamed(c)!))
                foreach (var track in clip.Tracks) Assert.True(Degrees(track.Rotations[0], track.Rotations[^1]) < .5f, $"{clip.Name} {track.Bone}");
        // Nothing jerks: no bone turns more than so far in a sixtieth of a second.
        foreach (var clip in _animator.Clips.Where(c => c.Name is not ("Recoil" or "Reload")))
            foreach (var track in clip.Tracks)
                for (var t = 0f; t + 1 / 60f < clip.Duration; t += 1 / 60f) Assert.True(Degrees(track.RotationAt(t), track.RotationAt(t + 1 / 60f)) < 48, $"{clip.Name} {track.Bone} at {t}: {Degrees(track.RotationAt(t), track.RotationAt(t + 1 / 60f))}");
    }
}

public sealed class ClipEars : Script
{
    public readonly List<string> Heard = [];
    void OnAnimationEvent(string name) => Heard.Add(name);
}
