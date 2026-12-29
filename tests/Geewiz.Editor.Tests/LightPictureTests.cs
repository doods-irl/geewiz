using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Pictures that lights throw: drawn, put in the sheet, and handed to the shaders.</summary>
public sealed class LightPictureTests
{
    static Light Lamp(Scene scene, LightType kind, LightPicture picture) => (Light)scene.Create(kind.ToString()).Add(new Light { Kind = kind, Picture = picture, SpotAngle = 90, PictureBlur = .5f, Shadows = ShadowMode.None });

    [Fact]
    public void EachBuiltInPicture_HasLightAndShade()
    {
        foreach (var picture in Enum.GetValues<LightPicture>().Where(p => p is not (LightPicture.None or LightPicture.Custom)))
        {
            var image = LightPictures.Of(picture);
            Assert.True(image.Pixels.Where((_, i) => i % 4 == 0).Max() > 150, picture.ToString());
            Assert.True(image.Pixels.Where((_, i) => i % 4 == 0).Min() < 110, picture.ToString());
            Assert.InRange(LightPictures.Average(image).X, .02f, .9f);
        }
    }

    [Fact]
    public void OnlyLightsWithAPicture_AreGivenAPlaceInTheSheet()
    {
        var scene = new Scene();
        Lamp(scene, LightType.Spot, LightPicture.None);
        Assert.Null(Lighting.From(scene).Pictures);
        var spot = Lamp(scene, LightType.Spot, LightPicture.Window);
        var point = Lamp(scene, LightType.Point, LightPicture.Stars);
        Lamp(scene, LightType.Area, LightPicture.Leaves);
        Lamp(scene, LightType.Point, LightPicture.Custom);                     // (no image chosen)
        var lighting = Lighting.From(scene);
        Assert.NotNull(lighting.Pictures);
        Assert.Equal(new[] { spot.Entity!.Id, point.Entity!.Id }, lighting.Locals.Where(l => l.Picture.Z > 0).Select(l => l.Entity));
        var (a, b) = (lighting.Locals.Single(l => l.Entity == spot.Entity.Id), lighting.Locals.Single(l => l.Entity == point.Entity.Id));
        Assert.NotEqual(a.Picture, b.Picture);
        Assert.Equal((1f, 0f, .5f), (MathF.Round(a.PictureReach, 3), b.PictureReach, a.PictureBlur));
        Assert.InRange(a.PictureShare.X, .1f, .6f);

        var data = LightClusters.Build(lighting.Locals, Vector3.Zero, Vector3.Zero);
        var at = LightClusters.HeaderEntries + Array.IndexOf(lighting.Locals, a) * LightClusters.LightEntries;
        float F(int entry, int lane) => BitConverter.UInt32BitsToSingle(data[(at + entry) * 4 + lane]);
        Assert.Equal((a.Picture, 1f, .5f), (new Vector4(F(4, 3), F(5, 3), F(6, 3), F(7, 3)), MathF.Round(F(3, 2), 3), F(3, 3)));
    }

    [Fact]
    public void TheInspector_OffersThePicture_AndItsImage()
    {
        var editor = new EditorContext(graphics: null);
        var light = editor.Scenes.CreateEntity("Lamp").Add<Light>();
        (light.Kind, light.Picture) = (LightType.Spot, LightPicture.Custom);
        var gui = new FakeGui();
        LightInspector.Draw(gui, editor, light, new MemberEditor());
        Assert.Contains(gui.Drawn, d => d.Contains("Choose an image"));
        light.Kind = LightType.Directional;
        gui = new FakeGui();
        LightInspector.Draw(gui, editor, light, new MemberEditor());
        Assert.DoesNotContain(gui.Drawn, d => d.Contains("Choose an image"));
    }
}
