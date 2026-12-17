using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Terrain collision as a heightfield per chunk, made only where something is: streaming, accuracy, edits and odd shapes.</summary>
public class TerrainPhysicsTests
{
    static (Scene Scene, Entity Entity, Terrain Terrain) Make(int resolution, Vector3 size, Vector3? at = null, Vector3? scale = null, Action<Terrain>? setup = null)
    {
        var scene = new Scene { Name = "Ground" };
        var entity = new Entity { Name = "Terrain" };
        entity.Transform.Position = at ?? Vector3.Zero;
        if (scale is { } s) entity.Transform.Scale = s;
        var terrain = new Terrain { Resolution = resolution, Size = size };
        setup?.Invoke(terrain);
        entity.Add(terrain);
        scene.Attach(entity, null);
        return (scene, entity, terrain);
    }

    /// <summary>Rolling ground (sines), so heights vary smoothly and a heightfield's error would show.</summary>
    static void Roll(Terrain t) => Roll(t, 0.4f);

    static void Roll(Terrain t, float amplitude)
    {
        for (var z = 0; z < t.Resolution; z++)
            for (var x = 0; x < t.Resolution; x++)
                t.SetHeightAtGrid(x, z, t.Size.Y * (0.5f + amplitude * MathF.Sin(x * 0.11f) * MathF.Cos(z * 0.07f)));
        t.Refresh();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CliffCapsCrossChunkBoundariesAndFollowEdits(bool solid)
    {
        var (scene, entity, terrain) = Make(257,new Vector3(256,60,256),setup:t=>t.Flatten(10));
        terrain.Landscape = new TerrainLandscape
        {
            Province = new TerrainProvince { Dip=0, SolidOutcrops=solid },
            Blocks = [new Vector4(-1,5,20,0),new Vector4(45,5,-8,0)]
        };
        using var runner = new ScriptRunner(scene);
        runner.Tick(1/60f);
        float Hit(float x)
        {
            Assert.True(Physics.Raycast(new(x,80,5),-Vector3.UnitY,out var hit,100));
            Assert.Same(entity,hit.Entity);
            return hit.Point.Y;
        }
        var cap = Hit(2);
        Assert.InRange(cap,solid ? 11 : 9.9f, solid ? 17 : 10.1f);
        Assert.InRange(Hit(45),9.9f,10.1f);
        Assert.InRange(Hit(-18),9.9f,10.1f);
        terrain.SetHeightAtGrid(127,133,15);
        terrain.Refresh();
        Assert.InRange(Hit(2)-cap,solid ? 4.9f : -.1f,solid ? 5.1f : .1f);
    }

    static Entity Ball(Scene scene, Vector3 at, float radius = 0.5f)
    {
        var ball = new Entity { Name = "Ball" };
        ball.Transform.Position = at;
        ball.Add(Collider.Sphere(radius));
        ball.Add(new Rigidbody());
        scene.Attach(ball, null);
        return ball;
    }

    [Fact]
    public void ABigTerrain_HasNoCollisionTiles_UntilSomethingComesNear()
    {
        var (scene, _, terrain) = Make(1025, new Vector3(3500, 100, 3500), setup: Roll);
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.Equal(0, Physics.World!.TerrainTileCount);
        Assert.Equal(1f, terrain.Coverage().Sum(), 2); // (the terrain itself is fine)

        var ball = Ball(scene, new Vector3(-1200, terrain.HeightAt(new Vector3(-1200, 0, 900)) + 3, 900));
        for (var i = 0; i < 10; i++) runner.Tick(1 / 60f);
        var tiles = Physics.World.TerrainTileCount;
        Assert.InRange(tiles, 1, 9);                // the chunk under it and perhaps its neighbours, not the 1,024 of the map
        Assert.True(ball.Transform.Position.Y > terrain.HeightAt(ball.Transform.Position) - 0.1f, "it fell through the ground");
    }

    [Fact]
    public void ABallFallingOnRollingGround_RestsOnItsSurface_ForTilesAtAnyPlace()
    {
        var (scene, _, terrain) = Make(257, new Vector3(800, 60, 800), setup: Roll);
        var points = new[] { new Vector3(-350, 0, -350), new Vector3(12, 0, 7), new Vector3(300, 0, -150), new Vector3(330, 0, 330) };
        var balls = points.Select(p => Ball(scene, p with { Y = terrain.HeightAt(p) + 8 })).ToList();
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 60 * 5; i++) runner.Tick(1 / 60f);
        foreach (var ball in balls)
        {
            var p = ball.Transform.Position;
            var ground = terrain.HeightAt(p);
            Assert.True(p.Y is >= 0 and var y && y > ground + 0.3f - 0.01f && y < ground + 2.5f, $"ball at {p}, ground {ground}"); // sitting on it (radius 0.5, rolling a little on the slope)
        }
    }

