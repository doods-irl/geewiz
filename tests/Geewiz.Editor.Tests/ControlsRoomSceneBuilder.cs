using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Controls Demo</b> scene from code. Its script is <c>ControlsRoom.cs</c> beside this, so the test plays the demo itself. Writes only with GEEWIZ_BUILD_CONTROLSDEMO set to a project's folder.</summary>
[Collection("Prefabs")] // ScriptTypes, Input.Settings and SavedGame.Folder are shared
public sealed class ControlsRoomSceneBuilder
{
    [Fact]
    public void TheDemo_IsPlayed_ChangedAndPlayedOn()
    {
        var saves = Directory.CreateTempSubdirectory("geewiz-room-").FullName;
        var previous = Input.Settings;
        try
        {
            ScriptTypes.Set([typeof(ControlsRoom)]);
            Input.Settings = new InputSettings();
            SavedGame.Folder = saves;
            Input.Reset();
            UISystem.Reset();
            using var session = new GameSession(SceneFile.Copy(Make()));
            var scene = session.Scene;
            Entity Named(string name) => scene.All().First(e => e.Name == name);
            void Step(int frames, params string[] held)
            {
                for (var i = 0; i < frames; i++)
                {
                    var frame = new InputFrame();
                    foreach (var key in held) frame.Values[key] = 1;
                    Input.Update(frame);
                    session.Tick(1 / 60f);
                    UISystem.HandlePointer(scene, new(1920, 1080), null, false);
                    UINavigation.Update(scene, new(1920, 1080), 1 / 60f);
                }
            }
            var player = Named("Player").Transform;
            Step(30);
            var from = player.WorldPosition();
            Step(30, "W");
            Assert.True(player.WorldPosition().Z < from.Z - 1.5f, "W walks forward");
            Step(1);
            Step(12, "Space");
            Assert.True(player.WorldPosition().Y > from.Y + 0.5f, "Space jumps");
            Step(90);

            Step(1, "Escape");
            Step(2);
            Assert.True(Named("Controls").Active && !Named("Game").Active, "Pause opens the menu");
            var jump = scene.All().Select(e => e.Get<UIKeyBinding>()).First(b => b is { Action: "Jump", Device: BindingDevice.Keyboard })!;
            jump.Listen();
            Step(2);
            Step(3, "J");
            Step(2);
            Step(1, "Escape");
            Step(12);
            Assert.True(Named("Game").Active, "Escape goes back to the game");
            Assert.Contains("J", Named("Help").Get<UIText>()!.PlainText);
            var y = player.WorldPosition().Y;
            Step(12, "Space");
            Assert.Equal(y, player.WorldPosition().Y, 2);
            Step(2);
            Step(12, "J");
            Assert.True(player.WorldPosition().Y > y + 0.5f, "J jumps now");
            Step(1);
            Step(1, "Mouse Left");
            Assert.Contains(scene.All(), e => e.Name == "Ball");
        }
        finally
        {
            Input.Settings = previous;
            Input.Reset();
            UISystem.Reset();
            ScriptTypes.Set([]);
            SavedGame.DefaultFolder();
            Directory.Delete(saves, recursive: true);
        }
    }

    [Fact]
    public void BuildTheControlsDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_CONTROLSDEMO") is not { Length: > 0 } project) return;
        var previous = Input.Settings;
        try
        {
            ScriptTypes.Set([typeof(ControlsRoom)]);
            Input.Settings = new InputSettings();
            foreach (var folder in new[] { "Scripts", "Scenes" }) Directory.CreateDirectory(Path.Combine(project, "Assets", folder));
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "ControlsRoom.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Controls Demo.scene"), SceneFile.Serialize(Make()));
            foreach (var made in new[] { "Scripts/ControlsRoom.cs", "Scenes/Controls Demo.scene" })
                Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally
        {
            Input.Settings = previous;
            ScriptTypes.Set([]);
        }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "ControlsRoom.cs");

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 colour, float smooth = 0.3f)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        return r;
    }

    static Scene Make()
    {
        var editor = new EditorContext();
        var scene = Scene.CreateNatural("Controls Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.5f;

        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        Put("Ground", new(0, -0.5f, 0), new(40, 1, 40), null, Paint(PrimitiveShape.Cube, new(0.4f, 0.42f, 0.4f), 0.12f), Collider.Box());
        for (var i = 0; i < 5; i++) Put($"Step {i + 1}", new(-6, 0.15f + i * 0.3f, -4 - i * 0.7f), new(3, 0.3f + i * 0.6f, 0.7f), null, Paint(PrimitiveShape.Cube, new(0.6f, 0.58f, 0.53f)), Collider.Box());
        for (var row = 0; row < 4; row++)
            for (var i = 0; i < 4 - row; i++)
                Put("Crate", new(2.6f + i * 0.95f + row * 0.47f, 0.45f + row * 0.9f, -5), new(0.88f), null, Paint(PrimitiveShape.Cube, new Vector3(0.56f, 0.38f, 0.2f) * (0.85f + 0.1f * ((i + row) % 3))), Collider.Box(), new Rigidbody { Mass = 8 });
        Put("Lamp Post", new(0, 0.75f, -6), new(0.16f, 0.75f, 0.16f), null, Paint(PrimitiveShape.Cylinder, new(0.2f, 0.2f, 0.22f)), Collider.Cylinder());
        Put("Lamp", new(0, 1.8f, -6), new(0.7f), null, new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = "Unlit" });
        var player = Put("Player", new(0, 0.95f, 1), Vector3.One, null, new CharacterController(), new ControlsRoom());
        Put("Looks", default, new(0.7f, 0.9f, 0.7f), player, Paint(PrimitiveShape.Capsule, new(0.85f, 0.86f, 0.9f), 0.5f));

        var canvas = Put("Screen", default, Vector3.One, null, new Canvas());
        var game = Put("Game", default, Vector3.One, canvas, new UIMenu { Id = "Game", StartVisible = true, Navigable = false });
        Put("Help", default, Vector3.One, game, new UIText
        {
            Anchor = UIAnchor.Bottom, Offset = new(0, -30), Size = new(1700, 50), FontSize = 28, OutlineWidth = 2, OutlineColor = new(0, 0, 0, 0.7f),
            Text = "<b><key=Jump></b> jump     <b><key=Fire></b> throw     <b><key=Interact></b> change the lamp     <b><key=Pause></b> controls",
        });
        var made = ControlsMenuTemplate.Build(editor, SceneCommands.CreateCanvas(editor), start: false, back: "Game");
        editor.Scenes.Active.Detach(made);
        scene.Attach(made, canvas);
        return scene;
    }
}
