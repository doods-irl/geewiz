using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Level Building Demo</b> scene from code, with the same operations the Scene view uses: a house, a roof terrace and a tower to walk through. Runs only with GEEWIZ_BUILD_LEVELDEMO set to a project's folder.</summary>
public class LevelDemoSceneBuilder
{
    const string Walk = """
        using System;
        using System.Linq;
        using System.Numerics;
        using Geewiz;

        /// <summary>The Level Building Demo: walks through the level by itself. WASD takes over (drag with the mouse to look, Space jumps), and T goes back to the tour.</summary>
        public class LevelWalk : Script
        {
            [Range(0.5f, 10), Tooltip("Metres per second")] public float speed = 2.6f;

            Vector3[] _way = [];
            Vector3 _start;
            int _next;
            bool _tour = true;
            float _yaw, _pitch, _stuck;
            CharacterController _body;
            Entity _eyes;

            void Start()
            {
                _body = Get<CharacterController>();
                _eyes = Find("Main Camera");
                _way = Find("Tour").Children.Select(c => c.Transform.WorldPosition()).ToArray();
                _start = Position;
                Look(_way[0] - Position, 1);
            }

            void Update()
            {
                var wish = new Vector2(Input.Horizontal, Input.Vertical);
                if (wish.LengthSquared() > 0.01f || Input.Pressed(Key.Space)) _tour = false;
                if (Input.Pressed(Key.T)) { Position = _start; _next = 0; _tour = true; }

                var move = Vector3.Zero;
                if (_tour)
                {
                    var to = _way[_next] - _body.Feet;
                    to.Y = 0;
                    if (to.Length() < 0.2f)
                    {
                        _next = (_next + 1) % _way.Length;
                        if (_next == 0) Position = _start;
                    }
                    else
                    {
                        // Slower round corners, and looking where it goes.
                        Look(to, 1 - MathF.Exp(-4 * Time.Delta));
                        move = Vector3.Normalize(to);
                    }
                }
                else
                {
                    if (Input.MouseDown(0) || Input.MouseDown(1))
                    {
                        _yaw -= Input.MouseDelta.X * 0.2f;
                        _pitch = Math.Clamp(_pitch - Input.MouseDelta.Y * 0.2f, -85, 85);
                    }
                    var (sin, cos) = MathF.SinCos(_yaw * MathF.PI / 180);
                    move = new Vector3(cos, 0, -sin) * wish.X + new Vector3(-sin, 0, -cos) * wish.Y;
                    if (move.Length() > 1) move = Vector3.Normalize(move);
                    if (Input.Pressed(Key.Space)) _body.Jump(4.5f);
                }
                _body.SimpleMove(move * speed);
                _eyes.Transform.Position = _body.Feet + new Vector3(0, 1.6f, 0);
                _eyes.Transform.Rotation = new Vector3(_pitch, _yaw, 0);
            }

            void Look(Vector3 way, float how)
            {
                var wanted = MathF.Atan2(-way.X, -way.Z) * 180 / MathF.PI;
                _yaw += Maths.DeltaAngle(_yaw, wanted) * how;
                _pitch += (-4 - _pitch) * how;
            }
        }
        """;