    [Fact]
    public void PhysicsRays_HitTheSameSurfaceThatIsDrawn_WithinAFewCentimetres()
    {
        var (scene, entity, terrain) = Make(513, new Vector3(1000, 80, 1000), setup: t => Roll(t, 0.45f));
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        var worst = 0f;
        var random = new Random(3);
        for (var i = 0; i < 80; i++)
        {
            var at = new Vector3(random.NextSingle() * 960 - 480, 200, random.NextSingle() * 960 - 480);
            Assert.True(Physics.Raycast(at, -Vector3.UnitY, out var hit, 400), $"missed at {at}");
            Assert.Equal(entity, hit.Entity);
            worst = MathF.Max(worst, MathF.Abs(hit.Point.Y - terrain.HeightAt(hit.Point)));
        }
        Assert.True(worst < 0.1f, $"the heightfield is {worst} m from the drawn ground");
    }

    [Fact]
    public void RaysAcrossAFarAwayStretch_StillFindTheGround_WithNothingNear()
    {
        var (scene, entity, _) = Make(1025, new Vector3(3500, 100, 3500), setup: Roll);
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.Equal(0, Physics.World!.TerrainTileCount);
        // A shallow ray from one side that comes down onto the ground half a kilometre away.
        Assert.True(Physics.Raycast(new Vector3(-1000, 60, 0), Vector3.Normalize(new Vector3(1, -0.1f, 0)), out var hit, 2000));
        Assert.Equal(entity, hit.Entity);
        Assert.InRange(Physics.World.TerrainTileCount, 1, 40); // the tiles along the ray, not the map
    }

    [Fact]
    public void Tiles_AreLetGoOf_WhenNothingIsNearForAWhile_AndComeBackWhenNeeded()
    {
        var (scene, _, terrain) = Make(513, new Vector3(1000, 60, 1000), setup: Roll);
        var ball = Ball(scene, new Vector3(0, terrain.HeightAt(Vector3.Zero) + 2, 0));
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 30; i++) runner.Tick(1 / 60f);
        Assert.True(Physics.World!.TerrainTileCount > 0);

        scene.Detach(ball);
        for (var i = 0; i < 200; i++) runner.Tick(1 / 60f);
        Assert.Equal(0, Physics.World.TerrainTileCount);

