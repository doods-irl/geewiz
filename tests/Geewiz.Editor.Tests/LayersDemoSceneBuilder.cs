using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Builds the sample project's <b>Layers Demo</b> scene from code, with its controllers and the animation file it borrows from another skeleton: one person runs while aiming and reloading, one walks
/// while waving with the other skeleton's arm, one plays the other skeleton's whole wave. Runs only with GEEWIZ_BUILD_LAYERSDEMO set to the project folder to write into; GEEWIZ_LAYERSDEMO_MODEL names another character for them.
/// </summary>
[Collection("Prefabs")] // AnimatorControllers.ProjectRoot is shared
public class LayersDemoSceneBuilder
{
    const string Runner = """
        # Running, aiming and reloading at once: the legs are the base layer's, the arms and back the Arms layer's.
        animator Runner

        state Run
          clip Run

        layer Arms
          mask Spine 0.5, Chest          # the lower back keeps half of the run's sway
          state Aim
            clip Aim
          state Reload
            clip Reload
            once
            event 0.75 MagazineIn
          transition Aim -> Reload exit 0.95 fade 0.15
          transition Reload -> Aim exit 0.98 fade 0.1
        """;

    const string Waver = """
        # The wave comes from a file with nothing but animations in it, made for a skeleton with other names and proportions.
        animator Waver
        param tired float = 1

        state Walk
          clip Walk

        layer Wave
          mask right arm, head 0.6
          state Wave
            clip Assets/Animation/Other Moves.glb#Wave

        layer Breath
          additive                       # added to whatever is playing beneath
          weight tired
          state Breathe
            clip Breathe
        """;

    [Theory]
    [InlineData(1 / 60f)]
    [InlineData(1 / 12f)] // a slow computer
    public void TheRunner_AimsAndReloads_OverAndOver(float step)
    {
        var controller = AnimatorController.Parse(Runner);
        Assert.True(controller.IsValid, string.Join("\n", controller.Diagnostics));
        Assert.True(AnimatorController.Parse(Waver).IsValid);
        using var dir = new TempDir();
        var before = AnimatorControllers.ProjectRoot;
        AnimatorControllers.ProjectRoot = dir.Path;
        AnimatorControllers.Clear();
        try
        {
            File.WriteAllText(Path.Combine(dir.Path, "Runner.animator"), Runner);
            var scene = new Scene { Name = "Demo" };
            var entity = new Entity { Name = "Runner" };
            var animator = new Animator { Controller = "Runner.animator" };
            entity.Add(new MeshRenderer { Model = HumanoidModel.Path });
            entity.Add(animator);
            scene.Attach(entity, null);
            using var runner = new ScriptRunner(scene);
            var states = new List<string>();
            for (var t = 0f; t < 6; t += step)
            {
                runner.Tick(step);
                if (states.LastOrDefault() != animator.StateOf("Arms")) states.Add(animator.StateOf("Arms")!);
                Assert.Equal("Run", animator.CurrentState);
            }
            Assert.Equal(["Aim", "Reload", "Aim", "Reload", "Aim"], states.Take(5));
        }
        finally
        {
            AnimatorControllers.ProjectRoot = before;
            AnimatorControllers.Clear();
        }
    }

    [Fact]
    public void BuildTheLayersDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_LAYERSDEMO") is not { Length: > 0 } project) return;
        var model = Environment.GetEnvironmentVariable("GEEWIZ_LAYERSDEMO_MODEL") is { Length: > 0 } other ? other : HumanoidModel.Path;
        var folder = Path.Combine(project, "Assets", "Animation");
        Directory.CreateDirectory(folder);
        OtherHumanoid.Write(Path.Combine(folder, "Other Moves.glb"), OtherHumanoid.Wave, OtherHumanoid.Stride);
        // (The built-in person's own clips are named by its path when another character plays them.)
        string For(string text) => model == HumanoidModel.Path ? text : System.Text.RegularExpressions.Regex.Replace(text, @"clip (\w+)\s*$", $"clip {HumanoidModel.Path}#$1", System.Text.RegularExpressions.RegexOptions.Multiline);
        File.WriteAllText(Path.Combine(folder, "Runner.animator"), For(Runner) + "\n");
        File.WriteAllText(Path.Combine(folder, "Waver.animator"), For(Waver) + "\n");

        var scene = Scene.CreateDefault("Layers Demo");
        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 15.5f;
        scene.Roots.First(r => r.Name == "Directional Light").Get<Light>()!.Shadows = ShadowMode.Soft;
        Entity Add(string name, Vector3 at, params Component[] components)
        {
            var entity = new Entity { Name = name };
            entity.Transform.Position = at;
            foreach (var c in components) entity.Add(c);
            scene.Attach(entity, null);
            return entity;
        }
        var ground = Add("Ground", new Vector3(0, -0.05f, 0), new MeshRenderer { Shape = PrimitiveShape.Cube, Properties = { ["Color"] = [0.46f, 0.52f, 0.4f, 1] } }, Collider.Box(Vector3.One));
        ground.Transform.Scale = new Vector3(14, 0.1f, 14);
        void Person(string name, float x, float turn, Animator animator) =>
            Add(name, new Vector3(x, 0, 0), new MeshRenderer { Model = model }, animator).Transform.Rotation = new Vector3(0, turn, 0);
        // (The built-in person faces -Z; turned round to face the camera.)
        var facing = model == HumanoidModel.Path ? 180 : 0;
        Person("Runs, Aims and Reloads", -1.5f, facing - 40, new Animator { Controller = "Assets/Animation/Runner.animator" });
        Person("Walks and Waves", 0, facing, new Animator { Controller = "Assets/Animation/Waver.animator" });
        Person("Waves Like the Other", 1.5f, facing + 40, new Animator { Clip = "Assets/Animation/Other Moves.glb#Wave" });

        var camera = scene.Roots.First(r => r.Name == "Main Camera");
        camera.Transform.Position = new Vector3(0, 1.35f, 4.2f);
        camera.Transform.Rotation = new Vector3(-6, 0, 0);
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scenes"));
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Layers Demo.scene"), SceneFile.Serialize(scene));
        foreach (var made in new[] { "Animation/Other Moves.glb", "Animation/Runner.animator", "Animation/Waver.animator", "Scenes/Layers Demo.scene" })
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
    }
}
