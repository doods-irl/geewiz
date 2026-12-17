using System.Numerics;
using Geewiz;
using Xunit;

namespace Geewiz.Editor.Tests;

public class CameraGradeTests
{
    [Theory]
    // Where middle grey sits in each log, as the makers publish it.
    [InlineData(PictureProfile.LogC3, 0.391)]
    [InlineData(PictureProfile.SLog3, 0.4106)]
    [InlineData(PictureProfile.AcesCct, 0.4135)]
    public void MiddleGrey_LandsWhereEachMakerPutsIt(PictureProfile profile, double expected) =>
        Assert.Equal(expected, LogProfiles.Encode(profile, 0.18f), 3);

    [Theory]
    [InlineData(PictureProfile.LogC3)]
    [InlineData(PictureProfile.SLog3)]
    [InlineData(PictureProfile.AcesCct)]
    public void TheLogCurves_RiseSmoothly_ThroughTheirToe(PictureProfile profile)
    {
        float previous = -1;
        for (var x = 0f; x < 8; x += 0.0005f)
        {
            var y = LogProfiles.Encode(profile, x);
            Assert.True(y > previous, $"{profile} at {x}");
            Assert.True(y - previous < 0.02f || previous < 0, $"{profile} jumps at {x}");
            previous = y;
        }
    }

    [Theory]
    [InlineData(PictureProfile.LogC3)]
    [InlineData(PictureProfile.SLog3)]
    [InlineData(PictureProfile.AcesCct)]
    public void White_StaysNeutral_InEachGamut(PictureProfile profile)
    {
        var m = LogProfiles.FromRec709(profile);
        foreach (var row in new[] { m.M11 + m.M12 + m.M13, m.M21 + m.M22 + m.M23, m.M31 + m.M32 + m.M33 })
            Assert.Equal(1, row, 3);
    }

    [Fact]
    public void Rec709ToAp1_MatchesThePublishedMatrix()
    {
        var m = LogProfiles.FromRec709(PictureProfile.AcesCct);
        Assert.Equal(0.6131, m.M11, 2); Assert.Equal(0.3395, m.M12, 2); Assert.Equal(0.0474, m.M13, 2);
        Assert.Equal(0.0702, m.M21, 2); Assert.Equal(0.9164, m.M22, 2); Assert.Equal(0.0134, m.M23, 2);
        Assert.Equal(0.0206, m.M31, 2); Assert.Equal(0.1096, m.M32, 2); Assert.Equal(0.8698, m.M33, 2);
    }

    [Fact]
    public void ACube_LoadsAsALookupStrip_RedFastest()
    {
        // A 2³ table that swaps red and blue.
        var text = "# a comment\nTITLE \"swap\"\nLUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 1 1 1\n";
        for (var b = 0; b < 2; b++)
            for (var g = 0; g < 2; g++)
                for (var r = 0; r < 2; r++)
                    text += $"{b}.0 {g}.0 {r}.0\n";
        var table = CubeLut.Decode("swap", text);
        Assert.Equal((4, 2), (table.Width, table.Height));
        Assert.Equal(2, LensEffects.LookupSize(table.Width, table.Height));
        var red = LensEffects.SampleLookup(table.Pixels, 2, new Vector3(1, 0, 0));
        Assert.Equal(new Vector3(0, 0, 1), red);
        var mixed = LensEffects.SampleLookup(table.Pixels, 2, new Vector3(1, 1, 0));
        Assert.Equal(new Vector3(0, 1, 1), mixed);
    }

    [Fact]
    public void ALargeCube_IsResampledTo64()
    {
        var text = "LUT_3D_SIZE 65\n" + string.Concat(Enumerable.Range(0, 65 * 65 * 65).Select(i => $"{i % 65 / 64f} {i / 65 % 65 / 64f} {i / 4225 / 64f}\n"));
        var table = CubeLut.Decode("big", text);
        Assert.Equal(64, LensEffects.LookupSize(table.Width, table.Height));
        var grey = LensEffects.SampleLookup(table.Pixels, 64, new Vector3(0.5f));
        Assert.Equal(0.5f, grey.X, 1);
    }

    [Fact]
    public void BadCubes_SayWhatIsWrong()
    {
        Assert.Throws<NotSupportedException>(() => CubeLut.Decode("1d", "LUT_1D_SIZE 4\n0 0 0\n"));
        Assert.Throws<InvalidOperationException>(() => CubeLut.Decode("short", "LUT_3D_SIZE 2\n0 0 0\n1 1 1\n"));
    }

    [Fact]
    public void ANeutralGrade_ChangesNothing()
    {
        var grade = new CameraGrade();
        Assert.True(grade.IsNeutral);
        foreach (var c in new[] { new Vector3(0.01f, 0.02f, 0.03f), new Vector3(0.18f), new Vector3(2, 1, 0.5f) })
        {
            var g = grade.Apply(c);
            Assert.Equal(c.X, g.X, 4); Assert.Equal(c.Y, g.Y, 4); Assert.Equal(c.Z, g.Z, 4);
        }
    }

    [Fact]
    public void Shadows_SinkTheDark_AndLeaveTheBright()
    {
        var grade = new CameraGrade { Shadows = -1 };
        var deep = new Vector3(0.18f / 32);                      // five stops under grey: all shadow
        Assert.Equal(deep.X / 2, grade.Apply(deep).X, 4);       // one stop darker
        var bright = new Vector3(0.18f * 4);                     // two stops over: no shadow
        Assert.Equal(bright.X, grade.Apply(bright).X, 4);
        var lifted = new CameraGrade { Highlights = 1 };
        Assert.Equal(0.18f * 16, lifted.Apply(new Vector3(0.18f * 8)).X, 3);   // three stops over: all highlight, one stop up
        Assert.Equal(deep.X, lifted.Apply(deep).X, 4);
    }

    [Fact]
    public void ShadowTint_ChangesHue_NotBrightness()
    {
        var grade = new CameraGrade { ShadowColor = new Vector4(0.2f, 0.4f, 1f, 1) };
        var deep = grade.Apply(new Vector3(0.18f / 32));
        Assert.True(deep.Z > deep.X);
        Assert.Equal(0.18f / 32, Vector3.Dot(deep, new Vector3(0.2126f, 0.7152f, 0.0722f)), 4);
    }

    [Fact]
    public void ACamera_HandsItsGradeToTheRenderer_OnlyWhenItChangesSomething()
    {
        var camera = new Camera();
        Assert.Null(camera.Grade);
        camera.GradeShadows = -0.5f;
        Assert.Equal(-0.5f, camera.Grade!.Shadows);
        camera.GradeShadows = 0;
        camera.PictureProfile = PictureProfile.LogC3;
        Assert.Equal(PictureProfile.LogC3, camera.Grade!.Profile);
    }
}