        Assert.True(Physics.Raycast(new Vector3(5, 100, 5), -Vector3.UnitY, out _, 200));
        Assert.True(Physics.World.TerrainTileCount > 0);
    }

    [Fact]
    public void SculptingTheGround_RebuildsOnlyTheTilesItTouched()
    {
        var (scene, _, terrain) = Make(257, new Vector3(800, 60, 800), setup: t => t.Flatten(10));
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new Vector3(-300, 100, -300), -Vector3.UnitY, out var near, 300));
        Assert.True(Physics.Raycast(new Vector3(300, 100, 300), -Vector3.UnitY, out var far, 300));
        Assert.Equal(10f, near.Point.Y, 1);

        terrain.Brush(TerrainTool.Raise, new Vector3(-300, 0, -300), 20, 1, 1, 5);
        var raised = terrain.HeightAt(new Vector3(-300, 0, -300));
        Assert.True(raised > 12f);
        Assert.True(Physics.Raycast(new Vector3(-300, 100, -300), -Vector3.UnitY, out var after, 300));
        Assert.Equal(raised, after.Point.Y, 1);
        Assert.True(Physics.Raycast(new Vector3(300, 100, 300), -Vector3.UnitY, out var untouched, 300));
        Assert.Equal(far.Point.Y, untouched.Point.Y, 2);
    }

    [Fact]
    public void ATerrainThatIsMovedScaledAndRotated_CollidesWhereItIsDrawn()
    {
        var (scene, entity, terrain) = Make(129, new Vector3(100, 20, 100), at: new Vector3(40, 5, -60), scale: new Vector3(2, 1.5f, 3), setup: Roll);
        entity.Transform.Rotation = new Vector3(0, 30, 0);
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        var worst = 0f;
        foreach (var local in new[] { new Vector2(0, 0), new Vector2(-40, 30), new Vector2(30, -35), new Vector2(45, 45) })
        {
            var world = Vector3.Transform(new Vector3(local.X, 0, local.Y), entity.Transform.WorldMatrix());
            Assert.True(Physics.Raycast(new Vector3(world.X, 300, world.Z), -Vector3.UnitY, out var hit, 600), $"missed at {local}");
            worst = MathF.Max(worst, MathF.Abs(hit.Point.Y - terrain.HeightAt(hit.Point)));
        }
        Assert.True(worst < 0.15f, $"{worst} m off");
    }

    [Fact]
    public void ThePartialLastChunk_HasGroundToItsEdge_AndNothingBeyond()
    {
        var (scene, _, terrain) = Make(100, new Vector3(99, 10, 99), setup: t => t.Flatten(4)); // 99 cells: three chunks and 3 left over
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.Equal(4, terrain.ChunksAcross);
        Assert.True(Physics.Raycast(new Vector3(48, 20, 48), -Vector3.UnitY, out var hit, 50));   // in the last, partial chunk
        Assert.Equal(4f, hit.Point.Y, 1);
        Assert.False(Physics.Raycast(new Vector3(52, 20, 0), -Vector3.UnitY, out _, 50));         // past the edge: no ledge
        Assert.False(Physics.Raycast(new Vector3(0, 20, -52), -Vector3.UnitY, out _, 50));
    }

    [Fact]
    public void ADisabledOrNonCollidingTerrain_HasNoTiles()
    {
        var (scene, _, terrain) = Make(129, new Vector3(100, 10, 100), setup: t => t.Collide = false);
        Ball(scene, new Vector3(0, 5, 0));
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 20; i++) runner.Tick(1 / 60f);
        Assert.Equal(0, Physics.World!.TerrainTileCount);
        Assert.False(Physics.Raycast(new Vector3(30, 50, 0), -Vector3.UnitY, out _, 100));
        terrain.Collide = true;
        runner.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new Vector3(30, 50, 0), -Vector3.UnitY, out _, 100));
    }

    [Fact]
    public void ManyBodiesOnABigMap_OnlyKeepTheTilesTheyAreOn()
    {
        var (scene, _, terrain) = Make(1025, new Vector3(3500, 120, 3500), setup: Roll);
        var random = new Random(5);
        for (var i = 0; i < 12; i++)
        {
            var x = -300 + random.NextSingle() * 600;
            var z = -300 + random.NextSingle() * 600;
            Ball(scene, new Vector3(x, terrain.HeightAt(new Vector3(x, 0, z)) + 4, z));
        }
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 180; i++) runner.Tick(1 / 60f);
        Assert.InRange(Physics.World!.TerrainTileCount, 4, 40);
        foreach (var ball in scene.All().Where(e => e.Name == "Ball"))
            Assert.True(ball.Transform.Position.Y > terrain.HeightAt(ball.Transform.Position) - 0.2f, $"{ball.Transform.Position} is under the ground");
    }
}
