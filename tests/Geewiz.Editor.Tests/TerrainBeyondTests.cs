using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>The land carried on past a terrain's edges, the shadows the ground casts at any distance, and the view reaching far enough to show it all.</summary>
public class TerrainBeyondTests
{
    [Fact]
    public void RidgeIncisionCutsContinentalRangesButLeavesIslandsAndBasinAlone()
    {
        var p=new TerrainProvince();
        var original=new TerrainGeology(p);
        var carved=new TerrainGeology(p with { RidgeIncision=1 });
        var island=new TerrainGeology(p with { Island=true });
        var other=new TerrainGeology(p with { Island=true, RidgeIncision=1 });
        float deepest=0;
        for(int x=-3000;x<=3000;x+=100)
        {
            float depth=original.Height(x,6400)-carved.Height(x,6400);
            Assert.InRange(depth,0,292.01f);
            deepest=Math.Max(depth,deepest);
            Assert.Equal(island.Height(x,100),other.Height(x,100));
        }
        Assert.True(deepest>25);
        // The low basin between the shoulders retains its original elevation.
        Assert.Contains(Enumerable.Range(-10,21),i=>original.Height(i*50,0)==carved.Height(i*50,0));
    }

    [Fact]
    public void IncisionRefinesTheHorizonWithoutAddingDrawTiles()
    {
        var t=Hills();
        List<TerrainBeyond.Node> Select(float amount)
        {
            t.Landscape=new TerrainLandscape { Province=new TerrainProvince { RidgeIncision=amount } };
            var nodes=new List<TerrainBeyond.Node>();
            t.Beyond.Select(Vector3.Zero,nodes);
            return nodes;
        }
        var plain=Select(0);
        var ridges=Select(.8f);
        Assert.Equal(plain.Count,ridges.Count);
        Assert.Contains(ridges,n=>TerrainBeyond.CellsIn(n)==96);   // the widest squares, kilometres off: ridges to about 40 m
        Assert.All(ridges,n=>Assert.InRange(TerrainBeyond.CellsIn(n),8,96));
    }

    static Terrain Hills(bool carriesOn = true)
    {
        var terrain = new Terrain { Size = new Vector3(1000, 200, 1000), ContinueBeyondEdges = carriesOn, BeyondDistance = 20000 };
        new Entity { Name = "Land" }.Add(terrain);
        var n = terrain.Resolution;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
                terrain.SetHeightAtGrid(x, z, 80 + 40 * MathF.Sin(x * 0.09f) * MathF.Cos(z * 0.07f));
        terrain.Refresh();
        return terrain;
    }

    [Theory]
    [InlineData(500, 130, 1, 0)]
    [InlineData(-500, -210, -1, 0)]
    [InlineData(77, 500, 0, 1)]
    [InlineData(-340, -500, 0, -1)]
    public void TheJoin_HasTheTerrainsHeight_AndCarriesItsSlopeOn(float x, float z, float outX, float outZ)
    {
        var terrain = Hills();
        var outward = new Vector2(outX, outZ);
        var edge = terrain.HeightAtLocal(x, z);
        var past = new Vector2(x, z) + outward * 0.5f;
        var before = new Vector2(x, z) - outward * 4;
        Assert.Equal(edge, terrain.Beyond.HeightAt(past.X, past.Y), 1f);
        var arriving = (edge - terrain.HeightAtLocal(before.X, before.Y)) / 4;
        var on = new Vector2(x, z) + outward * 4;
        Assert.Equal(arriving, (terrain.Beyond.HeightAt(on.X, on.Y) - edge) / 4, 0.12f);
    }

    [Fact]
    public void FarOut_ItIsNotAMirrorOrARepeat_AndStaysAmongTheTerrainsHeights()
    {
        var terrain = Hills();
        var different = 0;
        for (var i = 0; i < 100; i++)
        {
            var at = new Vector2(1800 + i * 37, -900 + i * 53);
            var h = terrain.Beyond.HeightAt(at.X, at.Y);
            Assert.InRange(h, -20, 220);
            if (MathF.Abs(h - terrain.Beyond.HeightAt(at.X + 2000, at.Y)) > 3) different++;    // two footprints along: a mirrored tiling would be the same
        }
        Assert.True(different > 50, $"only {different} points differ");
    }

