using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Two levels of detail drawn at once around the distance where they swap.</summary>
public class DissolveTests
{
    static InstanceField Field(float at, float dissolve)
    {
        var field = new InstanceField { Dissolve = dissolve };
        field.SetMeshes([(Primitives.Get(PrimitiveShape.Cube), 0), (Primitives.Get(PrimitiveShape.Sphere), 40)]);
        field.Build([Matrix4x4.CreateTranslation(0, 0, -at)], Primitives.Get(PrimitiveShape.Cube));
        return field;
    }

    static InstanceDraw[] Draws(InstanceField field) =>
        field.Visible(new Frustum(Matrix4x4.CreateOrthographic(100_000, 100_000, -100_000, 100_000)), Vector3.Zero, 0).ToArray();

    [Theory]
    [InlineData(20, 0)]
    [InlineData(60, 1)]
    public void AwayFromTheSwitch_OneLevel(float distance, int level) => Assert.Equal(level, Assert.Single(Draws(Field(distance, 0.2f))).Level);

    [Fact]
    public void AtTheSwitch_BothLevels_FadingAcrossTheSameBand()
    {
        var draws = Draws(Field(41, 0.2f));
        Assert.Equal([0, 1], draws.Select(d => d.Level));
        Assert.Equal(new Vector4(0, 0, 36, 44), draws[0].Fade);
        Assert.Equal(new Vector4(36, 44, 0, 0), draws[1].Fade);
    }

    [Fact]
    public void ALodScale_TakesCopiesAsFurtherAway_ForShadowsAndTheMirror()
    {
        // At 25 m: the full mesh as seen; taken as twice as far (50 m, past the switch at 40), the coarser one, in the view and in the shadow alike.
        var field = Field(25, 0);
        Assert.Equal(0, Assert.Single(Draws(field)).Level);
        field.LodScale = 2;
        Assert.Equal(1, Assert.Single(Draws(field)).Level);
        Assert.Equal(1, Assert.Single(field.Near(Vector3.Zero, 200, Vector3.Zero).ToArray()).Level);
        field.LodScale = 1;
        Assert.Equal(0, Assert.Single(field.Near(Vector3.Zero, 200, Vector3.Zero).ToArray()).Level);
    }

    [Fact]
    public void WithoutDissolve_AHardSwitch_AndShadowsAlwaysSwitchHard()
    {
        Assert.Equal(default, Assert.Single(Draws(Field(41, 0))).Fade);
        Assert.Single(Field(41, 0.2f).Near(Vector3.Zero, 200, Vector3.Zero).ToArray());
    }
}
