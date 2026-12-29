using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Timeline Demo</b> scene and its timeline from code. Writes only with GEEWIZ_BUILD_TIMELINEDEMO=&lt;project folder&gt;.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot is shared
public sealed class TimelineDemoSceneBuilder
{
    const string File_ = "Assets/Timelines/Vault Opens.asset";

    [Fact]
    public void TheVaultOpens()
    {
        var (scene, asset) = Make();
        Assert.All(asset.Tracks, t => Assert.NotNull(TimelineSetting.Find(scene.All().Single(e => e.Name == t.Target), t.Path)));
        using var session = new GameSession(scene);
        Entity Named(string name) => session.Scene.All().First(e => e.Name == name);
        session.Tick(1 / 60f);
        var (shut, dark) = (Named("Left Door").Transform.Position.X, Named("Vault Light").Get<Light>()!.Intensity);
        for (var i = 0; i < 60 * 5; i++) session.Tick(1 / 60f);
        Assert.True(Named("Left Door").Transform.Position.X < shut - 1.2f);
        Assert.True(Named("Vault Light").Get<Light>()!.Intensity > dark + 5);
        Assert.True(Named("Treasure").Transform.Position.Y > 1.2f);
    }

    [Fact]
    public void BuildTheTimelineDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_TIMELINEDEMO") is not { Length: > 0 } project) return;
        var before = DataAssets.ProjectRoot;
        try
        {
            DataAssets.ProjectRoot = project;
            var (scene, asset) = Make();
            Assert.True(DataAssets.Save(asset, File_, out var error), error);
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Timeline Demo.scene"), SceneFile.Serialize(scene));
            foreach (var made in new[] { "Timelines/Vault Opens.asset", "Scenes/Timeline Demo.scene" })
                Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally { DataAssets.ProjectRoot = before; }
    }

    static (Scene, TimelineAsset) Make()
    {
        var scene = Scene.CreateNatural("Timeline Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 17.6f;
        Vector3 stone = new(.42f, .43f, .47f), steel = new(.3f, .34f, .4f), gold = new(1, .72f, .25f);

        Entity Put(string name, Vector3 at, Vector3 size, Vector3 colour, float smooth = .25f, float metal = 0, PrimitiveShape shape = PrimitiveShape.Cube)
        {
            var renderer = new MeshRenderer { Shape = shape, Shader = "PBR" };
            renderer.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            renderer.Properties["Smoothness"] = [smooth];
            renderer.Properties["Metallic"] = [metal];
            var entity = new Entity { Name = name };
            entity.Add(renderer);
            (entity.Transform.Position, entity.Transform.Scale) = (at, size);
            scene.Attach(entity, null);
            return entity;
        }
        Put("Ground", new(0, -.5f, 0), new(40, 1, 40), new(.36f, .36f, .37f));
        Put("Wall Left", new(-4.25f, 2, 0), new(5.5f, 4, 1), stone);
        Put("Wall Right", new(4.25f, 2, 0), new(5.5f, 4, 1), stone);
        Put("Lintel", new(0, 3.5f, 0), new(3, 1, 1), stone);
        Put("Vault Back", new(0, 2, -5), new(6, 4, .5f), stone);
        Put("Vault Roof", new(0, 4.15f, -2.4f), new(14, .3f, 5.8f), stone);
        Put("Vault Side L", new(-2.8f, 2, -2.6f), new(.4f, 4, 4.4f), stone);
        Put("Vault Side R", new(2.8f, 2, -2.6f), new(.4f, 4, 4.4f), stone);
        for (var i = -1; i <= 1; i += 2)
        {
            Put("Pillar", new(i * 2.1f, 2, .7f), new(.6f, 4, .5f), stone * 1.25f);
            Put("Pillar Foot", new(i * 2.1f, .2f, .75f), new(.9f, .4f, .8f), stone * 1.25f);
            Put("Pillar Head", new(i * 2.1f, 3.9f, .75f), new(.9f, .3f, .8f), stone * 1.25f);
        }
        Put("Left Door", new(-.75f, 1.5f, .1f), new(1.5f, 3, .25f), steel, .55f, .9f);
        Put("Right Door", new(.75f, 1.5f, .1f), new(1.5f, 3, .25f), steel, .55f, .9f);
        Put("Pedestal", new(0, .45f, -2.6f), new(1, .9f, 1), stone * 1.3f);
        Put("Treasure", new(0, 1.15f, -2.6f), new(.55f), gold, .8f, 1, PrimitiveShape.Sphere);
        var lamp = new Entity { Name = "Vault Light" };
        lamp.Add(new Light { Kind = LightType.Point, Color = new(1, .75f, .4f, 1), Intensity = 0, Range = 14 });
        lamp.Transform.Position = new(0, 3.3f, -2.2f);
        scene.Attach(lamp, null);
        var volume = scene.Active<Volume>().First();
        (volume.Cavity.Active, volume.Cavity.Ridge, volume.Cavity.Valley) = (true, .6f, .7f);
        var camera = scene.Active<Camera>().Single().Entity!;
        (camera.Name, camera.Transform.Position, camera.Transform.Rotation) = ("Main Camera", new(4, 2.6f, 9), new(-6, 22, 0));

        static TimelineKey At(float time, Vector3 v, TimelineEase ease = TimelineEase.Smooth) => new() { Time = time, Value = new(v, 0), Ease = ease };
        static TimelineTrack Track(string target, string setting, params TimelineKey[] keys) => new() { Target = target, Setting = setting, Keys = [.. keys] };
        var asset = new TimelineAsset
        {
            Duration = 8,
            Tracks =
            [
                Track("Main Camera", "Transform.Position", At(0, new(4, 2.6f, 9)), At(5, new(.4f, 1.8f, 5)), At(8, new(0, 1.7f, 3.4f))),
                Track("Main Camera", "Transform.Rotation", At(0, new(-6, 22, 0)), At(5, new(-2, 3, 0)), At(8, Vector3.Zero)),
                Track("Left Door", "Transform.Position", At(1, new(-.75f, 1.5f, .1f), TimelineEase.Overshoot), At(3, new(-2.2f, 1.5f, .1f))),
                Track("Right Door", "Transform.Position", At(1, new(.75f, 1.5f, .1f), TimelineEase.Overshoot), At(3, new(2.2f, 1.5f, .1f))),
                Track("Vault Light", "Light.Intensity", At(1.4f, Vector3.Zero, TimelineEase.EaseIn), At(3.2f, new(140, 0, 0)), At(8, new(180, 0, 0))),
                Track("Vault Light", "Light.Color", new TimelineKey { Time = 3, Value = new(1, .75f, .4f, 1) }, new TimelineKey { Time = 7, Value = new(1, .5f, .25f, 1) }),
                Track("Treasure", "Transform.Position", At(3, new(0, 1.15f, -2.6f)), At(4.6f, new(0, 1.75f, -2.6f)), At(6.2f, new(0, 1.55f, -2.6f)), At(8, new(0, 1.75f, -2.6f))),
            ],
        };
        var director = new Entity { Name = "Opening" };
        director.Add(new Timeline { Asset = asset });
        scene.Attach(director, null);
        return (scene, asset);
    }
}