    [Fact]
    public void TheSquares_CoverTheLandToItsReach_WithoutOverlapping_AndStayCheap()
    {
        var terrain = Hills();
        foreach (var camera in new[] { new Vector3(0, 150, 0), new Vector3(700, 200, -300), new Vector3(0, 30000, 0), new Vector3(50000, 100, 0) })
        {
            var nodes = new List<TerrainBeyond.Node>();
            terrain.Beyond.Select(camera, nodes);
            var boxes = nodes.Select(terrain.Beyond.Bounds).ToList();
            Assert.True(boxes.Max(b => b.Max.X) >= 20500, "the land stops short, whatever the camera does");
            Assert.True(boxes.Min(b => b.Min.Z) <= -20500);
            var area = 0.0;
            foreach (var (min, max) in boxes)
            {
                Assert.False(min.X < 499 && max.X > -499 && min.Z < 499 && max.Z > -499, "a square lies on the terrain");
                area += (double)(max.X - min.X) * (max.Z - min.Z);
            }
            for (var a = 0; a < boxes.Count; a++)
                for (var b = a + 1; b < boxes.Count; b++)
                    Assert.False(boxes[a].Min.X < boxes[b].Max.X - 1 && boxes[a].Max.X > boxes[b].Min.X + 1 && boxes[a].Min.Z < boxes[b].Max.Z - 1 && boxes[a].Max.Z > boxes[b].Min.Z + 1, "two squares overlap");
            Assert.True(area >= 41000.0 * 41000 - 1000.0 * 1000);
            var triangles = nodes.Sum(n => TerrainBeyond.CellsIn(n) * TerrainBeyond.CellsIn(n) * 2);
            Assert.InRange(triangles, 1000, 250_000);
        }
    }

    [Fact]
    public void FarFromTheTerrain_TheSquaresStayCoarse_EvenWithTheCameraThere()
    {
        var terrain = Hills();
        var nodes = new List<TerrainBeyond.Node>();
        terrain.Beyond.Select(new Vector3(12000, 100, 0), nodes);
        float Width(float x) => nodes.Select(terrain.Beyond.Bounds).Where(b => b.Min.X <= x && b.Max.X >= x && b.Min.Z <= 1 && b.Max.Z >= 1).Min(b => b.Max.X - b.Min.X);
        Assert.True(Width(12000) > 4000, $"{Width(12000)} m squares at the far side");
        terrain.Beyond.Select(new Vector3(520, 100, 0), nodes = []);
        Assert.True(Width(501) < 100);
    }

    [Fact]
    public void ASquaresMesh_MeetsTheTerrain()
    {
        var terrain = Hills();
        var nodes = new List<TerrainBeyond.Node>();
        terrain.Beyond.Select(new Vector3(520, 100, 0), nodes);
        var beside = nodes.First(n => { var (min, max) = terrain.Beyond.Bounds(n); return MathF.Abs(min.X - 500) < 1 && min.Z <= 0 && max.Z >= 0; });
        var mesh = terrain.Beyond.NodeMesh(beside);
        var side = TerrainBeyond.CellsIn(beside) + 1;
        var atEdge = mesh.Positions.Take(side * side).Where(p => MathF.Abs(p.X - 500) < 0.01f).ToList();
        Assert.Equal(side, atEdge.Count);
        Assert.All(atEdge, p => Assert.Equal(terrain.HeightAtLocal(500, p.Z), p.Y, 0.01f));
    }

    [Fact]
    public void ThePaint_CarriesOnInItsOwnMaps_FoundFromTheSameCoordinates()
    {
        var terrain = Hills();
        foreach (var near in Enum.GetValues<TerrainBeyond.PaintBand>())
        {
            var tiling = terrain.Beyond.PaintTiling(near);
            var middle = new Vector2(0.5f) * new Vector2(tiling.X, tiling.Y) + new Vector2(tiling.Z, tiling.W);
            Assert.Equal(0.5f, middle.X, 3);                             // the terrain's middle is the map's
            var texture = Textures.Load(terrain.Beyond.PaintTexture(0, near))!;
            var far = (texture.Width * 40 + 40) * 4;
            Assert.Equal(255, texture.Pixels.Skip(far).Take(4).Sum(b => b), 3.0);   // painted all through with the first layer, as the terrain is
        }
    }

