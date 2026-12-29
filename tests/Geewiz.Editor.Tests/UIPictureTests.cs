using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Pictures, maps, compasses and markers in the game's UI.</summary>
public sealed class UIPictureTests
{
    sealed class ShapePainter : IUIPainter
    {
        public readonly List<(UISource Source, List<UIVertex> Triangles)> Shapes = [];
        public readonly List<(Vector2 At, string Text)> Texts = [];
        public void Rect(Vector2 min, Vector2 max, Vector4 color, float cornerRadius) { }
        public void RectOutline(Vector2 min, Vector2 max, Vector4 color, float cornerRadius, float thickness) { }
        public void Text(Vector2 position, string text, float size, Vector4 color) => Texts.Add((position, text));
        public Vector2 Measure(string text, float size) => new(text.Length * size * .5f, size);
        public void Shape(in UISource source, List<UIVertex> triangles) => Shapes.Add((source, triangles));
    }

    // What a shape covers, a soft edge counting by how much of it shows.
    static float Covered(IReadOnlyList<UIVertex> t)
    {
        var sum = 0f;
        for (var i = 0; i < t.Count; i += 3)
        {
            var (a, b) = (t[i + 1].Position - t[i].Position, t[i + 2].Position - t[i].Position);
            sum += MathF.Abs(a.X * b.Y - a.Y * b.X) / 2 * (t[i].Color.W + t[i + 1].Color.W + t[i + 2].Color.W) / 3;
        }
        return sum;
    }

    static (Vector2 Min, Vector2 Max) Bounds(IEnumerable<UIVertex> t) => (t.Aggregate(new Vector2(1e9f), (m, v) => Vector2.Min(m, v.Position)), t.Aggregate(new Vector2(-1e9f), (m, v) => Vector2.Max(m, v.Position)));

    static readonly Vector2 From = new(100, 50), To = new(300, 150);

    [Theory]
    [InlineData(UIImageFill.LeftToRight)]
    [InlineData(UIImageFill.RightToLeft)]
    [InlineData(UIImageFill.BottomToTop)]
    [InlineData(UIImageFill.TopToBottom)]
    public void ABar_FillsByItsShare_FromItsSide(UIImageFill fill)
    {
        foreach (var amount in new[] { 0, .25f, .6f, 1 })
            Assert.Equal(20000 * amount, Covered(new UIImage { Fill = fill, Amount = amount }.Build(From, To, 1, null, UIImageFit.Stretch).Triangles), 10f);
        var (min, max) = Bounds(new UIImage { Fill = fill, Amount = .25f }.Build(From, To, 1, null, UIImageFit.Stretch).Triangles);
        Assert.Equal(fill switch { UIImageFill.LeftToRight => (From, new Vector2(150, 150)), UIImageFill.RightToLeft => (new Vector2(250, 50), To), UIImageFill.BottomToTop => (new Vector2(100, 125), To), _ => (From, new Vector2(300, 75)) }, (min, max));
    }

    [Fact]
    public void AClock_FillsRound_InTheRightDirection()
    {
        var (min, max) = (Vector2.Zero, new Vector2(100));
        foreach (var amount in new[] { .1f, .25f, .5f, .75f, .9f })
        {
            var image = new UIImage { Fill = UIImageFill.Clockwise, Amount = amount, CornerRadius = 50 };
            Assert.Equal(MathF.PI * 2500 * amount, Covered(image.Build(min, max, 1, null, UIImageFit.Stretch).Triangles), 40f);
        }
        // A quarter: the top right going clockwise, the top left the other way.
        Assert.True(Bounds(new UIImage { Fill = UIImageFill.Clockwise, Amount = .25f }.Build(min, max, 1, null, UIImageFit.Stretch).Triangles).Min.X >= 49.9f);
        var back = Bounds(new UIImage { Fill = UIImageFill.Anticlockwise, Amount = .25f }.Build(min, max, 1, null, UIImageFit.Stretch).Triangles);
        Assert.True(back.Max.X <= 50.1f && back.Max.Y <= 50.1f);
    }

