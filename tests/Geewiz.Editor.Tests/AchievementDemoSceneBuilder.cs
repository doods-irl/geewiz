using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Achievements Demo</b>: shells, a hill, a bell and a secret, with no script. Writes into the project named by GEEWIZ_BUILD_ACHIEVEMENTS.</summary>
[Collection("Platform")]
public sealed class AchievementDemoSceneBuilder
{
    static PlatformSettings Settings() => new()
    {
        GameId = "SampleProject",
        Achievements =
        [
            new() { Id = "SHELL_SEEKER", Name = "Shell Seeker", Description = "Find all six shells", Goal = 6, Stat = "Shells", Icon = "Assets/UI/Achievements/Shell.png" },
            new() { Id = "ON_TOP", Name = "On Top of It", Description = "Stand on the highest block", Icon = "Assets/UI/Achievements/Peak.png" },
            new() { Id = "RING_RING", Name = "Anybody Home?", Description = "Ring the bell", Icon = "Assets/UI/Achievements/Bell.png" },
            new() { Id = "NOSY", Name = "Nosy", Description = "Look behind the wall", Hidden = true, Icon = "Assets/UI/Achievements/Eye.png" },
        ],
    };

    [Fact]
    public void EveryOneCanBeEarned()
    {
        using var dir = new TempDir();
        var previous = PlatformSettings.Current;
        try
        {
            PlatformSettings.Current = Settings();
            Platform.Use(new LocalPlatform(PlatformSettings.Current, dir.Path));
            using var session = new GameSession(SceneFile.Copy(Make()));
            session.Tick(1 / 30f);
            var player = session.Scene.All().First(e => e.HasTag("Player"));
            void GoTo(Vector3 place)
            {
                player.Transform.Position = place;
                for (var i = 0; i < 12; i++) session.Tick(1 / 30f);
            }
            foreach (var shell in session.Scene.All().Where(e => e.Name == "Shell").ToList()) GoTo(shell.Transform.WorldPosition());
            Assert.DoesNotContain(session.Scene.All(), e => e.Name == "Shell");
            foreach (var place in new[] { "Top", "Behind the Wall" }) GoTo(session.Scene.All().First(e => e.Name == place).Transform.WorldPosition());
            Assert.True(session.Scene.All().First(e => e.Name == "Bell").Get<Usable>()!.Use(player));
            Assert.All(Achievements.All, a => Assert.True(a.Unlocked, a.Id));
        }
        finally
        {
            Platform.Use(null);
            PlatformSettings.Current = previous;
            Toasts.Clear();
        }
    }

