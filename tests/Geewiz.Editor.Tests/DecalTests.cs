using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

public class DecalTests
{
    static (Scene Scene, Decal Decal) One(Action<Decal>? setup = null, Vector3 at = default)
    {
        var scene = new Scene();
        var decal = new Decal();
        setup?.Invoke(decal);
        scene.Create("Mark").Add(decal);
        decal.Entity!.Transform.Position = at;
        return (scene, decal);
    }

    static Vector3 ToBox(DecalInstance d, Vector3 world) => Vector3.Transform(world, d.ToBox);

    [Fact]
    public void AScenesDecals_AreFoundWhereTheyLie_AndNowhereElse()
    {
        var (scene, _) = One(d => d.Size = new(2, 1, 4), new(300, 5, -40));
        var camera = new Vector3(295, 8, -30);
        var origin = RenderView.OriginFor(camera);
        var data = LightClusters.Build([], origin, camera, decals: DecalView.From(scene, camera));
        Assert.Equal([0], DecalClusters.At(data, new Vector3(300.9f, 5.4f, -41.9f) - origin));
        Assert.Empty(DecalClusters.At(data, new Vector3(310, 5, -40) - origin));
        Assert.Empty(DecalClusters.At(LightClusters.Build([], origin, camera), new Vector3(300, 5, -40) - origin));
    }

    [Fact]
    public void ManyDecals_AreAllListedInDrawingOrder_BigAndSmallTogether()
    {
        var scene = new Scene();
        for (var i = 0; i < 40; i++)
        {
            var e = scene.Create($"Mark {i}");
            e.Add(new Decal { Size = i % 10 == 0 ? new(200, 50, 200) : new(1.5f, 1, 1.5f), Order = i % 3 });
            e.Transform.Position = new(i % 5 * 0.1f, 0, 0);
        }
        var view = DecalView.From(scene, Vector3.Zero)!;
        Assert.Equal(40, view.Decals.Length);
        var data = LightClusters.Build([], Vector3.Zero, Vector3.Zero, decals: view);
        var point = new Vector3(0.2f, 0.1f, 0.1f);
        var listed = DecalClusters.At(data, point);
        for (var i = 0; i < 40; i++)
        {
            var b = Vector3.Abs(ToBox(view.Decals[i], point));
            if (b.X < 0.5f && b.Y < 0.5f && b.Z < 0.5f) Assert.Contains(i, listed);
        }
        Assert.Equal(40, listed.Count);
    }

    [Fact]
    public void ABufferUsedAgain_ForgetsTheDecalsItHad()
    {
        var (scene, _) = One();
        var buffer = new uint[LightClusters.Entries * 4];
        LightClusters.Build([], Vector3.Zero, Vector3.Zero, into: buffer, decals: DecalView.From(scene, Vector3.Zero));
        Assert.Single(DecalClusters.At(buffer, Vector3.Zero));
        LightClusters.Build([], Vector3.Zero, Vector3.Zero, into: buffer);
        Assert.Empty(DecalClusters.At(buffer, Vector3.Zero));
        LightClusters.Build([], Vector3.Zero, new Vector3(500, 0, 0), into: buffer, decals: DecalView.From(scene, Vector3.Zero));
        Assert.Empty(DecalClusters.At(buffer, new Vector3(500, 0, 0)));
    }

    [Fact]
    public void ItsBox_FollowsTheObject_AndThePicturesTopIsForward()
    {
        var (scene, decal) = One(d => d.Size = new(2, 1, 4), new(1, 2, 3));
        decal.Entity!.Transform.Rotation = new(0, 90, 0);
        var d = DecalView.From(scene, Vector3.Zero)!.Decals[0];
        var ahead = decal.Entity.Transform.WorldPosition() + decal.Entity.Transform.Forward() * 2;   // half its length
        Assert.True(Vector3.Distance(ToBox(d, ahead), new Vector3(0, 0, -0.5f)) < 1e-4f);
    }

    [Fact]
    public void FarOff_ItFades_ThenGoes()
    {
        var (scene, decal) = One(d => d.DrawDistance = 50);
        Assert.Equal(1, DecalView.From(scene, new(20, 0, 0))!.Decals[0].Cover.X, 3);
        Assert.InRange(DecalView.From(scene, new(45.5f, 0, 0))!.Decals[0].Cover.X, 0.3f, 0.7f);
        Assert.Null(DecalView.From(scene, new(60, 0, 0)));
        decal.DrawDistance = 0;
        Assert.NotNull(DecalView.From(scene, new(6000, 0, 0)));
    }

