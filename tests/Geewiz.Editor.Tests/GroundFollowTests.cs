using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>What stands on the land stays on it when the land changes: painted things, single trees and grass.</summary>
public class GroundFollowTests
{
    static (Scene Scene, Terrain Terrain) Land()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Land" };
        var terrain = new Terrain { Size = new Vector3(200, 50, 200) };
        entity.Add(terrain);
        scene.Attach(entity, null);
        return (scene, terrain);
    }

    static T Put<T>(Scene scene, string name, T component, Vector3 at = default) where T : Component
    {
        var entity = new Entity { Name = name };
        entity.Transform.Position = at;
        entity.Add(component);
        scene.Attach(entity, null);
        return component;
    }

    static void Raise(Terrain terrain, Vector3 at, float radius) => terrain.Brush(TerrainTool.Raise, at, radius, 1f, 0.5f, 3f);

    [Fact]
    public void PaintedThings_FollowTheLandUpAndDown_KeepingTheirSink()
    {
        var (scene, terrain) = Land();
        var painted = Put(scene, "Rocks", new PaintedInstances { Palette = [new ScatterBrush { Sink = 0.5f, MinScale = 2, MaxScale = 2 }] });
        painted.Fill(new Vector2(20, 20), 8, seed: 1);
        Assert.NotEmpty(painted.Items.Items);
        painted.SettleOnGround();
        Assert.All(painted.Items.Items, i => Assert.Equal(terrain.HeightAt(i.Position) - 1f, i.Position.Y, 0.06f));   // sunk half of its size of 2

        Raise(terrain, Vector3.Zero, 40);
        Assert.True(terrain.HeightAt(Vector3.Zero) > 1);
        Assert.True(painted.SettleOnGround() > 0);
        Assert.All(painted.Items.Items, i => Assert.Equal(terrain.HeightAt(i.Position) - 1f, i.Position.Y, 0.06f));
        Assert.Equal(0, painted.SettleOnGround());                    // nothing changed since: nothing moves
    }

    [Fact]
    public void ThingsFoundFloating_ComeDown_ButNotThoseSetToStay_OrOffTheTerrain()
    {
        var (scene, _) = Land();
        var painted = Put(scene, "Trees", new PaintedInstances { Palette = [new ScatterBrush(), new ScatterBrush { FollowGround = false }] });
        painted.Items.Add(new ScatterInstance(0, new Vector3(0, 12, 0), Quaternion.Identity, 1));      // floating
        painted.Items.Add(new ScatterInstance(1, new Vector3(5, 12, 0), Quaternion.Identity, 1));      // on a brush that stays put
        painted.Items.Add(new ScatterInstance(0, new Vector3(500, 12, 0), Quaternion.Identity, 1));    // beyond the terrain
        Assert.Equal(1, painted.SettleOnGround());
        Assert.Equal(0f, painted.Items.Items[0].Position.Y, 0.06f);
        Assert.Equal(12f, painted.Items.Items[1].Position.Y);
        Assert.Equal(12f, painted.Items.Items[2].Position.Y);
    }

    [Fact]
    public void ATree_StandsOnTheLand_UnlessToldNotTo()
    {
        var (scene, terrain) = Land();
        var tree = Put(scene, "Tree", new Tree(), new Vector3(10, 30, 10));
        Assert.True(tree.SettleOnGround());
        Assert.Equal(0f, tree.Entity!.Transform.WorldPosition().Y, 0.06f);
        Raise(terrain, new Vector3(10, 0, 10), 20);
        Assert.True(tree.SettleOnGround());
        Assert.Equal(terrain.HeightAt(new Vector3(10, 0, 10)), tree.Entity.Transform.WorldPosition().Y, 0.06f);

        var perched = Put(scene, "Perched", new Tree { StickToGround = false }, new Vector3(-10, 30, -10));
        Assert.False(perched.SettleOnGround());
        Assert.Equal(30f, perched.Entity!.Transform.WorldPosition().Y);
    }

    [Fact]
    public void Grass_GrowsAgainWhereTheLandMoved_WithoutDisappearingFirst()
    {
        var (scene, terrain) = Land();
        var grass = Put(scene, "Grass", new Grass { Area = new Vector2(64, 64), Distance = 60 });
        var field = (GrassField)grass.InstanceLayers()[0].Field;
        field.Warm(Vector3.Zero, 30, 1000);
        var chunks = field.ChunkCount;
        Assert.True(chunks > 0);
        Assert.Equal(0, field.StaleCount);

        Raise(terrain, Vector3.Zero, 30);
        Thread.Sleep(150);                                      // grass looks at its settings and the land ten times a second
        grass.InstanceLayers();
        Assert.Equal(chunks, field.ChunkCount);                 // still there to draw
        Assert.Equal(chunks, field.StaleCount);                 // and all due to be grown again
        field.Warm(Vector3.Zero, 30, 1000);
        Assert.Equal(0, field.StaleCount);
    }

    static readonly Frustum Everything = new(Matrix4x4.CreateLookAt(new Vector3(0, 900, 0), Vector3.Zero, Vector3.UnitZ) * Matrix4x4.CreateOrthographic(2000, 2000, 0.1f, 5000));

    static Matrix4x4[] Drawn(InstanceLayer layer)
    {
        var all = new List<Matrix4x4>();
        foreach (var draw in layer.Field.Visible(Everything, Vector3.Zero, layer.DrawDistance)) all.AddRange(draw.Worlds.Take(draw.Count));
        return [.. all];
    }

    [Fact]
    public void Plants_GrownOnAllCoresTogether_AreTheSameAsThoseGrownOneByOne()
    {
        var (scene, terrain) = Land();
        terrain.Entity!.Transform.Rotation = new Vector3(4, 30, 0);
        Raise(terrain, new Vector3(10, 0, 5), 40);
        Put(scene, "Oak", new Tree(), new Vector3(6, 0, 6));
        Grass Grass(string name) => Put(scene, name, new Grass { Area = new Vector2(120, 120), Distance = 50, FlowerDensity = 2 });
        GroundCover Cover(string name) => Put(scene, name, new GroundCover { Area = new Vector2(120, 120), Layers = [new CoverLayer { Kind = CoverKind.Ferns }, new CoverLayer { Kind = CoverKind.Pebbles }] });
        var (grass, cover) = (Grass("Grass"), Cover("Cover"));
        grass.Warm(Vector3.Zero);
        cover.Warm(Vector3.Zero);
        InstanceLayer[] alone = [.. grass.InstanceLayers(), .. cover.InstanceLayers()];
        InstanceLayer[] together = [.. Grass("Grass 2").InstanceLayers(), .. Cover("Cover 2").InstanceLayers()];
        Assert.Equal(4, together.Length);
        var fields = together.Select(l => (l.Field, l.DrawDistance)).ToList();
        Assert.All(fields, f => Assert.True(f.Field.GrowsAhead));
        for (var frame = 0; frame < 1000 && InstanceField.GrowAhead(fields, Everything, Vector3.Zero) > 0; frame++) { }
        Assert.Equal(0, InstanceField.GrowAhead(fields, Everything, Vector3.Zero));                    // nothing left to grow
        for (var i = 0; i < alone.Length; i++)
        {
            var drawn = Drawn(together[i]);
            Assert.NotEmpty(drawn);
            Assert.Equal(Drawn(alone[i]), drawn);
        }
    }

    [Fact]
    public void AllTheFields_ShareOneBudget_AndWhatIsInViewGrowsFirst()
    {
        var (scene, _) = Land();
        var layers = Enumerable.Range(0, 3).Select(i => Put(scene, $"Grass {i}", new Grass { Area = new Vector2(190, 190), Distance = 80, Seed = i + 1 }).InstanceLayers()[0]).ToList();
        var fields = layers.Select(l => ((GrassField)l.Field, l.DrawDistance)).ToList();
        // Looking north (-Z) from the middle.
        var eye = new Vector3(0, 2, 0);
        var ahead = new Frustum(Matrix4x4.CreateLookAt(eye, eye - Vector3.UnitZ, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 500));
        var grown = GrassField.GrowAhead(fields, ahead, eye, default, milliseconds: 0);
        Assert.InRange(grown, 1, Environment.ProcessorCount);                                          // always gets on, and no more than was begun at once
        Assert.Equal(grown, fields.Sum(f => f.Item1.ChunkCount));
        // The draw that follows takes no time of its own to grow more.
        foreach (var layer in layers) _ = layer.Field.Visible(ahead, eye, layer.DrawDistance);
        Assert.Equal(grown, fields.Sum(f => f.Item1.ChunkCount));
        // Drawn without having been grown ahead, a field still grows by itself.
        _ = layers[0].Field.Visible(ahead, eye, layers[0].DrawDistance);
        Assert.True(fields.Sum(f => f.Item1.ChunkCount) > grown);
    }

    [Fact]
    public void GroundTiles_BuiltTogether_AreTheOnesDrawn()
    {
        var (_, terrain) = Land();
        Raise(terrain, Vector3.Zero, 40);
        var nodes = new List<Terrain.TerrainNode>();
        terrain.SelectNodes(new Vector3(0, 5, 0), nodes);
        Assert.True(nodes.Count > 1);
        Assert.DoesNotContain(nodes, terrain.IsBuilt);
        terrain.BuildNodes(nodes);
        Assert.All(nodes, n => Assert.True(terrain.IsBuilt(n)));
        var copy = new Terrain { Size = terrain.Size, Data = terrain.Data.Fork(), DetailDistance = terrain.DetailDistance };
        Assert.All(nodes, n => Assert.Equal(copy.NodeMesh(n).Positions, terrain.NodeMesh(n).Positions));
    }

    [Fact]
    public void AChangedGroundColour_ShowsAtOnce()
    {
        var terrain = new Terrain { RichGround = true };
        Vector4 Mean() { var (value, texture) = (Vector4.Zero, (string?)null); Assert.True(terrain.RichSetting("Mean1", ref value, ref texture)); return value; }
        terrain.Layers[0].Color = new Vector4(1, 0, 0, 1);
        var red = Mean();
        terrain.Layers[0].Color = new Vector4(0, 0, 1, 1);
        var blue = Mean();
        Assert.True(red.X > red.Z && blue.Z > blue.X, $"{red} then {blue}");
    }
}
