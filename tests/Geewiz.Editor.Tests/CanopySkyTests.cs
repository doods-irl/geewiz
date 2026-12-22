using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The sky's light under painted trees: little in a wood, all of it in the open, and more the higher up through the crowns.</summary>
public class CanopySkyTests
{
    static (Scene Scene, PaintedInstances Layer) Wood()
    {
        var scene = new Scene();
        var layer = new PaintedInstances { Palette = [new ScatterBrush { Tree = "Oak" }] };
        var entity = new Entity();
        entity.Add(layer);
        scene.Attach(entity, null);
        // A wood of oaks five metres apart, 60 m square, with ground beyond it at one side where one tree stands far off.
        for (var x = -30; x <= 30; x += 5)
            for (var z = -30; z <= 30; z += 5) layer.Items.Add(new ScatterInstance(0, new(x, 10, z), Quaternion.Identity, 1.6f));
        layer.Items.Add(new ScatterInstance(0, new(200, 10, 0), Quaternion.Identity, 1.6f));
        return (scene, layer);
    }

    static Vector4 At(CanopySky sky, Texture map, float x, float z)
    {
        int i = (int)((x - sky.Bounds.X) * sky.Bounds.Z * map.Width), j = (int)((z - sky.Bounds.Y) * sky.Bounds.W * map.Height), at = (j * map.Width + i) * 4;
        return new(map.Floats![at], map.Floats[at + 1], map.Floats[at + 2], map.Floats[at + 3]);
    }

    [Fact]
    public void AWoodHidesTheSky_AndOpenGroundKeepsIt()
    {
        var (scene, _) = Wood();
        var sky = new CanopySky();
        var map = sky.Update(scene)!;
        var (under, beside, open) = (At(sky, map, 1, 1), At(sky, map, 45, 0), At(sky, map, 115, 0));
        Assert.InRange(under.X, 0, 0.12f);
        Assert.InRange(beside.X, under.X + 0.2f, 0.98f);
        Assert.True(open.X > 0.95f, $"{open}");
        // The crowns lie above the ground they stand on, their tops above their feet.
        Assert.InRange(under.Y, 10.5f, under.Z - 2);
        Assert.InRange(under.Z, 14, 10 + Trees.BuiltIn("Oak")!.Height * 1.6f + 0.1f);
        // Beside a wood, an upright surface has more of it in its way than level ground has.
        Assert.True(beside.W < beside.X);
        Assert.All(map.Floats!, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void ItIsBuiltAgainWhenTreesArePainted_AndIsNothingWithoutAny()
    {
        var sky = new CanopySky();
        Assert.Null(sky.Update(new Scene()));
        var (scene, layer) = Wood();
        sky = new CanopySky();
        var map = sky.Update(scene)!;
        var version = map.Version;
        sky.Update(scene);
        Assert.Equal(version, map.Version);
        var before = At(sky, map, 115, 0).X;
        for (var x = 105; x <= 125; x += 5)
            for (var z = -10; z <= 10; z += 5) layer.Items.Add(new ScatterInstance(0, new(x, 10, z), Quaternion.Identity, 1.6f));
        Assert.True(At(sky, sky.Update(scene, wait: true)!, 115, 0).X < before * 0.5f);
    }
}