    [Fact]
    public void AnImage_FitsCoversAndSlices()
    {
        // 100 × 100 pixels in a space of 200 × 100.
        var image = new UIImage { Border = new(10, 10, 10, 10) };
        var pixels = new Vector2(100);
        Assert.Equal((new Vector2(150, 50), new Vector2(250, 150)), Bounds(image.Build(From, To, 1, pixels, UIImageFit.Fit).Triangles));
        var cover = image.Build(From, To, 1, pixels, UIImageFit.Cover).Triangles;
        Assert.Equal((From, To), Bounds(cover));
        Assert.Equal((.25f, .75f), (cover.Min(v => v.Uv.Y), cover.Max(v => v.Uv.Y)));                 // the top and bottom quarters are cut off
        var slices = image.Build(From, To, 2, pixels, UIImageFit.Slices).Triangles;                   // twice as large on this screen
        Assert.Equal(9 * 6, slices.Count);
        Assert.Contains(slices, v => v.Position == new Vector2(120, 70) && Vector2.Distance(v.Uv, new(.1f)) < 1e-5f);
        Assert.Contains(slices, v => v.Position == new Vector2(280, 130) && Vector2.Distance(v.Uv, new(.9f)) < 1e-5f);
        Assert.Equal(20000, Covered(image.Build(From, To, 1, new(7), UIImageFit.Tile).Triangles), 5f);
        // The second row's first picture of a 4 × 2 sheet.
        var frame = new UIImage { Columns = 4, Rows = 2, Frame = 4 }.Build(From, To, 1, new(400, 200), UIImageFit.Stretch).Triangles;
        Assert.True(frame.All(v => v.Uv is { X: > 0 and < .25f, Y: > .5f and < 1 }));
    }

    static (Scene Scene, Entity Eye, Entity Screen) Scene()
    {
        var scene = new Scene();
        var eye = scene.Create("Eye");
        eye.Add(new Camera());
        var canvas = scene.Create("Canvas");
        canvas.Add(new Canvas());
        return (scene, eye, canvas);
    }

    static T On<T>(Scene scene, Entity canvas, T element) where T : UIElement
    {
        var entity = new Entity { Name = typeof(T).Name };
        entity.Add(element);
        scene.Attach(entity, canvas);
        return element;
    }

    [Fact]
    public void AMap_PutsTheWorldWhereItIs_NorthUpOrTurned()
    {
        var (scene, eye, canvas) = Scene();
        var map = On(scene, canvas, new UIMap { Size = new(200, 200), Anchor = UIAnchor.TopLeft, Range = 50, TurnsWithView = false });
        eye.Transform.Position = new(10, 30, 20);
        eye.Transform.Rotation = new(0, -90, 0); // looking east
        UISystem.Layout(scene, new(1920, 1080));
        void Near(Vector2 expected, Vector3 world) => Assert.True(Vector2.Distance(expected, map.WorldToMap(world)!.Value) < .01f, $"{map.WorldToMap(world)}");
        Near(new(100, 100), new(10, 0, 20));
        Near(new(120, 100), new(20, 0, 20));    // east is right
        Near(new(100, 80), new(10, 0, 10));     // north is up
        map.TurnsWithView = true;
        Near(new(100, 80), new(20, 0, 20));     // what is ahead is up
        Near(new(80, 100), new(10, 0, 10));     // and north is to the left
        Assert.True(Vector2.Distance(new(20, 20), map.MapToWorld(new(100, 80))!.Value) < .01f);
    }

    [Fact]
    public void AMapsPicture_IsTakenAgain_OnlyWhenThePlayerLeavesIt()
    {
        var (scene, eye, canvas) = Scene();
        var map = On(scene, canvas, new UIMap { Size = new(200, 200), Range = 50 });
        UISystem.Layout(scene, new(1920, 1080));
        var taken = 0;
        void Go(float x, double now) { eye.Transform.Position = new(x, 0, 0); if (map.PictureDue(now) is { } area) { map.PictureTaken(area, now); taken++; Assert.True(area.Half > 50 * MathF.Sqrt(2)); } }
        for (var s = 0; s < 30; s++) Go(0, s);
        Assert.InRange(taken, 1, 5);            // a few to begin with, while things load
        var settled = taken;
        for (var x = 0; x < 45; x++) Go(x, 100 + x);
        Assert.Equal(settled, taken);
        for (var x = 45; x < 400; x++) Go(x, 200 + x);
        Assert.InRange(taken - settled, 3, 9);  // one each fifty metres or so
    }

