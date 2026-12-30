using System.Numerics;
using System.Runtime.CompilerServices;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Movement Demo</b> scene from code. Its scripts are <c>MovesCourse.cs</c> beside this, so the test runs the demo itself. Writes only with GEEWIZ_BUILD_MOVESDEMO set.</summary>
[Collection("Prefabs")] // ScriptTypes and Input.Settings are shared
public sealed class MovesDemoSceneBuilder
{
    static readonly Type[] Scripts = [typeof(MovesCourse), typeof(MovesLift), typeof(MovesFigure)];

    [Theory]
    [InlineData(10)]
    [InlineData(24)]
    [InlineData(60)]
    [InlineData(144)]
    [InlineData(400)]
    [InlineData(0)]     // all sorts, with a hitch now and then
    public void TheTour_GetsAllTheWayRound_DoingEverything_WithoutGettingStuck(int rate)
    {
        var previous = Input.Settings;
        try
        {
            ScriptTypes.Set(Scripts);
            Input.Settings = new InputSettings();
            Input.Reset();
            using var session = new GameSession(SceneFile.Copy(Make()));
            var player = session.Scene.All().Single(e => e.Name == "Player");
            var (moves, course, body) = (player.Get<CharacterMovement>()!, player.Get<MovesCourse>()!, player.Get<CharacterController>()!);
            var did = new HashSet<MoveState>();
            var last = (Next: 0, At: 0f);
            var random = new Random(5);
            for (var (time, dt) = (0f, 0f); course.rounds == 0; time += dt)
            {
                if (course.Next != last.Next) last = (course.Next, time);
                Assert.True(time - last.At < 13, $"Stuck at {body.Feet}, {moves.State}, on the way to place {course.Next}; did {string.Join(" ", did)}");
                dt = rate > 0 ? 1f / rate : random.Next(40) == 0 ? .1f : .004f + .02f * random.NextSingle();
                session.Tick(dt);
                did.Add(moves.State);
            }
            Assert.Equal(Enum.GetValues<MoveState>(), did.Order());
        }
        finally
        {
            Input.Settings = previous;
            Input.Reset();
            ScriptTypes.Set([]);
        }
    }

    [Fact]
    public void APlayerFromTheCreateMenu_IsMovedByTheKeys_AndTheCameraFollows()
    {
        var previous = Input.Settings;
        try
        {
            Input.Settings = new InputSettings();
            Input.Reset();
            var editor = new EditorContext();
            foreach (var e in editor.Scenes.Active.All().Where(e => e.Get<Script>() is not null).ToList()) editor.Scenes.Active.Detach(e);
            var made = SceneCommands.CreatePlayer(editor);
            made.Transform.Position = new(0, .95f, 0);
            made.Transform.Rotation = default;
            Assert.True(made.HasTag("Player"));
            var ladder = SceneCommands.CreateLadder(editor);
            Assert.NotNull(ladder.Get<MeshRenderer>());
            Assert.InRange(ladder.Get<MeshRenderer>()!.Mesh().Bounds.Max.Y, 4.8f, 5);
            ladder.Transform.Position = new(50, 0, 0);
            var floor = new Entity { Name = "Floor" };
            (floor.Transform.Position, floor.Transform.Scale) = (new(0, -.5f, 0), new(100, 1, 100));
            floor.Add(Collider.Box());
            editor.Scenes.Active.Attach(floor, null);

            using var session = new GameSession(SceneFile.Copy(editor.Scenes.Active));
            var player = session.Scene.All().Single(e => e.Name == "Player");
            var (moves, body) = (player.Get<CharacterMovement>()!, player.Get<CharacterController>()!);
            Assert.NotNull(moves.Body);
            void Hold(int frames, params string[] keys)
            {
                for (var i = 0; i < frames; i++)
                {
                    var frame = new InputFrame();
                    foreach (var key in keys) frame.Values[key] = 1;
                    Input.Update(frame);
                    session.Tick(1 / 60f);
                }
            }
            Hold(30);
            var from = body.Feet;
            Hold(60, "W");
            Assert.InRange(moves.Speed, 3.4f, 3.6f);
            Assert.InRange(Vector3.Distance(from, body.Feet), 2.8f, 3.6f);
            Hold(60, "W", "Shift");
            Assert.InRange(moves.Speed, 6.3f, 6.6f);
            Hold(3, "W", "Shift", "C");
            Assert.Equal(MoveState.Sliding, moves.State);
            Hold(60);
            Assert.Equal(MoveState.Walking, moves.State);

            // A tap makes a lower jump than a held press.
            float Jump(int held)
            {
                var top = 0f;
                for (var i = 0; i < 90; i++) { Hold(1, i < held ? ["Space"] : []); top = MathF.Max(top, body.Feet.Y); }
                return top;
            }
            var (tap, press) = (Jump(3), Jump(60));
            Assert.InRange(press, 1f, 1.2f);
            Assert.InRange(tap, .2f, .75f);
            var eyes = Camera.MainIn(session.Scene)!.Entity!.Transform.WorldPosition();
            Assert.InRange(Vector3.Distance(eyes, body.Feet), 3, 8);
        }
        finally
        {
            Input.Settings = previous;
            Input.Reset();
        }
    }

