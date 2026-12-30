using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

/// <summary>The zoomable map of a star system, and the panels it sits in.</summary>
public class UniverseMapTests
{
    readonly UniverseModel _solar = SolarSystem.Create();
    readonly UniverseMap _map;
    double _now = 100;

    public UniverseMapTests() => _map = new UniverseMap { Clock = () => _now };

    static readonly IGraphics Graphics = new EditorContext().Graphics;

    string? Frame(CanvasInput input = default, FakeGui? gui = null, UniverseModel? universe = null)
    {
        _now += .05;
        gui ??= new FakeGui();
        gui.Interaction = input;
        universe ??= _solar;
        return _map.Draw(gui, Graphics, universe, new UniverseSnapshot(universe, Astro.J2000), null, new Starfield(), 0);
    }

    UniverseMap.Placed Place(string id) => UniverseMap.Arrange(_solar, new UniverseSnapshot(_solar, Astro.J2000)).Single(p => p.Body.Id == id);
    Vector2 At(string id) => _map.ToScreen(Place(id).At);
    string? Click(Vector2 at) { Frame(new CanvasInput { Hovered = true, MousePosition = at, LeftPressed = true, LeftDown = true }); return Frame(new CanvasInput { Hovered = true, MousePosition = at, LeftReleased = true }); }
    void Settle(int frames = 60) { for (var i = 0; i < frames; i++) Frame(); }

    [Fact]
    public void TheWholeSystem_FitsAtFirst_WithNoTwoPlanetsTouching()
    {
        Settle(2);
        var placed = UniverseMap.Arrange(_solar, new UniverseSnapshot(_solar, Astro.J2000));
        var planets = placed.Where(p => p.Depth <= 1).ToList();
        Assert.Equal(10, planets.Count);
        foreach (var p in planets)
        {
            var at = _map.ToScreen(p.At);
            Assert.InRange(at.X, 0, 1000);
            Assert.InRange(at.Y, 0, 600);
            Assert.All(planets.Where(o => o != p), o => Assert.True(Vector2.Distance(o.At, p.At) > o.Radius + p.Radius, $"{o.Body.Name} touches {p.Body.Name}"));
        }
        // In order outwards, moons close round their own planet.
        Assert.Equal(["mercury", "venus", "earth", "mars", "jupiter", "saturn", "uranus", "neptune", "pluto"], planets.Skip(1).OrderBy(p => p.Orbit).Select(p => p.Body.Id));
        Assert.True(Vector2.Distance(Place("moon").At, Place("earth").At) < Place("earth").Radius * 3);
    }

    [Fact]
    public void TheWheel_ZoomsToThePointer()
    {
        Settle(2);
        var pointer = new Vector2(700, 200);
        Vector2 Under() => _map.Centre + (pointer - new Vector2(500, 300)) / _map.Scale;
        var (before, scale) = (Under(), _map.Scale);
        Frame(new CanvasInput { Hovered = true, MousePosition = pointer, Scroll = 3 });
        for (var i = 0; i < 40; i++) Frame(new CanvasInput { Hovered = true, MousePosition = pointer });
        Assert.InRange(_map.Scale / scale, 1.7, 1.9);
        Assert.True(Vector2.Distance(before, Under()) * _map.Scale < 1, "what was under the pointer still is");
        for (var i = 0; i < 200; i++) Frame(new CanvasInput { Hovered = true, MousePosition = pointer, Scroll = -5 });
        Assert.True(_map.Scale >= scale * .49f, "it stops a little way outside the system");
    }

    [Fact]
    public void ClickingAPlanet_GlidesToIt_AndItsFactsFlyOut()
    {
        Settle(2);
        Assert.Equal("saturn", Click(At("saturn")));
        Assert.Equal("saturn", _map.Focused);
        var early = new FakeGui();
        Frame(default, early);
        Assert.DoesNotContain("Gravity", early.OverlayTexts);               // still on its way
        Settle();
        Assert.True(Vector2.Distance(At("saturn"), new Vector2(500, 300)) < 1);
        var gui = new FakeGui();
        Frame(default, gui);
        foreach (var text in new[] { "Saturn", "Gas giant", "Radius", "60,268 km", "Gravity", "Year", "Moons", "Rings" }) Assert.Contains(text, gui.OverlayTexts);
        Assert.Contains("Titan", gui.OverlayTexts);                           // its moons are out too

        // A click on nothing puts the facts away; Escape goes back to everything.
        Click(new Vector2(990, 590));
        Assert.Null(_map.Focused);
        Frame(new CanvasInput { Hovered = true, Keys = CanvasKeys.Cancel });
        Settle();
        gui = new FakeGui();
        Frame(default, gui);
        Assert.DoesNotContain("Titan", gui.OverlayTexts);
    }

