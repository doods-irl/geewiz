using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Dance Demo</b> scene from code: the built-in person's moves side by side, and one dancing to a clip made of keys. Writes into the project named by GEEWIZ_BUILD_ANIMDEMO.</summary>
[Collection("Prefabs")]
public class AnimationDemoSceneBuilder
{
    const string Dance = "Assets/Animation/Dance.anim";

    static readonly string[][] Rows =
    [
        ["Idle", "Walk", "Jog", "Run", "CrouchIdle", "CrouchWalk", "Slide"],
        ["Hang", "ShimmyRight", "ClimbUp", "Vault", "LadderUp", "Jump", "Fall"],
        ["TreadWater", "Swim", "Dive", "Land", "Wave"],
    ];

    [Fact]
    public void TheDemo_Plays_AndTheDanceKeepsItsFeetOnTheFloor()
    {
        var file = MakeDance();
        var rig = ModelRig.Of(Models.Load(HumanoidModel.Path)!);
        Assert.InRange(file.Bones.Sum(b => b.Keys.Count), 40, 160);
        for (var t = 0f; t < file.Duration; t += .05f)
        {
            var pose = AnimationEditing.PoseAt(rig, file.Clip, t);
            var feet = MathF.Min(pose.PositionOf(rig.IndexOf("LeftToes")).Y, pose.PositionOf(rig.IndexOf("RightToes")).Y);
            Assert.InRange(feet, -.03f, .09f);
        }
        var scene = Make();
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 90; i++) runner.Tick(1 / 60f);
        foreach (var animator in scene.All().Select(e => e.Get<Animator>()).OfType<Animator>().Where(a => a.Clip != Dance)) Assert.True(animator.Problem is null && animator.IsPlaying, animator.Clip);
    }

    [Fact]
    public void WriteDemo()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_ANIMDEMO") is not { Length: > 0 } project) return;
        var file = Path.Combine(project, Dance);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, MakeDance().Write());
        SceneFile.Save(Make(), Path.Combine(project, "Assets/Scenes/Dance Demo.scene"));
        foreach (var made in new[] { Dance, "Assets/Scenes/Dance Demo.scene" }) Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, made), settings => settings);
    }

    /// <summary>Posed as one would by hand: the hips and hands put somewhere at a few moments, the other side by flipping, and the rest left to the curves.</summary>
    static ClipFile MakeDance()
    {
        var editor = new Host.EditorContext();
        var person = editor.Scenes.CreateEntity("Dancer", null, e => { e.Add(new MeshRenderer { Model = HumanoidModel.Path }); e.Add(new Animator()); });
        var file = new ClipFile { Skeleton = HumanoidModel.Path, Duration = 2 };
        var editing = new AnimationEditing(editor);
        editing.Open(person.Get<Animator>()!, file, null);
        var rig = editing.Rig!;
        int Bone(string name) => rig.IndexOf(name);
        void Move(string bone, Vector3 by) { var pose = editing.PoseNow()!; AnimationTools.MoveBone(editing, pose, Bone(bone), pose.PositionOf(Bone(bone)) + by); }
        void Turn(string bone, Vector3 degrees) => AnimationTools.TurnBone(editing, editing.PoseNow()!, Bone(bone), Maths.Euler(degrees));

        // On one leg with that hip out, an arm up; then low in the middle; then both again on the other side.
        Move("LeftFoot", new(-.12f, 0, 0));
        Move("RightFoot", new(.12f, 0, 0));
        editing.KeyPose();
        Move("Hips", new(-.13f, -.1f, 0));
        Turn("Chest", new(0, 14, 9));
        Move("LeftHand", new(-.24f, .95f, -.12f));
        Move("RightHand", new(-.12f, .3f, -.26f));
        Turn("Head", new(6, 16, 0));
        editing.KeyPose();
        editing.CopyPose();
        editing.Seek(1);
        editing.PastePose(flipped: true);
        foreach (var (time, flipped) in new[] { (.5f, false), (1.5f, true) })
        {
            editing.Seek(time);
            var pose = editing.PoseNow()!;
            AnimationTools.MoveBone(editing, pose, Bone("Hips"), new(0, .74f, .04f));
            pose = editing.PoseNow()!;
            AnimationTools.TurnBone(editing, pose, Bone("Spine"), Maths.Euler(-14, 0, 0));
            foreach (var (hand, side) in new[] { ("LeftHand", -1f), ("RightHand", 1f) }) { pose = editing.PoseNow()!; AnimationTools.MoveBone(editing, pose, Bone(hand), new(side * .42f, 1.05f, -.24f)); }
            editing.KeyPose();
        }
        file.Events.Add(new(.5f, "Beat"));
        file.Events.Add(new(1.5f, "Beat"));
        editing.Close();
        file.Changed();
        return file;
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Dance Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 10;
        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        MeshRenderer Paint(PrimitiveShape shape, Vector3 c, float smooth = .3f) => new() { Shape = shape, Shader = "PBR", Properties = { ["Color"] = [c.X, c.Y, c.Z, 1], ["Smoothness"] = [smooth] } };
        Put("Floor", new(0, -.5f, 0), new(24, 1, 20), null, Paint(PrimitiveShape.Cube, new(.38f, .4f, .44f), .35f), Collider.Box());
        Entity Person(string name, Vector3 at, float turn, string clip, Vector3 colour)
        {
            var look = new MeshRenderer { Model = HumanoidModel.Path, Shader = "PBR", Properties = { ["Color"] = [colour.X, colour.Y, colour.Z, 1], ["Smoothness"] = [.35f] } };
            var person = Put(name, at, Vector3.One, null, look, new Animator { Clip = clip });
            person.Transform.Rotation = new(0, turn, 0);
            return person;
        }
        for (var r = 0; r < Rows.Length; r++)
            for (var i = 0; i < Rows[r].Length; i++)
            {
                var hue = (r * 7 + i) / 19f * MathF.Tau;
                var colour = new Vector3(.5f + .3f * MathF.Cos(hue), .5f + .3f * MathF.Cos(hue - 2.1f), .5f + .3f * MathF.Cos(hue + 2.1f));
                Person(Rows[r][i], new((i - (Rows[r].Length - 1) / 2f) * 2.2f, 0, -r * 3.2f - 2.4f), 125, Rows[r][i], colour);
            }
        Put("Stage", new(0, .1f, 1.6f), new(2.6f, .2f, 2.6f), null, Paint(PrimitiveShape.Cylinder, new(.75f, .55f, .2f), .6f));
        Person("Dancer", new(0, .2f, 1.6f), 180, Dance, new(.95f, .62f, .22f));
        var eyes = scene.All().First(e => e.Get<Camera>() is not null);
        (eyes.Transform.Position, eyes.Transform.Rotation) = (new(0, 3.6f, 8.6f), new(-15, 0, 0));
        return scene;
    }
}