    [Fact]
    public void BuildTheMovementDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_MOVESDEMO") is not { Length: > 0 } project) return;
        try
        {
            ScriptTypes.Set(Scripts);
            foreach (var folder in new[] { "Scripts", "Scenes" }) Directory.CreateDirectory(Path.Combine(project, "Assets", folder));
            File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "MovesCourse.cs"), File.ReadAllText(Source()).Replace("#nullable disable\n", ""));
            File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Movement Demo.scene"), SceneFile.Serialize(Make()));
            foreach (var made in new[] { "Scripts/MovesCourse.cs", "Scenes/Movement Demo.scene" })
                Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
        }
        finally { ScriptTypes.Set([]); }
    }

    static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "MovesCourse.cs");

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 colour, float smooth = .3f)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        return r;
    }

    internal static Scene Make()
    {
        var scene = Scene.CreateNatural("Movement Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.8f;

        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        var level = Put("Level", default, Vector3.One, null);
        // A block from one corner to the other.
        Entity Block(string name, Vector3 from, Vector3 to, Vector3 colour, float smooth = .2f) =>
            Put(name, (from + to) / 2, Vector3.Abs(to - from), level, Paint(PrimitiveShape.Cube, colour, smooth), Collider.Box());

        Vector3 floor = new(.36f, .39f, .36f), wall = new(.86f, .55f, .24f), tower = new(.62f, .62f, .6f), tile = new(.32f, .56f, .62f);
        Block("Ground", new(-60, -5, 50), new(60, 0, -53), floor, .1f);
        Block("Ground Beside", new(-60, -5, -53), new(-10, 0, -73), floor, .1f);
        Block("Ground Beside", new(10, -5, -53), new(60, 0, -73), floor, .1f);
        Block("Ground Beyond", new(-60, -5, -73), new(60, 0, -130), floor, .1f);

        for (var i = 0; i < 2; i++) Block("Low Wall", new(-3, 0, -5 - i * 5.5f), new(3, 1, -5.3f - i * 5.5f), wall);
        Block("Beam", new(-3, 1.3f, -19), new(3, 2.6f, -20.2f), wall);
        foreach (var x in new[] { -3.3f, 3f }) Block("Post", new(x, 0, -19), new(x + .3f, 2.6f, -20.2f), tower);
        Block("High Block", new(-3, 0, -27), new(3, 2.9f, -33), tower);
        Block("Middle Tower", new(-3, 0, -42), new(3, 2.9f, -46), tower);
        Block("Tall Tower", new(-3, 0, -46), new(3, 6.9f, -53), tower);
        var lift = Put("Lift", new(0, 2.8f, -34.6f), new(3, .2f, 3), level, Paint(PrimitiveShape.Cube, new(.8f, .24f, .2f), .5f), Collider.Box(), new Rigidbody { IsKinematic = true },
            new MovesLift { by = new(0, 0, -5.8f) });
        var ladder = Put("Ladder", new(0, 2.9f, -45.93f), Vector3.One, level, new Ladder { Height = 4 }, Paint(PrimitiveShape.Cube, new(.75f, .7f, .2f), .5f));
        ladder.Transform.Rotation = new(0, 180, 0);

        Block("Pool Floor", new(-10, -5.5f, -53), new(10, -4.6f, -73), tile, .4f);
        Block("Pool Wall", new(-10, -1.4f, -62.8f), new(10, 1, -63.2f), wall);
        Put("Pool", new(0, -.35f, -63), Vector3.One, level, new Water { Size = new(20, 20), WaveHeight = .05f });

        var course = Put("Course", default, Vector3.One, null);
        foreach (var (how, at) in new (string, Vector3)[]
        {
            ("Run", new(0, 0, -14)), ("Run", new(0, 0, -16)), ("Slide", new(0, 0, -20.7f)), ("Crouch", new(0, 0, -23.6f)), ("Walk", new(-1, 0, -25.6f)), ("Hang", new(.6f, 2.9f, -29)),
            ("Walk", new(0, 2.9f, -32.2f)), ("Ride", new(0, 2.9f, -40)), ("Walk", new(0, 2.9f, -43.6f)), ("Ladder", new(0, 6.9f, -47)), ("Run", new(0, 6.9f, -51.8f)), ("Swim", new(0, 0, -57)),
            ("Dive", new(0, -4.2f, -62)), ("Dive", new(0, -4.2f, -65)), ("Swim", new(0, 0, -69)), ("Walk", new(0, 0, -76)),
        }) Put(how, at, Vector3.One, course);

        var player = Put("Player", new(0, .95f, 3), Vector3.One, null, new CharacterController(), new CharacterMovement { SlideSpeed = 8.5f }, new Collider { Shape = ColliderShape.Capsule, Radius = .35f, Height = 1.8f },
            new Rigidbody { IsKinematic = true }, new Footsteps(), new MovesCourse());
        player.Tags.Add("Player");
        Figure(Put, player);

        var eyes = scene.All().First(e => e.Get<Camera>() is not null);
        eyes.Add(new CameraRig { Target = player, Height = .6f, Distance = 5.5f, Pitch = 14, Yaw = 28, Recentre = 0 });

        var canvas = Put("Screen", default, Vector3.One, null, new Canvas());
        Put("Doing", default, Vector3.One, canvas, new UIText { Anchor = UIAnchor.Top, Offset = new(0, 40), Size = new(900, 80), FontSize = 54, OutlineWidth = 3, OutlineColor = new(0, 0, 0, .7f), Text = "Walking" });
        Put("Help", default, Vector3.One, canvas, new UIText
        {
            Anchor = UIAnchor.Bottom, Offset = new(0, -30), Size = new(1800, 50), FontSize = 27, OutlineWidth = 2, OutlineColor = new(0, 0, 0, .7f),
            Text = "<b><key=Move></b> take over     <b><key=Jump></b> jump, climb, swim up     <b><key=Sprint></b> run     <b><key=Crouch></b> crouch, slide, let go, dive     <b>T</b> watch the tour",
        });
        return scene;
    }

    static void Figure(Func<string, Vector3, Vector3, Entity?, Component[], Entity> put, Entity player)
    {
        Vector3 shirt = new(.2f, .42f, .7f), trousers = new(.17f, .18f, .22f), skin = new(.78f, .56f, .42f);
        Entity Joint(string name, Vector3 at, Entity parent) => put(name, at, Vector3.One, parent, []);
        void Limb(Entity on, float length, float thick, Vector3 colour) => put("Shape", new(0, -length / 2, 0), new(thick, length / 2 + thick * .25f, thick), on, [Paint(PrimitiveShape.Capsule, colour)]);
        var figure = put("Figure", default, Vector3.One, player, [new MovesFigure()]);
        var hips = Joint("Hips", new(0, -.02f, 0), figure);
        put("Torso", new(0, .28f, 0), new(.34f, .33f, .22f), hips, [Paint(PrimitiveShape.Capsule, shirt)]);
        put("Head", new(0, .75f, 0), new(.22f, .27f, .24f), hips, [Paint(PrimitiveShape.Sphere, skin)]);
        put("Nose", new(0, .74f, -.125f), new(.05f), hips, [Paint(PrimitiveShape.Sphere, skin)]);
        foreach (var (side, x) in new[] { ("L", -1f), ("R", 1f) })
        {
            var thigh = Joint($"Thigh {side}", new(x * .1f, 0, 0), hips);
            Limb(thigh, .43f, .16f, trousers);
            var knee = Joint($"Knee {side}", new(0, -.43f, 0), thigh);
            Limb(knee, .42f, .13f, trousers);
            put("Foot", new(0, -.42f, -.06f), new(.1f, .07f, .24f), knee, [Paint(PrimitiveShape.Cube, new(.1f, .1f, .1f))]);
            var arm = Joint($"Arm {side}", new(x * .22f, .5f, 0), hips);
            Limb(arm, .3f, .11f, shirt);
            var elbow = Joint($"Elbow {side}", new(0, -.3f, 0), arm);
            Limb(elbow, .3f, .09f, skin);
        }
    }
}