    [Fact]
    public void EveryPlanetsOrbit_IsDrawn_AndAClickOnOne_PicksItOut()
    {
        Settle(2);
        Frame();
        // A place on Neptune's orbit, a tenth of a lap from Neptune, away from everything else.
        var neptune = Place("neptune");
        var on = OnOrbit(neptune, .1);
        Assert.Null(Click(on));
        Assert.Equal("neptune", _map.OrbitClicked);
        Assert.Equal("neptune", _map.ChosenOrbit);
        Assert.Null(_map.Focused);
        Settle();
        var gui = new FakeGui();
        Frame(default, gui);
        Assert.Contains("Neptune's orbit", gui.OverlayTexts);
        // An oval one says how near and far it comes; all of it is in view.
        _map.LookAtOrbit("pluto");
        Settle();
        gui = new FakeGui();
        Frame(default, gui);
        Assert.Contains("Closest", gui.OverlayTexts);
        for (var laps = 0d; laps < 1; laps += .05)
        {
            var at = OnOrbit(Place("pluto"), laps);
            Assert.True(at.X is > 0 and < 1000 && at.Y is > 0 and < 600, $"{at}");
        }
        // Looking at a world again puts the orbit away.
        _map.Look("mars");
        Assert.Null(_map.ChosenOrbit);
    }

    [Fact]
    public void ABody_CanBeDraggedAlongThePickedOrbit()
    {
        _map.Movable = true;
        Settle(2);
        _map.LookAtOrbit("jupiter");
        Settle();
        var (from, to) = (At("jupiter"), OnOrbit(Place("jupiter"), .04));
        var centre = _map.Centre;
        Frame(new CanvasInput { Hovered = true, MousePosition = from, LeftPressed = true, LeftDown = true });
        Frame(new CanvasInput { Hovered = true, MousePosition = to, MouseDelta = to - from, LeftDown = true });
        Assert.InRange(_map.Moved, .035, .045);
        Assert.Equal(centre, _map.Centre);                                    // the body moves, not the map
        Assert.Null(Frame(new CanvasInput { Hovered = true, MousePosition = to, LeftReleased = true }));
        Assert.True(_map.Dropped);
        Assert.Equal("jupiter", _map.ChosenOrbit);
        Frame();
        Assert.False(_map.Dropped);
    }

    Vector2 OnOrbit(UniverseMap.Placed p, double laps)
    {
        var later = new UniverseSnapshot(_solar, Astro.J2000 + laps * p.Body.Orbit!.PeriodDays);
        return _map.ToScreen(UniverseMap.Arrange(_solar, later).Single(q => q.Body == p.Body).At);
    }

    [Fact]
    public void DraggingWithAWorldLookedAt_TurnsRoundIt_AndTheWholeSystemIsSeenTheUsualWayAgain()
    {
        Settle(2);
        _map.Look("jupiter");
        Settle();
        Vector2 Seen(string id) => _map.ToScreen(UniverseMap.Arrange(_solar, new UniverseSnapshot(_solar, Astro.J2000), _map.Side).Single(p => p.Body.Id == id).At);
        void Drag(Vector2 by, int steps = 10)
        {
            var at = new Vector2(500, 300);
            Frame(new CanvasInput { Hovered = true, MousePosition = at, LeftPressed = true, LeftDown = true });
            for (var i = 0; i < steps; i++) Frame(new CanvasInput { Hovered = true, MousePosition = at += by / steps, MouseDelta = by / steps, LeftDown = true });
            Assert.Null(Frame(new CanvasInput { Hovered = true, MousePosition = at, LeftReleased = true }));
        }
        var (ganymede, scale, sun) = (Seen("ganymede"), _map.Scale, Seen("sun"));
        Drag(new(200, 0));
        Assert.Equal("jupiter", _map.Focused);
        Assert.InRange(_map.Side.Turn, 1.4f, 1.55f);
        Assert.True(Vector2.Distance(Seen("jupiter"), new(500, 300)) < 1, "it stays in the middle");
        Assert.Equal(scale, _map.Scale, .01f);
        Assert.True(Vector2.Distance(ganymede, Seen("ganymede")) > 40 && Vector2.Distance(sun, Seen("sun")) > 100, "and the rest goes round it");
        // Up over the pole and no further; down underneath it.
        Drag(new(0, 900));
        Assert.InRange(_map.Side.Height, 1.5f, MathF.PI / 2);
        Drag(new(0, -900));
        Assert.InRange(_map.Side.Height, -MathF.PI / 2, -1.5f);

        // The wheel goes nearer to it wherever the pointer is.
        Frame(new CanvasInput { Hovered = true, MousePosition = new(900, 100), Scroll = 2 });
        Settle();
        Assert.InRange(_map.Scale / scale, 1.45f, 1.53f);
        Assert.True(Vector2.Distance(Seen("jupiter"), new(500, 300)) < 1);
        // Another world is seen from the same side; everything, from the usual one.
        var side = _map.Side;
        _map.Look("mars");
        Settle();
        Assert.Equal(side, _map.Side);
        _map.LookAtAll();
        Settle();
        Assert.Equal(UniverseMap.View.Usual, _map.Side);
    }

