using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Marks and Trails Demo</b> scene from code: a wall to shoot at, marks on the floor, a beam, cables and trails. Runs only with GEEWIZ_BUILD_MARKSDEMO set to a project's folder.</summary>
public class MarksDemoSceneBuilder
{
    const string Shooter = """
        using System.Numerics;
        using Geewiz;

        /// <summary>The Marks and Trails Demo's gun: click to shoot. The shot leaves a hole in what it hits, and a tracer to it.</summary>
        public class MarksShooter : Script
        {
            public DecalPicture picture = DecalPicture.BulletHole;
            [Range(0.05f, 2)] public float size = 0.22f;
            [Tooltip("Seconds each mark stays (0: until there are 200)")] public float lifetime = 30;

            void Update()
            {
                if (!Input.MousePressed(0) || Camera.Main is not { } camera) return;
                var ray = camera.ScreenPointToRay(Input.MousePosition);
                if (!Physics.Raycast(ray, out var hit)) return;
                Decal.Spawn(hit, picture, size, lifetime);

                // The tracer: an object of its own, which removes itself when its trail has gone.
                var tracer = Spawn("Tracer", ray.Origin + new Vector3(0.3f, -0.3f, 0));
                tracer.Add(new MarksTracer { target = hit.Point });
            }

            static Entity Spawn(string name, Vector3 at)
            {
                var entity = Camera.Main.Entity.Scene.Create(name);
                entity.Transform.Position = at;
                entity.Add(new TrailRenderer { Width = 0.05f, Time = 0.12f, Color = new Vector4(1, 0.75f, 0.35f, 1), Intensity = 8, Blend = ParticleBlend.Additive, Softness = 1, DestroyWhenFinished = true });
                return entity;
            }
        }

        /// <summary>Flies to where the shot landed, then lets its trail run out.</summary>
        public class MarksTracer : Script
        {
            public Vector3 target;
            public float speed = 90;

            void Update()
            {
                var left = target - Position;
                var step = speed * Time.Delta;
                if (left.Length() > step) { Position += Vector3.Normalize(left) * step; return; }
                Position = target;
                Get<TrailRenderer>().Emitting = false;
            }
        }
        """;

    const string Orbit = """
        using System;
        using System.Numerics;
        using Geewiz;

        /// <summary>Carries the object round a circle, dipping as it goes.</summary>
        public class MarksOrbit : Script
        {
            public Vector3 centre;
            public float radius = 1, turnsASecond = 0.5f, dip = 0.4f, startAt;

            void Update()
            {
                var angle = (Time.Elapsed * turnsASecond + startAt) * MathF.Tau;
                Position = centre + new Vector3(MathF.Cos(angle) * radius, MathF.Sin(angle * 2) * dip, MathF.Sin(angle) * radius);
            }
        }
        """;