    [Fact]
    public void AWall_ShadesTheGroundBehindIt_AsFarAsTheSunsHeightSays()
    {
        const int n = 200;
        var heights = new float[n * n];
        for (var z = 0; z < n; z++) heights[z * n + 150] = 50;          // a wall across x = 150, 50 m high, points 10 m apart
        var sun = Vector3.Normalize(new Vector3(1, 0.1f, 0));           // low, from beyond the wall
        var shadow = TerrainShadows.Cast(heights, n, new Vector2(10, 10), sun);
        Assert.True(shadow[100 * n + 120] > 0, "300 m behind the wall is still under its shadow (50 - 30)");
        Assert.Equal(20, shadow[100 * n + 120], 2f);
        Assert.True(shadow[100 * n + 90] < 0, "600 m behind, the sun clears it");
        Assert.True(shadow[100 * n + 170] <= 0, "the sunward side is lit");
    }

    [Fact]
    public void InTheBackground_NewGroundsShadowsArriveAMomentLater_AndMatch()
    {
        var sun = Vector3.Normalize(new Vector3(1, 0.25f, 0.3f));
        var expected = new TerrainShadows().Update([Hills()], sun, 256);
        var was = TerrainShadows.Background;
        try
        {
            TerrainShadows.Background = true;
            var shadows = new TerrainShadows();
            var terrain = Hills();
            Assert.Empty(shadows.Update([terrain], sun, 256)); // the scene's first frame isn't held up
            TerrainShadowLevel[] levels = [];
            for (var tries = 0; tries < 400 && levels.Length == 0; tries++)
            {
                Thread.Sleep(25);
                levels = shadows.Update([terrain], sun, 256);
            }
            Assert.Equal(expected.Length, levels.Length);
            for (var i = 0; i < levels.Length; i++) Assert.Equal(expected[i].Ground, levels[i].Ground);
        }
        finally { TerrainShadows.Background = was; }
    }

    [Fact]
    public void LitGridPoints_KeepTheirShadowUnderTheGroundAroundThem_SoSlopesDoNotStripe()
    {
        var levels = new TerrainShadows().Update([Hills()], Vector3.Normalize(new Vector3(1, 0.25f, 0.3f)), 256);
        int lit = 0;
        foreach (var level in levels)
        {
            var (n, ground) = (level.Size, level.Ground);
            for (var z = 1; z < n - 1; z++)
                for (var x = 1; x < n - 1; x++)
                {
                    var h = ground[z * n + x];
                    if (h < -1e4f || level.ShadowHeight(x, z) > h) continue;
                    lit++;
                    var lowest = h;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                            if (ground[(z + dz) * n + x + dx] is var g && g > -1e4f) lowest = MathF.Min(lowest, g);
                    // (the stored value is a 32-bit fraction of the grid's height range: allow its rounding)
                    Assert.True(level.ShadowHeight(x, z) <= lowest + level.Range * 1e-5f, $"lit point {x},{z}: shadow {level.ShadowHeight(x, z)} above the ground around it ({lowest})");
                }
        }
        Assert.True(lit > 1000);
    }

    [Fact]
    public void TheShadowGrids_ReachWhereTheLandCarriesOn_AndNoneWhenTheSunIsDown()
    {
        var terrain = Hills();
        var shadows = new TerrainShadows();
        var levels = shadows.Update([terrain], Vector3.Normalize(new Vector3(1, 0.15f, 0.3f)), 256);
        Assert.Equal(3, levels.Length);
        Assert.InRange(levels[2].Extent.X, 20000, 23000);        // as far as the carried-on land keeps its shape, not the whole way to the horizon
        Assert.True(levels[2].Extent.X / levels[2].Size < 100);
        Assert.True(levels[1].Extent.X < 5000);
        Assert.True(levels[0].Extent.X < 2000);
        Assert.Contains(levels[0].Stored, v => v < 0.999f);
        Assert.Same(levels, shadows.Update([terrain], Vector3.Normalize(new Vector3(1, 0.15f, 0.3f)), 256));
        Assert.Empty(shadows.Update([terrain], new Vector3(0, -1, 0), 256));
    }