    [Fact]
    public void AClickOnAPlanet_IsNeverTakenByAMoonTooSmallToSee()
    {
        Settle(2);
        var at = At("jupiter");
        for (var i = 0; i < 12; i++)
        {
            Assert.Equal("jupiter", Click(at + 3 * new Vector2(MathF.Cos(i * MathF.PI / 6), MathF.Sin(i * MathF.PI / 6))));
            _map.LookAtAll();
            Settle();
        }
    }

    [Fact]
    public void NothingInFront_HidesTheWorldLookedAt_FromAnySide()
    {
        Settle(2);
        _map.Look("moon");
        Settle();
        var radius = (float)_solar["moon"].RadiusKm;
        Frame(new CanvasInput { Hovered = true, MousePosition = new(500, 300), LeftPressed = true, LeftDown = true });
        for (var i = 0; i < 30; i++)
        {
            Frame(new CanvasInput { Hovered = true, MousePosition = new(520 + i, 300), MouseDelta = new(30, 0), LeftDown = true });
            var drawn = _map.Drawn;
            var moon = Array.FindIndex(drawn, s => s.RadiusKm == radius);
            Assert.True(moon >= 0);
            Assert.All(drawn.Take(moon), s => Assert.True(MathF.Acos(Math.Clamp(Vector3.Dot(s.Direction, drawn[moon].Direction), -1, 1)) > MathF.Asin(s.RadiusRatio), $"{s.RadiusKm} km covers it at step {i}"));
        }
    }

    [Fact]
    public void ScrollingFarEnoughOut_FromAWorld_ShowsEverything()
    {
        Settle(2);
        var whole = _map.Scale;
        _map.Look("earth");
        Settle();
        for (var i = 0; i < 40 && _map.Focused is not null; i++) Frame(new CanvasInput { Hovered = true, MousePosition = new(500, 300), Scroll = -1 });
        Assert.Null(_map.Focused);
        Settle();
        Assert.Equal(whole, _map.Scale, .01f);
    }

    [Fact]
    public void TurnedAway_ThePictureStillPutsEachWorldWhereTheMapHasIt()
    {
        Settle(2);
        _map.Look("saturn");
        Settle();
        Frame(new CanvasInput { Hovered = true, MousePosition = new(500, 300), LeftPressed = true, LeftDown = true });
        Frame(new CanvasInput { Hovered = true, MousePosition = new(800, 330), MouseDelta = new(300, 30), LeftDown = true });
        var snapshot = new UniverseSnapshot(_solar, Astro.J2000);
        var shown = UniverseMap.Arrange(_solar, snapshot, _map.Side).Select(p => (p, _map.ToScreen(p.At), p.Radius * _map.Scale)).ToList();
        var (sky, _) = _map.Compose(_solar, snapshot, shown, new Starfield());
        Assert.Contains(sky.Spheres, s => s.RadiusKm == (float)_solar["saturn"].RadiusKm && Vector3.Distance(s.Direction, -Vector3.UnitZ) < .001f);
        Assert.All(sky.Spheres, s => Assert.Equal(1, s.Axis.Length(), .001f));
        Assert.Equal(1, sky.Stars!.Value.IcrfX.Length(), .001f);
    }

