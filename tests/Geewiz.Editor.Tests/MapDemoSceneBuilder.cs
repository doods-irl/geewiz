using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Village Map Demo</b> scene from code. Writes only with GEEWIZ_BUILD_MAPDEMO=&lt;project folder&gt;.</summary>
[Collection("Prefabs")] // DataAssets.ProjectRoot is shared
public sealed class MapDemoSceneBuilder
{
    [Fact]
    public void BuildTheVillageMapDemoScene()
    {
        var scene = Make(new Quest());
        Assert.Equal(9, scene.All().Count(e => e.Get<Marker>() is not null));
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_MAPDEMO") is not { Length: > 0 } project) return;
        var before = DataAssets.ProjectRoot;
        DataAssets.ProjectRoot = project;
        var herbs = new Quest
        {
            Title = "Herbs for the Well", About = "The water has turned. The old remedy is three bunches of herbs.",
            Steps = [new() { Text = "Pick herbs west of the village", ListensFor = "Herb", Count = 3 }, new() { Text = "Look out from the watch tower", ListensFor = "Tower", Optional = true }, new() { Text = "Bring them to the well", ListensFor = "Well" }],
        };
        Assert.True(DataAssets.Save(herbs, "Assets/Quests/Herbs for the Well.asset", out _));
        var key = new GameItem { Title = "Shed Key", About = "For the shed by the road.", Kind = "Key", Picture = "Assets/Textures/Icons/Key.png" };
        Assert.True(DataAssets.Save(key, "Assets/Items/Shed Key.asset", out _));
        scene = Make(herbs, key);
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Village Map Demo.scene"), SceneFile.Serialize(scene));
        DataAssets.ProjectRoot = before;
        Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", "Quests", "Herbs for the Well.asset"), settings => settings);
        Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", "Scenes", "Village Map Demo.scene"), settings => settings);
    }

    [Fact]
    public void TheDemosQuest_CanBeDone_ByWalkingToEachPlace()
    {
        using var dir = new TempDir();
        var before = DataAssets.ProjectRoot;
        DataAssets.ProjectRoot = dir.Path;
        ScriptTypes.Set([]);
        try
        {
            var quest = new Quest { Steps = [new() { ListensFor = "Herb", Count = 3 }, new() { ListensFor = "Tower", Optional = true }, new() { ListensFor = "Well" }], Notes = false };
            Assert.True(DataAssets.Save(quest, "Assets/Herbs.asset", out _));
            var key = new GameItem { Title = "Key" };
            Assert.True(DataAssets.Save(key, "Assets/Key.asset", out _));
            using var session = new GameSession(Make(quest, key));
            var body = session.Scene.All().Single(e => e.Name == "Player").Get<CharacterController>()!;
            void Walk(float x, float z)
            {
                for (var i = 0; i < 1200; i++)
                {
                    var way = new Vector3(x, 0, z) - body.Entity!.Transform.Position with { Y = 0 };
                    if (way.Length() < .5f) return;
                    body.SimpleMove(Vector3.Normalize(way) * 8);
                    session.Tick(1 / 60f);
                }
                Assert.Fail($"Stuck on the way to {x}, {z}, at {body.Entity!.Transform.Position}");
            }
            session.Tick(1 / 60f);
            Assert.Equal(QuestState.Active, Quests.State(quest));
            Walk(0, 36);
            Walk(-9, 38);
            Walk(-17, 36);
            Walk(-17, 28);
            Assert.Equal(1, Quests.Count(quest, 0));
            Walk(-19, 24);
            Walk(-16.5f, 20);
            Assert.True(Quests.IsOpen(quest, 2));
            Assert.Single(session.Scene.All(), e => e.Name.StartsWith("Herbs "));       // the three picked are gone
            Walk(-20, 5);
            Walk(-20, -12);
            Walk(-7, -8);
            Assert.Equal(QuestState.Done, Quests.State(quest));

            // The shed: locked, until the key is picked up.
            var door = session.Scene.All().Single(e => e.Name == "Shed Door");
            void Look(Vector3 at)
            {
                var eye = session.Scene.All().Single(e => e.Name == "Main Camera").Transform;
                eye.Position = body.Entity!.Transform.Position + new Vector3(0, .6f, 0);
                eye.Rotation = Quaternions.ToEuler(Quaternions.Look(Vector3.Normalize(at - eye.Position)));
            }
            void Press()
            {
                for (var i = 0; i < 2; i++)
                {
                    var frame = new InputFrame();
                    if (i == 1) frame.Values["E"] = 1;
                    Input.Update(frame);
                    session.Tick(1 / 60f);
                }
                Input.Update(new InputFrame());
                session.Tick(1 / 60f);
            }
            Walk(0, -8);
            Walk(1, 24.4f);
            Walk(3.4f, 24.4f);
            Look(door.Transform.Position);
            Press();
            Assert.Equal("Locked", Usable.Current!.Says(null));
            Assert.False(door.Get<Geewiz.Door>()!.IsOpen);
            Walk(1.2f, 30);
            Look(new(2, 0, 31));
            Press();
            Assert.DoesNotContain(session.Scene.All(), e => e.Name == "Shed Key");
            Walk(3.4f, 24.4f);
            Look(door.Transform.Position);
            Press();
            Assert.True(door.Get<Geewiz.Door>()!.IsOpen);
            for (var i = 0; i < 60; i++) session.Tick(1 / 60f);
            Walk(6, 24.4f);         // and in
        }
        finally { DataAssets.ProjectRoot = before; }
    }

