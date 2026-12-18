using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

public class TerrainTests
{
    static (Scene Scene, Entity Entity, Terrain Terrain) Make(Action<Terrain>? setup = null, Vector3? at = null)
    {
        var scene = new Scene { Name = "Land" };
        var entity = new Entity { Name = "Terrain" };
        entity.Transform.Position = at ?? Vector3.Zero;
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) };
        setup?.Invoke(terrain);
        entity.Add(terrain);
        scene.Attach(entity, null);
        return (scene, entity, terrain);
    }

    /// <summary>A ramp rising along +X: 0 at the left edge, the full height at the right.</summary>
    static void Ramp(Terrain t)
    {
        for (var z = 0; z < t.Resolution; z++)
            for (var x = 0; x < t.Resolution; x++) t.SetHeightAtGrid(x, z, t.Size.Y * x / (t.Resolution - 1));
        t.Refresh();
    }

    [Fact]
    public async Task VisibleTileConsumesCompletedWorkerBeforeTheNextPrefetch()
    {
        var (_,_,terrain)=Make();
        var camera=new Vector3(-20,1,-20);
        terrain.DetailDistance=0;
        Assert.True(terrain.PrepareAround(camera));
        var prepared=await terrain.PendingTile!.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Same(prepared,terrain.ChunkMesh(0,0));
        Assert.Null(terrain.PendingTile);
    }

    // ---------------------------------------------------------------- reading

    [Fact]
    public void NewTerrain_IsFlat_AtTheBase()
    {
        var (_, entity, terrain) = Make(at: new Vector3(5, 3, -2));
        Assert.Equal(3f, terrain.HeightAt(new Vector3(5, 100, -2)), 3);
        Assert.Equal(Vector3.UnitY, terrain.NormalAt(entity.Transform.Position));
        Assert.Equal(0f, terrain.SlopeAt(entity.Transform.Position), 2);
        Assert.True(terrain.Contains(new Vector3(5 + 31, 0, -2 + 31)));
        Assert.False(terrain.Contains(new Vector3(5 + 40, 0, -2)));
    }

    [Fact]
    public void Heights_AreReadBetweenGridPoints_OnTheSameTrianglesAsTheMesh()
    {
        var (_, _, terrain) = Make();
        Ramp(terrain);
        Assert.Equal(0f, terrain.HeightAtLocal(-32, 0), 2);
        Assert.Equal(5f, terrain.HeightAtLocal(0, 17), 2);
        Assert.Equal(10f, terrain.HeightAtLocal(32, -5), 2);
        Assert.Equal(7.5f, terrain.HeightAtLocal(16, 0), 2);
        Assert.Equal(10f, terrain.HeightAtLocal(500, 0), 2); // past the edge: the edge's height

        // The mesh's own vertices agree with what HeightAtLocal says at each of them.
        var mesh = terrain.ChunkMesh(0, 0);
        foreach (var p in mesh.Positions.Where((_, i) => i % 7 == 0).Take(40))
            if (p.Y > -1) Assert.Equal(terrain.HeightAtLocal(p.X, p.Z), p.Y, 2);
    }

    [Fact]
    public void Slope_AndNormal_FollowTheGround()
    {
        var (_, _, terrain) = Make();
        Ramp(terrain); // 10 m over 64 m
        var normal = terrain.NormalAt(Vector3.Zero);
        Assert.True(normal.X < 0 && normal.Y > 0.9f); // leans away from the rise
        Assert.Equal(float.RadiansToDegrees(MathF.Atan(10f / 64)), terrain.SlopeAt(Vector3.Zero), 0);
    }

    [Fact]
    public void ATransformedTerrain_ReportsHeightsInTheWorld()
    {
        var (_, entity, terrain) = Make(at: new Vector3(100, 50, 0));
        Ramp(terrain);
        Assert.Equal(50f + 5f, terrain.HeightAt(new Vector3(100, 0, 0)), 2);
        Assert.Equal(50f + 10f, terrain.HeightAt(new Vector3(100 + 32, 0, 0)), 2);
        entity.Transform.Scale = new Vector3(2, 2, 2);
        Assert.Equal(50f + 10f, terrain.HeightAt(new Vector3(100, 0, 0)), 2); // doubled: the middle is now 10 up
        Assert.True(terrain.Contains(new Vector3(100 + 60, 50, 60)));
    }

    [Fact]
    public void Raycast_FindsTheGround_FromAboveAndTheSide_AndMissesOutside()
    {
        var (_, _, terrain) = Make();
        Ramp(terrain);
        Assert.True(terrain.Raycast(new Vector3(0, 50, 0), -Vector3.UnitY, 200, out var point, out var distance));
        Assert.Equal(5f, point.Y, 2);
        Assert.Equal(45f, distance, 1);

        // Along the ground from the low side: it meets the slope where the ramp reaches the ray's height.
        Assert.True(terrain.Raycast(new Vector3(-40, 5, 0), Vector3.UnitX, 200, out point, out _));
        Assert.Equal(0f, point.X, 1);
        Assert.Equal(5f, point.Y, 1);

        Assert.False(terrain.Raycast(new Vector3(200, 50, 0), -Vector3.UnitY, 200, out _, out _));
        Assert.False(terrain.Raycast(new Vector3(0, 50, 0), Vector3.UnitY, 200, out _, out _));
        Assert.False(terrain.Raycast(new Vector3(0, 50, 0), -Vector3.UnitY, 20, out _, out _)); // too short
    }

    // ---------------------------------------------------------------- saving

    [Fact]
    public void Terrain_SavesAndLoads_HeightsAndPaint_Compactly()
    {
        var (scene, entity, terrain) = Make();
        terrain.Generate(5);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 10, 1, 0.5f, 1, layer: 2);
        terrain.Layers[1].Texture = "Assets/Textures/Rock.png";
        terrain.Layers[1].Tiling = 9;
        var json = SceneFile.Serialize(scene);

        var loaded = SceneFile.Deserialize(json).Find(entity.Id)!.Get<Terrain>()!;
        Assert.Equal(65, loaded.Resolution);
        Assert.Equal(terrain.Size, loaded.Size);
        for (var i = 0; i < 65; i += 8)
            Assert.Equal(terrain.HeightAtGrid(i, 65 - i - 1), loaded.HeightAtGrid(i, 65 - i - 1), 3);
        Assert.Equal(terrain.LayerWeightsAt(Vector3.Zero), loaded.LayerWeightsAt(Vector3.Zero));
        Assert.Equal(("Assets/Textures/Rock.png", 9f, "Rock"), (loaded.Layers[1].Texture, loaded.Layers[1].Tiling, loaded.Layers[1].Name));

        var flat = SceneFile.Serialize(Make().Scene);
        Assert.True(flat.Length < 6000, $"a flat terrain should save small: {flat.Length}"); // deflate squashes it
    }

    [Fact]
    public void BrokenSavedData_IsIgnored_NotACrash()
    {
        var (scene, entity, _) = Make();
        var json = SceneFile.Serialize(scene).Replace("\"heightData\": \"", "\"heightData\": \"@@");
        var loaded = SceneFile.Deserialize(json).Find(entity.Id)!.Get<Terrain>()!;
        Assert.Equal(0f, loaded.HeightAtLocal(0, 0), 3);
    }

    // ---------------------------------------------------------------- editing

    [Fact]
    public void Raise_PushesGroundUp_Lower_Down_OnlyUnderTheBrush()
    {
        var (_, _, terrain) = Make(t => t.Flatten(5));
        terrain.Brush(TerrainTool.Raise, new Vector3(-10, 0, 0), 6, 1, 0.5f, 1);
        Assert.True(terrain.HeightAtLocal(-10, 0) > 5.5f);
        Assert.Equal(5f, terrain.HeightAtLocal(10, 0), 3); // far away: untouched
        var raised = terrain.HeightAtLocal(-10, 0);
        terrain.Brush(TerrainTool.Lower, new Vector3(-10, 0, 0), 6, 1, 0.5f, 1);
        Assert.Equal(5f, terrain.HeightAtLocal(-10, 0), 1);
        Assert.True(raised > terrain.HeightAtLocal(-10, 0));
    }

    [Fact]
    public void TheBrush_FadesTowardsItsEdge_AndHeightsStayInRange()
    {
        var (_, _, terrain) = Make();
        terrain.Brush(TerrainTool.Raise, Vector3.Zero, 10, 1, 0, 2);
        var centre = terrain.HeightAtLocal(0, 0);
        var middle = terrain.HeightAtLocal(5, 0);
        var edge = terrain.HeightAtLocal(9, 0);
        Assert.True(centre > middle && middle > edge && edge >= 0);
        for (var i = 0; i < 50; i++) terrain.Brush(TerrainTool.Raise, Vector3.Zero, 10, 1, 1, 1);
        Assert.Equal(10f, terrain.HeightAtLocal(0, 0), 2); // clamped at the top
        for (var i = 0; i < 100; i++) terrain.Brush(TerrainTool.Lower, Vector3.Zero, 10, 1, 1, 1);
        Assert.Equal(0f, terrain.HeightAtLocal(0, 0), 2);
    }

    [Fact]
    public void Smooth_EvensOutASpike_Flatten_PullsToTheTarget()
    {
        var (_, _, terrain) = Make();
        terrain.SetHeightAtGrid(32, 32, 10);
        terrain.Refresh();
        var spike = terrain.HeightAtGrid(32, 32);
        for (var i = 0; i < 10; i++) terrain.Brush(TerrainTool.Smooth, Vector3.Zero, 6, 1, 1, 0.2f);
        Assert.True(terrain.HeightAtGrid(32, 32) < spike * 0.7f);
        Assert.True(terrain.HeightAtGrid(33, 32) > 0.05f); // it went somewhere

        terrain.Generate(3);
        for (var i = 0; i < 30; i++) terrain.Brush(TerrainTool.Flatten, new Vector3(5, 0, 5), 12, 1, 1, 0.3f, target: 4f);
        Assert.Equal(4f, terrain.HeightAtLocal(5, 5), 1);
    }

    [Fact]
    public void Paint_MovesWeightToTheLayer_AndAlwaysSumsToFull()
    {
        var (_, _, terrain) = Make();
        Assert.Equal(new Vector4(1, 0, 0, 0), terrain.LayerWeightsAt(Vector3.Zero));
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 8, 1, 1, 0.2f, layer: 1);
        var some = terrain.LayerWeightsAt(Vector3.Zero);
        Assert.True(some.Y > 0.1f && some.X < 0.9f);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 8, 1, 1, 5, layer: 1);
        var all = terrain.LayerWeightsAt(Vector3.Zero);
        Assert.True(all.Y > 0.99f);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 8, 0.5f, 1, 0.3f, layer: 3);
        var mixed = terrain.LayerWeightsAt(Vector3.Zero);
        Assert.InRange(mixed.X + mixed.Y + mixed.Z + mixed.W, 0.98f, 1.02f);
        Assert.True(mixed.W > 0.05f && mixed.Y > 0.05f);
        Assert.Equal(new Vector4(1, 0, 0, 0), terrain.LayerWeightsAt(new Vector3(25, 0, 25))); // outside the brush
    }

    [Fact]
    public void AutoPaint_PutsSandLow_SnowHigh_RockOnSteepSlopes_GrassBetween()
    {
        var (_, _, terrain) = Make(t => t.Size = new Vector3(64, 30, 64));
        // A low flat shore on the left, a gentle slope, a steep face, then a high flat top on the right.
        for (var z = 0; z < 65; z++)
            for (var x = 0; x < 65; x++)
            {
                float h = x < 10 ? 1f : x < 30 ? 1f + (x - 10) * 0.35f : x < 36 ? 8f + (x - 30) * 2.2f : 21f;
                terrain.SetHeightAtGrid(x, z, h);
            }
        terrain.Refresh();
        terrain.AutoPaint(sandBelow: 0.1f, snowAbove: 0.6f, rockSlope: 30);

        Vector4 At(float gridX) => terrain.LayerWeightsAt(new Vector3((gridX / 64 - 0.5f) * 64, 0, 0));
        Assert.True(At(4).Z > 0.9f, "the low shore is sand");
        Assert.True(At(20).X > 0.9f, "the gentle slope is grass");
        Assert.True(At(33).Y > 0.9f, "the steep face is rock");
        Assert.True(At(52).W > 0.9f, "the high top is snow");
        var sum = At(33);
        Assert.InRange(sum.X + sum.Y + sum.Z + sum.W, 0.98f, 1.02f);
    }

    [Fact]
    public void Generate_MakesHills_RepeatablyBySeed()
    {
        var (_, _, a) = Make();
        var (_, _, b) = Make();
        a.Generate(7);
        b.Generate(7);
        Assert.Equal(a.HeightData, b.HeightData);
        var heights = Enumerable.Range(0, 65).Select(i => a.HeightAtGrid(i, i)).ToList();
        Assert.True(heights.Max() - heights.Min() > 0.5f);
        b.Generate(8);
        Assert.NotEqual(a.HeightData, b.HeightData);
    }

    [Fact]
    public void ImportHeightmap_UsesBrightness()
    {
        var (_, _, terrain) = Make();
        var pixels = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
            {
                var v = (byte)(x * 85);
                pixels[(y * 4 + x) * 4] = pixels[(y * 4 + x) * 4 + 1] = pixels[(y * 4 + x) * 4 + 2] = v;
                pixels[(y * 4 + x) * 4 + 3] = 255;
            }
        terrain.ImportHeightmap(new Texture("h", 4, 4, pixels));
        Assert.Equal(0f, terrain.HeightAtGrid(0, 10), 2);
        Assert.Equal(10f, terrain.HeightAtGrid(64, 10), 2);
        Assert.InRange(terrain.HeightAtGrid(32, 10), 6f, 7f); // 2 of 3 steps across a 4-pixel image
    }

    [Fact]
    public void ChangingResolution_KeepsTheShapeAndPaint()
    {
        var (_, _, terrain) = Make();
        Ramp(terrain);
        terrain.Brush(TerrainTool.Paint, new Vector3(-20, 0, 0), 5, 1, 1, 5, layer: 2);
        terrain.Resolution = 129;
        Assert.Equal(129, terrain.Resolution);
        Assert.Equal(5f, terrain.HeightAtLocal(0, 3), 1);
        Assert.True(terrain.LayerWeightsAt(new Vector3(-20, 0, 0)).Z > 0.9f);
        terrain.Resolution = 33;
        Assert.InRange(terrain.HeightAtLocal(16, 0), 7f, 8f);
    }

    [Fact]
    public void CaptureAndRestore_UndoEdits()
    {
        var (_, _, terrain) = Make();
        var before = terrain.Capture();
        terrain.Brush(TerrainTool.Raise, Vector3.Zero, 10, 1, 1, 2);
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 10, 1, 1, 2, layer: 3);
        terrain.Restore(before);
        Assert.Equal(0f, terrain.HeightAtLocal(0, 0), 3);
        Assert.Equal(new Vector4(1, 0, 0, 0), terrain.LayerWeightsAt(Vector3.Zero));
    }

    // ---------------------------------------------------------------- meshes

    [Fact]
    public void ChunkMeshes_CoverTheGround_WithSkirts_AndAreReusedUntilEdited()
    {
        var (_, _, terrain) = Make();
        Assert.Equal(2, terrain.ChunksAcross); // 64 cells in chunks of 32
        var mesh = terrain.ChunkMesh(0, 0);
        Assert.Same(mesh, terrain.ChunkMesh(0, 0));
        Assert.Equal(33 * 33 + 4 * 32 * 2, mesh.Positions.Count); // grid + two skirt points per edge cell... per edge: 32 cells × 2 drops
        Assert.True(mesh.Positions.Min(p => p.Y) < -0.1f); // skirts hang below the ground
        Assert.All(mesh.Normals.Take(33 * 33), n => Assert.True(n.Y > 0.99f));
        Assert.Equal(-32f, mesh.Bounds.Min.X, 1);
        Assert.Equal(0f, mesh.Bounds.Max.X, 1);

        var coarse = terrain.NodeMesh(new Terrain.TerrainNode(1, 0, 0)); // all four chunks as one mesh with as many triangles as one chunk
        Assert.Equal(mesh.TriangleCount, coarse.TriangleCount);
        Assert.True(coarse.Bounds.Max.X > mesh.Bounds.Max.X + 20);

        terrain.Brush(TerrainTool.Raise, new Vector3(-20, 0, -20), 4, 1, 1, 1);
        Assert.NotSame(mesh, terrain.ChunkMesh(0, 0)); // changed under it
        var far = terrain.ChunkMesh(1, 1);
        terrain.Brush(TerrainTool.Raise, new Vector3(-20, 0, -20), 4, 1, 1, 1);
        Assert.Same(far, terrain.ChunkMesh(1, 1)); // untouched chunks keep theirs
    }

    [Fact]
    public void ChunkMeshes_FaceUp_AndTheirSkirtsFaceOutwards()
    {
        var (_, _, terrain) = Make();
        Ramp(terrain);
        var mesh = terrain.ChunkMesh(0, 0);
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Positions[(int)mesh.Indices[i]];
            var b = mesh.Positions[(int)mesh.Indices[i + 1]];
            var c = mesh.Positions[(int)mesh.Indices[i + 2]];
            var normal = Vector3.Cross(b - a, c - a);
            if (normal.LengthSquared() < 1e-9f) continue;
            normal = Vector3.Normalize(normal);
            var centre = (a + b + c) / 3;
            if (mesh.Indices.Count - i > 4 * 32 * 6) Assert.True(normal.Y > 0.9f, $"top triangle {i / 3} faces {normal}");
            else
            {
                // a skirt: it faces away from the chunk's middle (−X and −Z sides are this chunk's outer edges)
                var outward = new Vector3(centre.X + 16, 0, centre.Z + 16);
                if (centre.X < -31.9f) Assert.True(normal.X < -0.9f, $"west skirt {normal}");
                if (centre.Z < -31.9f) Assert.True(normal.Z < -0.9f, $"north skirt {normal}");
                _ = outward;
            }
        }
    }

    static List<Terrain.TerrainNode> Select(Terrain terrain, Vector3 camera, Func<Vector3, Vector3, bool>? visible = null, int minLevel = 0, float maxDistance = 0)
    {
        var nodes = new List<Terrain.TerrainNode>();
        terrain.SelectNodes(camera, nodes, visible, minLevel, maxDistance);
        return nodes;
    }

    /// <summary>The chunks a node set covers: each chunk exactly once.</summary>
    static void AssertCoversOnce(Terrain terrain, List<Terrain.TerrainNode> nodes)
    {
        var seen = new int[terrain.ChunksAcross, terrain.ChunksAcross];
        foreach (var n in nodes)
            for (var z = n.Z << n.Level; z < n.Z + 1 << n.Level && z < terrain.ChunksAcross; z++)
                for (var x = n.X << n.Level; x < n.X + 1 << n.Level && x < terrain.ChunksAcross; x++) seen[x, z]++;
        for (var z = 0; z < terrain.ChunksAcross; z++)
            for (var x = 0; x < terrain.ChunksAcross; x++) Assert.True(seen[x, z] == 1, $"chunk {x},{z} covered {seen[x, z]} times");
    }

    static Terrain Big(Action<Terrain>? setup = null) => Make(t => { t.Resolution = 513; t.Size = new Vector3(1600, 100, 1600); setup?.Invoke(t); }).Terrain;

    [Fact]
    public void Nodes_FormAQuadtree_FineNearTheCamera_AndCoarseFarAway()
    {
        var terrain = Big();
        Assert.Equal(16, terrain.ChunksAcross);
        Assert.Equal(4, terrain.TopLevel);
        var nodes = Select(terrain, new Vector3(-700, 5, -700)); // near a corner
        AssertCoversOnce(terrain, nodes);
        Assert.Contains(nodes, n => n.Level == 0);
        Assert.Contains(nodes, n => n.Level >= 2);
        var nearest = nodes.OrderBy(n => Vector3.Distance(terrain.NodeBounds(n).Min, new Vector3(-700, 0, -700))).First();
        Assert.Equal(0, nearest.Level);
        Assert.True(nodes.Count < 100, $"{nodes.Count} nodes for 256 chunks");
        var farthest = nodes.OrderByDescending(n => Vector3.Distance(terrain.NodeBounds(n).Max, new Vector3(-700, 0, -700))).First();
        Assert.True(farthest.Level >= 2, $"the far corner is level {farthest.Level}");
    }

    [Fact]
    public void Nodes_Detail_Controls_HowFarFullDetailReaches()
    {
        var terrain = Big(t => t.DetailDistance = 2);
        var few = Select(terrain, Vector3.Zero).Count(n => n.Level == 0);
        terrain.DetailDistance = 8;
        var many = Select(terrain, Vector3.Zero).Count(n => n.Level == 0);
        Assert.True(many > few * 2, $"{few} then {many}");
        terrain.DetailDistance = 0;
        var all = Select(terrain, Vector3.Zero);
        Assert.Equal(256, all.Count);
        Assert.All(all, n => Assert.Equal(0, n.Level));
    }

    [Fact]
    public void Nodes_AreSkipped_WhenOutOfView_OrBeyondTheDrawLimit_AndNeverFinerThanTheMinimum()
    {
        var terrain = Big();
        var all = Select(terrain, Vector3.Zero);
        var half = Select(terrain, Vector3.Zero, (min, max) => max.X > 0); // only the +X half is in view
        Assert.True(half.Count < all.Count);
        Assert.All(half, n => Assert.True(terrain.NodeBounds(n).Max.X > 0));
        var near = Select(terrain, new Vector3(-780, 5, -780), maxDistance: 300);
        Assert.NotEmpty(near);
        Assert.All(near, n => Assert.True(terrain.NodeBounds(n).Min.X < -780 + 300));
        Assert.All(Select(terrain, Vector3.Zero, minLevel: 2), n => Assert.True(n.Level >= 2));
    }

    [Fact]
    public void Nodes_CoverTerrainsThatAreNotAPowerOfTwoWide()
    {
        var terrain = Make(t => { t.Resolution = 600; t.Size = new Vector3(1200, 50, 1200); }).Terrain;
        Assert.Equal(19, terrain.ChunksAcross);
        AssertCoversOnce(terrain, Select(terrain, new Vector3(500, 5, 500)));
        foreach (var node in Select(terrain, new Vector3(-500, 5, -500)))
        {
            var mesh = terrain.NodeMesh(node);
            Assert.True(mesh.Bounds.Max.X <= 600.1f && mesh.Bounds.Min.X >= -600.1f, $"{node} reaches {mesh.Bounds.Min.X}..{mesh.Bounds.Max.X}");
        }
    }

    [Fact]
    public void NodeMeshes_AreRebuilt_OnlyWhereTheGroundChanged_AtEveryLevel()
    {
        var terrain = Big();
        var low = terrain.NodeMesh(new Terrain.TerrainNode(0, 0, 0));
        var coarse = terrain.NodeMesh(new Terrain.TerrainNode(2, 0, 0)); // covers chunks 0..3
        var elsewhere = terrain.NodeMesh(new Terrain.TerrainNode(2, 3, 3));
        var farChunk = terrain.NodeMesh(new Terrain.TerrainNode(0, 9, 9));
        terrain.Brush(TerrainTool.Raise, new Vector3(-790, 0, -790), 4, 1, 1, 1);
        Assert.NotSame(low, terrain.NodeMesh(new Terrain.TerrainNode(0, 0, 0)));
        Assert.NotSame(coarse, terrain.NodeMesh(new Terrain.TerrainNode(2, 0, 0)));
        Assert.Same(elsewhere, terrain.NodeMesh(new Terrain.TerrainNode(2, 3, 3)));
        Assert.Same(farChunk, terrain.NodeMesh(new Terrain.TerrainNode(0, 9, 9)));
    }

    [Fact]
    public void NodeMeshes_NeighboursAtDifferentLevels_ShareTheirEdgeHeightsAtTheCoarserSpacing()
    {
        // The coarse node's edge points are a subset of the fine node's, so seams differ only between points (the skirts cover that).
        var terrain = Big();
        for (var i = 0; i < 40; i++) terrain.SetHeightAtGrid(i * 7 % 513, i * 11 % 513, 50);
        terrain.Refresh();
        var coarse = terrain.NodeMesh(new Terrain.TerrainNode(1, 1, 0)); // chunks 2..3 across, 0..1 down
        var fine = terrain.NodeMesh(new Terrain.TerrainNode(0, 1, 0));   // chunk 1: its east edge is the coarse node's west edge
        var fineEdge = fine.Positions.Take(33 * 33).Where(p => MathF.Abs(p.X - fine.Bounds.Max.X) < 0.01f).ToDictionary(p => MathF.Round(p.Z, 1), p => p.Y);
        var shared = 0;
        foreach (var p in coarse.Positions.Take(33 * 33).Where(p => MathF.Abs(p.X - coarse.Bounds.Min.X) < 0.01f))
            if (fineEdge.TryGetValue(MathF.Round(p.Z, 1), out var y)) { Assert.Equal(y, p.Y, 3); shared++; }
        Assert.True(shared >= 16, $"{shared} shared edge points");
    }

    [Fact]
    public void FarNodesCost_NoMoreTrianglesThanNearOnes()
    {
        var terrain = Big();
        var nodes = Select(terrain, new Vector3(-700, 5, -700));
        var triangles = nodes.Sum(n => terrain.NodeMesh(n).TriangleCount);
        var flat = 256 * terrain.NodeMesh(new Terrain.TerrainNode(0, 0, 0)).TriangleCount;
        Assert.True(triangles < flat / 3, $"{triangles} of {flat}");
    }

    // ---------------------------------------------------------------- physics

    [Fact]
    public void ASphere_FallsOntoTheGround_AndRestsOnIt()
    {
        var (scene, _, terrain) = Make();
        Ramp(terrain);
        var ball = new Entity { Name = "Ball" };
        ball.Transform.Position = new Vector3(-10, 30, 3);
        ball.Add(Collider.Sphere(0.5f));
        ball.Add(new Rigidbody());
        scene.Attach(ball, null);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 60 * 6; i++) runner.Tick(1 / 60f);

        Assert.True(ball.Transform.Position.Y > 0.4f, $"it fell through: {ball.Transform.Position}");
        Assert.True(ball.Transform.Position.Y < 30);
        Assert.True(MathF.Abs(ball.Transform.Position.Y - terrain.HeightAt(ball.Transform.Position)) < 3.5f, $"{ball.Transform.Position} vs ground {terrain.HeightAt(ball.Transform.Position)}");
    }

    [Fact]
    public void ABoxDroppedOnFlatGround_StopsOnTheSurface()
    {
        var (scene, _, _) = Make(t => t.Flatten(2), at: new Vector3(0, 10, 0));
        var box = new Entity { Name = "Box" };
        box.Transform.Position = new Vector3(0, 20, 0);
        box.Add(Collider.Box());
        box.Add(new Rigidbody());
        scene.Attach(box, null);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 60 * 5; i++) runner.Tick(1 / 60f);
        Assert.InRange(box.Transform.Position.Y, 12.4f, 12.6f); // ground at 10 + 2, half a metre of box
    }

    [Fact]
    public void PhysicsRaycasts_HitTheTerrain()
    {
        var (scene, entity, _) = Make(t => t.Flatten(1));
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new Vector3(3, 20, 3), -Vector3.UnitY, out var hit, 100));
        Assert.Equal(entity, hit.Entity);
        Assert.Equal(1f, hit.Point.Y, 1);
        Assert.True(hit.Normal.Y > 0.9f);
    }

    [Fact]
    public void EditingTheGroundMidGame_ChangesWhatPhysicsSees()
    {
        var (scene, _, terrain) = Make(t => t.Flatten(1));
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new Vector3(0, 20, 0), -Vector3.UnitY, out var before, 100));
        terrain.Flatten(6);
        runner.Tick(1 / 60f);
        runner.Tick(1 / 60f);
        Assert.True(Physics.Raycast(new Vector3(0, 20, 0), -Vector3.UnitY, out var after, 100));
        Assert.Equal(1f, before.Point.Y, 1);
        Assert.Equal(6f, after.Point.Y, 1);
    }

    [Fact]
    public void WithCollideOff_ItIsNotSolid()
    {
        var (scene, _, _) = Make(t => t.Collide = false);
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.False(Physics.Raycast(new Vector3(0, 20, 0), -Vector3.UnitY, out _, 100));
    }

    [Fact]
    public void ScriptsFindTheGroundUnderThem()
    {
        var (scene, _, terrain) = Make(t => t.Flatten(4));
        using var runner = new ScriptRunner(scene);
        Assert.Equal(4f, Terrain.GroundHeight(new Vector3(10, 50, 10))!.Value, 2);
        Assert.Null(Terrain.GroundHeight(new Vector3(500, 0, 0)));
        Assert.Same(terrain, Terrain.Under(Vector3.Zero));
    }

    /// <summary>Waits for <see cref="Terrain.PrepareAround"/> to run out of ground to build (it builds one node at a time on a worker).</summary>
    static void PrepareAll(Func<bool> step)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (step())
        {
            Assert.True(DateTime.UtcNow < deadline, "the ground ahead never finished building");
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void GroundOutOfView_IsBuiltAhead_SoTurningRoundFindsItReady()
    {
        var terrain = Big(t => t.DetailDistance = 4);
        var camera = new Vector3(0, 60, 0);
        // Looking north (+Z): only the nodes in front are drawn, so only they are built.
        var ahead = Select(terrain, camera, (min, max) => max.Z > camera.Z);
        foreach (var node in ahead) terrain.NodeMesh(node);
        var behind = Select(terrain, camera, (min, max) => min.Z < camera.Z).Except(ahead).ToList();
        Assert.NotEmpty(behind);
        Assert.All(behind, n => Assert.False(terrain.IsBuilt(n)));

        PrepareAll(() => terrain.PrepareAround(camera));
        Assert.All(Select(terrain, camera), n => Assert.True(terrain.IsBuilt(n), $"{n} wasn't built ahead"));
        // What was built ahead is what drawing would have built.
        var turned = behind[0];
        var prepared = terrain.NodeMesh(turned);
        var fresh = Big(t => t.DetailDistance = 4).NodeMesh(turned);
        Assert.Equal(fresh.Positions, prepared.Positions);
        Assert.Equal(fresh.Indices, prepared.Indices);
    }

    [Fact]
    public void GroundBuiltAhead_IsDropped_WhenTheGroundChangedMeanwhile()
    {
        var terrain = Big(t => t.DetailDistance = 4);
        var camera = new Vector3(0, 60, 0);
        Assert.True(terrain.PrepareAround(camera));            // a node is being built from the flat ground...
        terrain.SetHeightAtGrid(256, 256, 50);                  // ...when the ground changes
        terrain.Refresh();
        PrepareAll(() => terrain.PrepareAround(camera));
        var node = Select(terrain, camera).First(n => { var (min, max) = terrain.NodeBounds(n); return min.X <= 0 && max.X >= 0 && min.Z <= 0 && max.Z >= 0; });
        Assert.Contains(terrain.NodeMesh(node).Positions, p => p.Y > 1);   // the raised point, not a stale flat copy
    }
}


