using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

public class ShadowCascadeTests
{
    static readonly Vector3 Sun = Vector3.Normalize(new Vector3(-0.4f, -1, -0.3f));

    static Matrix4x4 CameraViewProjection(out Vector3 position, out Vector3 forward)
    {
        position = new Vector3(3, 4, 12);
        forward = Vector3.Normalize(new Vector3(0.2f, -0.3f, -1));
        var view = Matrix4x4.CreateLookAt(position, position + forward, Vector3.UnitY);
        return view * Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(60), 16f / 9, 0.1f, 500);
    }

    [Fact]
    public void AFarReachingShadow_KeepsTheDetailNearBy()
    {
        var shares = new GraphicsSettings().CascadeEnds();
        Assert.Equal(shares.Select(s => s * 420), SceneRenderer.CascadeReaches(shares, 420));
        var far = SceneRenderer.CascadeReaches(shares, 900);
        Assert.Equal(420 * shares[0], far[0], 1);
        Assert.Equal(900, far[^1], 1);
        Assert.True(far.Zip(far.Skip(1)).All(p => p.First < p.Second), string.Join(" ", far));
    }

    [Theory]
    [InlineData(40)] [InlineData(120)] [InlineData(900)]
    public void Shadows_GoAsFarAsTheScene_WhateverTheLightsDistance(float distance)
    {
        var shares = new GraphicsSettings().CascadeEnds();
        var ends = SceneRenderer.CascadeReaches(shares, distance, 2000);
        Assert.Equal(2000, ends[^1], 1);
        Assert.InRange(ends[0], 8, 28.2f);
        Assert.True(ends.Zip(ends.Skip(1)).All(p => p.First < p.Second), string.Join(" ", ends));
        // A small scene keeps its detail: nothing is spent on distance it does not have.
        Assert.Equal(shares.Select(s => s * 60), SceneRenderer.CascadeReaches(shares, 60, 60));
    }

    [Fact]
    public void CascadeEnds_StayInOrder_AndTheLastIsTheShadowDistance()
    {
        Assert.Equal([0.067f, 0.2f, 0.467f, 1f], new GraphicsSettings().CascadeEnds());
        Assert.Equal([1f], new GraphicsSettings { ShadowCascades = 1 }.CascadeEnds());
        Assert.Equal([1f], new GraphicsSettings { ShadowCascades = 0 }.CascadeEnds()); // clamped
        var tangled = new GraphicsSettings { ShadowCascades = 3, CascadeSplit1 = 0.5f, CascadeSplit2 = 0.1f };
        var ends = tangled.CascadeEnds();
        Assert.True(ends[0] < ends[1] && ends[1] < ends[2], string.Join(", ", ends));
    }

    [Fact]
    public void Cascades_EachCoverTheirSliceOfTheView_NearOnesSharper()
    {
        var viewProjection = CameraViewProjection(out var position, out var forward);
        var ends = new[] { 4f, 12f, 28f, 60f };
        var cascades = ShadowView.FitCascades(Sun, viewProjection, ends, 2048, bias: 0.05f);

        Assert.Equal(4, cascades.Length);
        for (var i = 1; i < 4; i++) Assert.True(cascades[i].TexelWorldSize > cascades[i - 1].TexelWorldSize * 1.5f);

        // Points along the middle of the view land inside the cascade for their distance.
        foreach (var (depth, index) in new[] { (2f, 0), (10f, 1), (20f, 2), (55f, 3) })
        {
            var point = position + forward * depth;
            var clip = Vector4.Transform(new Vector4(point, 1), cascades[index].LightViewProjection);
            var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
            Assert.InRange(ndc.X, -1, 1);
            Assert.InRange(ndc.Y, -1, 1);
            Assert.InRange(ndc.Z, 0, 1);
        }
    }

    [Fact]
    public void EverythingThatShadesASliceIsDrawn_AndMuchOfTheBoxIsNot()
    {
        var viewProjection = CameraViewProjection(out var position, out var forward);
        var ends = new[] { 4f, 12f, 28f, 60f };
        var cascades = ShadowView.FitCascades(Sun, viewProjection, ends, 2048, bias: 0.05f);
        Matrix4x4.Invert(viewProjection, out var inverse);
        var random = new Random(5);
        for (var c = 0; c < 4; c++)
        {
            var slice = new ShadowSlice(cascades[c].Slice!, cascades[c].LightViewProjection, 0.01f);
            for (var k = 0; k < 500; k++)
            {
                // A place the camera sees, at a depth this cascade is read for, and a ball that stands between it and the sun.
                var far = Vector4.Transform(new Vector4(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, 1, 1), inverse);
                var ray = new Vector3(far.X, far.Y, far.Z) / far.W - position;
                var depth = float.Lerp(c == 0 ? .1f : ends[c - 1], ends[c], random.NextSingle());
                var seen = position + ray * (depth / Vector3.Dot(ray, forward));
                var aside = Vector3.Normalize(Vector3.Cross(Sun, new Vector3(random.NextSingle(), 1, random.NextSingle())));
                Assert.True(slice.Reaches(seen - Sun * random.NextSingle() * 40 + aside * .99f, 1), $"cascade {c}, depth {depth}");
            }
            int drawn = 0;
            Matrix4x4.Invert(cascades[c].LightViewProjection, out var box);
            for (var k = 0; k < 1000; k++)
                if (slice.Reaches(Vector3.Transform(new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, .5f), box), 0)) drawn++;
            Assert.InRange(drawn, 1, 750);
        }
    }

    [Fact]
    public void Cascades_DontChangeSize_AsTheCameraTurns()
    {
        var a = ShadowView.FitCascades(Sun, CameraViewProjection(out _, out _), [5f, 20f], 1024, 0.05f);
        var turned = Matrix4x4.CreateLookAt(new Vector3(-8, 2, 0), new Vector3(-8, 2, 0) + Vector3.UnitX, Vector3.UnitY)
            * Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(60), 16f / 9, 0.1f, 500);
        var b = ShadowView.FitCascades(Sun, turned, [5f, 20f], 1024, 0.05f);
        Assert.Equal(a[0].TexelWorldSize, b[0].TexelWorldSize, 5);
        Assert.Equal(a[1].TexelWorldSize, b[1].TexelWorldSize, 5);
    }

    [Fact]
    public void ShadowFor_UsesTheProjectSettings()
    {
        var entity = new Entity { Name = "Sun" };
        var light = new Light { Shadows = ShadowMode.Soft, ShadowDistance = 100, ShadowResolution = ShadowResolution.High };
        entity.Add(light);
        var settings = new GraphicsSettings { ShadowCascades = 2, CascadeSplit1 = 0.25f, CascadeBlend = 0.3f, ShadowFadeOut = 0.2f, SoftShadowFilter = ShadowFilter.High };

        var shadow = SceneRenderer.ShadowFor(light, CameraViewProjection(out _, out _), settings);
        Assert.Equal([25f, 100f], shadow.Cascades.Select(c => c.End));
        Assert.Equal(0.3f, shadow.Blend);
        Assert.Equal(80f, shadow.FadeStart, 3);
        Assert.Equal(6, shadow.Taps);
    }

    [Fact]
    public void FarLocalLights_GetSmallerShadowMaps()
    {
        var settings = new GraphicsSettings { LocalShadowLodDistance = 10 };
        Assert.Equal(1024, settings.LocalShadowResolution(1024, 5));
        Assert.Equal(512, settings.LocalShadowResolution(1024, 15));
        Assert.Equal(256, settings.LocalShadowResolution(1024, 25));
        Assert.Equal(64, settings.LocalShadowResolution(128, 100)); // never below 64
        Assert.Equal(1024, new GraphicsSettings { LocalShadowLodDistance = 0 }.LocalShadowResolution(1024, 500));
    }

    [Fact]
    public void GraphicsSettings_SaveAndLoad()
    {
        using var dir = new TempDir();
        new GraphicsSettings { ShadowCascades = 2, SoftShadowFilter = ShadowFilter.Low, LocalShadowLodDistance = 7 }.Save(dir.Path);
        var loaded = GraphicsSettings.Load(dir.Path);
        Assert.Equal(2, loaded.ShadowCascades);
        Assert.Equal(ShadowFilter.Low, loaded.SoftShadowFilter);
        Assert.Equal(7, loaded.LocalShadowLodDistance);
        Assert.Contains("\"softShadowFilter\": \"Low\"", File.ReadAllText(Path.Combine(dir.Path, GraphicsSettings.File)));
        Assert.Equal(4, GraphicsSettings.Load(Path.Combine(dir.Path, "missing")).ShadowCascades);
    }
}