    [Fact]
    public void EveryWorld_IsLitFromWhereItsSunIs_FromWhicheverSideItIsSeen()
    {
        var snapshot = new UniverseSnapshot(_solar, Astro.J2000);
        foreach (var id in new[] { "earth", "moon", "jupiter", "titan" })
        foreach (var turned in new[] { 0f, 250f, 500f })
        {
            _map.Look(id);
            Settle(40);
            Frame(new CanvasInput { Hovered = true, MousePosition = new(500, 300), LeftPressed = true, LeftDown = true });
            Frame(new CanvasInput { Hovered = true, MousePosition = new(510, 300), MouseDelta = new(turned + 5, 20), LeftDown = true });
            Frame();
            var body = _solar[id];
            var sphere = _map.Drawn.Single(s => s.RadiusKm == (float)body.RadiusKm);
            var toSun = UniverseViews.EclipticOffset(-snapshot.Position(body)).Normalized;
            var there = _map.Side.See(new Vector3((float)toSun.X, (float)toSun.Y, (float)toSun.Z));
            Assert.True(Vector3.Distance(there, sphere.Sun) < .001f, $"{id}: {sphere.Sun} rather than {there}");
        }
    }

    [Fact]
    public void AtRealScale_EverythingIsInItsTrueProportion()
    {
        var snapshot = new UniverseSnapshot(_solar, Astro.J2000);
        Settle(2);
        var squeezed = _map.Scale;
        _map.Real = true;
        Settle(2);
        var placed = _map.Lay(_solar, snapshot);
        Assert.All(placed.Where(p => p.Depth <= 1), p => { var at = _map.ToScreen(p.At); Assert.True(at.X is > 0 and < 1000 && at.Y is > 0 and < 600, p.Body.Name); });
        var earth = placed.Single(p => p.Body.Id == "earth");
        foreach (var p in placed.Where(p => p.Depth > 0))
        {
            Assert.Equal(p.Body.RadiusKm / earth.Body.RadiusKm, p.Radius / earth.Radius, .001 * p.Body.RadiusKm / earth.Body.RadiusKm);
            var away = Vector3d.Distance(snapshot.Position(p.Body), snapshot.Position(p.Around!.Body));
            Assert.InRange(p.Orbit / earth.Radius * earth.Body.RadiusKm / away, .74, 1.35);              // half the length of an oval, against where it is on it today
        }

        // Up close it keeps still, and scrolling out finds the Moon sixty radii off.
        _map.Look("earth");
        Settle();
        Vector2 Seen(string id) => _map.ToScreen(_map.Lay(_solar, snapshot).Single(p => p.Body.Id == id).At);
        Assert.True(Vector2.Distance(Seen("earth"), new(500, 300)) < .1f);
        var pixels = earth.Radius * _map.Scale;
        Assert.InRange(pixels, 20, 200);
        for (var i = 0; i < 8; i++) Frame(new CanvasInput { Hovered = true, MousePosition = new(500, 300), Scroll = -1 });
        Settle();
        Assert.Equal("earth", _map.Focused);
        Assert.True(Vector2.Distance(Seen("earth"), new(500, 300)) < .1f);
        Assert.InRange(Vector2.Distance(Seen("moon"), Seen("earth")) / (earth.Radius * _map.Scale), 20, 64);
        var gui = new FakeGui();
        Frame(default, gui);
        Assert.Contains("Moon", gui.OverlayTexts);

        // And back.
        _map.Real = false;
        Settle(3);
        Assert.Equal("earth", _map.Focused);
        _map.LookAtAll();
        Settle();
        Assert.Equal(squeezed, _map.Scale, .01f);
    }

    [Fact]
    public void AtRealScale_AnyWorldCanBeGoneTo_AndTurnedRound()
    {
        _map.Real = true;
        Settle(2);
        foreach (var id in new[] { "sun", "mercury", "saturn", "titan", "moon", "pluto", "jupiter" })
        {
            _map.Look(id);
            Settle(40);
            Frame(new CanvasInput { Hovered = true, MousePosition = new(500, 300), LeftPressed = true, LeftDown = true });
            for (var i = 0; i < 12; i++) Frame(new CanvasInput { Hovered = true, MousePosition = new(520 + i, 300), MouseDelta = new(60, 5), LeftDown = true });
            var drawn = _map.Drawn;
            var it = Array.FindIndex(drawn, s => s.RadiusKm == (float)_solar[id].RadiusKm);
            Assert.True(it >= 0 && Vector3.Distance(drawn[it].Direction, -Vector3.UnitZ) < .002f, $"{id} is in the middle");
            Frame();
        }
    }

