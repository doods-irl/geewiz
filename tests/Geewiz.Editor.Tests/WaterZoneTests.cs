using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Zones of murk, and the ground's colour, in the pictures the water shader reads.</summary>
public class WaterZoneTests
{
    static (Scene Scene, Water Water) Setup(params WaterZone[] zones)
    {
        var scene = new Scene();
        var seaEntity = new Entity { Name = "Sea" };
        var water = new Water { DepthArea = new Vector2(200, 200) };
        seaEntity.Add(water);
        scene.Attach(seaEntity, null);
        var i = 0;
        foreach (var zone in zones)
        {
            var e = new Entity { Name = "Zone " + i++ };
            e.Transform.Position = new Vector3(40, 0, 0);
            e.Add(zone);
            scene.Attach(e, null);
        }
        return (scene, water);
    }

    static byte[] Atlas(Water water)
    {
        return water.MapsPicture!.Pixels;
    }

    [Fact]
    public void AZone_IsStrongInside_FadesAtTheEdge_AndIsNothingOutside()
    {
        var zone = new WaterZone { Size = new Vector3(40, 10, 40), Edge = 10, Murk = 1 };
        var (_, _) = Setup(zone);
        Assert.Equal(1f, zone.StrengthAt(40, 0), 0.01f);
        Assert.InRange(zone.StrengthAt(58, 0), 0.05f, 0.95f);
        Assert.Equal(0f, zone.StrengthAt(80, 0), 0.001f);
        Assert.Equal(0f, zone.StrengthAt(40, 60), 0.001f);
    }

    [Fact]
    public void TheWaterPictures_CarryTheZone_WhereItLies()
    {
        var zone = new WaterZone { Size = new Vector3(40, 10, 40), Edge = 6, Murk = 0.8f, Color = new Vector4(0.5f, 0.4f, 0.2f, 1) };
        var (_, water) = Setup(zone);
        var pixels = Atlas(water);
        var width = (int)Math.Sqrt(pixels.Length / 4);
        var r = width / 2;
        // The zones panel is the bottom left; the water's picture covers -100..100 so x = 40 is 70% across, z = 0 is half way down.
        byte[] At(int panelX, int panelY, float u, float v)
        {
            var (x, y) = (panelX * r + (int)(u * (r - 1)), panelY * r + (int)(v * (r - 1)));
            var i = (y * width + x) * 4;
            return pixels[i..(i + 4)];
        }
        var inside = At(0, 1, 0.7f, 0.5f);
        var outside = At(0, 1, 0.2f, 0.5f);
        Assert.InRange(inside[3], 190, 210);              // 0.8 murk
        Assert.InRange(inside[0], 120, 135);              // its colour
        Assert.Equal(0, outside[3]);
    }

    [Fact]
    public void WithoutATerrain_ThereIsNoGroundColour_SoTheShaderKeepsTheOldLook()
    {
        var (_, water) = Setup();
        var pixels = Atlas(water);
        var width = (int)Math.Sqrt(pixels.Length / 4);
        var r = width / 2;
        var i = ((r / 2) * width + r + r / 2) * 4;       // the ground's panel, its middle
        Assert.Equal(0, pixels[i + 3]);
    }
}
