using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Visual Scripting Demo</b>, where everything that happens is done by graphs, and plays it. Writes into the project only with GEEWIZ_BUILD_GRAPHDEMO set to a project folder.</summary>
[Collection("Prefabs")] // Prefabs.ProjectRoot is shared
public sealed class GraphRoomSceneBuilder
{
    const string Name = "Visual Scripting Demo";

    [Fact]
    public void TheDemo_PlaysItself_WithNoCode_AndNothingGoesWrong()
    {
        var root = Directory.CreateTempSubdirectory("geewiz-room-").FullName;
        var previous = Prefabs.ProjectRoot;
        try
        {
            Write(root);
            foreach (var (name, graph) in Graphs()) Assert.True(VisualProgram.Compile(graph).Problems is [], name + ": " + string.Join(" ", VisualProgram.Compile(graph).Problems.Select(p => p.Message)));
            using var session = new GameSession(SceneFile.Load(Path.Combine(root, "Assets", "Scenes", Name + ".scene")), projectRoot: root);
            Entity Get(string name) => session.Scene.All().Single(e => e.Name == name);
            VisualScript Script(string name) => Get(name).Get<VisualScript>()!;
            var (doorWent, crates, party) = (0f, 0, false);
            var first = session.Scene;
            for (var i = 0; session.Scene == first; i++)
            {
                Assert.True(i < 60 * 90, $"Stuck going to stop {Script("Walker").Get("next", 0f)} at {Get("Walker").Transform.Position}, {Script("Count").Get("coins", 0f)} coins");
                session.Tick(1 / 60f);
                if (session.Scene != first) break;                                  // it starts again by itself
                doorWent = MathF.Max(doorWent, Get("Door").Transform.Position.Y);
                crates = Math.Max(crates, session.Scene.WithTag("crate").Count());
                party |= Script("Lamp 1").Get("on", false);
            }
            Assert.InRange(doorWent, 2.9f, 3.2f);
            Assert.InRange(crates, 5, 12);
            Assert.True(party);
            foreach (var script in first.All().SelectMany(e => e.Components.OfType<VisualScript>()))
                foreach (var block in script.Program?.Graph.Blocks ?? []) Assert.Null(script.ErrorOf(block.Id));
        }
        finally { Prefabs.ProjectRoot = previous; VisualGraphs.Clear(); Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void BuildTheVisualScriptingDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_GRAPHDEMO") is not { Length: > 0 } project) return;
        var previous = Prefabs.ProjectRoot;
        try { Write(project); }
        finally { Prefabs.ProjectRoot = previous; VisualGraphs.Clear(); }
    }

    static void Write(string project)
    {
        Prefabs.ProjectRoot = project;
        VisualGraphs.Clear();
        foreach (var folder in new[] { "Graphs", "Scenes", "Prefabs" }) Directory.CreateDirectory(Path.Combine(project, "Assets", folder));
        var made = new List<string>();
        foreach (var (name, graph) in Graphs())
        {
            File.WriteAllText(Path.Combine(project, "Assets", "Graphs", name + ".graph"), graph.ToJson());
            made.Add($"Graphs/{name}.graph");
        }
        var workshop = new Scene();
        var crate = workshop.Create("Room Crate");
        crate.Transform.Scale = new(0.7f, 0.7f, 0.7f);
        crate.Tags.Add("crate");
        crate.Add(Paint(PrimitiveShape.Cube, new(0.72f, 0.46f, 0.22f)));
        crate.Add(Collider.Box());
        crate.Add(new Rigidbody { Mass = 6 });
        crate.Add(Runs("Crate"));
        Prefabs.Create(crate, "Assets/Prefabs/Room Crate.prefab");
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", Name + ".scene"), SceneFile.Serialize(Make()));
        foreach (var file in made.Append($"Scenes/{Name}.scene").Append("Prefabs/Room Crate.prefab")) Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", file), settings => settings);
    }

    static VisualScript Runs(string graph, params (string Name, object Value)[] settings) => new()
    {
        graph = $"Assets/Graphs/{graph}.graph",
        settings = [.. settings.Select(s => s.Value is Entity thing ? new VariableSetting { name = s.Name, thing = thing } : new VariableSetting { name = s.Name, value = BlockValues.Write(s.Value) })],
    };

    // ---------------------------------------------------------------- the graphs

    sealed class Drawing(string description)
    {
        public readonly VisualGraph Graph = new() { Description = description };
        public void Has(string name, VariableKind kind, string value = "", bool shown = true, bool saved = false) => Graph.Variables.Add(new() { Name = name, Kind = kind, Value = value, Shown = shown, Saved = saved });
        public GraphBlock Put(string type, int column, float row, params (string, string)[] set) => Graph.Add(type, column * 300, MathF.Round(row * 6) * 20, set);
        public GraphBlock Var(string name, int column, float row) => Put("variable.get", column, row, ("variable", name));
        public void Note(string text, int column, float row) => Put("note", column, row, ("text", text));

        /// <summary>One after another, from each block's first way on.</summary>
        public void Then(params GraphBlock[] blocks) { for (var i = 0; i + 1 < blocks.Length; i++) Way(blocks[i], BlockTypes.Shape(Graph, blocks[i])!.Outputs[0].Id, blocks[i + 1]); }
        public void Way(GraphBlock from, string way, GraphBlock to) => Graph.Join(from, way, to, "do");
        public void Give(GraphBlock from, GraphBlock to, string input) => Graph.Join(from, BlockTypes.Shape(Graph, from)!.Outputs.First(o => !o.IsFlow).Id, to, input);
    }

    static IEnumerable<(string Name, VisualGraph Graph)> Graphs()
    {
        {
            var d = new Drawing("Opens a door while something tagged player stands here.");
            d.Has("door", VariableKind.Object);
            d.Has("height", VariableKind.Number, "2");
            d.Note("Up when the player comes, down when they have gone. Each adds its own part, so changing your mind half way works too.", 0, -1.3f);
            var (enter, tag, check, up) = (d.Put("event.enter", 0, 0), d.Put("HasTag", 1, 1, ("tag", "player")), d.Put("flow.if", 2, 0), d.Put("move.by", 4, 0, ("seconds", "0.6")));
            var (leave, tag2, check2, wait, down) = (d.Put("event.leave", 0, 3), d.Put("HasTag", 1, 4, ("tag", "player")), d.Put("flow.if", 2, 3), d.Put("flow.wait", 3, 3, ("seconds", "0.5")), d.Put("move.by", 4, 3, ("seconds", "0.6")));
            var (door, height, way, back) = (d.Var("door", 2, 1.4f), d.Var("height", 2, 2.1f), d.Put("MakeVector", 3, 1.6f), d.Put("Times", 3, 4.2f, ("times", "-1")));
            d.Then(enter, check, up);
            d.Then(leave, check2, wait, down);
            d.Give(enter, tag, "on"); d.Give(tag, check, "condition");
            d.Give(leave, tag2, "on"); d.Give(tag2, check2, "condition");
            d.Give(height, way, "y"); d.Give(way, up, "by"); d.Give(way, back, "vector"); d.Give(back, down, "by");
            d.Give(door, up, "on"); d.Give(door, down, "on");
            yield return ("Door", d.Graph);
        }
        {
            var d = new Drawing("Turns, and is collected when the player touches it.");
            var (frame, share, vector, turn) = (d.Put("event.frame", 0, 0), d.Put("PerSecond", 0, 1, ("amount", "140")), d.Put("MakeVector", 1, 1), d.Put("Turn", 2, 0));
            d.Then(frame, turn); d.Give(share, vector, "y"); d.Give(vector, turn, "degrees");
            var (enter, tag, check, once) = (d.Put("event.enter", 0, 2.6f), d.Put("HasTag", 1, 3.6f, ("tag", "player")), d.Put("flow.if", 2, 2.6f), d.Put("flow.once", 3, 2.6f));
            var (tell, small, gone) = (d.Put("TellEveryone", 4, 2.6f, ("message", "Coin"), ("tag", "score")), d.Put("size.to", 5, 2.6f, ("to", "0, 0, 0"), ("seconds", "0.25"), ("ease", "In Back")), d.Put("Destroy", 6, 2.6f));
            d.Then(enter, check, once, tell, small, gone);
            d.Give(enter, tag, "on"); d.Give(tag, check, "condition");
            yield return ("Coin", d.Graph);
        }
        {
            var d = new Drawing("Counts the coins and shows them. With all of them, everyone hears Party, and later the room starts again.");
            d.Has("coins", VariableKind.Number, "0", shown: false, saved: true);
            d.Has("all", VariableKind.Number, "6");
            var (start, words, show) = (d.Put("event.start", 0, 0), d.Put("JoinText", 1, 1, ("text", "Coins: {a} of {b}")), d.Put("ShowText", 2, 0));
            var (coins, all) = (d.Var("coins", 0, 1), d.Var("all", 0, 1.8f));
            d.Then(start, show); d.Give(coins, words, "a"); d.Give(all, words, "b"); d.Give(words, show, "text");
            var (coin, add, show2, enough, check) = (d.Put("event.message", 0, 3, ("message", "Coin")), d.Put("variable.add", 1, 3, ("variable", "coins")), d.Put("ShowText", 2, 3), d.Put("IsAtLeast", 2, 4), d.Put("flow.if", 3, 3));
            d.Then(coin, add, show2, check); d.Give(words, show2, "text"); d.Give(coins, enough, "a"); d.Give(all, enough, "b"); d.Give(enough, check, "condition");
            var (party, wait, again) = (d.Put("TellEveryone", 4, 3, ("message", "Party")), d.Put("flow.wait", 5, 3, ("seconds", "7")), d.Put("GoToScene", 6, 3, ("scene", $"Assets/Scenes/{Name}.scene")));
            d.Way(check, "yes", party); d.Then(party, wait, again);
            yield return ("Score", d.Graph);
        }
        {
            var d = new Drawing("Drops crates when it is stepped on, or clicked.");
            d.Has("how many", VariableKind.Number, "5");
            d.Has("above", VariableKind.Object);
            var (enter, tag, check, click) = (d.Put("event.enter", -1, 0), d.Put("HasTag", 0, 1, ("tag", "player")), d.Put("flow.if", 1, 0), d.Put("event.click", 1, -1));
            var (often, repeat, spawn, wait) = (d.Put("flow.cooldown", 2, 0, ("seconds", "4")), d.Put("flow.loop.repeat", 3, 0), d.Put("Spawn", 4, 0, ("prefab", "Room Crate")), d.Put("flow.wait", 5, 0, ("seconds", "0.35")));
            var (many, above, place, angle) = (d.Var("how many", 2, 1), d.Var("above", 2, 1.8f), d.Put("RandomPlace", 3, 1.6f, ("reach", "1, 0, 1")), d.Put("RandomPlace", 3, 2.6f, ("around", "0, 0, 0"), ("reach", "40, 180, 40")));
            d.Then(enter, check, often, repeat, spawn, wait); d.Way(click, "then", often);
            d.Give(enter, tag, "on"); d.Give(tag, check, "condition"); d.Give(many, repeat, "times"); d.Give(above, place, "around"); d.Give(place, spawn, "at"); d.Give(angle, spawn, "angles");
            d.Note("The wait is inside the loop, so they come one after another and the game goes on meanwhile.", 5, 1.3f);
            yield return ("Crate Machine", d.Graph);
        }
        {
            var d = new Drawing("A crate from the machine: lies about for a while, shrinks and goes.");
            d.Has("seconds", VariableKind.Number, "9");
            var wait = d.Put("flow.wait", 1, 0);
            d.Then(d.Put("event.start", 0, 0), wait, d.Put("size.to", 2, 0, ("to", "0.05, 0.05, 0.05"), ("seconds", "0.4")), d.Put("Destroy", 3, 0));
            d.Give(d.Var("seconds", 0, 1), wait, "seconds");
            yield return ("Crate", d.Graph);
        }
        {
            var d = new Drawing("Goes up and down for ever, each one as high and as slow as it is told in its Inspector.");
            d.Has("height", VariableKind.Number, "1.5");
            d.Has("seconds", VariableKind.Number, "1.5");
            var (start, loop, up, wait, down, wait2) = (d.Put("event.start", 0, 0), d.Put("flow.loop.while", 1, 0, ("condition", "yes")), d.Put("move.by", 3, 0), d.Put("flow.wait", 4, 0, ("seconds", "0.3")), d.Put("move.by", 5, 0), d.Put("flow.wait", 6, 0, ("seconds", "0.3")));
            var (height, seconds, by, back) = (d.Var("height", 1, 1), d.Var("seconds", 2, 1.8f), d.Put("MakeVector", 2, 0.8f), d.Put("Times", 4, 1.2f, ("times", "-1")));
            d.Then(start, loop, up, wait, down, wait2);
            d.Give(height, by, "y"); d.Give(by, up, "by"); d.Give(by, back, "vector"); d.Give(back, down, "by"); d.Give(seconds, up, "seconds"); d.Give(seconds, down, "seconds");
            yield return ("Piston", d.Graph);
        }
        {
            var d = new Drawing("Dark until it hears Party, then goes through the rainbow.");
            d.Has("shift", VariableKind.Number, "0");
            d.Has("on", VariableKind.YesNo, "no", shown: false);
            d.Then(d.Put("event.message", 0, 0, ("message", "Party")), d.Put("variable.set", 1, 0, ("variable", "on"), ("value", "yes")));
            var (frame, on, check) = (d.Put("event.frame", 0, 1.4f), d.Var("on", 0, 2.2f), d.Put("flow.if", 1, 1.4f));
            var (time, slow, shift, sum, hue) = (d.Put("Seconds", 0, 3.2f), d.Put("Multiply", 1, 3.2f, ("b", "0.3")), d.Var("shift", 1, 4.2f), d.Put("Add", 2, 3.2f), d.Put("FromHue", 3, 3.2f, ("strength", "0.85")));
            var (paint, light, bright) = (d.Put("SetColor", 4, 1.4f), d.Put("set:Light.Color", 5, 1.4f), d.Put("set:Light.Intensity", 6, 1.4f, ("value", "6")));
            d.Then(frame, check, paint, light, bright);
            d.Give(on, check, "condition"); d.Give(time, slow, "a"); d.Give(slow, sum, "a"); d.Give(shift, sum, "b"); d.Give(sum, hue, "hue"); d.Give(hue, paint, "color"); d.Give(hue, light, "value");
            yield return ("Lamp", d.Graph);
        }
        {
            var d = new Drawing("Walks with WASD. Left alone, goes from stop to stop; T starts that again.");
            d.Has("speed", VariableKind.Number, "3.2");
            d.Has("next", VariableKind.Number, "1", shown: false);
            d.Has("touring", VariableKind.YesNo, "yes");
            d.Note("Someone is playing: walk where the keys say, and face that way.", 2, -1.2f);
            d.Then(d.Put("event.key", 0, -1.6f, ("key", "T")), d.Put("variable.set", 1, -1.6f, ("variable", "touring"), ("value", "yes")));
            var (frame, keys, length, pushed, playing) = (d.Put("event.frame", 0, 0), d.Put("MoveKeys", -2, 1), d.Put("LengthOf", -1, 1), d.Put("IsGreater", 0, 1, ("b", "0.1")), d.Put("flow.if", 1, 0));
            d.Then(frame, playing); d.Give(keys, length, "vector"); d.Give(length, pushed, "a"); d.Give(pushed, playing, "condition");
            var (mine, here, ahead, look, speed, step, walk) = (d.Put("variable.set", 2, 0, ("variable", "touring"), ("value", "no")), d.Put("PositionOf", 1, 1.2f), d.Put("AddVectors", 2, 1), d.Put("LookAt", 3, 0, ("speed", "540")), d.Var("speed", 1, 2.1f), d.Put("Times", 3, 1.4f), d.Put("Walk", 4, 0));
            d.Way(playing, "yes", mine); d.Then(mine, look, walk);
            d.Give(here, ahead, "a"); d.Give(keys, ahead, "b"); d.Give(ahead, look, "place"); d.Give(keys, step, "vector"); d.Give(speed, step, "times"); d.Give(step, walk, "speed");

            d.Note("Nobody is: go to the object called Stop 1, then Stop 2, and so on, and round again.", 1, 3.2f);
            var (touring, tour, stand) = (d.Var("touring", 1, 5.4f), d.Put("flow.if", 2, 4.4f), d.Put("Walk", 3, 6.8f));
            d.Way(playing, "no", tour); d.Give(touring, tour, "condition"); d.Way(tour, "no", stand);
            var (next, name, stop, there, far, near, arrived) = (d.Var("next", 0, 6.4f), d.Put("JoinText", 1, 6.4f, ("text", "Stop {a}")), d.Put("FindObject", 2, 6), d.Put("PositionOf", 1, 7.8f), d.Put("Distance", 2, 7.8f), d.Put("IsLess", 3, 5.6f, ("b", "0.4")), d.Put("flow.if", 3, 4.4f));
            d.Give(next, name, "a"); d.Give(name, stop, "name"); d.Give(there, far, "a"); d.Give(stop, far, "b"); d.Give(far, near, "a"); d.Give(near, arrived, "condition"); d.Way(tour, "yes", arrived);
            var (count, exists, more, round) = (d.Put("variable.add", 4, 3.2f, ("variable", "next")), d.Put("Exists", 4, 2.2f), d.Put("flow.if", 5, 3.2f), d.Put("variable.set", 6, 3.2f, ("variable", "next"), ("value", "1")));
            d.Way(arrived, "yes", count); d.Then(count, more); d.Way(more, "no", round); d.Give(stop, exists, "thing"); d.Give(exists, more, "condition");
            var (face, way, pace, go) = (d.Put("LookAt", 4, 4.8f, ("speed", "540")), d.Put("Direction", 4, 6.4f), d.Put("Times", 5, 6), d.Put("Walk", 6, 4.8f));
            d.Way(arrived, "no", face); d.Then(face, go); d.Give(stop, face, "place"); d.Give(there, way, "from"); d.Give(stop, way, "to"); d.Give(way, pace, "vector"); d.Give(speed, pace, "times"); d.Give(pace, go, "speed");
            yield return ("Walker", d.Graph);
        }
    }

    // ---------------------------------------------------------------- the room

    static MeshRenderer Paint(PrimitiveShape shape, Vector3 colour, float smooth = 0.3f, float metal = 0)
    {
        var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
        r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
        r.Properties["Smoothness"] = [smooth];
        r.Properties["Metallic"] = [metal];
        return r;
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural(Name);
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 16.6f;

        Entity Put(string name, Vector3 at, Vector3 scale, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Scale) = (at, scale);
            scene.Attach(entity, parent);
            return entity;
        }
        Vector3 stone = new(0.55f, 0.57f, 0.62f), dark = new(0.3f, 0.33f, 0.4f), gold = new(1, 0.72f, 0.2f), teal = new(0.12f, 0.5f, 0.55f), red = new(0.75f, 0.24f, 0.18f);
        var room = Put("Room", default, Vector3.One, null);
        void Wall(string name, Vector3 at, Vector3 size) => Put(name, at, size, room, Paint(PrimitiveShape.Cube, stone), Collider.Box());
        Put("Floor", new(0, -0.25f, 0), new(20, 0.5f, 13), room, Paint(PrimitiveShape.Cube, new(0.44f, 0.46f, 0.42f), 0.2f), Collider.Box());
        Wall("Back Wall", new(0, 1.25f, -6.4f), new(20, 2.5f, 0.3f));
        Wall("Left Wall", new(-9.9f, 1.25f, 0), new(0.3f, 2.5f, 13));
        Wall("Right Wall", new(9.9f, 1.25f, 0), new(0.3f, 2.5f, 13));
        Wall("Middle Wall North", new(-3, 1.25f, -3.6f), new(0.3f, 2.5f, 5.4f));
        Wall("Middle Wall South", new(-3, 1.25f, 3.9f), new(0.3f, 2.5f, 5.2f));
        var door = Put("Door", new(-3, 1.1f, 0.2f), new(0.2f, 2.2f, 2.2f), null, Paint(PrimitiveShape.Cube, red, 0.6f), Collider.Box());
        var sensor = Put("Door Sensor", new(-3, 1, 0.2f), new(4.4f, 2, 2), null, Collider.Box(), Runs("Door", ("door", door)));
        sensor.Get<Collider>()!.IsTrigger = true;

        Vector3[] coins = [new(-7.6f, 0.75f, -4), new(-5.2f, 0.75f, -4), new(0, 0.75f, 4), new(3.4f, 0.75f, 4.4f), new(8, 0.75f, 1.6f), new(-1, 0.75f, -4.4f)];
        for (var i = 0; i < coins.Length; i++)
        {
            var coin = Put($"Coin {i + 1}", coins[i], Vector3.One, null, Collider.Sphere(0.5f), Runs("Coin"));
            coin.Get<Collider>()!.IsTrigger = true;
            Put("Disc", default, new(0.62f, 0.05f, 0.62f), coin, Paint(PrimitiveShape.Cylinder, gold, 0.75f, 1)).Transform.Rotation = new(90, 0, 0);
        }

        var above = Put("Drop Here", new(5.6f, 4.5f, -3.4f), Vector3.One, null);
        var plate = Put("Crate Plate", new(2.2f, 0.05f, -2.6f), new(1.5f, 0.1f, 1.5f), null, Paint(PrimitiveShape.Cube, gold, 0.6f), new Collider { Shape = ColliderShape.Box, Size = new(1, 12, 1), IsTrigger = true }, Runs("Crate Machine", ("above", above)));

        (float X, float Height, float Seconds)[] pistons = [(-8.6f, 0.7f, 0.8f), (-7.4f, 1.1f, 1.2f), (-6.2f, 1.5f, 1.7f), (-5, 0.9f, 0.6f)];
        for (var i = 0; i < pistons.Length; i++)
            Put($"Piston {i + 1}", new(pistons[i].X, 0.3f, -5.6f), new(0.8f, 0.6f, 0.8f), null, Paint(PrimitiveShape.Cube, teal, 0.6f), Collider.Box(), new Rigidbody { IsKinematic = true }, Runs("Piston", ("height", pistons[i].Height), ("seconds", pistons[i].Seconds)));

        for (var i = 0; i < 6; i++)
            Put($"Lamp {i + 1}", new(-1.6f + i * 2.1f, 2.8f, -6.4f), new(0.6f, 0.6f, 0.6f), null, Paint(PrimitiveShape.Sphere, dark, 0.8f), new Light { Kind = LightType.Point, Range = 7, Intensity = 0, Shadows = ShadowMode.None }, Runs("Lamp", ("shift", i / 6f)));

        var walker = Put("Walker", new(-7.4f, 0.95f, 3.6f), Vector3.One, null, new CharacterController { Height = 1.8f, Radius = 0.35f }, Collider.Capsule(0.35f, 1.8f), new Rigidbody { IsKinematic = true }, Runs("Walker"));
        walker.Tags.Add("player");
        Put("Body", default, new(0.7f, 0.9f, 0.7f), walker, Paint(PrimitiveShape.Capsule, new(0.95f, 0.5f, 0.2f), 0.5f));
        Put("Visor", new(0, 0.5f, -0.25f), new(0.5f, 0.2f, 0.3f), walker, Paint(PrimitiveShape.Cube, new(0.06f, 0.07f, 0.09f), 0.9f));

        var tour = Put("Tour", default, Vector3.One, null);
        (float X, float Z)[] stops = [(-7.6f, 0), (-7.6f, -4), (-5.2f, -4), (-5, 0.2f), (-1, 0.2f), (-1, -4.4f), (2.2f, -2.6f), (2.6f, 0.6f), (8, 1.6f), (3.4f, 4.4f), (0, 4)];
        for (var i = 0; i < stops.Length; i++) Put($"Stop {i + 1}", new(stops[i].X, 0.95f, stops[i].Z), Vector3.One, tour);

        var canvas = Put("Screen", default, Vector3.One, null, new Canvas());
        UIText Text(string text, UIAnchor anchor, float y, float size) => new() { Anchor = anchor, Offset = new(0, y), Size = new(1500, 60), Text = text, FontSize = size, OutlineWidth = 3 };
        var count = Put("Count", default, Vector3.One, canvas, Text("", UIAnchor.Top, 36, 40), Runs("Score"));
        count.Tags.Add("score");
        Put("Help", default, Vector3.One, canvas, Text("No code here: everything that moves is a graph. WASD to walk, T for the tour, click the gold plate for crates.", UIAnchor.Bottom, -24, 24));

        var camera = scene.Active<Camera>().Single();
        camera.Entity!.Transform.Position = new(0, 13, 12.5f);
        camera.Entity.Transform.Rotation = new(-48, 0, 0);
        return scene;
    }
}