    [Fact]
    public void ACrumb_GoesBackUp()
    {
        Settle(2);
        _map.Look("titan");
        Settle();
        var gui = new FakeGui();
        Frame(default, gui);
        Assert.Equal(["Sun", "›", "Saturn", "›", "Titan"], gui.OverlayTexts.SkipWhile(t => t != "Sun").Take(5));
        Click(new Vector2(14, 14));
        Assert.Null(_map.Focused);
    }

    [Fact]
    public void Dragging_MovesIt_AndIsNotAClick()
    {
        Settle(2);
        var centre = _map.Centre;
        var on = At("jupiter");
        Frame(new CanvasInput { Hovered = true, MousePosition = on, LeftPressed = true, LeftDown = true });
        Frame(new CanvasInput { Hovered = true, MousePosition = on + new Vector2(50, 0), MouseDelta = new Vector2(50, 0), LeftDown = true });
        Assert.Null(Frame(new CanvasInput { Hovered = true, MousePosition = on + new Vector2(50, 0), LeftReleased = true }));
        Assert.Null(_map.Focused);
        Assert.Equal(centre.X - 50 / _map.Scale, _map.Centre.X, 3);
    }

    [Fact]
    public void ThePicture_PutsEachWorldWhereTheMapHasIt_NearestFirst_NeverMoreThanTheShaderTakes()
    {
        Settle(2);
        _map.Look("jupiter");
        Settle();
        var snapshot = new UniverseSnapshot(_solar, Astro.J2000);
        var shown = UniverseMap.Arrange(_solar, snapshot).Select(p => (p, _map.ToScreen(p.At), p.Radius * _map.Scale)).ToList();
        var (sky, view) = _map.Compose(_solar, snapshot, shown, new Starfield());
        Assert.InRange(sky.Spheres.Length, 5, UniverseSpheres.Max);
        Assert.NotNull(sky.Stars);
        var jupiter = shown.Single(s => s.p.Body.Id == "jupiter");
        var sphere = sky.Spheres.Single(s => s.RadiusKm == (float)_solar["jupiter"].RadiusKm);
        var clip = Vector4.Transform(new Vector4(sphere.Direction, 1), view);
        Assert.Equal(jupiter.Item2.X, (clip.X / clip.W * .5f + .5f) * 1000, .5f);
        Assert.Equal(jupiter.Item2.Y, (.5f - clip.Y / clip.W * .5f) * 600, .5f);
        Assert.All(sky.Spheres, s => Assert.InRange(s.RadiusRatio, 0, .95f));
        Assert.All(sky.Spheres, s => Assert.Equal(1, s.Axis.Length(), .001f));
    }

    [Fact]
    public void EveryGeneratedSystem_CanBeLaidOut_AndEveryWorldLookedAt()
    {
        for (var seed = 1; seed <= 30; seed++)
        {
            var universe = UniverseGenerator.StarSystem(seed).Build();
            Frame(universe: universe);
            foreach (var body in universe.Bodies.Where(b => b.Kind != CelestialKind.Rings))
            {
                _map.Look(body.Id);
                Frame(universe: universe);
                Assert.True(float.IsFinite(_map.Scale) && _map.Scale > 0 && float.IsFinite(_map.Centre.X));
                Assert.NotEmpty(UniverseMap.FactsOf(body, new UniverseSnapshot(universe, Astro.J2000), universe.Star));
            }
        }
    }

    // ---------------------------------------------------------------- in the panels

    static (EditorContext Editor, T Panel) Open<T>(string id) where T : EditorPanel
    {
        var editor = new EditorContext();
        new ExtensionHost(editor).LoadBuiltin(typeof(UniversePanel).Assembly, "Standard");
        editor.Scenes.Active.Universe.UseUniverse = true;
        return (editor, (T)editor.Panels.Open(id));
    }

