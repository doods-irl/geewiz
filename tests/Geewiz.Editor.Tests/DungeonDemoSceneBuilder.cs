using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's Dungeon Demo: its script makes the dungeon when it starts. Set GEEWIZ_BUILD_DUNGEONDEMO to a project folder to (re)write it there.</summary>
public sealed class DungeonDemoSceneBuilder
{
    [Fact]
    public void BuildTheDungeonDemoScene()
    {
        var scene = Make();
        Assert.Single(scene.All().Where(e => e.Get<GridMover>() is { Sight: > 0 }));
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_DUNGEONDEMO") is not { Length: > 0 } project) return;
        var file = Path.Combine(project, "Assets", "Scenes", "Dungeon Demo.scene");
        File.WriteAllText(file, SceneFile.Serialize(scene));
        Geewiz.Core.AssetDatabase.EditSettings(file, settings => settings);
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Dungeon Demo");
        foreach (var root in scene.Roots.ToList()) if (root.Get<Camera>() is null) scene.Detach(root);
        var environment = scene.Environment;
        (environment.Sky, environment.SkyColor, environment.Ambient, environment.AmbientColor, environment.AmbientIntensity, environment.Clouds) =
            (SkyMode.Color, new(.006f, .007f, .011f, 1), AmbientMode.Color, new(.3f, .34f, .46f, 1), .5f, false);
        var camera = scene.All().First(e => e.Get<Camera>() is not null);
        (camera.Transform.Position, camera.Transform.Rotation) = (new(0, 11, 6.5f), new(-59, 0, 0));

        var board = scene.Create("Dungeon");
        board.Add(new Grid
        {
            Columns = 44, Rows = 32,
            Palette =
            [
                new() { Name = "Floor", Color = new(.5f, .46f, .42f, 1), Thickness = .1f },
                new() { Name = "Wall", Color = new(.42f, .43f, .5f, 1), Thickness = 1, Walkable = false, BlocksSight = true },
                new() { Name = "Corridor", Color = new(.38f, .36f, .36f, 1), Thickness = .1f },
                new() { Name = "Door", Color = new(.62f, .36f, .16f, 1), Thickness = .14f, BlocksSight = true, MoveCost = 2 },
            ],
        });
        board.Add(new GridVeil());
        board.Add(new MissingScript("GridDungeon", System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone()));

        void Part(Entity on, string name, PrimitiveShape shape, Vector3 place, Vector3 size, Vector4 color)
        {
            var e = scene.Create(name, on);
            (e.Transform.Position, e.Transform.Scale) = (place, size);
            e.Add(new MeshRenderer { Shape = shape, Shader = "PBR", Color = color });
        }
        void Piece(string name, Vector4 paint, GridMover mover, Light? light)
        {
            var piece = scene.Create(name);
            mover.On = null;
            piece.Add(mover);
            Part(piece, "Body", PrimitiveShape.Capsule, new(0, .42f, 0), new(.36f, .38f, .36f), paint);
            Part(piece, "Head", PrimitiveShape.Sphere, new(0, .9f, 0), new(.34f), paint);
            Part(piece, "Nose", PrimitiveShape.Cube, new(0, .9f, -.18f), new(.08f, .08f, .16f), new(.95f, .6f, .15f, 1));
            if (light is null) return;
            var lamp = scene.Create("Lamp", piece);
            lamp.Transform.Position = new(0, 2.2f, 0);
            lamp.Add(light);
        }
        Piece("Hero", new(.95f, .93f, .86f, 1), new() { Speed = 4.5f, Hop = .15f, Sight = 7 }, new Light { Kind = LightType.Point, Color = new(1, .72f, .42f, 1), Intensity = 9, Range = 12 });
        for (var i = 1; i <= 6; i++) Piece($"Guard {i}", new(.75f, .12f, .1f, 1), new() { Speed = 2, Hop = .1f }, new Light { Kind = LightType.Point, Color = new(1, .25f, .15f, 1), Intensity = 1.2f, Range = 4, Shadows = ShadowMode.None });

        var exit = scene.Create("Way Out");
        exit.Add(new GridMover { Speed = 0, InTheWay = false });
        Part(exit, "Marker", PrimitiveShape.Cylinder, new(0, .04f, 0), new(.7f, .04f, .7f), new(1, .78f, .2f, 1));
        var glow = scene.Create("Glow", exit);
        glow.Transform.Position = new(0, .8f, 0);
        glow.Add(new Light { Kind = LightType.Point, Color = new(1, .8f, .3f, 1), Intensity = 2.5f, Range = 4, Shadows = ShadowMode.None });

        var screen = scene.Create("Screen");
        screen.Add(new Canvas());
        scene.Create("Help", screen).Add(new UIText { Text = "Click where to go. Find the gold marker. Space makes another level.", Anchor = UIAnchor.Bottom, Offset = new(0, -40), Size = new(1500, 40), FontSize = 24 });
        scene.Create("Says", screen).Add(new UIText { Text = "", Anchor = UIAnchor.Top, Offset = new(0, 40), Size = new(1200, 50), FontSize = 30 });
        return scene;
    }
}