    [Fact]
    public void AMovedSunIsSweptInTheBackground_WithTheOldGridsKeptMeanwhile()
    {
        var terrain = Hills();
        var shadows = new TerrainShadows();
        var levels = shadows.Update([terrain], Vector3.Normalize(new Vector3(1, 0.15f, 0.3f)), 256);

        // Twice over, so the second sweep writes into arrays that have been used before.
        foreach (var moved in new[] { new Vector3(0.3f, 0.2f, 1), new Vector3(-1, 0.1f, 0.2f), new Vector3(0.2f, 0.4f, -1) })
        {
            var sun = Vector3.Normalize(moved);
            Assert.Same(levels, shadows.Update([terrain], sun, 256));   // not waited for
            var next = levels;
            Assert.True(SpinWait.SpinUntil(() => !ReferenceEquals(next = shadows.Update([terrain], sun, 256), levels), TimeSpan.FromSeconds(30)));
            var fresh = new TerrainShadows().Update([terrain], sun, 256);
            for (var i = 0; i < fresh.Length; i++) Assert.Equal(fresh[i].Stored, next[i].Stored);
            levels = next;
        }
    }

    [Fact]
    public void AViewIsMadeToSeeAsFarAsTheLandGoes()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.3f, 1000);
        var turned = Matrix4x4.CreateLookAt(Vector3.Zero, new Vector3(0.3f, -0.2f, -1), Vector3.UnitY) * projection;
        var further = turned * SceneRenderer.FarPlaneTo(turned, 40000);
        var expected = Matrix4x4.CreateLookAt(Vector3.Zero, new Vector3(0.3f, -0.2f, -1), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.6f, 0.3f, 40000);
        foreach (var at in new[] { new Vector3(10, -5, -40), new Vector3(3000, -2000, -10000), new Vector3(9000, -6000, -30000) })
        {
            var (a, b) = (Vector4.Transform(new Vector4(at, 1), further), Vector4.Transform(new Vector4(at, 1), expected));
            Assert.Equal(b.Z / b.W, a.Z / a.W, 4);
            Assert.Equal(b.X / b.W, a.X / a.W, 4);
        }
        Assert.Equal(Matrix4x4.Identity, SceneRenderer.FarPlaneTo(turned, 500));      // it already sees that far

        var scene = new Scene();
        var terrain = Hills(carriesOn: false);
        scene.Attach(terrain.Entity!, null);
        Assert.Equal(0, SceneRenderer.LandReach(scene, Vector3.Zero));
        terrain.ContinueBeyondEdges = true;
        Assert.True(SceneRenderer.LandReach(scene, Vector3.Zero) > 28000);
    }

    [Fact]
    public async Task HorizonTileIsReadyBeforeNextPrefetch()
    {
        var land=Hills().Beyond;
        var camera=Vector3.Zero;
        var nodes=new List<TerrainBeyond.Node>();
        land.Select(camera,nodes);
        Assert.True(land.PrepareAround(camera));
        var ready=await land.PendingTile!.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains(nodes,n=>ReferenceEquals(land.NodeMesh(n),ready));
        Assert.Null(land.PendingTile);
    }

    [Fact]
    public void HorizonOutOfView_IsBuiltAhead_OnAWorker()
    {
        var t=Hills();
        var camera=new Vector3(0,120,0);
        var nodes=new List<TerrainBeyond.Node>();
        t.Beyond.Select(camera,nodes,(min,max)=>max.Z>camera.Z);
        foreach (var node in nodes) t.Beyond.NodeMesh(node);
        var all=new List<TerrainBeyond.Node>();
        t.Beyond.Select(camera,all);
        Assert.Contains(all,n=>!t.Beyond.IsBuilt(n));
        var deadline=DateTime.UtcNow.AddSeconds(120);
        while (t.Beyond.PrepareAround(camera))
        {
            Assert.True(DateTime.UtcNow<deadline,"the horizon never finished building");
            Thread.Sleep(1);
        }
        Assert.All(all,n=>Assert.True(t.Beyond.IsBuilt(n),$"{n} wasn't built ahead"));
        // A change to the settings drops what was built, ahead or not.
        t.BeyondDistance=10000;
        Assert.Contains(all,n=>!t.Beyond.IsBuilt(n));
    }
}