    static FakeGui Draw(EditorPanel panel, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui { Width = 1300 };
        setup?.Invoke(gui);
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void TheUniversePanel_OpensOnTheMap_AndFliesTheSceneToWhatIsLookedAt()
    {
        var (editor, panel) = Open<UniversePanel>("geewiz.universe");
        var gui = Draw(panel);
        Assert.Contains("universeMap", gui.Canvases);
        Assert.DoesNotContain(gui.CanvasButtons, b => b.Id.StartsWith("body.", StringComparison.Ordinal));
        Assert.Contains("Fly to Earth", gui.Drawn);

        var mars = panel.Map.ToScreen(UniverseMap.Arrange(UniverseSky.Solar, UniverseSky.Snapshot(UniverseSky.Solar, editor.Scenes.Active.Universe.JulianDate)).Single(p => p.Body.Id == "mars").At);
        Draw(panel, g => g.Interaction = new CanvasInput { Hovered = true, MousePosition = mars, LeftPressed = true, LeftDown = true });
        Draw(panel, g => g.Interaction = new CanvasInput { Hovered = true, MousePosition = mars, LeftReleased = true });
        Draw(panel, g => g.Click.Add("Fly to Mars"));
        Assert.Equal(("mars", UniverseAnchorMode.Space), (editor.Scenes.Active.Universe.Focus, editor.Scenes.Active.Universe.Mode));
        editor.Undo.Undo();
        Assert.Equal(UniverseAnchorMode.Surface, editor.Scenes.Active.Universe.Mode);
    }

    [Fact]
    public void TheStars_ChangeAsTheyAreMoved_AndUndo()
    {
        var (editor, panel) = Open<UniversePanel>("geewiz.universe");
        var stars = editor.Scenes.Active.Universe.Stars;
        Assert.DoesNotContain("How many", Draw(panel).Drawn);                 // they have a tab of their own
        var tab = Draw(panel, g => g.Segments[""] = 1);
        Assert.Equal(["Planets", "Stars", "List"], tab.SegmentOptions[""]);
        Assert.Contains("starfieldView", tab.Canvases);
        Assert.DoesNotContain("universeMap", tab.Canvases);
        Draw(panel, g => g.NumberEdits["How many"] = 2.5f);
        Assert.Equal(2.5f, stars.Density);
        Assert.True(editor.Scenes.HasUnsavedChanges);
        editor.Undo.Undo();
        Assert.Equal(1, stars.Density);
        Draw(panel, g => g.DropdownChoice["Sky"] = 4);
        Assert.Equal(Starfield.Presets[3].Look.Nebula, stars.Nebula);
        editor.Undo.Undo();
        Assert.Equal(0, stars.Nebula);
        var seed = stars.Seed;
        Draw(panel, g => g.Click.Add("Surprise me"));
        editor.Undo.Undo();
        Assert.Equal(seed, stars.Seed);
    }

    [Fact]
    public void WithoutTheUniverse_TheStarsCanStillBeABackdrop()
    {
        var (editor, panel) = Open<UniversePanel>("geewiz.universe");
        editor.Scenes.Active.Universe.UseUniverse = false;
        Assert.DoesNotContain("How many", Draw(panel).Drawn);
        Draw(panel, g => g.FlipToggles.Add("Stars behind this scene"));
        Assert.True(editor.Scenes.Active.Universe.Stars.Backdrop);
        Assert.Contains("How many", Draw(panel).Drawn);
    }

    [Fact]
    public void InTheEditor_LookingAtAWorld_BringsItsSettingsIn_AndItCanBeMadeOver()
    {
        var (editor, panel) = Open<UniverseEditorPanel>("geewiz.universeeditor");
        var now = 5.0;
        panel.Map.Clock = () => now += .1;
        Assert.DoesNotContain("Type of world", Draw(panel).Drawn);
        panel.Map.Look("planet");
        for (var i = 0; i < 12; i++) Draw(panel);
        Assert.Contains("Type of world", Draw(panel).Drawn);

        var before = panel.Document.ToJson();
        Draw(panel, g => g.DropdownChoice["Type of world"] = (int)WorldType.Molten);
        Assert.Equal("lava", panel.Document.Find("planet")!.Look!.Style);
        Assert.Null(panel.Error);
        editor.Undo.Undo();
        Assert.Equal(before, panel.Document.ToJson());
    }

    [Fact]
    public void AWholeSystem_CanBeGenerated_AndUndone()
    {
        var (editor, panel) = Open<UniverseEditorPanel>("geewiz.universeeditor");
        Draw(panel);
        var before = panel.Document.ToJson();
        panel.Generate(12);
        Assert.Null(panel.Error);
        Assert.Equal(UniverseGenerator.StarSystem(12).Bodies.Select(b => b.Id), panel.Document.Bodies.Select(b => b.Id));
        Draw(panel);
        editor.Undo.Undo();
        Assert.Equal(before, panel.Document.ToJson());
    }
}