    [Fact]
    public void BuildTheMarksDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_MARKSDEMO") is not { Length: > 0 } project) return;
        var scene = Scene.CreateNatural("Marks and Trails Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Active<Volume>().Single().ScreenSpaceReflections = new() { Active = true, Intensity = 1, MaxDistance = 30 };   // (the wall and the sky in the puddle)
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.2f;
        Entity Put(string name, Vector3 at, Vector3 turn, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            (entity.Transform.Position, entity.Transform.Rotation) = (at, turn);
            scene.Attach(entity, parent);
            return entity;
        }
        MeshRenderer Solid(PrimitiveShape shape, Vector4 colour, float smooth = 0.25f)
        {
            var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
            r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            r.Properties["Smoothness"] = [smooth];
            return r;
        }
        Entity Block(string name, Vector3 at, Vector3 size, Vector4 colour, float turn = 0, float smooth = 0.25f)
        {
            var e = Put(name, at, new(0, turn, 0), null, Solid(PrimitiveShape.Cube, colour, smooth), Collider.Box());
            e.Transform.Scale = size;
            return e;
        }
        Block("Floor", new(0, -0.5f, 0), new(40, 1, 40), new(0.52f, 0.5f, 0.47f, 1), smooth: 0.3f);
        Block("Wall", new(0, 1.75f, -4), new(12, 3.5f, 0.4f), new(0.72f, 0.67f, 0.6f, 1));
        Block("Crate", new(3.4f, 0.6f, -1.2f), new(1.2f, 1.2f, 1.2f), new(0.55f, 0.36f, 0.2f, 1), 24);
        var ball = Put("Ball", new(-3.6f, 0.8f, -1.6f), default, null, Solid(PrimitiveShape.Sphere, new(0.85f, 0.86f, 0.88f, 1), 0.55f), Collider.Sphere());
        ball.Transform.Scale = new(1.6f);

        // A decal points down its own Y: turned 90 degrees about X, onto the wall.
        var onWall = new Vector3(90, 0, 0);
        var marks = Put("Marks", default, default, null);
        Vector2[] holes = [new(-1.5f, 1.4f), new(-1.1f, 1.9f), new(-0.75f, 1.55f), new(-1.3f, 2.3f), new(-0.4f, 2.05f), new(-1.85f, 1.95f)];
        for (var i = 0; i < holes.Length; i++) Put($"Bullet Hole {i + 1}", new(holes[i], -3.8f), onWall, marks, new Decal { Picture = DecalPicture.BulletHole, Size = new(0.3f, 0.2f, 0.3f) });
        Put("Paint Splat", new(1.3f, 2.2f, -3.8f), onWall, marks, new Decal { Picture = DecalPicture.Splat, Size = new(1.7f, 0.4f, 1.7f), Color = new(0.05f, 0.42f, 0.75f, 1), ShineAmount = 0.8f, Smoothness = 0.8f });
        Put("Second Splat", new(1.95f, 1.75f, -3.8f), onWall, marks, new Decal { Picture = DecalPicture.Splat, Size = new(1.1f, 0.4f, 1.1f), Color = new(0.95f, 0.65f, 0.08f, 1), ShineAmount = 0.8f, Smoothness = 0.8f, Order = 1 });
        Put("Cracks", new(-3.6f, 2.4f, -3.8f), onWall, marks, new Decal { Picture = DecalPicture.Cracks, Size = new(1.9f, 0.3f, 1.9f) });
        Put("Rune", new(4.2f, 2.2f, -3.8f), onWall, marks, new Decal { Picture = DecalPicture.Ring, Size = new(1.3f, 0.4f, 1.3f), Color = new(0.25f, 0.95f, 0.8f, 1), Glow = 4 });
        Put("Puddle", new(0.9f, 0, 1.4f), default, marks, new Decal { Picture = DecalPicture.Puddle, Size = new(4.2f, 0.2f, 3), Color = new(0.12f, 0.11f, 0.1f, 1), ColorAmount = 0.6f, ShineAmount = 1, Smoothness = 0.97f });
        Put("Scorch", new(3, 0.2f, -1), default, marks, new Decal { Picture = DecalPicture.Scorch, Size = new(3.4f, 3, 3.4f), AngleFade = 0 });
        Put("Paint on Ball", new(-3.4f, 1.5f, -1.1f), new(35, 10, 0), marks, new Decal { Picture = DecalPicture.Splat, Size = new(1.1f, 1.2f, 1.1f), Color = new(0.75f, 0.08f, 0.1f, 1), ShineAmount = 0.8f, Smoothness = 0.8f });

        var lines = Put("Lines", default, default, null);
        var (left, right) = (Put("Left Post Top", new(-5.6f, 3.5f, -3.4f), default, lines), Put("Right Post Top", new(5.6f, 3.5f, -3.4f), default, lines));
        for (var i = 0; i < 2; i++) Put($"Cable {i + 1}", default, default, left, new LineRenderer { End = right, Sag = 0.55f + i * 0.3f, Width = 0.035f, Color = new(0.05f, 0.05f, 0.06f, 1), Lit = true });
        Put("Beam", new(-5.4f, 0.5f, -3.6f), default, lines, new LineRenderer { Points = [Vector3.Zero, new(10.8f, 0, 0)], Width = 0.09f, Color = new(1, 0.15f, 0.12f, 1), Blend = ParticleBlend.Additive, Softness = 1, Intensity = 7 });
        Put("Path on the Floor", new(-2.6f, 0.015f, 1.6f), default, lines, new LineRenderer { Points = [new(-1.6f, 0, 0), new(-0.6f, 0, 0.7f), new(0.4f, 0, -0.1f), new(1.6f, 0, 0.7f)], Smooth = true, Width = 0.16f, Facing = RibbonFacing.Up, Color = new(1, 1, 1, 0.85f), Lit = true });

        Vector4[] colours = [new(0.35f, 0.75f, 1, 1), new(1, 0.5f, 0.2f, 1), new(0.7f, 1, 0.4f, 1)];
        for (var i = 0; i < colours.Length; i++)
        {
            var tip = Put($"Mover {i + 1}", new(-3.6f, 1, -1.6f), default, null, Solid(PrimitiveShape.Sphere, colours[i]),
                new TrailRenderer { Width = 0.16f, Time = 0.85f, MinDistance = 0.05f, Color = colours[i], Intensity = 2.5f, Softness = 0.5f, Blend = ParticleBlend.Additive },
                new OrbitPlaceholder { centre = new(-3.6f, 1.1f, -1.6f), radius = 1.35f, turnsASecond = 0.55f, dip = 0.45f, startAt = i / 3f });
            tip.Transform.Scale = new(0.14f);
        }

        var camera = scene.Active<Camera>().Single();
        camera.Entity!.Transform.Position = new(0.2f, 2, 6.2f);
        camera.Entity.Transform.Rotation = new(-7, 0, 0);
        camera.Entity.Add(new ShooterPlaceholder());

        var text = SceneFile.Serialize(scene).Replace("\"ShooterPlaceholder\"", "\"MarksShooter\"").Replace("\"OrbitPlaceholder\"", "\"MarksOrbit\"");
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scripts"));
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scenes"));
        File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "MarksShooter.cs"), Shooter + "\n");
        File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "MarksOrbit.cs"), Orbit + "\n");
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Marks and Trails Demo.scene"), text);
        foreach (var made in new[] { "Scripts/MarksShooter.cs", "Scripts/MarksOrbit.cs", "Scenes/Marks and Trails Demo.scene" })
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
    }
}

public sealed class ShooterPlaceholder : Script;
public sealed class OrbitPlaceholder : Script { public Vector3 centre; public float radius, turnsASecond, dip, startAt; }