    [Fact]
    public void TheSheet_KeepsEveryPicture_AsItGrows_AndPremultiplies()
    {
        var sheet = new DecalSheet();
        var pictures = Enumerable.Range(0, 9).Select(i => new Texture($"p{i}", 2, 2, [.. Enumerable.Repeat(new byte[] { (byte)(i * 20), 200, 0, 128 }, 4).SelectMany(p => p)])).ToList();
        sheet.Begin();
        foreach (var p in pictures) Assert.NotNull(sheet.Place(p, false));
        Assert.Equal(DecalSheet.Cell * 4, sheet.Picture.Width);
        for (var i = 0; i < pictures.Count; i++)
        {
            var at = sheet.Place(pictures[i], false)!.Value;
            var (x, y) = ((int)((at.X + at.Z / 2) * sheet.Picture.Width), (int)((at.Y + at.W / 2) * sheet.Picture.Height));
            var o = (y * sheet.Picture.Width + x) * 4;
            Assert.InRange(sheet.Picture.Pixels[o], i * 10 - 1, i * 10 + 1);
            Assert.InRange(sheet.Picture.Pixels[o + 1], 99, 101);
            Assert.Equal(128, sheet.Picture.Pixels[o + 3]);
        }
    }

    [Fact]
    public void AFullSheet_DropsTheLongestUnused()
    {
        var sheet = new DecalSheet();
        Texture Picture() => new("p", 1, 1, [9, 9, 9, 255]);
        sheet.Begin();
        var first = Picture();
        sheet.Place(first, false);
        for (var i = 1; i < 64; i++) Assert.NotNull(sheet.Place(Picture(), false));
        Assert.Null(sheet.Place(Picture(), false));   // all in use by this very view
        sheet.Begin();
        Assert.NotNull(sheet.Place(first, false));
        Assert.NotNull(sheet.Place(Picture(), false));
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0.6f, 0.8f, 0)]
    public void Facing_PointsUpAlongTheSurface(float x, float y, float z)
    {
        var up = new Vector3(x, y, z);
        var turn = Decal.Facing(up, new Vector3(0, 0, -1));
        Assert.True(Vector3.Distance(Vector3.Transform(Vector3.UnitY, turn), up) < 1e-4f);
        Assert.True(Vector3.Distance(Vector3.Transform(-Vector3.UnitZ, turn), -Vector3.UnitZ) < 1e-4f);
    }

    [Fact]
    public void SnapFinds_TheSlopeOfWhatIsDrawn()
    {
        var scene = new Scene();
        var ramp = scene.Create("Ramp");
        ramp.Add(new MeshRenderer { Shape = PrimitiveShape.Cube });
        ramp.Transform.Scale = new(10, 1, 10);
        ramp.Transform.Rotation = new(0, 0, 30);
        var found = EffectInspectors.SurfaceFrom(scene, new(0, 5, 0), -Vector3.UnitY)!.Value;
        Assert.True(Vector3.Distance(found.Normal, ramp.Transform.Up()) < 0.01f);
    }

    [Fact]
    public void AllItSays_IsSaved()
    {
        var (scene, _) = One(d => { d.Picture = DecalPicture.Splat; d.Glow = 2; d.ShineAmount = 0.5f; d.Lifetime = 9; d.Frame = 3; d.Age = 4; });
        var copy = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Decal>()!;
        Assert.Equal((DecalPicture.Splat, 2f, 0.5f, 9f, 3, 0f), (copy.Picture, copy.Glow, copy.ShineAmount, copy.Lifetime, copy.Frame, copy.Age));
    }

    [Fact]
    public void OnlySolidShaders_ShowThem()
    {
        Assert.Contains("uDecalSheet", Shaders.FragmentSource(Shaders.Find("PBR")!));
        Assert.DoesNotContain("uDecalSheet", Shaders.FragmentSource(Shaders.Find("Water")!));
    }
}

public class RibbonTests
{
    static LineRenderer Line(Action<LineRenderer> setup)
    {
        var line = new LineRenderer { Width = 0.2f };
        setup(line);
        new Scene().Create("Line").Add(line);
        return line;
    }

    static readonly Vector3 Eye = new(0, 0, 10);

    [Fact]
    public void PiecesMeetExactly_AndFaceTheCamera()
    {
        var line = Line(l => l.Points = [new(-2, 0, 0), new(0, 1, 0), new(2, 0, 0), new(4, 2, 0)]);
        var pieces = line.Gather(Eye, Vector3.One)!.Pieces;
        Assert.Equal(3, pieces.Length);
        for (var i = 1; i < pieces.Length; i++) Assert.Equal((pieces[i - 1].To, pieces[i - 1].ToSide, pieces[i - 1].ToAlong), (pieces[i].From, pieces[i].FromSide, pieces[i].FromAlong));
        Assert.Equal(0.1f, pieces[0].FromSide.Length(), 4);
        Assert.True(MathF.Abs(Vector3.Dot(Vector3.Normalize(pieces[0].FromSide), Vector3.Normalize(Eye - pieces[0].From))) < 1e-4f);
        Assert.Equal((0f, 1f), (pieces[0].FromAlong, pieces[^1].ToAlong));
    }