    /// <summary>A grey board with a line every quarter metre and a strong one every metre, for 2 metres of wall.</summary>
    static Texture Grid()
    {
        const int n = 512;
        var pixels = new byte[n * n * 4];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                int Edge(int every) => Math.Min(Math.Min(x % every, every - 1 - x % every), Math.Min(y % every, every - 1 - y % every));
                var shade = Edge(256) < 2 ? 150 : Edge(64) < 1 ? 212 : ((x / 256 + y / 256) & 1) == 0 ? 238 : 228;
                var i = (y * n + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)shade, (byte)shade, (byte)shade, 255);
            }
        return new("Level Grid", n, n, pixels);
    }

    /// <summary>Cuts a door or window (width, height) in the wall of a block that a line from outside meets, its middle there.</summary>
    static void Cut(LevelBlock block, Vector3 from, Vector3 way, float width, float height)
    {
        var shape = block.Shape;
        var hit = Assert.NotNull(shape.Raycast(new Ray(from, way), inside: false));
        var (right, up) = shape.Directions(shape.Faces[hit.Face]);
        var at = from + way * hit.Distance;
        Assert.True(shape.CutOpening(hit.Face, new(Vector3.Dot(at, right), Vector3.Dot(at, up)), new(width, height)), $"No opening at {at}");
    }

    [Fact]
    public void TheWholeLevel_CanBeWalked_UpTheStairs_OverTheBridge_AndDownTheTower()
    {
        var scene = SceneFile.Deserialize(SceneFile.Serialize(Make()).Replace("\"LevelWalkPlaceholder\"", "\"None\""));
        var body = scene.All().Select(e => e.Get<CharacterController>()).OfType<CharacterController>().Single();
        using var runner = new ScriptRunner(scene);
        foreach (var stop in scene.All().Single(e => e.Name == "Tour").Children)
        {
            var to = stop.Transform.WorldPosition();
            var left = 0f;
            for (var frame = 0; ; frame++)
            {
                var way = (to - body.Feet) with { Y = 0 };
                left = way.Length();
                if (left < 0.2f) break;
                Assert.True(frame < 60 * 12, $"Stuck at {body.Feet} on the way to {stop.Name} ({to}), by {body.WallEntity?.Name}");
                runner.Tick(1f / 60);
                body.SimpleMove(way / left * 2.6f);
            }
            if (stop.Name.StartsWith("Stop")) Assert.True(MathF.Abs(body.Feet.Y - to.Y) < 0.3f, $"At {stop.Name} the feet are at {body.Feet.Y}, not {to.Y}");
        }
        Assert.InRange(body.Feet.Y, -0.01f, 0.1f);
    }

    [Fact]
    public void BuildTheLevelDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_LEVELDEMO") is not { Length: > 0 } project) return;
        var text = SceneFile.Serialize(Make()).Replace("\"LevelWalkPlaceholder\"", "\"LevelWalk\"");
        foreach (var folder in new[] { "Scripts", "Scenes", "Textures" }) Directory.CreateDirectory(Path.Combine(project, "Assets", folder));
        GroundImages.SavePng(Grid(), Path.Combine(project, "Assets", "Textures", "LevelGrid.png"));
        File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "LevelWalk.cs"), Walk + "\n");
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Level Building Demo.scene"), text);
        foreach (var made in new[] { "Scripts/LevelWalk.cs", "Scenes/Level Building Demo.scene", "Textures/LevelGrid.png" })
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
    }

    static Scene Make()
    {
        var scene = Scene.CreateNatural("Level Building Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 15.6f;

        MeshRenderer Paint(Vector3 colour, float smooth = 0.25f)
        {
            var r = new MeshRenderer { Shader = "PBR", Textures = new() { ["Texture"] = "Assets/Textures/LevelGrid.png" } };
            r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            r.Properties["Smoothness"] = [smooth];
            return r;
        }
        Entity Put(string name, Vector3 at, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            entity.Transform.Position = at;
            scene.Attach(entity, parent);
            return entity;
        }
        var level = Put("Level", default, null);
        LevelBlock Block(string name, Vector3 at, BlockRecipe recipe, Vector3 colour, float turn = 0)
        {
            var block = LevelBlock.From(recipe);
            Put(name, at, level, block, Paint(colour), Collider.MeshShape()).Transform.Rotation = new(0, turn, 0);
            return block;
        }
        void Surface(LevelBlock block, int number, string name, Vector3 colour, Func<BlockFace, bool> which, float smooth = 0.25f)
        {
            Put(name, default, block.Entity, new LevelBlockSurface { Number = number }, Paint(colour, smooth));
            foreach (var face in block.Shape.Faces.Where(which)) face.Surface = number;
            block.Shape.Changed();
        }
        static BlockRecipe Of(BlockShape shape, Vector3 size, Action<BlockRecipe>? more = null)
        {
            var recipe = BlockRecipe.For(shape);
            recipe.Size = size;
            more?.Invoke(recipe);
            return recipe;
        }
        Vector3 plaster = new(0.86f, 0.83f, 0.76f), stone = new(0.55f, 0.57f, 0.6f), wood = new(0.55f, 0.36f, 0.2f), clay = new(0.78f, 0.36f, 0.24f), teal = new(0.2f, 0.5f, 0.52f);

        Block("Ground", new(2, -0.5f, 2), Of(BlockShape.Box, new(60, 0.5f, 50)), new(0.42f, 0.5f, 0.36f));

        // The house: a floor plan drawn as walls, then doors and windows cut.
        const float floor = 0.15f, tall = 3, roof = floor + tall + 0.25f;
        var house = Block("House", new(0, floor, 0), Of(BlockShape.Plan, new(1, tall, 1), r => { r.Ceiling = true; r.Outline = [new(-6, 5), new(1, 5), new(1, 1), new(6, 1), new(6, -5), new(-6, -5)]; }), plaster);
        Cut(house, new(-1, 1.1f, 9), -Vector3.UnitZ, 1.2f, 2.2f);
        Cut(house, new(-4, 1.6f, 9), -Vector3.UnitZ, 1.8f, 1.3f);
        Cut(house, new(3.5f, 1.1f, 9), -Vector3.UnitZ, 1.2f, 2.2f);
        Cut(house, new(9, 1.6f, -2), -Vector3.UnitX, 2.4f, 1.3f);
        Cut(house, new(-9, 1.6f, -3), Vector3.UnitX, 1.6f, 1.3f);
        foreach (var x in new[] { -3f, 3 }) Cut(house, new(x, 1.6f, -9), Vector3.UnitZ, 2, 1.3f);
        Assert.True(house.Shape.IsClosed);
        var mesh = house.Shape;
        bool Inside(BlockFace f) => mesh.Centre(f) is var c && mesh.Raycast(new Ray(c + mesh.Normal(f) * 0.05f, Vector3.UnitY)) is { Distance: < tall + 0.1f };
        Surface(house, 1, "Floor and Terrace", wood, f => mesh.Normal(f).Y > 0.9f && mesh.Area(f) > 5, 0.45f);
        Surface(house, 2, "Window and Door Frames", clay, f => mesh.Area(f) < 0.7f);
        Surface(house, 3, "Rooms Inside", new(0.7f, 0.8f, 0.8f), f => f.Surface == 0 && MathF.Abs(mesh.Normal(f).Y) < 0.1f && Inside(f));
        Cut(Block("Inner Wall", new(1, floor, -2), Of(BlockShape.Box, new(0.2f, tall, 5.5f)), new(0.7f, 0.8f, 0.8f)), new(5, 1.1f, 0.5f), -Vector3.UnitX, 1.1f, 2.2f);

        // Up to the roof, which has a wall round it with a gap at each end of the way across.
        Block("Stairs", new(-6.8f, 0, 2.5f), Of(BlockShape.Stairs, new(1.6f, roof, 5), r => r.Steps = 17), stone);
        var landing = Block("Landing", new(-6.8f, 0, -0.8f), Of(BlockShape.Box, new(1.6f, roof, 1.6f)), stone);
        landing.Shape.Bevel([landing.Shape.Edges().Keys.Single(e => landing.Shape.Points[e.A] is { X: < 0, Z: < 0 } a && landing.Shape.Points[e.B] is { X: < 0, Z: < 0 })], 0.35f);
        BlockRecipe Solid(params Vector2[] outline) => Of(BlockShape.Plan, new(1, 0.9f, 1), r => { r.Walls = false; r.Outline = [.. outline]; });
        var north = Block("Roof Wall North", new(0, roof, 0), Solid(new(-6, -1.5f), new(-5.75f, -1.5f), new(-5.75f, -4.75f), new(5.75f, -4.75f), new(5.75f, -2.7f), new(6, -2.7f), new(6, -5), new(-6, -5)), plaster);
        var south = Block("Roof Wall South", new(0, roof, 0), Solid(new(-6, -0.1f), new(-6, 5), new(1, 5), new(1, 1), new(6, 1), new(6, -1.3f), new(5.75f, -1.3f), new(5.75f, 0.75f), new(0.75f, 0.75f), new(0.75f, 4.75f), new(-5.75f, 4.75f), new(-5.75f, -0.1f)), plaster);
        foreach (var wall in new[] { north, south }) Surface(wall, 1, "Coping", clay, f => wall.Shape.Normal(f).Y > 0.9f);

        // The bridge, on an arch, to a tower with stairs winding up inside.
        Block("Bridge", new(7.45f, roof - 0.3f, -2), Of(BlockShape.Box, new(2.9f, 0.3f, 1.4f)), stone);
        Block("Bridge Arch", new(7.35f, 0, -2), Of(BlockShape.Arch, new(2.7f, roof - 0.3f, 1), r => r.Sides = 16), stone);
        var tower = Block("Tower", new(11, 0, -2), Of(BlockShape.Pipe, new(5, 6.4f, 5), r => { r.Sides = 8; r.Thickness = 0.3f; }), teal);
        foreach (var face in tower.Shape.Faces) face.Smooth = 0;
        Vector3 Way(float angle) => new(MathF.Sin(angle * MathF.PI / 180), 0, MathF.Cos(angle * MathF.PI / 180));
        Cut(tower, Way(315) * 6 + new Vector3(0, 1.1f, 0), -Way(315), 1.1f, 2.2f);
        Cut(tower, Way(270) * 6 + new Vector3(0, roof + 1.1f, 0), -Way(270), 1.1f, 2.2f);
        foreach (var angle in new[] { 0f, 90, 180 }) Cut(tower, Way(angle) * 6 + new Vector3(0, 4.6f, 0), -Way(angle), 0.8f, 1.4f);
        Surface(tower, 1, "Frames", clay, f => tower.Shape.Area(f) < 0.7f && MathF.Abs(tower.Shape.Normal(f).Y) < 0.1f || tower.Shape.Normal(f).Y > 0.9f);
        Block("Spiral Stairs", new(11, 0, -2), Of(BlockShape.SpiralStairs, new(3.95f, roof, 3.95f), r => { r.Steps = 20; r.Turn = 290; r.Thickness = 0.25f; }), wood, 340);

        // The way in.
        Block("Gate", new(-1, 0, 13), Of(BlockShape.Arch, new(4, 3.6f, 0.9f), r => { r.Thickness = 0.8f; r.Sides = 20; }), clay);
        for (var i = 0; i < 4; i++)
        {
            // A plinth pulled out of a box: inset the top, raise it, then cut the corners off.
            var plinth = Block($"Plinth {i + 1}", new(i % 2 == 0 ? -3.2f : 1.2f, 0, 10.5f - i / 2 * 3), Of(BlockShape.Box, new(1.1f, 0.35f, 1.1f)), stone);
            var shape = plinth.Shape;
            int Top() => shape.Faces.FindIndex(f => shape.Normal(f).Y > 0.99f && shape.Centre(f).Y > shape.Points.Max(p => p.Y) - 0.01f);
            shape.Inset([Top()], 0.15f);
            shape.Extrude([Top()], 0.9f);
            shape.Inset([Top()], -0.1f);
            shape.Extrude([Top()], 0.15f);
            shape.Bevel(shape.EdgesOf(shape.Faces[Top()]), 0.05f);
            Assert.True(shape.IsClosed);
            Block($"Ornament {i + 1}", plinth.Entity!.Transform.Position + new Vector3(0, 1.4f, 0), Of(i / 2 == 0 ? BlockShape.Cone : BlockShape.Cylinder, new(0.6f, 0.8f, 0.6f), r => r.Sides = 24), teal);
        }
        Block("Ramp", new(-11, 0, 3), Of(BlockShape.Ramp, new(2.5f, 1.2f, 5)), stone);
        Block("Lookout", new(-11, 0, -1), Of(BlockShape.Room, new(2.5f, 1.2f, 3), r => { r.Floor = false; r.Ceiling = false; r.Thickness = 1.24f; }), stone);

        // The tour, corner by corner.
        var tour = Put("Tour", default, null);
        (float X, float Y, float Z)[] stops =
        [
            (-1, 0, 13), (-1, 0, 6.5f), (-1, floor, 3.5f), (-1.2f, floor, -1.5f), (2.6f, floor, -1.5f), (3.5f, floor, 0), (3.5f, 0, 3.5f), (0, 0, 7.2f), (-6.8f, 0, 6.8f), (-6.8f, 0, 5.4f), (-6.8f, roof, -0.7f),
            (-3, roof, -0.8f), (-1, roof, 2.5f), (2, roof, -1.5f), (5, roof, -2), (8.4f, roof, -2), (9.7f, roof, -2),
        ];
        for (var i = 0; i < stops.Length; i++) Put($"Stop {i + 1}", new(stops[i].X, stops[i].Y, stops[i].Z), tour);
        // Down the tower: round the pole on the steps, and out of the door at the bottom.
        for (var angle = 262f; angle >= -8; angle -= 18) Put($"Down {angle}", new Vector3(11, 0, -2) + Way(angle) * 1.3f, tour);
        foreach (var (n, out_) in new[] { (1, 1.5f), (2, 5f) }) Put($"Out {n}", new Vector3(11, 0, -2) + Way(315) * out_, tour);
        Put("Out 3", new(4, 0, 9), tour);
        Put("Out 4", new(2.5f, 0, 14.5f), tour);

        var walker = Put("Walker", new(-1, 0.95f, 17), null, new CharacterController { Height = 1.8f, Radius = 0.28f }, new LevelWalkPlaceholder());
        walker.Transform.Position = new(-1, 0.95f, 17);
        var canvas = Put("Words", default, null, new Canvas());
        Put("Help", default, canvas, new UIText { Anchor = UIAnchor.Bottom, Offset = new(0, -30), Size = new(1200, 50), Text = "WASD to walk, drag to look, Space to jump, T for the tour.", FontSize = 24, OutlineWidth = 2, OutlineColor = new(0, 0, 0, 0.7f) });
        var camera = scene.Active<Camera>().Single();
        camera.Entity!.Transform.Position = new(-1, 1.65f, 17);
        camera.Entity.Transform.Rotation = default;

        return scene;
    }
}

public sealed class LevelWalkPlaceholder : Script;