/// <summary>Drawing terrain, and the editor's brushes and Inspector (the brush settings are shared, so one test at a time).</summary>
[Collection("TerrainTools")]
public class TerrainEditorTests
{
    static Terrain Land(Scene scene, Action<Terrain>? setup = null, Vector3? at = null)
    {
        var entity = new Entity { Name = "Terrain" };
        entity.Transform.Position = at ?? Vector3.Zero;
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) };
        setup?.Invoke(terrain);
        entity.Add(terrain);
        scene.Attach(entity, null);
        return terrain;
    }

    sealed class DrawRecorder : IRenderContext
    {
        public readonly List<(Mesh Mesh, string?[] Textures, Vector4[] Values)> Meshes = [];
        public readonly List<ShadowCaster> Casters = [];
        public int Width => 1;
        public int Height => 1;
        public void Clear(Vector4 color) { }
        public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection) { }
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting) { }
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default) =>
            Meshes.Add((mesh, textures.ToArray(), values.ToArray()));
        public void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters) => Casters.AddRange(casters.ToArray());
        public void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters) { }
        public void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects) { }
        public void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids) { }
        public void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace) { }
        public void UseProbe(in ProbeUse probe) { }
        public void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings) { }
        public void DrawSky(in SkyView sky, Matrix4x4 viewProjection) { }
    }

    static Matrix4x4 ViewFrom(Vector3 eye, Vector3 target) =>
        Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 500);

    [Fact]
    public void TheRenderer_DrawsChunks_WithTheTerrainShader_AndThePaintAndLayersAsSettings()
    {
        var scene = new Scene { Name = "Draw" };
        var terrain = Land(scene);
        terrain.Layers[0].Texture = "Assets/Textures/Grass.png";
        terrain.Layers[2].Tiling = 9;
        var context = new DrawRecorder();
        SceneRenderer.Render(context, scene, new SceneView(ViewFrom(new Vector3(0, 30, 50), Vector3.Zero), new Vector4(0, 0, 0, 1)));

        Assert.Equal(4, context.Meshes.Count); // 2 × 2 chunks, all in view
        var shader = Shaders.Find("Terrain")!;
        var textures = context.Meshes[0].Textures;
        Assert.Equal(terrain.PaintTexture, textures[shader.Properties.ToList().FindIndex(p => p.Name == "Splat")]);
        Assert.Equal("Assets/Textures/Grass.png", textures[shader.Properties.ToList().FindIndex(p => p.Name == "Layer1")]);
        var values = context.Meshes[0].Values;
        Assert.Equal(9f, values[shader.Properties.ToList().FindIndex(p => p.Name == "Tile3")].X);
        Assert.Equal(64f, values[shader.Properties.ToList().FindIndex(p => p.Name == "SizeX")].X);
        Assert.Equal(terrain.Layers[1].Color, values[shader.Properties.ToList().FindIndex(p => p.Name == "Color2")]);
    }

    [Fact]
    public void ATerrainWithManyLayers_IsDrawnWithTheLayersShader()
    {
        var scene = new Scene { Name = "Draw" };
        var terrain = Land(scene);
        terrain.SetLayerCount(6);
        var context = new DrawRecorder();
        SceneRenderer.Render(context, scene, new SceneView(ViewFrom(new Vector3(0, 30, 50), Vector3.Zero), new Vector4(0, 0, 0, 1)));
        Assert.NotEmpty(context.Meshes);
        var shader = Shaders.Find("TerrainLayers")!;
        var atlas = shader.Properties.ToList().FindIndex(p => p.Name == "Atlas");
        Assert.All(context.Meshes, m => Assert.Equal(terrain.LayerAtlasTexture, m.Textures[atlas]));
    }

    [Fact]
    public void Chunks_OutOfView_AreSkipped_AndFarOnesUseLessDetail()
    {
        var scene = new Scene { Name = "Cull" };
        var terrain = Land(scene, t => { t.Resolution = 257; t.Size = new Vector3(1000, 30, 1000); t.DetailDistance = 1; });
        var looking = new DrawRecorder();
        SceneRenderer.Render(looking, scene, new SceneView(ViewFrom(new Vector3(-480, 20, -480), new Vector3(0, 0, 0)), new Vector4(0, 0, 0, 1)));
        var away = new DrawRecorder();
        SceneRenderer.Render(away, scene, new SceneView(ViewFrom(new Vector3(-480, 20, -480), new Vector3(-900, 0, -900)), new Vector4(0, 0, 0, 1)));

        Assert.True(looking.Meshes.Count > away.Meshes.Count);
        Assert.True(looking.Meshes.Count < terrain.ChunksAcross * terrain.ChunksAcross + 1);
        // every mesh has the same triangle count; far ones just cover more ground (coarser)
        var widths = looking.Meshes.Select(m => MathF.Round(m.Mesh.Bounds.Max.X - m.Mesh.Bounds.Min.X)).Distinct().Count();
        Assert.True(widths > 1, "near ground and far ground are cut into different sized pieces");
    }

    [Fact]
    public void Terrain_BlocksLight_AsShadowCasters_UnlessSwitchedOff()
    {
        var scene = new Scene { Name = "Shadows" };
        var sun = new Entity { Name = "Sun" };
        sun.Add(new Light());
        scene.Attach(sun, null);
        var terrain = Land(scene);
        var view = new SceneView(ViewFrom(new Vector3(0, 30, 50), Vector3.Zero), new Vector4(0, 0, 0, 1));

        var on = new DrawRecorder();
        SceneRenderer.Render(on, scene, view);
        Assert.NotEmpty(on.Casters);

        terrain.CastShadows = false;
        var off = new DrawRecorder();
        SceneRenderer.Render(off, scene, view);
        Assert.Empty(off.Casters);
    }

    [Fact]
    public void ClickingInTheSceneView_PicksTheTerrain()
    {
        var scene = new Scene { Name = "Pick" };
        Land(scene, t => t.Flatten(2));
        var ray = new Ray(new Vector3(5, 20, 5), -Vector3.UnitY);
        Assert.Equal("Terrain", SceneRenderer.Pick(scene, ray)!.Name);
        Assert.Null(SceneRenderer.Pick(scene, new Ray(new Vector3(500, 20, 5), -Vector3.UnitY)));
    }

    static (EditorContext Editor, Entity Entity, Terrain Terrain) EditorWith()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) }));
        return (editor, entity, entity.Get<Terrain>()!);
    }

    static FakeGui DrawInspector(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void ABrushStroke_IsOneUndoStep()
    {
        var (editor, _, terrain) = EditorWith();
        TerrainTools.Active = true;
        TerrainTools.Tool = TerrainTool.Raise;
        TerrainTools.Size = 8;
        TerrainTools.Strength = 1;
        var hover = ((Terrain, Vector3)?)(terrain, Vector3.Zero);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(TerrainTools.Stroke(editor, hover, leftDown: true, shift: false));
            Thread.Sleep(15);
        }
        Assert.False(TerrainTools.Stroke(editor, hover, leftDown: false, shift: false)); // let go: the stroke ends
        var raised = terrain.HeightAtLocal(0, 0);
        Assert.True(raised > 0.01f);

        editor.Undo.Undo();
        Assert.Equal(0f, terrain.HeightAtLocal(0, 0), 3);
        editor.Undo.Redo();
        Assert.Equal(raised, terrain.HeightAtLocal(0, 0), 3);
        TerrainTools.Active = false;
    }

    [Fact]
    public void Shift_AndAMissedTerrain_LeaveTheMouseToTheView()
    {
        var (editor, _, terrain) = EditorWith();
        TerrainTools.Active = true;
        Assert.False(TerrainTools.Stroke(editor, (terrain, Vector3.Zero), leftDown: true, shift: true)); // shift pans
        Assert.False(TerrainTools.Stroke(editor, null, leftDown: true, shift: false)); // not over the ground
        Assert.Equal(0f, terrain.HeightAtLocal(0, 0), 3);
        TerrainTools.Active = false;
    }

    [Fact]
    public void Inspector_ShowsTheBrushesOnlyWhileEditing_AndTheLayers()
    {
        var (editor, _, _) = EditorWith();
        TerrainTools.Active = false;
        var off = DrawInspector(editor).Drawn.Select(d => d.Replace(" ", "")).ToList();
        Assert.Contains("EditTerrain", off);
        Assert.Contains("Resolution", off);
        Assert.Contains("Layers", off);
        Assert.DoesNotContain("Brushsize(m)", off);
        Assert.DoesNotContain("Hardness", off);

        TerrainTools.Active = true;
        var gui = DrawInspector(editor);
        var on = gui.Drawn.Select(d => d.Replace(" ", "")).ToList();
        foreach (var name in new[] { "Brushsize(m)", "Strength", "Hardness" }) Assert.Contains(name, on);
        Assert.Equal(["Off", "Raise", "Lower", "Smooth", "Flatten", "Paint"], gui.SegmentOptions["Edit Terrain"]);
        TerrainTools.Active = false;
    }

    [Fact]
    public void ChangesFromTheInspector_AreUndoable()
    {
        var (editor, _, terrain) = EditorWith();
        TerrainInspector.Change(editor, terrain, "Generate Terrain", () => terrain.Generate(3));
        Assert.True(terrain.HeightAtLocal(0, 0) > 0.1f);
        editor.Undo.Undo();
        Assert.Equal(0f, terrain.HeightAtLocal(0, 0), 3);

        TerrainInspector.Change(editor, terrain, "Auto Paint", () => terrain.AutoPaint());
        editor.Undo.Undo();
        Assert.Equal(new Vector4(1, 0, 0, 0), terrain.LayerWeightsAt(Vector3.Zero));
    }

    [Fact]
    public void DroppingAnImage_OnALayer_SetsItsTexture_Undoably()
    {
        var (editor, _, terrain) = EditorWith();
        DrawInspector(editor, g => g.Drop[ProjectPanel.FileDragKind] = "Assets/Textures/Grass.png");
        Assert.Equal("Assets/Textures/Grass.png", terrain.Layers[0].Texture);
        editor.Undo.Undo();
        Assert.Null(terrain.Layers[0].Texture);
    }

    [Fact]
    public void Menus_CreateATerrainOfHills()
    {
        Assert.Contains(typeof(Terrain), EntityInspector.ComponentTypes);
        Assert.Contains(SceneCommands.Creators, c => c.Label == "Terrain");
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var made = SceneCommands.CreateTerrain(editor).Get<Terrain>()!;
        var heights = Enumerable.Range(0, 20).Select(i => made.HeightAtGrid(i * 6, i * 5)).ToList();
        Assert.True(heights.Max() - heights.Min() > 0.2f); // not flat
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference FirstMesh(Terrain terrain) => new(terrain.ChunkMesh(0, 0));

    [Fact]
    public void ChunkMeshes_FreeTheirGpuCopies_WhenReplaced()
    {
        // Sculpting makes new meshes all the time; the old ones must be collectable.
        var scene = new Scene { Name = "Leak" };
        var terrain = Land(scene);
        var weak = FirstMesh(terrain);
        terrain.Brush(TerrainTool.Raise, new Vector3(-20, 0, -20), 5, 1, 1, 1);
        terrain.ChunkMesh(0, 0);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive);
    }
}