    [Fact]
    public void ALoop_ClosesWithoutASeam()
    {
        var pieces = Line(l => { l.Points = [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)]; l.Loop = true; }).Gather(Eye, Vector3.One)!.Pieces;
        Assert.Equal(4, pieces.Length);
        Assert.True(Vector3.Distance(pieces[^1].To, pieces[0].From) < 1e-5f);
        Assert.True(Vector3.Distance(pieces[^1].ToSide, pieces[0].FromSide) < 1e-4f);
    }

    [Fact]
    public void OddPoints_AreNoTrouble()
    {
        Assert.Null(Line(l => l.Points = []).Gather(Eye, Vector3.One));
        Assert.Null(Line(l => l.Points = [Vector3.One, Vector3.One]).Gather(Eye, Vector3.One));
        var back = Line(l => l.Points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitX, Vector3.Zero, new(float.NaN), new(0, 0, 9)]).Gather(Eye, Vector3.One)!;
        Assert.All(back.Pieces, p => Assert.True(float.IsFinite(p.FromSide.Length() + p.ToSide.Length()) && p.ToSide.Length() < 0.25f));
    }

    [Fact]
    public void AColour_SurvivesBeingPacked_AndIsAlwaysANumber()
    {
        foreach (var c in new[] { Vector4.One, Vector4.Zero, new(0.2f, 0.5f, 0.9f, 0.4f), new(5, -1, float.NaN, 9) })
        {
            var packed = RibbonPiece.Pack(c);
            Assert.True(float.IsFinite(packed));
            var back = RibbonPiece.Unpack(packed);
            if (c.X <= 1 && c.W <= 1) Assert.True(Vector4.Distance(c, back) < 0.01f);
        }
    }

    [Fact]
    public void ALine_RunsToAnotherObject_AndSags_AndIsSaved()
    {
        var scene = new Scene();
        var (a, b) = (scene.Create("A"), scene.Create("B"));
        b.Transform.Position = new(4, 0, 0);
        a.Add(new LineRenderer { End = b, Sag = 1 });
        var line = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single(e => e.Name == "A").Get<LineRenderer>()!;
        var pieces = line.Gather(Eye, Vector3.One)!.Pieces;
        Assert.Equal(new(4, 0, 0), pieces[^1].To);
        Assert.Equal(-1, pieces.Min(p => p.To.Y), 3);
    }

    [Fact]
    public void ATrail_FollowsFadesAndEnds()
    {
        var entity = new Scene().Create("Tip");
        var trail = new TrailRenderer { Time = 0.5f, MinDistance = 0.1f };
        entity.Add(trail);
        for (var i = 0; i < 30; i++) { entity.Transform.Position = new(i * 0.1f, 0, 0); trail.Step(0.02f); }
        var pieces = Assert.Single(trail.GatherAll(Eye, Vector3.One)).Pieces;
        Assert.True(Vector3.Distance(pieces[0].From, entity.Transform.Position) < 1e-4f);
        Assert.InRange(Vector3.Distance(pieces[0].From, pieces[^1].To), 2.3f, 2.6f);   // half a second at 5 m/s
        Assert.Equal(1, RibbonPiece.Unpack(pieces[0].FromColor).W, 2);
        Assert.Equal(0, RibbonPiece.Unpack(pieces[^1].ToColor).W, 2);

        trail.Emitting = false;
        trail.Step(0.02f);
        Assert.NotEmpty(trail.GatherAll(Eye, Vector3.One));
        entity.Transform.Position = new(50, 0, 0);
        trail.Emitting = true;
        trail.Step(0.02f);
        entity.Transform.Position = new(51, 0, 0);
        trail.Step(0.02f);
        Assert.Equal(2, trail.GatherAll(Eye, Vector3.One).Count());   // no line across the jump
        trail.Emitting = false;
        for (var i = 0; i < 40; i++) trail.Step(0.02f);
        Assert.Equal(0, trail.PointCount);
    }

    [Fact]
    public void ATrailStandingStill_ShrinksAway_AndGrowsAgain()
    {
        var entity = new Scene().Create("Tip");
        var trail = new TrailRenderer { Time = 0.3f };
        entity.Add(trail);
        for (var i = 0; i < 10; i++) { entity.Transform.Position += Vector3.UnitX * 0.2f; trail.Step(0.02f); }
        for (var i = 0; i < 60; i++) trail.Step(0.02f);
        Assert.Empty(trail.GatherAll(Eye, Vector3.One));
        for (var i = 0; i < 5; i++) { entity.Transform.Position += Vector3.UnitX * 0.2f; trail.Step(0.02f); }
        Assert.Single(trail.GatherAll(Eye, Vector3.One));
    }
}