    [Fact]
    public void BuildTheAchievementsDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_ACHIEVEMENTS") is not { Length: > 0 } project) return;
        var pictures = Path.Combine(project, "Assets", "UI", "Achievements");
        Directory.CreateDirectory(pictures);
        // Little badges, drawn here from circles and slopes.
        void Draw(string name, Vector3 back, Func<Vector2, float> shape)
        {
            const int N = 128;
            var pixels = new byte[N * N * 4];
            for (var i = 0; i < N * N; i++)
            {
                var (light, sum) = (0f, 0f);
                for (var k = 0; k < 9; k++, sum++)
                    light += shape(new Vector2((i % N + (k % 3 + .5f) / 3) / N * 2 - 1, 1 - (i / N + (k / 3 + .5f) / 3) / N * 2)) < 0 ? 1 : 0;
                var y = i / N / (float)N;
                var colour = Vector3.Lerp(back * (1.25f - y * .6f), new(1, .96f, .86f), light / sum);
                for (var c = 0; c < 3; c++) pixels[i * 4 + c] = (byte)Math.Clamp(colour[c] * 255, 0, 255);
                pixels[i * 4 + 3] = 255;
            }
            GroundImages.SavePng(new Texture(name, N, N, pixels), Path.Combine(pictures, name + ".png"));
        }
        static float Disc(Vector2 p, float x, float y, float r) => Vector2.Distance(p, new(x, y)) - r;
        Draw("Shell", new(.85f, .45f, .4f), p =>
        {
            var q = p - new Vector2(0, -.6f);
            var turn = MathF.Atan2(q.X, q.Y);
            var ribs = 1.15f + .06f * MathF.Cos(turn * 11);
            return q.Length() < .16f ? -1 : MathF.Max(MathF.Max(q.Length() - ribs, MathF.Abs(turn) - .85f), .035f - MathF.Abs(MathF.Sin(turn * 5.5f)) * q.Length() * .3f);
        });
        Draw("Peak", new(.3f, .5f, .75f), p => MathF.Min(MathF.Max(MathF.Abs(p.X + .15f) * 1.3f + p.Y - .45f, -.6f - p.Y), MathF.Max(MathF.Abs(p.X - .4f) * 1.3f + p.Y - .1f, -.6f - p.Y)));
        Draw("Bell", new(.8f, .6f, .2f), p =>
        {
            var wide = p.Y > .1f ? MathF.Sqrt(MathF.Max(0, .16f - (p.Y - .1f) * (p.Y - .1f))) : .4f + MathF.Pow(MathF.Max(0, (.1f - p.Y) / .5f), 3) * .22f;
            var body = p.Y is > -.4f and < .5f ? MathF.Abs(p.X) - wide : 1;
            return MathF.Min(body, MathF.Min(Disc(p, 0, -.53f, .11f), Disc(p, 0, .56f, .09f)));
        });
        Draw("Eye", new(.45f, .3f, .65f), p =>
        {
            var white = MathF.Max(Disc(p, 0, -.45f, .85f), Disc(p, 0, .45f, .85f));
            var iris = MathF.Max(p.Length() - .32f, .16f - p.Length());       // (a ring cut out of the white)
            return MathF.Max(white, -iris);
        });
        Settings().Save(project);
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Achievements Demo.scene"), SceneFile.Serialize(Make()));
        foreach (var made in new[] { "Scenes/Achievements Demo.scene", "UI/Achievements/Shell.png", "UI/Achievements/Peak.png", "UI/Achievements/Bell.png", "UI/Achievements/Eye.png" })
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
    }

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 colour, float smooth = .3f)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        return r;
    }

    internal static Scene Make()
    {
        var editor = new EditorContext();
        var scene = editor.Scenes.Active;
        scene.Name = "Achievements Demo";
        foreach (var e in scene.All().Where(e => e.Get<Script>() is not null || e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9;
        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        static Collider Trigger() { var box = Collider.Box(); box.IsTrigger = true; return box; }
        var level = Put("Level", default, Vector3.One, null);
        void Block(string name, Vector3 at, Vector3 size, Vector3 colour) => Put(name, at, size, level, Paint(PrimitiveShape.Cube, colour, .2f), Collider.Box());
        Vector3 sand = new(.72f, .62f, .42f), stone = new(.55f, .55f, .58f), brick = new(.6f, .33f, .25f);
        Block("Beach", new(0, -.5f, 0), new(40, 1, 40), sand);
        for (var i = 0; i < 5; i++) Block("Step", new(9, .4f + i * .4f, 4 - i * 2.4f), new(4, .8f + i * .8f, 2.4f), stone);
        Block("Wall", new(-9, 1.5f, -6), new(8, 3, .5f), brick);
        Block("Bell Post", new(-3, .6f, -10), new(.5f, 1.2f, .5f), brick);

        var things = Put("Things to Do", default, Vector3.One, null);
        foreach (var at in new Vector3[] { new(3, .3f, 2), new(-5, .3f, 4), new(-11, .3f, 1), new(4, .3f, -7), new(13, .3f, 6), new(1, .3f, -13) })
        {
            var shell = Put("Shell", at, new(.7f, .35f, .6f), things, Paint(PrimitiveShape.Sphere, new(.95f, .6f, .5f), .7f), Trigger(),
                new AchievementAction { Does = AchievementDoes.AddToStat, Stat = "Shells", Vanishes = true });
            shell.Transform.Rotation = new(0, at.X * 40, 14);
        }
        Put("Top", new(9, 5, -5.6f), new(3, 2, 2), things, Trigger(), new AchievementAction { Achievement = "ON_TOP" });
        Put("Behind the Wall", new(-9, 1.5f, -8.5f), new(7, 3, 3), things, Trigger(), new AchievementAction { Achievement = "NOSY" });
        Put("Bell", new(-3, 1.45f, -10), new(.55f), things, Paint(PrimitiveShape.Sphere, new(.85f, .62f, .2f), .85f), new Usable { Prompt = "Ring", NeedsSight = false },
            new AchievementAction { Achievement = "RING_RING", When = AchievementWhen.Manual });

        editor.Selection.Clear();
        var player = SceneCommands.CreatePlayer(editor);
        player.Transform.Position = new(0, .95f, 9);
        player.Transform.Rotation = default;
        var screen = Put("Screen", default, Vector3.One, null, new Canvas());
        Put("Achievements", default, Vector3.One, screen, new UIAchievements { Anchor = UIAnchor.Left, Offset = new(36, 0), Size = new(620, 560), UnlockedFirst = false });
        return scene;
    }
}
