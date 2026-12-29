using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Cutting shapes into pieces (<see cref="Fracture"/>), and things that break in a running game.</summary>
public class BreakingTests
{
    // ---------------------------------------------------------------- cutting

    static List<CutTriangle> Shape(Mesh mesh, Matrix4x4? at = null, int skin = 0)
    {
        var m = at ?? Matrix4x4.Identity;
        CutVertex V(uint i) => new(Vector3.Transform(mesh.Positions[(int)i], m), Vector3.Normalize(Vector3.TransformNormal(mesh.Normals[(int)i], m)), mesh.UVs?[(int)i] ?? default);
        var list = new List<CutTriangle>();
        for (var i = 0; i < mesh.Indices.Count; i += 3) list.Add(new(V(mesh.Indices[i]), V(mesh.Indices[i + 1]), V(mesh.Indices[i + 2]), skin));
        return list;
    }

    static List<CutTriangle> Named(string shape)
    {
        switch (shape)
        {
            case "cube": return Shape(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(2, 1, 1.5f) * Matrix4x4.CreateTranslation(3, 1, -2));
            case "sphere": return Shape(Primitives.Get(PrimitiveShape.Sphere));
            case "cylinder": return Shape(Primitives.Get(PrimitiveShape.Cylinder), Matrix4x4.CreateScale(0.5f, 1, 0.5f));
            case "pane": return Shape(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(2, 1.5f, 0.02f));
            case "wall": return Shape(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(3, 2, 0.22f));
            case "arch":
            {
                // Two legs and a lintel, one outline.
                Vector2[] outline = [new(-1.5f, 0), new(-0.8f, 0), new(-0.8f, 1.6f), new(0.8f, 1.6f), new(0.8f, 0), new(1.5f, 0), new(1.5f, 2.2f), new(-1.5f, 2.2f)];
                return Prism([outline], 0.5f);
            }
            case "frame":
            {
                // A square with a square hole through it.
                Vector2[] outside = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)], hole = [new(-0.5f, -0.5f), new(-0.5f, 0.5f), new(0.5f, 0.5f), new(0.5f, -0.5f)];
                return Prism([outside, hole], 0.4f);
            }
            default: throw new ArgumentException(shape);
        }
    }

    /// <summary>Outlines (anticlockwise round what is solid) pushed through to a depth; the ends are filled by the cutter itself, from longer sides.</summary>
    static List<CutTriangle> Prism(Vector2[][] outlines, float depth)
    {
        var list = new List<CutTriangle>();
        var builder = new MeshBuilder();
        foreach (var outline in outlines)
            for (var i = 0; i < outline.Length; i++)
            {
                var (a, b) = (outline[i], outline[(i + 1) % outline.Length]);
                builder.AddFlatQuad(new(a.X, a.Y, depth), new(b.X, b.Y, depth), new(b.X, b.Y, -depth), new(a.X, a.Y, -depth));
            }
        var sides = Shape(builder.ToMesh());
        if (Vector3.Dot(sides[0].Cross, Vector3.Cross(new Vector3(outlines[0][1] - outlines[0][0], 0), Vector3.UnitZ)) < 0) sides = [.. sides.Select(t => t with { B = t.C, C = t.B })];
        var ends = Fracture.Slice(sides, Vector3.UnitZ, depth / 2, 0);
        return Fracture.Slice(ends, -Vector3.UnitZ, depth / 2, 0);
    }

    static float Volume(string shape) => shape switch
    {
        "cube" => 3, "pane" => 0.06f, "wall" => 1.32f, "arch" => (3 * 2.2f - 1.6f * 1.6f) * 0.5f, "frame" => 3 * 0.4f, _ => Fracture.Measure(Named(shape)).Volume,
    };

    [Theory]
    [InlineData("cube", BreakPattern.Chunks)] [InlineData("sphere", BreakPattern.Chunks)] [InlineData("cylinder", BreakPattern.Chunks)] [InlineData("arch", BreakPattern.Chunks)] [InlineData("frame", BreakPattern.Chunks)]
    [InlineData("cube", BreakPattern.Splinters)] [InlineData("cylinder", BreakPattern.Splinters)] [InlineData("frame", BreakPattern.Splinters)]
    [InlineData("wall", BreakPattern.Bricks)] [InlineData("cube", BreakPattern.Bricks)] [InlineData("arch", BreakPattern.Bricks)]
    [InlineData("pane", BreakPattern.Shards)] [InlineData("frame", BreakPattern.Shards)] [InlineData("cylinder", BreakPattern.Shards)]
    public void ThePieces_FillTheWhole_AndAreEachClosed(string shape, BreakPattern pattern)
    {
        for (var seed = 1; seed <= 4; seed++)
        {
            var pieces = Fracture.Cut(Named(shape), new CutSettings(pattern, 30, seed, new(0.4f, 0.2f, 0.3f)), 1);
            Assert.True(pieces.Length > 5, $"{pieces.Length} pieces");
            Assert.InRange(pieces.Sum(p => p.Volume), Volume(shape) * 0.998f, Volume(shape) * 1.002f);
            // Every cut leaves a few flat faces, not a heap of slivers.
            Assert.InRange(pieces.Sum(p => p.Triangles.Count(t => t.Across >= 0)), 1, pieces.Length * 90 + Named(shape).Count * 8);
            foreach (var piece in pieces)
            {
                // Nothing missing: the sides of a closed shape cancel out, whichever way they are added up.
                var area = piece.Triangles.Sum(t => t.Cross.Length()) / 2;
                Assert.True(piece.Triangles.Aggregate(Vector3.Zero, (sum, t) => sum + t.Cross / 2).Length() < area * 0.002f, $"{shape} {pattern} {seed}: a piece has a hole in it");
                Assert.All(piece.Triangles, t => Assert.True(t.Skin == 0 || Vector3.Dot(t.Cross, t.A.Normal) > -area * 1e-4f));
                Assert.True(piece.Hull.Valid);
            }
        }
    }

    [Fact]
    public void ThingsBuiltOfPartsThatRunIntoEachOther_AreFilledAsOne()
    {
        // Two crossed beams: a cut through the crossing must not leave a hollow where both are.
        var beams = Shape(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(3, 0.5f, 0.5f)).Concat(Shape(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(0.4f, 3, 0.4f))).ToList();
        var half = Fracture.Slice(beams, Vector3.UnitX, 0.05f, 1);
        var cut = half.Where(t => t.Skin == 1).Sum(t => t.Cross.Length()) / 2;
        Assert.Equal(3 * 0.4f + 0.5f * 0.5f - 0.4f * 0.5f, cut, 0.002f);
    }

    [Fact]
    public void AnOpenShape_StillGivesPieces()
    {
        var open = Named("cube").Skip(2).ToList();     // one side missing
        var pieces = Fracture.Cut(open, new CutSettings(BreakPattern.Chunks, 12, 1, Vector3.One), 1);
        Assert.InRange(pieces.Length, 8, 20);
        Assert.All(pieces, p => Assert.True(float.IsFinite(p.Volume) && p.Volume > 0));
    }

    [Fact]
    public void SplintersRunAlongTheGrain_AndShardsAreSmallNearTheBlow()
    {
        var plank = Fracture.Cut(Shape(Primitives.Get(PrimitiveShape.Cube), Matrix4x4.CreateScale(0.4f, 3, 0.4f)), new(BreakPattern.Splinters, 16, 3, Vector3.One), 1);
        Assert.True(plank.Average(p => (p.Max.Y - p.Min.Y) / MathF.Max(p.Max.X - p.Min.X, p.Max.Z - p.Min.Z)) > 2.5f);

        var hit = new Vector3(0.6f, 0.4f, 0);
        var pane = Fracture.Cut(Named("pane"), new(BreakPattern.Shards, 60, 3, Vector3.One, hit), 1).OrderBy(p => Vector3.Distance(p.Centre, hit)).ToList();
        Assert.InRange(pane.Count, 40, 110);
        Assert.True(pane.Take(10).Average(p => p.Volume) * 4 < pane.TakeLast(10).Average(p => p.Volume));
    }

    [Fact]
    public void PiecesKnowTheirNeighbours_BothWays()
    {
        foreach (var pattern in Enum.GetValues<BreakPattern>())
        {
            var pieces = Fracture.Cut(Named("wall"), new(pattern, 60, 2, new(0.44f, 0.2f, 0.22f)), 1);
            for (var i = 0; i < pieces.Length; i++) foreach (var other in pieces[i].Links) Assert.Contains(i, pieces[other].Links);
            // All one thing: everything can be reached from anywhere.
            var seen = new HashSet<int> { 0 };
            var next = new Queue<int>([0]);
            while (next.TryDequeue(out var at)) foreach (var other in pieces[at].Links) if (seen.Add(other)) next.Enqueue(other);
            Assert.Equal(pieces.Length, seen.Count);
        }
    }

    // ---------------------------------------------------------------- the running game

    static Entity Put(Scene scene, string name, Vector3 at, Vector3 size, params Component[] more)
    {
        var entity = new Entity { Name = name };
        (entity.Transform.Position, entity.Transform.Scale) = (at, size);
        entity.Add(new MeshRenderer());
        entity.Add(Collider.Box());
        foreach (var component in more) entity.Add(component);
        scene.Attach(entity, null);
        return entity;
    }

    static Scene World()
    {
        var scene = new Scene();
        Put(scene, "Floor", new(0, -0.5f, 0), new(60, 1, 60));
        return scene;
    }

    static Breakable Of(BreakMaterial material, Action<Breakable>? change = null)
    {
        var made = new Breakable();
        made.Use(material);
        change?.Invoke(made);
        return made;
    }

    static void Run(ScriptRunner runner, float seconds) { for (var i = 0; i < seconds * 60; i++) runner.Tick(1f / 60); }
    static List<Entity> Loose(Scene scene) => [.. scene.Active<BrokenPiece>().Where(p => p.Kind is not null).Select(p => p.Entity!)];
    static BrokenRemains? Standing(Scene scene) => scene.Active<BrokenRemains>().FirstOrDefault(r => !r.IsFalling);

    [Fact]
    public void ADroppedPot_BreaksOnTheFloor_IntoPiecesOfTheSameWeight_ThatLieThere()
    {
        var scene = World();
        var pot = Put(scene, "Pot", new(0, 4, 0), new(0.5f), Of(BreakMaterial.Pottery, b => b.PiecesBreakAgain = 0), new Rigidbody { Mass = 6 });
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.5f);
        Assert.Same(scene, pot.Scene);
        Run(runner, 3);
        Assert.Null(pot.Scene);
        var pieces = Loose(scene);
        Assert.InRange(pieces.Count, 10, 25);
        Assert.Equal(6, pieces.Sum(p => p.Get<Rigidbody>()!.Mass), 0.05f);
        Assert.All(pieces, p => Assert.InRange(p.Transform.WorldPosition().Y, -0.05f, 0.5f));
        Assert.All(pieces, p => Assert.True(p.Get<Rigidbody>()!.Velocity.Length() < 0.5f));
        Assert.All(pieces, p => Assert.Equal("Pot Pieces", p.Parent!.Name));
    }

    [Fact]
    public void AGentleTouch_BreaksNothing()
    {
        var scene = World();
        var pot = Put(scene, "Pot", new(0, 0.27f, 0), new(0.5f), Of(BreakMaterial.Pottery), new Rigidbody { Mass = 6 });
        var wall = Put(scene, "Wall", new(3, 1, 0), new(0.2f, 2, 3), Of(BreakMaterial.Brick));
        using var runner = new ScriptRunner(scene);
        Run(runner, 1);
        Assert.True(pot.Active && wall.Active);
        Assert.Empty(Loose(scene));
        Assert.True(wall.Get<Breakable>()!.WasHeld);
    }

    [Fact]
    public void AHeavyBall_KnocksAHoleInABrickWall_TheRestStands_AndTheBallGoesOnThrough()
    {
        var scene = World();
        var wall = Put(scene, "Wall", new(0, 1.5f, 0), new(5, 3, 0.22f), Of(BreakMaterial.Brick, b => b.PiecesStay = 0));
        var ball = Put(scene, "Ball", new(0.3f, 1.4f, -4), new(0.6f), new Rigidbody { Mass = 120, Velocity = new(0, 1, 14) });
        using var runner = new ScriptRunner(scene);
        Run(runner, 2);
        Assert.False(wall.Active);
        Assert.True(wall.Get<Breakable>()!.IsBroken);
        var left = Standing(scene)!;
        var loose = Loose(scene);
        Assert.InRange(loose.Count, 3, 60);
        Assert.True(left.PiecesLeft > 60, $"{left.PiecesLeft} stand");
        Assert.True(ball.Transform.WorldPosition().Z > 1, $"ball at {ball.Transform.WorldPosition()}");
        // There is a real hole: a ray goes through it, and not through the wall beside it.
        Assert.False(Physics.Raycast(new(0.3f, 1.45f, -2), Vector3.UnitZ, out _, 2.3f));
        Assert.True(Physics.Raycast(new(2.2f, 0.3f, -2), Vector3.UnitZ, out var hit, 3));
        Assert.Same(left.Entity, hit.Entity);
    }

    [Fact]
    public void KnockingOutThePillars_BringsDownWhatStoodOnThem()
    {
        var scene = World();
        var one = Put(scene, "Pillar A", new(-2, 1, 0), new(0.5f, 2, 0.5f), Of(BreakMaterial.Concrete));
        var two = Put(scene, "Pillar B", new(2, 1, 0), new(0.5f, 2, 0.5f), Of(BreakMaterial.Concrete));
        var roof = Put(scene, "Roof", new(0, 2.15f, 0), new(5, 0.3f, 2), Of(BreakMaterial.Concrete, b => b.BreakingMomentum = 1e9f));
        var lamp = Put(scene, "Floating", new(0, 5, 0), new(0.5f), Of(BreakMaterial.Glass));
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.3f);
        Assert.True(roof.Get<Breakable>()!.WasHeld);
        Assert.False(lamp.Get<Breakable>()!.WasHeld);
        void Smash(Entity pillar) { for (var i = 0; i < 5; i++) if (Breaking.Target(pillar) is not null || Standing(scene) is not null) Breaking.Explode(pillar.Transform.WorldPosition(), 1.6f, 4000, 5, effect: false); }
        Smash(one);
        Run(runner, 1);
        Assert.True(roof.Transform.WorldPosition().Y > 2.1f, "still on the other pillar");
        Smash(two);
        Run(runner, 2);
        Assert.True(!roof.Active || roof.Transform.WorldPosition().Y < 1.4f, $"roof at {roof.Transform.WorldPosition().Y}");
        Assert.Equal(5, lamp.Transform.WorldPosition().Y);     // floated from the start
    }

    [Fact]
    public void ALumpNothingHolds_ComesDownInOne()
    {
        var scene = World();
        var pillar = Put(scene, "Pillar", new(0, 2, 0), new(0.6f, 4, 0.6f), Of(BreakMaterial.Concrete, b => { b.HoleSize = 0.9f; b.PiecesBreakAgain = 0; }));
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);
        for (var i = 0; i < 4; i++) Breaking.Damage(i == 0 ? pillar : Standing(scene)!.Entity!, 900, new(0, 1.5f, 0.3f), new(0, 0, -2), 0.9f);
        Run(runner, 0.1f);
        var falling = scene.Active<BrokenRemains>().Single(r => r.IsFalling);
        Assert.True(falling.PiecesLeft >= 5);
        var from = falling.Pieces.Max(p => p.Cut.Centre.Y);
        Assert.NotNull(Standing(scene));     // its foot
        Assert.True(from > 0.5f);
        var high = falling.Entity!.Transform.WorldPosition().Y;
        Run(runner, 0.4f);
        Assert.True(falling.Entity is null || falling.Entity.Transform.WorldPosition().Y < high - 0.2f, $"from {high} to {falling.Entity?.Transform.WorldPosition()}, {falling.PiecesLeft} left, {falling.Pieces.Min(p => p.Cut.Centre.Y)}; standing {Standing(scene)?.Pieces.Max(p => p.Cut.Max.Y)}; loose {string.Join(' ', Loose(scene).Select(l => l.Transform.WorldPosition().Y.ToString("0.0")))}");
    }

    [Fact]
    public void Bullets_WearItDown_AndTheWindowsBrokenEdgesStayInTheFrame()
    {
        var scene = World();
        foreach (var x in new[] { -1.1f, 1.1f }) Put(scene, "Post", new(x, 1, 0), new(0.2f, 2, 0.2f));
        Put(scene, "Window", new(0, 1, 0), new(2, 2, 0.02f), Of(BreakMaterial.Glass));
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);
        Assert.False(Breaking.Damage(scene.All().Single(e => e.Name == "Window"), 2, new(0, 1, 0)));
        var shot = Put(scene, "Bullet", new(0.2f, 1.2f, -3), new(0.05f), new Bullet { Damage = 10 });
        shot.Remove(shot.Get<Collider>()!);
        shot.Get<Bullet>()!.Fire(Vector3.UnitZ);
        Run(runner, 0.5f);
        var left = Standing(scene)!;
        Assert.True(left.PiecesLeft > 10);
        Assert.NotEmpty(Loose(scene));
        Assert.All(left.Pieces, p => Assert.True(left.Groups().Single(g => g.Contains(p)).Any(q => q.Anchored)));
    }

    sealed class Listener : Script
    {
        public BreakHit? Hurt, Broke;
        public ExplosionHit? Blast;
        void OnDamaged(BreakHit hit) => Hurt = hit;
        void OnBroken(BreakHit hit) => Broke = hit;
        void OnExplosion(ExplosionHit hit) => Blast = hit;
    }

    [Fact]
    public void ScriptsHear_AndBreakThingsThemselves()
    {
        var scene = World();
        var ears = new Listener();
        var crate = Put(scene, "Crate", new(0, 0.5f, 0), Vector3.One, Of(BreakMaterial.Wood), ears);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        Assert.False(Breaking.Damage(crate, 12, new(0, 1, 0), new(0, -1, 0)));
        Assert.Equal(0.6f, ears.Hurt!.Left, 0.001f);
        Assert.Null(ears.Broke);
        Assert.True(crate.Get<Breakable>()!.Break());
        Assert.False(crate.Get<Breakable>()!.Break());
        Assert.InRange(ears.Broke!.Pieces.Count, 12, 40);
        Assert.Equal(550, ears.Broke.Pieces.Sum(p => p.Get<Rigidbody>()!.Mass), 2f);
        Run(runner, 0.1f);
        Assert.Null(crate.Scene);
    }

    [Fact]
    public void OneBarrel_SetsOffTheNext()
    {
        var scene = World();
        var barrels = Enumerable.Range(0, 4).Select(i => Put(scene, $"Barrel {i}", new(i * 2, 0.5f, 0), new(0.7f, 1, 0.7f), Of(BreakMaterial.Wood), new Explosive { Radius = 3.5f }, new Rigidbody { Mass = 40 })).ToList();
        var ears = new Listener();
        Put(scene, "Witness", new(8, 0.5f, 0), new(0.5f), ears);
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.2f);
        barrels[0].Get<Breakable>()!.Break();
        Run(runner, 0.05f);
        Assert.True(barrels[1].Active);
        Run(runner, 1.5f);
        Assert.All(barrels, b => Assert.Null(b.Scene));
        Assert.Same(barrels[3], ears.Blast!.By);
        Assert.Contains(Loose(scene), p => (p.Transform.WorldPosition() - new Vector3(3, 0, 0)).Length() > 4);
    }

    [Fact]
    public void PiecesGoWhenTheirTimeIsUp_OrWhenThereAreTooMany()
    {
        var scene = World();
        var crate = Put(scene, "Crate", new(0, 0.5f, 0), Vector3.One, Of(BreakMaterial.Wood, b => b.PiecesStay = 2));
        var stays = Put(scene, "Vase", new(6, 0.5f, 0), Vector3.One, Of(BreakMaterial.Pottery, b => { b.PiecesStay = 0; b.PiecesBreakAgain = 0; }));
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        crate.Get<Breakable>()!.Break();
        stays.Get<Breakable>()!.Break();
        Run(runner, 1);
        var all = Loose(scene).Count;
        Run(runner, 3);
        var kept = Loose(scene);
        Assert.InRange(kept.Count, 10, all - 10);
        Assert.All(kept, p => Assert.Equal("Vase", p.Get<BrokenPiece>()!.Of));
        Assert.DoesNotContain(scene.All(), e => e.Name == "Crate Pieces");
        Breaking.MostPieces = 5;
        try
        {
            Put(scene, "Vase", new(-6, 0.5f, 0), Vector3.One, Of(BreakMaterial.Pottery, b => { b.PiecesStay = 0; b.PiecesBreakAgain = 0; })).Get<Breakable>()!.Break();
            Run(runner, 1);
            Assert.InRange(Loose(scene).Count, 1, 5);
        }
        finally { Breaking.MostPieces = 600; }
    }

    [Fact]
    public void BigPieces_BreakAgain()
    {
        var scene = World();
        var block = Put(scene, "Block", new(0, 3, 0), Vector3.One, Of(BreakMaterial.Stone, b => { b.Style = BreakStyle.AllAtOnce; b.Pieces = 6; b.PiecesStay = 0; b.BreakingMomentum = 50; }));
        using var runner = new ScriptRunner(scene);
        Run(runner, 0.1f);
        block.Get<Breakable>()!.Break();
        var first = Loose(scene).Count;
        var mass = Loose(scene).Sum(p => p.Get<Rigidbody>()!.Mass);
        Run(runner, 3);
        Assert.True(Loose(scene).Count > first + 5, $"{first} then {Loose(scene).Count}");
        Assert.Equal(mass, Loose(scene).Sum(p => p.Get<Rigidbody>()!.Mass), mass * 0.01f);
    }

    [Fact]
    public void WhatIsMadeOfSeveralParts_KeepsItsPictures_AndWhatHangsOnItCarriesOn()
    {
        var scene = World();
        var cart = Put(scene, "Cart", new(0, 1, 0), new(2, 1, 1), Of(BreakMaterial.Wood));
        Entity Child(string name, Vector3 at, Vector4 color, params Component[] more)
        {
            var child = new Entity { Name = name };
            (child.Transform.Position, child.Transform.Scale) = (at, new(0.3f));
            child.Add(new MeshRenderer { Color = color });
            foreach (var c in more) child.Add(c);
            scene.Attach(child, cart);
            return child;
        }
        Child("Red Knob", new(0, 0.6f, 0), new(1, 0, 0, 1));
        var lantern = Child("Lantern", new(0.4f, 0.65f, 0), Vector4.One, Collider.Box(), new Rigidbody());
        var (place, size) = (lantern.Transform.WorldPosition(), lantern.Get<MeshRenderer>()!.DrawMatrix());
        using var runner = new ScriptRunner(scene);
        cart.Get<Breakable>()!.Break();
        Assert.Null(lantern.Parent);
        Assert.True((lantern.Transform.WorldPosition() - place).Length() < 0.001f);
        Assert.Equal(size.M11, lantern.Get<MeshRenderer>()!.DrawMatrix().M11, 0.001f);
        var colours = Loose(scene).SelectMany(p => p.SelfAndDescendants()).Select(e => e.Get<MeshRenderer>()!.Color).Distinct().ToList();
        Assert.Contains(new(1, 0, 0, 1), colours);
        Assert.Contains(cart.Get<Breakable>()!.InsideColor, colours);
        Assert.Equal(3, colours.Count);
        Run(runner, 1);
        Assert.Same(scene, lantern.Scene);
    }

    [Fact]
    public void ItsSettingsAreSaved_AndEveryMaterialBreaks()
    {
        foreach (var material in Enum.GetValues<BreakMaterial>())
        {
            var scene = World();
            var thing = Put(scene, "Thing", new(0, 0.5f, 0), new(1.4f, 1, 0.3f), Of(material), new Explosive { Radius = 7, When = ExplodeWhen.Told });
            scene = SceneFile.Deserialize(SceneFile.Serialize(scene));
            thing = scene.All().Single(e => e.Name == "Thing");
            Assert.Equal(Of(material).Strength, thing.Get<Breakable>()!.Strength);
            Assert.Equal(7, thing.Get<Explosive>()!.Radius);
            using var runner = new ScriptRunner(scene);
            Run(runner, 0.1f);
            Assert.True(thing.Get<Breakable>()!.Break(), $"{material}");
            Run(runner, 0.3f);
            Assert.NotEmpty(Loose(scene));
        }
    }
}
