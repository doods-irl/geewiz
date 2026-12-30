using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's Light Pictures Demo: a dark hall with one light for each picture. Set GEEWIZ_BUILD_LIGHTPICTURES to a project folder to (re)write it there.</summary>
public sealed class LightPicturesDemoSceneBuilder
{
    [Fact]
    public void BuildTheLightPicturesDemoScene()
    {
        var scene = Make();
        Assert.Equal(7, Lighting.From(scene).Locals.Count(l => l.Picture.Z > 0));
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_LIGHTPICTURES") is not { Length: > 0 } project) return;
        var file = Path.Combine(project, "Assets", "Scenes", "Light Pictures Demo.scene");
        File.WriteAllText(file, SceneFile.Serialize(scene));
        Geewiz.Core.AssetDatabase.EditSettings(file, settings => settings);
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Light Pictures Demo");
        foreach (var root in scene.Roots.ToList()) if (root.Get<Camera>() is null) scene.Detach(root);
        var environment = scene.Environment;
        (environment.Sky, environment.SkyColor, environment.Ambient, environment.AmbientColor, environment.AmbientIntensity) = (SkyMode.Color, new(.004f, .005f, .008f, 1), AmbientMode.Color, new(.16f, .18f, .24f, 1), .25f);
        environment.Clouds = false;
        var camera = scene.All().First(e => e.Get<Camera>() is not null);
        (camera.Transform.Position, camera.Transform.Rotation) = (new(0, 4.2f, 11.5f), new(-9, 0, 0));

        scene.Create("Haze").Add(new Volume { VolumetricFog = new VolumetricFogOverride { Active = true, Density = .035f, Anisotropy = .3f, Intensity = .03f, MaxDistance = 40, BaseHeight = 20 } });

        void Box(string name, Vector3 at, Vector3 size, Vector4 color)
        {
            var e = scene.Create(name);
            (e.Transform.Position, e.Transform.Scale) = (at, size);
            e.Add(new MeshRenderer { Shape = PrimitiveShape.Cube, Shader = "PBR", Color = color, Properties = { ["Smoothness"] = [.35f] } });
        }
        Box("Floor", new(0, -.25f, 0), new(24, .5f, 16), new(.5f, .47f, .43f, 1));
        Box("Wall", new(0, 4, -6), new(24, 9, .5f), new(.72f, .7f, .66f, 1));
        Box("Left Wall", new(-12, 4, 0), new(.5f, 9, 16), new(.6f, .58f, .56f, 1));
        Box("Right Wall", new(12, 4, 0), new(.5f, 9, 16), new(.6f, .58f, .56f, 1));

        void Lamp(LightPicture picture, Vector3 at, Vector3 turn, Vector4 color, float intensity, float angle, float blur = 0)
        {
            var e = scene.Create($"{picture} Light");
            (e.Transform.Position, e.Transform.Rotation) = (at, turn);
            e.Add(new Light { Kind = picture == LightPicture.Stars ? LightType.Point : LightType.Spot, Picture = picture, PictureBlur = blur, Color = color, Intensity = intensity, SpotAngle = angle, Range = 22, Shadows = ShadowMode.None });
        }
        Lamp(LightPicture.Window, new(-7.5f, 6, 2), new(-14, 0, 0), new(1, .82f, .55f, 1), 90, 52);
        Lamp(LightPicture.Blinds, new(-2.6f, 5.5f, 2), new(-12, 0, 0), new(1, .72f, .42f, 1), 80, 46);
        Lamp(LightPicture.Grille, new(2.6f, 5.5f, 2), new(-12, 0, 0), new(.6f, .8f, 1, 1), 80, 42);
        Lamp(LightPicture.Torch, new(7.5f, 5, 2), new(-8, 0, 0), new(1, .95f, .82f, 1), 90, 42);
        Lamp(LightPicture.Leaves, new(-6, 8.5f, 2.5f), new(-90, 0, 0), new(.95f, 1, .75f, 1), 100, 60);
        Lamp(LightPicture.Ripples, new(0, 8.5f, 2.5f), new(-90, 0, 0), new(.45f, .85f, 1, 1), 100, 60);
        Lamp(LightPicture.Stars, new(7, 1.6f, 2.5f), new(0, 20, 0), new(1, .8f, .5f, 1), 14, 0);
        return scene;
    }
}
