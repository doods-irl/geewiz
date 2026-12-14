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
}