    [Fact]
    public void TheFarmer_WalksToTheWellAtOne()
    {
        var scene = Make(new Quest());
        scene.Environment.TimeOfDay = 12.9f;
        using var session = new GameSession(scene);
        Vector3 Farmer() => session.Scene.All().Single(e => e.Name == "Farmer").Transform.Position with { Y = 0 };
        session.Tick(1 / 60f);
        Assert.True(Vector3.Distance(Farmer(), new(-13.6f, 0, 16)) < 1.5f, $"{Farmer()}");      // where he fishes
        for (var i = 0; i < 60 * 40; i++) session.Tick(1 / 60f);
        Assert.True(Vector3.Distance(Farmer(), new(-6, 0, -3.6f)) < 2, $"{Farmer()}");
    }

    static Scene Make(Quest quest, GameItem? key = null)
    {
        var scene = Scene.CreateNatural("Village Map Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.5f;
        Entity Put(string name, PrimitiveShape shape, Vector3 at, Vector3 size, Vector3 colour, float turn = 0, bool solid = true, Entity? under = null)
        {
            var entity = new Entity { Name = name };
            var renderer = (MeshRenderer)entity.Add(new MeshRenderer { Shape = shape, Shader = "PBR" });
            renderer.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            renderer.Properties["Smoothness"] = [.2f];
            if (solid) entity.Add(new Collider { Shape = shape == PrimitiveShape.Sphere ? ColliderShape.Sphere : ColliderShape.Box });
            (entity.Transform.Position, entity.Transform.Scale, entity.Transform.Rotation) = (at, size, new(0, turn, 0));
            scene.Attach(entity, under);
            return entity;
        }
        Vector3 grass = new(.2f, .34f, .12f), path = new(.5f, .42f, .3f), wall = new(.75f, .68f, .56f), stone = new(.42f, .42f, .44f);
        Put("Grass", PrimitiveShape.Cube, new(0, -.5f, 0), new(160, 1, 160), grass);
        Put("Road", PrimitiveShape.Cube, new(0, .01f, 0), new(5, .04f, 150), path, solid: false);
        Put("Cross Road", PrimitiveShape.Cube, new(0, .012f, -12), new(110, .04f, 4), path, solid: false);
        Put("Pond", PrimitiveShape.Cylinder, new(-26, .01f, 14), new(22, .02f, 16), new(.08f, .25f, .38f), solid: false);
        var random = new Random(4);
        Vector3[] roofs = [new(.5f, .16f, .1f), new(.22f, .27f, .38f), new(.42f, .3f, .14f)];
        for (var i = 0; i < 14; i++)
        {
            var (side, along) = (i % 2 == 0 ? -1 : 1, 44 - i / 2 * 13f);
            if (MathF.Abs(along + 12) < 6) along -= 9;
            var (x, turn, size) = (side * (8.5f + random.NextSingle() * 3), random.NextSingle() * 16 - 8, new Vector3(6 + random.NextSingle() * 2, 3.2f + random.NextSingle(), 6 + random.NextSingle() * 3));
            Put($"House {i + 1}", PrimitiveShape.Cube, new(x, size.Y / 2, along), size, wall * (.8f + random.NextSingle() * .3f), turn);
            // Two slabs leaning together.
            foreach (var lean in new[] { -1, 1 })
                Put("Roof", PrimitiveShape.Cube, new(x + lean * MathF.Cos(turn * MathF.PI / 180) * size.X * .27f, size.Y + 1, along - lean * MathF.Sin(turn * MathF.PI / 180) * size.X * .27f), new(size.X * .68f, .25f, size.Z + 1), roofs[i % 3], turn, solid: false)
                    .Transform.Rotation = new(0, turn, -lean * 32);
        }
        for (var i = 0; i < 46; i++)
        {
            var at = new Vector3(random.NextSingle() * 150 - 75, 0, random.NextSingle() * 150 - 75);
            if (MathF.Abs(at.X) < 19 || MathF.Abs(at.Z + 12) < 5 || new Vector2(at.X + 26, at.Z - 14).Length() < 14) continue;
            var size = 2.5f + random.NextSingle() * 3;
            Put("Trunk", PrimitiveShape.Cylinder, at + new Vector3(0, 1.4f, 0), new(.4f, 1.4f, .4f), new(.24f, .16f, .1f));
            Put("Leaves", PrimitiveShape.Sphere, at + new Vector3(0, 2.4f + size * .4f, 0), new(size, size * 1.1f, size), new Vector3(.13f, .27f, .08f) * (.8f + random.NextSingle() * .6f), solid: false);
        }
        Marker Mark(string name, string label, MarkerShape shape, Vector3 at, Vector4 colour, Vector3 size, Vector3 looks)
        {
            var entity = Put(name, PrimitiveShape.Cube, at + new Vector3(0, size.Y / 2, 0), size, looks);
            return (Marker)entity.Add(new Marker { Label = label, Shape = shape, Color = colour, Height = size.Y / 2 + 1 });
        }
        // A place to reach, or a thing to pick up: a ball round it that something can come into.
        void Reach(Entity at, float metres, string what, bool vanishes = false)
        {
            var size = at.Transform.Scale;
            var place = vanishes ? at : scene.Create($"{at.Name} Place");
            if (!vanishes) (place.Transform.Position, size) = (at.Transform.Position with { Y = 1 }, Vector3.One);
            place.Add(new Collider { Shape = ColliderShape.Sphere, IsTrigger = true, Radius = metres / MathF.Max(size.X, MathF.Max(size.Y, size.Z)) });
            place.Add(new QuestAction { What = what, Vanishes = vanishes });
        }
        var tower1 = Mark("Watch Tower", "Watch Tower", MarkerShape.Star, new(6, 0, -62), new(1, .8f, .25f, 1), new(5, 14, 5), stone);
        tower1.Size = 28;
        Reach(tower1.Entity!, 6, "Tower");
        Mark("Smithy", "Blacksmith", MarkerShape.Square, new(34, 0, -19), new(.95f, .5f, .3f, 1), new(8, 4, 6), new(.3f, .25f, .24f));
        var well = Mark("Well", "Well", MarkerShape.Dot, new(-6, 0, -6), new(.4f, .8f, 1, 1), new(1.6f, 1, 1.6f), stone);
        Reach(well.Entity!, 3, "Well");
        // The way back: shown only once the herbs are picked.
        var back = Mark("Bring Them Here", "Bring them here", MarkerShape.Ring, new(-6, 1, -6), new(1, 1, .6f, 1), new(.1f), stone);
        (back.Quest, back.Step, back.Size, back.Height) = (quest, 3, 40, 3);
        foreach (var (at, n) in new Vector3[] { new(-17, 0, 28), new(-19, 0, 24), new(-16.5f, 0, 20), new(-44, 0, 22) }.Select((at, n) => (at, n)))
        {
            var bunch = Put($"Herbs {n + 1}", PrimitiveShape.Sphere, at + new Vector3(0, .3f, 0), new(.9f, .6f, .9f), new(.35f, .75f, .3f), solid: false);
            bunch.Add(new Marker { Label = "Herbs", Shape = MarkerShape.Diamond, Color = new(.5f, .95f, .45f, 1), Height = 1, Size = 18, Quest = quest, Step = 1 });
            Reach(bunch, 1.3f, "Herb", vanishes: true);
        }
        // A shed that is locked, and its key on the ground beside the road: walk up and press E.
        Vector3 wood = new(.36f, .25f, .15f);
        var shed = new Vector3(4.6f, 0, 24.4f);
        Put("Shed Back", PrimitiveShape.Cube, shed + new Vector3(3, 1.2f, 0), new(.12f, 2.4f, 3), wood);
        foreach (var side in new[] { -1, 1 })
        {
            Put("Shed Side", PrimitiveShape.Cube, shed + new Vector3(1.5f, 1.2f, side * 1.5f), new(3, 2.4f, .12f), wood);
            Put("Shed Front", PrimitiveShape.Cube, shed + new Vector3(0, 1.2f, side * 1.03f), new(.12f, 2.4f, .94f), wood);
        }
        Put("Shed Roof", PrimitiveShape.Cube, shed + new Vector3(1.5f, 2.5f, 0), new(3.5f, .14f, 3.5f), wood * .7f).Transform.Rotation = new(0, 0, -5);
        var door = Put("Shed Door", PrimitiveShape.Cube, shed + new Vector3(0, 1.1f, 0), new(.08f, 2.2f, 1.1f), wood * 1.5f);
        door.Add(new Geewiz.Door { Hinge = new(0, 0, -.5f), AwayFromUser = true });
        door.Add(new Usable { Prompt = "Open", Needs = key, TakesIt = true, Point = new(-.1f, 0, .3f) });
        var shedKey = Put("Shed Key", PrimitiveShape.Cube, new(2, .06f, 31), new(.35f, .05f, .12f), new(.9f, .7f, .2f), 25, solid: false);
        shedKey.Add(new ItemPickup { Item = key, OnTouch = false });
        shedKey.Add(new Usable { Prompt = "Take the key", Range = 2.2f });
        scene.Create("Quest Start").Add(new QuestAction { Does = QuestActionKind.Start, Quest = quest, When = QuestActionTrigger.OnStart });
        var guard = Put("Guard", PrimitiveShape.Capsule, new(5, .9f, 6), new(.6f, .9f, .6f), new(.55f, .15f, .15f));
        guard.Add(new Marker { Shape = MarkerShape.Triangle, Color = new(1, .35f, .3f, 1), Size = 18, Turns = true, OnCompass = false, OnScreen = false, StaysAtEdge = false, Range = 60 });

        // He swings at whoever comes near, and the fire burns; the well is where you come back.
        var reach = scene.Create("Guard's Reach", guard);
        reach.Add(new Collider { Shape = ColliderShape.Sphere, IsTrigger = true, Radius = 2.6f });
        reach.Add(new Hurts { Amount = 25, Every = 1.2f, Push = 7 });
        guard.Add(new Health { Side = "Guards" });
        var fire = scene.Create("Fire");
        fire.Transform.Position = new(-3.4f, .2f, 12);
        fire.Add(new Collider { Shape = ColliderShape.Sphere, IsTrigger = true, Radius = .8f });
        fire.Add(new Hurts { Amount = 8, Every = .8f });
        for (var i = 0; i < 3; i++) Put("Log", PrimitiveShape.Cylinder, new(-3.4f, .12f, 12), new(.18f, .55f, .18f), wood, solid: false).Transform.Rotation = new(90, i * 60, 0);
        var flames = new ParticleSystem();
        flames.ApplyPreset(ParticlePreset.Fire);
        fire.Add(flames);
        fire.Add(new Distortion { Radius = .9f, Height = 3 });
        var spring = scene.Create("Well Checkpoint");
        spring.Transform.Position = new(-6, 1, -6);
        spring.Add(new Collider { Shape = ColliderShape.Sphere, IsTrigger = true, Radius = 4 });
        spring.Add(new Checkpoint { Place = new(3, 0, 0) });

        // A day in twelve minutes: lamps along the road, and a farmer who goes out to the pond in the morning and home at night.
        scene.Create("Day And Night").Add(new DayAndNight { MinutesADay = 12, NightSpeed = 1.5f });
        var street = scene.Create("Street Lamps");
        for (var i = 0; i < 8; i++)
        {
            var at = new Vector3(i % 2 == 0 ? -3.1f : 3.1f, 0, 40 - i * 11);
            Put("Post", PrimitiveShape.Cylinder, at + new Vector3(0, 1.5f, 0), new(.12f, 1.5f, .12f), new(.1f), solid: false, under: street);
            var lamp = Put("Lamp", PrimitiveShape.Sphere, at + new Vector3(0, 3.1f, 0), new(.34f), new(.9f, .8f, .6f), solid: false);
            var look = lamp.Get<MeshRenderer>()!;
            (look.Properties["Emission"], look.Properties["EmissionIntensity"]) = ([1, .68f, .34f, 1], [7]);
            look.CastShadows = false;
            lamp.Add(new SimpleLight { Color = new(1, .72f, .42f, 1), Intensity = 5, Range = 13, CastShadows = false });
            lamp.Add(new NightLights { Spread = 6 });
        }
        Entity Spot(string name, Vector3 at, float turn) { var e = scene.Create(name); (e.Transform.Position, e.Transform.Rotation) = (at, new(0, turn, 0)); return e; }
        var farmer = Put("Farmer", PrimitiveShape.Capsule, new(-5.4f, .85f, 31), new(.62f, .85f, .62f), new(.2f, .4f, .55f), solid: false);
        Put("Straw Hat", PrimitiveShape.Cylinder, new(0, .8f, 0), new(1.4f, .05f, 1.4f), new(.75f, .6f, .3f), solid: false, under: farmer);
        farmer.Add(new NavAgent { Speed = 1.6f, BaseOffset = .85f });
        farmer.Add(new Footsteps { Otherwise = Underfoot.Grass, Volume = .4f });
        var day = (DailyRoutine)farmer.Add(new DailyRoutine { Steps = [new() { From = 7, Does = "Fish" }, new() { From = 13, Does = "Fetch water" }, new() { From = 15, Does = "Fish" }, new() { From = 19.5f, Does = "Sleep" }] });
        (day.Steps[0].At, day.Steps[1].At, day.Steps[3].At) = (Spot("Fishing Place", new(-13.6f, 0, 16), 90), Spot("By The Well", new(-6, 0, -3.6f), 180), Spot("Farmer's Home", new(-5.4f, 0, 31), -90));
        day.Steps[2].At = day.Steps[0].At;
        scene.Create("Where People Walk").Add(new NavMeshSurface());

        var player = new Entity { Name = "Player" };
        player.Add(new CharacterController());
        player.Add(new Footsteps { Otherwise = Underfoot.Grass });
        player.Add(new Inventory { Slots = 8, KeptAs = "Bag" });
        player.Tags.Add("Player");
        player.Add(new Health { SafeFor = .6f, Mends = 4, MendsAfter = 6, FallsFrom = 12, LowestPlace = -20, WhenGone = WhenGone.Respawn });
        player.Add(new Feedback { Effects = [new FloatingTextEffect { Color = new(1, .35f, .3f, 1), Size = 40 }] });
        player.Add(new MissingScript("VillageWalk", System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone()));
        player.Transform.Position = new(0, .95f, 34);
        scene.Attach(player, null);
        Put("Looks", PrimitiveShape.Capsule, Vector3.Zero, new(.7f, .9f, .7f), new(.85f, .86f, .9f), solid: false, under: player);
        Put("Hat", PrimitiveShape.Sphere, new(0, .82f, 0), new(.75f, .3f, .75f), new(.8f, .3f, .15f), solid: false, under: player);
        Put("Nose", PrimitiveShape.Sphere, new(0, .5f, -.36f), new(.14f), new(.9f, .6f, .5f), solid: false, under: player);
        var face = scene.Create("Portrait Camera", player);
        face.Add(new Camera { OnlyInPictures = true, FieldOfView = 34 });
        (face.Transform.Position, face.Transform.Rotation) = (new(.5f, .8f, -2.2f), new(-6, 167, 0));
        var tower = scene.Create("Tower Camera");
        tower.Add(new Camera { OnlyInPictures = true, FieldOfView = 50 });
        (tower.Transform.Position, tower.Transform.Rotation) = (new(-3, 14, -8), new(-24, 180, 0));

        var camera = scene.Active<Camera>().First(c => !c.OnlyInPictures).Entity!;
        (camera.Name, camera.Transform.Position, camera.Transform.Rotation) = ("Main Camera", new(0, 3.4f, 39.4f), new(-14, 0, 0));

        // ---------------------------------------------------------------- the screen
        var canvas = scene.Create("Screen");
        canvas.Add(new Canvas());
        Entity On(string name, UIElement element, Entity? under = null)
        {
            var entity = new Entity { Name = name };
            entity.Add(element);
            scene.Attach(entity, under ?? canvas);
            return entity;
        }
        On("Markers", new UIMarkers());
        On("Compass", new UICompass { ShowDegrees = true });
        On("Map", new UIMap { Anchor = UIAnchor.TopRight, Offset = new(-32, 32), Target = player, Range = 34 });
        On("Use Prompt", new UIPrompt());
        On("Subtitles", new UISubtitles());
        On("Belt", new UIInventory { Columns = 8, CanMove = false, NumberKeys = true, Anchor = UIAnchor.Bottom, Offset = new(0, -24), Size = new(552, 62) });
        On("Quests", new UIQuests { Offset = new(32, -120), Size = new(430, 420), ShowAbout = true });
        On("Tower View", new UIImage { Anchor = UIAnchor.BottomRight, Offset = new(-32, -32), Size = new(400, 225), CornerRadius = 12, View = tower, ViewsPerSecond = 10 });
        On("Tower View Name", new UIText { Text = "Tower camera", Anchor = UIAnchor.BottomRight, Offset = new(-32, -262), Size = new(400, 30), FontSize = 20 });
        On("Portrait Ring", new UIImage { Anchor = UIAnchor.BottomLeft, Offset = new(28, -28), Size = new(148, 148), CornerRadius = 74, Color = new(1, 1, 1, .85f) });
        On("Portrait", new UIImage { Anchor = UIAnchor.BottomLeft, Offset = new(32, -32), Size = new(140, 140), CornerRadius = 70, View = face });
        On("Health", new UIHealth { Offset = new(192, -94) });
        On("Health Overhead", new UIHealth { OverHeads = true, Size = new(90, 10), CornerRadius = 5 });
        On("Dash Back", new UIImage { Anchor = UIAnchor.BottomLeft, Offset = new(192, -32), Size = new(52, 52), CornerRadius = 26, Color = new(0, 0, 0, .5f) });
        On("Dash Ready", new UIImage { Anchor = UIAnchor.BottomLeft, Offset = new(196, -36), Size = new(44, 44), CornerRadius = 22, Color = new(1, .8f, .3f, 1), Fill = UIImageFill.Clockwise });
        On("Dash Text", new UIText { Text = "<key=Jump> dash     Scroll: zoom the map", Anchor = UIAnchor.BottomLeft, Offset = new(256, -40), Size = new(460, 34), FontSize = 22, Align = TextAlign.Left });
        return scene;
    }
}