    [Fact]
    public void Markers_ShowWhereTheyStand_AndPointTheWayWhenOutOfSight()
    {
        var (scene, eye, canvas) = Scene();
        On(scene, canvas, new UIMarkers { EdgeGap = 50 });
        var goal = scene.Create("Goal");
        goal.Add(new Marker { Label = "Gate", Height = 0 });
        Vector2 At(Vector3 position, out bool named)
        {
            goal.Transform.Position = position;
            var painter = new ShapePainter();
            UISystem.Draw(scene, new(1920, 1080), painter);
            named = painter.Texts.Any(t => t.Text == "Gate");
            Assert.Contains(painter.Texts, t => t.Text == $"{position.Length():0} m");
            var (min, max) = Bounds(painter.Shapes[0].Triangles);
            return (min + max) / 2;
        }
        Assert.True(Vector2.Distance(new(960, 540), At(new(0, 0, -30), out var shown)) < .5f && shown);
        Assert.True(At(new(5, 0, -30), out _).X > 1000);
        Assert.True(MathF.Abs(1870 - At(new(100, 0, -30), out shown).X) < .5f && !shown);  // to the right
        Assert.True(MathF.Abs(50 - At(new(-30, 0, 30), out _).X) < .5f);                   // behind, to the left
        goal.Get<Marker>()!.Range = 20;
        var none = new ShapePainter();
        UISystem.Draw(scene, new(1920, 1080), none);
        Assert.Empty(none.Shapes);
    }

    [Fact]
    public void MarkersWaitingAtTheEdge_KeepOffEachOther()
    {
        List<Vector2> taken = [];
        for (var i = 0; i < 12; i++)
            if (UIMarkers.Room(taken, new(60, 500 + i), Vector2.Zero, new(1920, 1080), 60, 50) is { } at) taken.Add(at);
        Assert.InRange(taken.Count, 4, 6);          // those with nowhere near to go are left out
        Assert.All(taken, a => Assert.Equal(60, a.X));
        Assert.All(taken, a => Assert.All(taken.Where(b => b != a), b => Assert.True(MathF.Abs(a.Y - b.Y) >= 49)));
        Assert.Equal(new(500), UIMarkers.Room([], new(500), Vector2.Zero, new(1920, 1080), 60, 50));
    }

    [Fact]
    public void ACompass_HasWhatIsAheadInTheMiddle()
    {
        var (scene, eye, canvas) = Scene();
        On(scene, canvas, new UICompass { Size = new(900, 60), Anchor = UIAnchor.Top, Offset = default, Shows = 200, ShowDegrees = true });
        eye.Transform.Rotation = new(0, -90, 0); // east
        var painter = new ShapePainter();
        UISystem.Draw(scene, new(1920, 1080), painter);
        float X(string text) => painter.Texts.First(t => t.Text == text).At.X + text.Length * 26 * .5f / 2;
        Assert.Equal(960, X("E"), 1f);
        Assert.Equal(555, X("N"), 1f);
        Assert.Equal(1365, X("S"), 1f);
        Assert.Contains(painter.Texts, t => t.Text == "90°");
    }

    [Fact]
    public void ACameraForPictures_IsNeverTheGamesView_AndThePictureFindsIt()
    {
        var (scene, eye, canvas) = Scene();
        var security = scene.Create("Security");
        var camera = (Camera)security.Add(new Camera { Priority = 50, OnlyInPictures = true });
        Assert.Same(eye.Get<Camera>(), Camera.MainIn(scene));
        var image = On(scene, canvas, new UIImage { Size = new(320, 180), View = security });
        var copy = SceneFile.Copy(scene);
        var painter = new ShapePainter();
        UISystem.Draw(copy, new(1920, 1080), painter);
        var (source, _) = Assert.Single(painter.Shapes);
        Assert.Equal((security.Id, new Vector2(320, 180)), (source.Camera!.Entity!.Id, source.Size));
        Assert.NotSame(camera, source.Camera);
    }
}
