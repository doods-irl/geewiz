using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>What is hidden behind solid things: only ever what truly is.</summary>
public class OcclusionTests
{
    static readonly Vector3 Eye = new(0, 1.7f, 0);
    static readonly Matrix4x4 Projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 16 / 9f, .1f, 1000);
    static readonly OcclusionBuffer.Shape Cube = OcclusionBuffer.Shape.Of(Primitives.Get(PrimitiveShape.Cube))!;
    static readonly BoundingBox One = new(new(-.5f), new(.5f));

    static Matrix4x4 Box(Vector3 at, Vector3 size, float turn = 0) => Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(turn) * Matrix4x4.CreateTranslation(at);

    static OcclusionBuffer Look(Vector3 eye, Vector3 at, params Matrix4x4[] walls)
    {
        var buffer = new OcclusionBuffer();
        buffer.Begin(Matrix4x4.CreateLookAt(eye, at, Vector3.UnitY) * Projection);
        foreach (var wall in walls) buffer.Add(Cube, wall, eye);
        buffer.Finish();
        return buffer;
    }

    [Fact]
    public void AWall_HidesWhatIsBehindIt_AndNothingElse()
    {
        var wall = Box(new(0, 2, -10), new(12, 8, .5f));
        var seen = Look(Eye, Eye - Vector3.UnitZ, wall);
        Assert.True(seen.Hides(One, Box(new(0, 1, -20), Vector3.One)));
        Assert.False(seen.Hides(One, Box(new(0, 1, -5), Vector3.One)));       // before it
        Assert.False(seen.Hides(One, Box(new(12, 1, -20), new(4, 1, 1))));     // past its end, in part
        Assert.False(seen.Hides(One, Box(new(0, 1, -10), new(1, 1, 2))));      // through it
        Assert.False(seen.Hides(One, wall));                                    // itself
        Assert.False(seen.Hides(One, Box(new(0, 1, 0), new(3))));              // around the eye
        Assert.InRange(1 / seen.At(.5f, .5f), 9.7f, 9.9f);                      // its near face
        Assert.False(Look(Eye, Eye + Vector3.UnitZ, wall).Ready);               // behind the eye
    }

    [Fact]
    public void AGapBetweenWalls_IsSeenThrough_HoweverThin()
    {
        for (var width = .02f; width < 1; width *= 1.7f)
        {
            var (left, right) = (Box(new(-6 - width / 2, 2, -10), new(12, 8, .1f)), Box(new(6 + width / 2, 2, -10), new(12, 8, .1f)));
            Assert.False(Look(Eye, new(1.3f, 1.7f, -10), left, right).Hides(One, Box(new(0, 1.7f, -14), new(3, 1, 1))), $"{width} m");
        }
    }

    [Fact]
    public void AWallTheEyeStandsBeside_IsCutAtTheEye()
    {
        // Runs from behind the camera to far in front of it, a metre to the right.
        var seen = Look(Eye, Eye - Vector3.UnitZ, Box(new(1.2f, 2, 0), new(.4f, 8, 80)));
        Assert.True(seen.Hides(One, Box(new(6, 1, -12), Vector3.One)));
        Assert.False(seen.Hides(One, Box(new(-2, 1, -12), Vector3.One)));
        Assert.False(seen.Hides(One, Box(new(1.2f, 1, -60), Vector3.One)));      // past the far end
    }

    [Fact]
    public void WhateverIsHidden_NoRayFromTheEyeReaches()
    {
        var random = new Random(4);
        float Any(float from, float to) => from + random.NextSingle() * (to - from);
        var (hidden, wrong, why) = (0, 0, "");
        for (var round = 0; round < 60; round++)
        {
            var walls = Enumerable.Range(0, 12).Select(_ => Box(new(Any(-15, 15), Any(0, 5), Any(-25, -4)), new(Any(.3f, 9), Any(1, 9), Any(.2f, 3)), Any(0, 6))).ToArray();
            var look = new Vector3(Any(-4, 4), Any(0, 3), -10);
            var seen = Look(Eye, look, walls);
            for (var i = 0; i < 40; i++)
            {
                var thing = Box(new(Any(-20, 20), Any(0, 6), Any(-45, -8)), new(Any(.2f, 3)), Any(0, 6));
                if (!seen.Hides(One, thing)) continue;
                hidden++;
                for (var p = 0; p < 60; p++)
                {
                    var target = Vector3.Transform(new Vector3(Any(-.5f, .5f), Any(-.5f, .5f), Any(-.5f, .5f)), thing);
                    var clip = Vector4.Transform(new Vector4(target, 1), Matrix4x4.CreateLookAt(Eye, look, Vector3.UnitY) * Projection);
                    if (MathF.Abs(clip.X) > clip.W || MathF.Abs(clip.Y) > clip.W) continue;      // off the picture
                    var blocked = walls.Any(w =>
                    {
                        Matrix4x4.Invert(w, out var back);
                        var (from, to) = (Vector3.Transform(Eye, back), Vector3.Transform(target, back));
                        return One.Intersects(new Ray(from, to - from), out var t) && t < 1;
                    });
                    if (!blocked) { wrong++; why += $"round {round}: pixel {(clip.X / clip.W * .5f + .5f) * OcclusionBuffer.Width}, {(clip.Y / clip.W * .5f + .5f) * OcclusionBuffer.Height}, {clip.W} m; covered at {1 / seen.At(clip.X / clip.W * .5f + .5f, clip.Y / clip.W * .5f + .5f)}\n"; break; }
                }
            }
        }
        Assert.True(hidden > 200, $"{hidden} hidden");
        Assert.True(wrong == 0, why);
    }

    [Fact]
    public void AHill_HidesTheValleyBehindIt_AndItsSheetIsNeverAboveTheGround()
    {
        const int n = 257;
        float Height(float x, float z) => 60 * MathF.Exp(-(z + 100) * (z + 100) / 1800) + 3 * MathF.Sin(x * .2f) * MathF.Cos(z * .17f);
        var ground = new OcclusionBuffer.LowGround(i => Height((i % n / 256f - .5f) * 600, (i / n / 256f - .5f) * 600), n, new(600, 600), 64);
        var eye = new Vector3(0, 12, 50);
        var buffer = new OcclusionBuffer();
        buffer.Begin(Matrix4x4.CreateLookAt(eye, new(0, 10, -100), Vector3.UnitY) * Projection);
        buffer.Add(ground, Matrix4x4.Identity, eye);
        buffer.Finish();
        Assert.True(buffer.Hides(new Vector3(-10, 0, -220), new Vector3(10, 20, -200)));
        Assert.False(buffer.Hides(new Vector3(-10, 60, -110), new Vector3(10, 75, -90)));     // on the top
        Assert.False(buffer.Hides(new Vector3(-5, 5, -20), new Vector3(5, 15, 0)));            // on this side
        // From underneath, ground hides nothing.
        buffer.Begin(Matrix4x4.CreateLookAt(new(0, -300, 0), new(0, 0, -60), Vector3.UnitY) * Projection);
        buffer.Add(ground, Matrix4x4.Identity, new(0, -300, 0));
        buffer.Finish();
        Assert.False(buffer.Ready);
    }

    [Fact]
    public void ShapesThatBendOrAreTooFine_HideNothing()
    {
        Assert.Equal(12, Cube.TriangleCount);
        Assert.NotNull(OcclusionBuffer.Shape.Of(Primitives.Get(PrimitiveShape.Sphere)));
        // A ball hides about its own size, and no more.
        var ball = Primitives.Get(PrimitiveShape.Sphere);
        var buffer = new OcclusionBuffer();
        buffer.Begin(Matrix4x4.CreateLookAt(Eye, Eye - Vector3.UnitZ, Vector3.UnitY) * Projection);
        buffer.Add(OcclusionBuffer.Shape.Of(ball)!, Box(new(0, 1.7f, -10), new(6)), Eye);
        buffer.Finish();
        Assert.True(buffer.Hides(One, Box(new(0, 1.7f, -20), new(2))));
        Assert.False(buffer.Hides(One, Box(new(0, 1.7f, -20), new(9))));
        // Flat views have no nearness to go by.
        buffer.Begin(Matrix4x4.CreateOrthographic(10, 10, .1f, 100));
        buffer.Add(Cube, Box(new(0, 0, -5), new(20)), Eye);
        buffer.Finish();
        Assert.False(buffer.Ready);
    }

    [Fact]
    public void Copies_AreLeftOutByTheCell()
    {
        var field = new InstanceField();
        var mesh = Primitives.Get(PrimitiveShape.Cube);
        field.Build([.. Enumerable.Range(0, 400).Select(i => Matrix4x4.CreateTranslation(i % 20 * 1.5f - 15, 1, -20 - i / 20 * 5))], mesh);
        field.SetMesh(mesh, []);
        var view = Matrix4x4.CreateLookAt(Eye, Eye - Vector3.UnitZ, Vector3.UnitY) * Projection;
        field.Visible(new Frustum(view), Eye, 0);
        var all = field.DrawnLast;
        field.Occlusion = Look(Eye, Eye - Vector3.UnitZ, Box(new(0, 2, -8), new(40, 20, .5f)));
        field.Visible(new Frustum(view), Eye, 0);
        Assert.True(all > 300);
        Assert.Equal(0, field.DrawnLast);
        field.Occlusion = null;
        field.Visible(new Frustum(view), Eye, 0);
        Assert.Equal(all, field.DrawnLast);
    }
}
