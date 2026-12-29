using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>The steps of the Terrain tab, in order (see <see cref="TerrainWorkflow"/>).</summary>
public enum DesignMode { Start, Shape, Water, Roads, Build, Paint, Plants, Beyond, Finish }

/// <summary>What the Build sub-tab lays out: a wall along a drawn line, buildings down a drawn street, or what fills a drawn area.</summary>
public enum BuildTool { Select, Wall, Street, Area }

/// <summary>What dragging or clicking on the design map does while shaping.</summary>
public enum ShapeTool { Raise, Lower, Smooth, Flatten, Mountain, Mesa, Crater, Ridge, Valley }

/// <summary>What clicking on the map does in the Water sub-tab.</summary>
public enum WaterTool { Select, Spring, River, Lake }

/// <summary>What clicking on the map does in the Roads sub-tab.</summary>
public enum RoadTool { Select, Route, Road }

/// <summary>
/// What the Terrain tab is doing, shared by its tool column and its map: the sub-tab, the tool, the line being drawn, and the actions that turn clicks on the map into land,
/// rivers, lakes and roads. One per editor.
/// </summary>
public sealed class TerrainDesign
{
    static readonly ConditionalWeakTable<IEditorContext, TerrainDesign> All = [];

    public static TerrainDesign Of(IEditorContext editor) => All.GetValue(editor, e => new TerrainDesign(e));

    readonly IEditorContext _editor;

    TerrainDesign(IEditorContext editor) => _editor = editor;

    DesignMode _mode = DesignMode.Start;
    ShapeTool _shape = ShapeTool.Raise;
    WaterTool _water = WaterTool.Spring;
    RoadTool _road = RoadTool.Route;

    public DesignMode Mode { get => _mode; set { if (_mode != value) { _mode = value; Pending.Clear(); Report = null; } } }
    public ShapeTool Shape { get => _shape; set { Moving = false; if (_shape != value) { _shape = value; Pending.Clear(); } } }
    public WaterTool Water { get => _water; set { if (_water != value) { _water = value; Pending.Clear(); } } }
    public RoadTool Road { get => _road; set { if (_road != value) { _road = value; Pending.Clear(); } } }

    // ---------------------------------------------------------------- starting and how far it has come

    /// <summary>The kind of land the Start step makes, and what level ground and heightmaps are made to.</summary>
    public LandKind Land;
    public float PlainWidth = 1000, PlainHeight = 200;
    public int PlainQuality = 1;
    public string? Heightmap;

    Terrain? _draft;

    /// <summary>The terrain being set up in a scene that has none: it holds the settings until it is made.</summary>
    public Terrain Draft => _draft ??= new Terrain();

    public Terrain TakeDraft()
    {
        var land = Draft;
        _draft = null;
        return land;
    }

    (Terrain Terrain, Scene Scene, long At, TerrainProgress Progress)? _progress;

    /// <summary>What the terrain has so far, worked out again about twice a second (it reads all of the ground).</summary>
    public TerrainProgress Progress(Terrain terrain)
    {
        var (now, scene) = (Environment.TickCount64, _editor.Scenes.Active);
        if (_progress is { } last && ReferenceEquals(last.Terrain, terrain) && ReferenceEquals(last.Scene, scene) && now - last.At < 500) return last.Progress;
        var progress = TerrainWorkflow.Measure(scene, terrain, now: _progress is null);
        _progress = (terrain, scene, Environment.TickCount64, progress);
        return progress;
    }

    /// <summary>Has <see cref="Progress"/> look again next time: something was just made.</summary>
    public void Changed() => _progress = null;

    BuildTool _build = BuildTool.Street;
    public BuildTool Build { get => _build; set { if (_build != value) { _build = value; Pending.Clear(); } } }

    // What the Build sub-tab lays out with.
    public string? Kit;

    /// <summary>The wall piece walls are made of (a model path), or <see cref="Mixed"/>; null: the kit's biggest panel.</summary>
    public string? WallPiece;
    public const string Mixed = "*";
    public bool LevelPads = true, Solid = true, CloseWall, LayStreet = true, BothSides = true, Orderly, WallRound;
    public float Gate = 8, Jitter = 0.2f, Setback = 3, BuildingGap = 4, StreetWidth = 8, ClutterDensity = 0.4f;

    /// <summary>Brush radius and landform reach, in metres.</summary>
    public float BrushSize = 40, StampWidth = 160, StampHeight = 60, Ruggedness = 0.6f;
    public int Seed = 1;
    public int RoadPreset;
    public float RoadFade = 7;
    public float RiverWidth = 12, RiverDepth = 2, RiverBank = 8, RoadWidth = 7, LakeDepth = 4;
    public bool CarveRivers = true, GradeRoads = true, FillHollows = true, JoinRoads = true;
    public float SourceWidth = 3, Meander = 0.6f, Branching = 0.5f, Erosion = 0.5f, WaterAmount = 1;
    public float MaxGradePercent = 9, Earthworks = 5;
    public float Rain = 0.6f;
    public int MostLakes = 6;
    public int ForestYears = 30;
    public bool ReplacePaintedPlants;
    public float ForestFounders = 60, GrassClustering = 0.85f;

    /// <summary>What the last simulated river or route did, or why it couldn't.</summary>
    public string? Report;

    /// <summary>The points of the line being drawn (world space, on the ground).</summary>
    public List<Vector3> Pending { get; } = [];

    /// <summary>The terrain being designed: the selected one, else the first in the scene.</summary>
    public Terrain? Terrain
    {
        get
        {
            var selected = _editor.Selection.Objects.OfType<Entity>().Select(e => e.Get<Terrain>()).FirstOrDefault(t => t is not null);
            if (selected is not null) return _last = selected;
            var all = _editor.Scenes.Active.All().Select(e => e.Get<Terrain>()).OfType<Terrain>().ToList();
            return _last = _last is not null && all.Contains(_last) ? _last : all.FirstOrDefault();
        }
    }

    Terrain? _last;

    /// <summary>Dragging moves the view instead of working the brush. So it starts, until a brush is picked: looking around never changes the land.</summary>
    public bool Moving = true;

    /// <summary>Whether the mode's tool is a brush, in use or not.</summary>
    public bool BrushTool => Mode == DesignMode.Paint || Mode == DesignMode.Shape && Shape <= ShapeTool.Flatten;

    /// <summary>Whether dragging works a brush (the Scene view's then works too).</summary>
    public bool Brushing => BrushTool && !Moving;

    /// <summary>Whether clicks add points to a line that Finish turns into something.</summary>
    public bool Drawing => Mode == DesignMode.Shape && Shape is ShapeTool.Ridge or ShapeTool.Valley
        || Mode == DesignMode.Water && Water == WaterTool.River || Mode == DesignMode.Roads && Road == RoadTool.Road
        || Mode == DesignMode.Build && Build != BuildTool.Select;

    /// <summary>Keeps the shared brush (which the Scene view draws too) in step with the mode.</summary>
    public void SyncBrush()
    {
        TerrainTools.Hold(Brushing && Terrain is not null);
        if (!Brushing) return;
        TerrainTools.Tool = Mode == DesignMode.Paint ? TerrainTool.Paint : Shape switch
        {
            ShapeTool.Lower => TerrainTool.Lower,
            ShapeTool.Smooth => TerrainTool.Smooth,
            ShapeTool.Flatten => TerrainTool.Flatten,
            _ => TerrainTool.Raise,
        };
        TerrainTools.Size = BrushSize;
    }

    /// <summary>A world point on the ground under a place on the map, or at the terrain's base off it.</summary>
    public Vector3 OnGround(Vector2 at)
    {
        var point = new Vector3(at.X, 0, at.Y);
        if (Terrain is not { Entity: { } entity } terrain) return point;
        return point with { Y = terrain.TryGround(point, out var height, out _, withNormal: false) ? height : entity.Transform.WorldPosition().Y };
    }

    /// <summary>A click with a tool that places things: a landform, a lake, or the next point of a line.</summary>
    public void Click(Vector3 point)
    {
        if (Drawing)
        {
            if (Pending.Count == 0 || Vector3.Distance(Pending[^1], point) > 0.5f) Pending.Add(point);
        }
        else if (Mode == DesignMode.Shape && Shape is ShapeTool.Mountain or ShapeTool.Mesa or ShapeTool.Crater) Stamp([point]);
        else if (Mode == DesignMode.Water && Water == WaterTool.Lake) AddLake(point);
        else if (Mode == DesignMode.Water && Water == WaterTool.Spring) RunRiver(point);
        else if (Mode == DesignMode.Roads && Road == RoadTool.Route)
        {
            if (Pending.Count == 0) { Pending.Add(point); Report = null; return; }
            var from = Pending[0];
            Pending.Clear();
            RouteRoad(from, point);
        }
    }

    /// <summary>Turns the line drawn so far into its ridge, valley, river or road. True if something was made (a line needs two points).</summary>
    public bool Finish()
    {
        if (!Drawing || Pending.Count < 2) return false;
        if (Mode == DesignMode.Build && Build == BuildTool.Area && Pending.Count < 3) return false;
        var points = Pending.ToList();
        Pending.Clear();
        if (Mode == DesignMode.Build) Settle(points);
        else if (Mode == DesignMode.Shape) Stamp(points);
        else if (Mode == DesignMode.Water) AddRiver(points);
        else AddRoad(points);
        return true;
    }

    void Stamp(IReadOnlyList<Vector3> points)
    {
        if (Terrain is not { } terrain) return;
        var kind = Shape switch
        {
            ShapeTool.Mesa => Landform.Mesa,
            ShapeTool.Crater => Landform.Crater,
            ShapeTool.Ridge => Landform.Ridge,
            ShapeTool.Valley => Landform.Valley,
            _ => Landform.Mountain,
        };
        TerrainInspector.Change(_editor, terrain, $"Stamp {kind}", () => TerrainLandforms.Stamp(terrain, kind, points, StampWidth, StampHeight, Ruggedness, Seed));
        Seed++;     // the next one like it is its own shape
    }

    /// <summary>A river along the drawn points (first is upstream), laid on the ground, and its channel cut if asked.</summary>
    public Entity AddRiver(IReadOnlyList<Vector3> points)
    {
        var origin = points[0];
        var entity = OnLand(TerrainLayout.Rivers, "River", e =>
        {
            e.Transform.Position = origin;
            e.Add(new Spline { Points = points.Select(p => p - origin).ToList() });
            e.Add(new River { Width = RiverWidth, Depth = RiverDepth });
        });
        var river = entity.Get<River>()!;
        if (Terrain is { } terrain)
        {
            river.SettleOnTerrain(0);
            if (CarveRivers) TerrainInspector.Change(_editor, terrain, "Carve River", () => river.Carve(terrain, RiverBank));
        }
        _editor.Selection.Select((object)entity);
        return entity;
    }

    /// <summary>
    /// Lets water out at a point and follows it: a river along the way it takes over this terrain, widening as it goes, its channel cut, the hollows it fills made into lakes.
    /// Null (with <see cref="Report"/> saying why) when no river can start there.
    /// </summary>
    public Entity? RunRiver(Vector3 spring)
    {
        if (Terrain is not { } terrain) return null;
        var sea = _editor.Scenes.Active.All().Select(e => e.Get<Water>()).OfType<Water>().Where(w => w is not WaterBody && w.Enabled).Select(w => (float?)w.Level).FirstOrDefault();
        if (RiverSimulation.Trace(terrain, spring, SourceWidth, Meander, sea, Seed, Branching) is not { } course)
        {
            Report = "No river can start there: choose dry ground inside the terrain.";
            return null;
        }
        // The water works on the land first; the river then takes its way over what that left.
        if (Erosion > 0)
        {
            var streams = course.Branches.Select(br => br.Points).Prepend(course.Points).ToList();
            TerrainInspector.Change(_editor, terrain, "Erode River Valley", () => HydraulicErosion.Run(terrain, streams, Erosion, Seed));
            course = RiverSimulation.Trace(terrain, spring, SourceWidth, Meander, sea, Seed, Branching) ?? course;
        }
        var length = MathF.Max(course.Length, 1);

        // The water in each stream: what rises at the spring, plus the rain on the ground draining in along it. Widths and depths follow from that and the shape of the gully.
        var spring0 = MathF.Pow(MathF.Max(SourceWidth - 1, 0.3f) / 3.5f, 2) * WaterAmount;
        List<RiverReach> Reaches(IReadOnlyList<Vector3> points, IReadOnlyList<float> widths, bool main)
        {
            // The traced widths grow with the ground that drains in: their growth sets how the flow grows.
            float Flow(float width) => spring0 * MathF.Pow(width / MathF.Max(SourceWidth, 0.1f), 3);
            var first = main ? spring0 : Flow(widths[0]) * 0.5f;
            return RiverHydraulics.Solve(terrain, points, first, MathF.Max(Flow(widths[^1]), first), MathF.Max(terrain.CellSize.X, 3));
        }
        var main = Reaches(course.Points, course.Widths, main: true);
        var entity = Stream("River", null, course.Points, main, RiverDepth);
        var rivers = new List<River> { entity.Get<River>()! };
        var tributaries = 0;
        var (narrowest, widest) = (main.Min(r => r.Width), main.Max(r => r.Width));
        foreach (var branch in course.Branches)
        {
            var name = branch.Delta ? "Delta Arm" : $"Tributary {++tributaries}";
            var reaches = Reaches(branch.Points, branch.Widths, main: false);
            if (reaches.Count < 2) continue;
            rivers.Add(Stream(name, entity, branch.Points, reaches, MathF.Max(RiverDepth * MathF.Pow(0.75f, branch.Order), 0.3f)).Get<River>()!);
        }
        if (CarveRivers) Carve(terrain, rivers);
        var made = 0;
        if (FillHollows)
            foreach (var lake in course.Lakes.OrderByDescending(l => l.Area).Take(6))
            {
                var body = OnLand(TerrainLayout.Lakes, "Lake", e =>
                {
                    var water = new WaterBody();
                    e.Transform.Position = new Vector3(lake.Centre.X, lake.Level - water.Box.Y / 2, lake.Centre.Z);
                    e.Add(water);
                });
                if (body.Get<WaterBody>()!.FitToBasin()) made++;
                else _editor.Scenes.Delete([body]);
            }
        Seed++;
        Report = $"A river {length:0} m long, {narrowest:0.#} to {widest:0.#} m wide, with {tributaries} tributar{(tributaries == 1 ? "y" : "ies")}, {(course.ReachesWater ? "down to the sea" : "off the edge of the terrain")}" +
            (made > 0 ? $", through {made} lake{(made == 1 ? "" : "s")}." : ".");
        _editor.Selection.Select((object)entity);
        return entity;
    }

    /// <summary>What generated lakes are called, so a new generation can take the old ones away.</summary>
    public const string GeneratedLake = "Lake (generated)";

    /// <summary>
    /// Puts lakes where water would collect on the terrain (see <see cref="LakeSimulation"/>), replacing those generated before, digging a basin where one is wanted and the
    /// ground has none. Returns how many there are now.
    /// </summary>
    public int AddLakes(Geewiz.Terrain terrain)
    {
        var old = _editor.Scenes.Active.All().Where(e => e.Name == GeneratedLake && e.Get<WaterBody>() is not null).ToList();
        if (old.Count > 0) _editor.Scenes.Delete(old);
        var sea = _editor.Scenes.Active.All().Select(e => e.Get<Water>()).OfType<Water>().Where(w => w is not WaterBody && w.Enabled).Select(w => (float?)w.Level).FirstOrDefault();
        var selected = _editor.Selection.Objects.ToList();
        var made = 0;
        foreach (var site in LakeSimulation.Find(terrain, Rain, MostLakes, dig: true, sea))
        {
            var lake = site.Lake;
            var side = Math.Clamp(MathF.Sqrt(lake.Area) * 1.3f, 20, 900);
            var entity = OnLand(TerrainLayout.Lakes, GeneratedLake, e =>
            {
                var water = new WaterBody { Box = new Vector3(side, MathF.Max(lake.Depth * 1.5f, 4), side) };
                e.Transform.Position = new Vector3(lake.Centre.X, lake.Level - water.Box.Y / 2, lake.Centre.Z);
                e.Add(water);
            });
            var body = entity.Get<WaterBody>()!;
            if (site.Dug) TerrainInspector.Change(_editor, terrain, "Dig Lake", () => body.DigBasin(terrain, lake.Depth));
            else if (!body.FitToBasin())
            {
                _editor.Scenes.Delete([entity]);
                continue;
            }
            made++;
        }
        if (selected.Count > 0 && selected[0] is Entity keep) _editor.Selection.Select((object)keep);
        Report = made == 0 ? "No lakes: nowhere on this land would hold water at this rainfall." : $"{made} lake{(made == 1 ? "" : "s")}.";
        return made;
    }

    /// <summary>Something that belongs to the terrain being worked on, in its group for such things.</summary>
    Entity OnLand(string group, string name, Action<Entity> setup) => TerrainLayout.Create(_editor, Terrain?.Entity, group, name, setup);

    /// <summary>
    /// One stream of a simulated river as a river object (the branches are children of the main stream): its path, and a width profile that swells and narrows as its reaches do.
    /// </summary>
    Entity Stream(string name, Entity? parent, IReadOnlyList<Vector3> points, IReadOnlyList<RiverReach> reaches, float depth)
    {
        var origin = points[0];
        var widest = MathF.Max(reaches.Max(r => r.Width), 0.5f);
        var total = 0f;
        for (var i = 1; i < points.Count; i++) total += Vector3.Distance(points[i - 1], points[i]);
        total = MathF.Max(total, 1);
        var keys = new List<CurveKey>();
        var every = Math.Max(1, reaches.Count / 64);
        for (var i = 0; i < reaches.Count; i++)
            if (i % every == 0 || i == reaches.Count - 1) keys.Add(new CurveKey(i / (float)(reaches.Count - 1), reaches[i].Width / widest, Linear: true));
        var typical = reaches.Select(r => r.Depth).OrderBy(d => d).ElementAt(reaches.Count / 2);
        var speed = reaches.Average(r => r.Speed);
        Entity Make(Action<Entity> setup) => parent is null ? OnLand(TerrainLayout.Rivers, name, setup) : _editor.Scenes.CreateEntity(name, parent, e => { setup(e); TerrainLayout.ToLocal(e, parent); });
        return Make(e =>
        {
            e.Transform.Position = origin;
            e.Add(new Spline { Points = points.Select(p => p - origin).ToList() });
            e.Add(new River { Width = widest, WidthProfile = new Curve(keys), Depth = MathF.Max(depth * 0.5f, MathF.Min(typical, depth * 1.5f)), Speed = Math.Clamp(speed, 0.3f, 6), Detail = MathF.Max(1, total / 4000),
                // Ripples no finer than the surface's mesh can hold, or a wide river shows stripes.
                RippleLength = MathF.Max(2, widest * 0.45f), Ripple = widest > 12 ? 0.02f : 0.05f });
        });
    }

    /// <summary>Cuts rivers' channels without building banks up where the ground is already lower (across a lake it would make a causeway).</summary>
    void Carve(Geewiz.Terrain terrain, IReadOnlyList<River> rivers) => TerrainInspector.Change(_editor, terrain, "Carve River", () =>
    {
        var n = terrain.Resolution;
        var before = new float[n * n];
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++) before[z * n + x] = terrain.HeightAtGrid(x, z);
        var changed = 0;
        foreach (var river in rivers) changed += river.Carve(terrain, MathF.Min(RiverBank, MathF.Max(river.Width, 2)));
        if (changed == 0) return;
        for (var z = 0; z < n; z++)
            for (var x = 0; x < n; x++)
                if (terrain.HeightAtGrid(x, z) > before[z * n + x]) terrain.SetHeightAtGrid(x, z, before[z * n + x]);
        terrain.Refresh();
    });

    /// <summary>A road along the drawn points, laid on the ground, and the land cut and filled to it if asked.</summary>
    public Entity AddRoad(IReadOnlyList<Vector3> points, string name = "Road")
    {
        using var group = _editor.Undo.BeginGroup($"Draw {name}");
        var origin = points[0];
        // Points every few widths between the clicks, so the road can follow the ground between them and not only at them.
        var along = new List<Vector3> { points[0] };
        var apart = MathF.Max(RoadWidth * 5, 40);
        for (var i = 1; i < points.Count; i++)
        {
            var steps = Math.Clamp((int)MathF.Ceiling(Vector3.Distance(points[i - 1], points[i]) / apart), 1, 60);
            for (var k = 1; k <= steps; k++) along.Add(Vector3.Lerp(points[i - 1], points[i], k / (float)steps));
        }
        var entity = OnLand(TerrainLayout.Roads, name, e =>
        {
            e.Transform.Position = origin;
            e.Add(new Spline { Points = along.Select(p => p - origin).ToList() });
            var drawn = RoadPresets.Create(Mode == DesignMode.Build ? 0 : RoadPreset, RoadWidth);
            if (Mode != DesignMode.Build) drawn.SurfaceFade = RoadFade;
            e.Add(drawn);
        });
        var road = entity.Get<Road>()!;
        if (Terrain is { } terrain)
        {
            TerrainInspector.Change(_editor, terrain, "Bed Road", () => road.Seat(terrain, subtle: !GradeRoads));
        }
        if (JoinRoads) Join(entity);
        _editor.Selection.Select((object)entity);
        return entity;
    }

    /// <summary>Makes a new road meet the ones it touches (junctions where three or more meet), and says so.</summary>
    void Join(Entity road)
    {
        var joined = RoadConnect.Apply(_editor, [road]);
        if (joined.Mended > 0 || joined.Junctions > 0) Report = (Report is { } said ? said + " " : "") + joined;
    }

    /// <summary>Makes every road in the scene meet the others properly.</summary>
    public RoadConnect.Result ConnectRoads()
    {
        var joined = RoadConnect.Apply(_editor);
        Report = joined.ToString();
        return joined;
    }

    /// <summary>
    /// A road found between two points by <see cref="RoadRouter"/>: switchbacks where it must climb, over small rises where earthworks allow, round water. The land is cut and
    /// filled to it if asked. Null (with <see cref="Report"/> saying why) when there is no way.
    /// </summary>
    public Entity? RouteRoad(Vector3 from, Vector3 to, string name = "Road")
    {
        if (Terrain is not { } terrain) return null;
        var waters = _editor.Scenes.Active.All().Select(e => e.Get<Water>()).OfType<Water>().Where(w => w.Enabled).ToList();
        var rivers = _editor.Scenes.Active.All().Select(e => e.Get<River>()).OfType<River>().Where(r => r.Enabled).ToList();
        var flowing = FlowingWater.In(_editor.Scenes.Active).Waters;
        bool Wet(Vector3 p) => waters.Any(w => w is WaterBody body ? body.Contains(p with { Y = body.Level - 0.05f }) && p.Y < body.Level : p.Y < w.Level) || rivers.Any(r => r.Contains(p)) || FlowingWater.Covers(flowing, p);
        // Buildings, walls and other solid things standing about are gone round like water (not those right by the ends, where the road is meant to arrive).
        var solid = _editor.Scenes.Active.All().Where(e => e.IsActiveInHierarchy() && e.Get<MeshRenderer>() is { Enabled: true, Model: not null })
            .Select(SceneRenderer.WorldBounds).Where(b => b.Size.X * b.Size.Z > 3 && b.Size.Y > 1).ToList();
        var margin = RoadWidth / 2 + 2;
        bool Built(Vector3 p) => Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(from.X, from.Z)) > margin * 2 && Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(to.X, to.Z)) > margin * 2 &&
            solid.Any(b => MathF.Abs(p.X - b.Center.X) < b.Size.X / 2 + margin && MathF.Abs(p.Z - b.Center.Z) < b.Size.Z / 2 + margin);
        if (RoadRouter.Find(terrain, from, to, MaxGradePercent / 100, Earthworks, RoadWidth, p => Wet(p) || Built(p)) is not { } route)
        {
            Report = "No way found: both ends need to be on the terrain, and somewhere a road can climb from one to the other.";
            return null;
        }
        using var group = _editor.Undo.BeginGroup($"Route {name}");
        var origin = route.Points[0];
        var entity = OnLand(TerrainLayout.Roads, name, e =>
        {
            e.Transform.Position = origin;
            e.Add(new Spline { Points = route.Points.Select(p => p - origin).ToList() });
            var routed = RoadPresets.Create(RoadPreset, RoadWidth);
            routed.SurfaceFade = RoadFade;
            routed.MaxGrade = route.GradeAllowed;
            routed.GradeMargin = MathF.Max(Earthworks * 2.5f, 6);
            e.Add(routed);
        });
        var road = entity.Get<Road>()!;
        // The route's profile is already worked out: the ground is only brought to it (not the path eased again).
        road.Height = RoadHeight.Spline;
        road.LiftOverWater();
        var banks = road.GradeMargin;
        if (!GradeRoads) road.GradeMargin = MathF.Max(terrain.CellSize.X, terrain.CellSize.Y) * 3;
        TerrainInspector.Change(_editor, terrain, "Bed Road", () => road.Grade(terrain));
        road.GradeMargin = banks;
        Report = $"{route.Length:0} m of road, climbing and falling {route.Climb:0} m, at most {route.Steepest * 100:0}%." +
            (route.GradeAllowed > MaxGradePercent / 100 + 0.001f ? $" There was no way within {MaxGradePercent:0}%, so it allows {route.GradeAllowed * 100:0}%." : "");
        if (road.BridgeSpans is { Count: > 0 } bridges) Report += $" {bridges.Count} bridge{(bridges.Count == 1 ? "" : "s")}.";
        if (JoinRoads) Join(entity);
        _editor.Selection.Select((object)entity);
        return entity;
    }

    /// <summary>A lake where the map was clicked: the surface <see cref="LakeDepth"/> above the ground there, fitted to the basin that holds it (dug first if none does).</summary>
    public Entity AddLake(Vector3 point)
    {
        var entity = OnLand(TerrainLayout.Lakes, "Lake", e =>
        {
            var body = new WaterBody();
            e.Transform.Position = new Vector3(point.X, point.Y + LakeDepth - body.Box.Y / 2, point.Z);
            e.Add(body);
        });
        var lake = entity.Get<WaterBody>()!;
        if (!lake.FitToBasin() && Terrain is Geewiz.Terrain terrain)
        {
            // No basin holds water here: dig one, with the surface just under the ground that was clicked.
            entity.Transform.SetWorldPosition(new Vector3(point.X, point.Y - 0.5f - lake.Box.Y / 2, point.Z));
            TerrainInspector.Change(_editor, terrain, "Dig Lake", () => lake.DigBasin(terrain, LakeDepth));
        }
        _editor.Selection.Select((object)entity);
        return entity;
    }

    // ---------------------------------------------------------------- the lines already there

    /// <summary>The scene's rivers or roads, for the mode.</summary>
    public IEnumerable<Entity> Lines() => _editor.Scenes.Active.All().Where(e => e.IsActiveInHierarchy() && e.Get<Spline>() is not null &&
        (Mode == DesignMode.Water ? e.Get<River>() is not null : Mode == DesignMode.Roads && e.Get<Road>() is not null));

    /// <summary>Moves one point of a path to a place on the ground (no undo: call <see cref="RecordPoints"/> when the drag ends).</summary>
    public void MovePoint(Spline spline, int index, Vector2 to)
    {
        if (index < 0 || index >= spline.Points.Count) return;
        spline.SetWorldPoint(index, OnGround(to));
        _editor.Scenes.MarkDirty();
    }

    /// <summary>Changes a path's points as one undo step, from how they were.</summary>
    public void RecordPoints(Spline spline, string name, List<Vector3> before)
    {
        var after = spline.Points.ToList();
        if (after.SequenceEqual(before)) return;
        _editor.Undo.Record(new UndoableAction(name,
            () => { spline.Points = after.ToList(); _editor.Scenes.MarkDirty(); },
            () => { spline.Points = before.ToList(); _editor.Scenes.MarkDirty(); }));
        _editor.Scenes.MarkDirty();
    }

    /// <summary>After a road's path was changed on the map, the ground is brought to it again so it doesn't come through.</summary>
    public void BedAgain(Entity entity)
    {
        if (entity.Get<Road>() is not { Height: RoadHeight.Spline } road || entity.Get<Spline>() is not { } spline || Terrain is not { } terrain) return;
        var before = spline.Points.ToList();
        TerrainInspector.Change(_editor, terrain, "Bed Road", () => road.Seat(terrain, subtle: !GradeRoads));
        RecordPoints(spline, "Ease Road", before);
    }

    /// <summary>The kit being built from: the one chosen, else the project's first.</summary>
    public ModelKit? LoadedKit()
    {
        var kits = SettlementBuilder.Kits(_editor);
        if (Kit is null || !kits.Contains(Kit)) Kit = kits.Count > 0 ? kits[0] : null;
        return Kit is null ? null : SettlementBuilder.Load(_editor, Kit);
    }

    /// <summary>The wall pieces a wall is built of: one kind by default, so it reads as one wall.</summary>
    public (List<KitPiece> Pieces, List<Footprint> Footprints, List<BoundingBox> Bounds) Walls(ModelKit kit)
    {
        var (pieces, footprints, bounds) = SettlementBuilder.Ready(kit, KitRole.Wall);
        if (WallPiece == Mixed || pieces.Count < 2) return (pieces, footprints, bounds);
        var chosen = pieces.FindIndex(p => p.Model == WallPiece);
        if (chosen < 0) chosen = Enumerable.Range(0, pieces.Count).MaxBy(i => bounds[i].Size.Y * MathF.Max(bounds[i].Size.X, bounds[i].Size.Z));
        return ([pieces[chosen]], [footprints[chosen]], [bounds[chosen]]);
    }

    /// <summary>Lays out the Build tool's pieces on a drawn line or area. Returns what was made, or null (with <see cref="Report"/> saying why).</summary>
    public Entity? Settle(IReadOnlyList<Vector3> points)
    {
        if (Terrain is not { } terrain) return null;
        if (LoadedKit() is not { } kit)
        {
            Report = "No kit yet: make one from a folder of models above.";
            return null;
        }
        var line = points.Select(p => new Vector2(p.X, p.Z)).ToList();
        var options = new SettleOptions(LevelPads, Solid, ClearPlants: true, Seed);
        var scene = _editor.Scenes.Active;
        Entity? made = null;

        if (Build == BuildTool.Wall)
        {
            var (pieces, footprints, bounds) = Walls(kit);
            var blocked = SettlementBuilder.Blocked(scene, terrain);
            var layout = SettlementLayout.Line(line, footprints, CloseWall, Gate, Jitter, Seed)
                .Where(p => !blocked(SettlementLayout.Corners(p.At, footprints[p.Piece].Half * 0.8f, p.Yaw))).ToList();   // a wall stops for a road or water
            made = SettlementBuilder.Place(_editor, terrain, kit, "Wall", pieces, bounds, layout, options with { Level = false });
        }
        else if (Build == BuildTool.Street)
        {
            Road? road = null;
            if (LayStreet)
            {
                var (width, grade) = (RoadWidth, GradeRoads);
                (RoadWidth, GradeRoads) = (StreetWidth, false);
                var entity = AddRoad(points, "Street");
                (RoadWidth, GradeRoads) = (width, grade);
                road = entity.Get<Road>();
            }
            var (pieces, footprints, bounds) = SettlementBuilder.Ready(kit, KitRole.Building);
            var half = (road is null ? StreetWidth / 2 : road.Width / 2 + road.Shoulder);
            var layout = SettlementLayout.Street(line, footprints, half, Setback, BuildingGap, Seed, SettlementBuilder.Blocked(scene, terrain), BothSides);
            made = SettlementBuilder.Place(_editor, terrain, kit, "Street Buildings", pieces, bounds, layout, options);
            var (small, smallFootprints, smallBounds) = SettlementBuilder.Ready(kit, KitRole.Prop);
            if (ClutterDensity > 0 && small.Count > 0)
            {
                var strewn = new List<Placement>();
                var blocked = SettlementBuilder.Blocked(scene, terrain);
                for (var i = 1; i < line.Count; i++)
                    foreach (var side in new[] { 1, -1 })
                    {
                        var way = Vector2.Normalize(line[i] - line[i - 1]);
                        var out_ = new Vector2(-way.Y, way.X) * side;
                        Vector2[] band = [line[i - 1] + out_ * (half + 0.3f), line[i] + out_ * (half + 0.3f), line[i] + out_ * (half + Setback + 1), line[i - 1] + out_ * (half + Setback + 1)];
                        strewn.AddRange(SettlementLayout.Clutter(band, smallFootprints, (int)(Vector2.Distance(line[i - 1], line[i]) * ClutterDensity * 0.15f), Seed + i * 2 + side, blocked));
                    }
                SettlementBuilder.Place(_editor, terrain, kit, "Street Clutter", small, smallBounds, strewn, options with { Level = false, Solid = false });
            }
        }
        else if (Build == BuildTool.Area)
        {
            var (pieces, footprints, bounds) = SettlementBuilder.Ready(kit, KitRole.Building);
            var blocked = SettlementBuilder.Blocked(scene, terrain);
            if (WallRound)
            {
                var (walls, wallFootprints, wallBounds) = Walls(kit);
                var round = SettlementLayout.Line(line, wallFootprints, closed: true, Gate, Jitter, Seed + 3)
                    .Where(p => !blocked(SettlementLayout.Corners(p.At, wallFootprints[p.Piece].Half * 0.8f, p.Yaw))).ToList();
                made = SettlementBuilder.Place(_editor, terrain, kit, "Compound Wall", walls, wallBounds, round, options with { Level = false });
                blocked = SettlementBuilder.Blocked(scene, terrain);       // what is inside keeps off the wall too
            }
            var layout = SettlementLayout.Area(line, footprints, BuildingGap, Orderly, Seed, blocked);
            made = SettlementBuilder.Place(_editor, terrain, kit, "Compound Buildings", pieces, bounds, layout, options) ?? made;
            var (small, smallFootprints, smallBounds) = SettlementBuilder.Ready(kit, KitRole.Prop);
            if (ClutterDensity > 0 && small.Count > 0)
            {
                var area = 0f;
                for (var i = 0; i < line.Count; i++) area += line[i].X * line[(i + 1) % line.Count].Y - line[(i + 1) % line.Count].X * line[i].Y;
                var strewn = SettlementLayout.Clutter(line, smallFootprints, (int)MathF.Min(MathF.Abs(area) / 2 * ClutterDensity * 0.02f, 400), Seed + 9, SettlementBuilder.Blocked(scene, terrain));
                SettlementBuilder.Place(_editor, terrain, kit, "Compound Clutter", small, smallBounds, strewn, options with { Level = false, Solid = false });
            }
        }
        Seed++;
        Report = made is null ? "Nothing fitted there: check the kit has pieces in use for this, and there's dry, clear ground." : $"{made.Name}: {made.Children.Count} pieces.";
        if (made is not null) _editor.Selection.Select((object)made);
        return made;
    }

    /// <summary>Abandoned vehicles from the kit along a road: askew, on and off the carriageway.</summary>
    public Entity? StrewVehicles(Entity roadEntity, float spacing)
    {
        if (Terrain is not { } terrain || roadEntity.Get<Road>() is not { } road || LoadedKit() is not { } kit) return null;
        var (pieces, footprints, bounds) = SettlementBuilder.Ready(kit, KitRole.Vehicle);
        if (pieces.Count == 0) { Report = "The kit has no vehicles in use."; return null; }
        var random = new Random(Seed++);
        var layout = new List<Placement>();
        for (var d = spacing * 0.7f; d < road.Length - 8; d += spacing * (0.5f + (float)random.NextDouble()))
        {
            if (road.OnBridge(d)) continue;     // they'd be set down on the ground under it
            var (point, direction) = road.PointAt(d);
            var right = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
            var at = point + right * (((float)random.NextDouble() - 0.5f) * road.Width * 0.9f);
            var piece = random.Next(pieces.Count);
            // Along the road, by whichever way the model is long.
            var longIsX = footprints[piece].Half.X >= footprints[piece].Half.Y;
            var yaw = (longIsX ? MathF.Atan2(-direction.Z, direction.X) : MathF.Atan2(direction.X, direction.Z)) * 180 / MathF.PI;
            layout.Add(new Placement(piece, new Vector2(at.X, at.Z), yaw + ((float)random.NextDouble() - 0.5f) * 60 + (random.Next(2) == 0 ? 180 : 0)));
        }
        var made = SettlementBuilder.Place(_editor, terrain, kit, "Wrecks", pieces, bounds, layout, new SettleOptions(Level: false, Solid, ClearPlants: false, Seed));
        if (made is not null) _editor.Selection.Select((object)made);
        return made;
    }

    /// <summary>What a grown forest is called when the scene had no tree layer to grow it in.</summary>
    public const string GrownForest = "Forest";

    /// <summary>The layer a forest grows into: the selected one with tree brushes, else the first in the scene.</summary>
    public PaintedInstances? TreeLayer =>
        _editor.Selection.Objects.OfType<Entity>().Select(e => e.Get<PaintedInstances>()).FirstOrDefault(p => p is not null && p.Palette.Any(IsPlant))
        ?? _editor.Scenes.Active.All().Select(e => e.Get<PaintedInstances>()).FirstOrDefault(p => p is not null && p.Palette.Any(IsPlant));

    static bool IsPlant(ScatterBrush brush) => brush.Tree is not null || brush.Grows;

    /// <summary>
    /// Grows a forest over the terrain by letting it spread (see <see cref="ForestSimulation"/>), in place of the trees of the tree layer (one is made if the scene has none;
    /// what it holds that isn't a tree stays). Nothing grows in water or on roads. Returns how many plants stand.
    /// </summary>
    public int GrowForest(Geewiz.Terrain terrain)
    {
        var layer = TreeLayer;
        if (layer is null)
        {
            ScatterBrush Brush(string name, string tree, float spacing, float low, float high, float slope) =>
                new() { Name = name, Tree = tree, TreeVariants = 4, Spacing = spacing, MinScale = low, MaxScale = high, MaxSlope = slope, Sink = 0.1f, Tilt = 2 };
            layer = OnLand(TerrainLayout.Trees, GrownForest, e => e.Add(new PaintedInstances
            {
                Palette = [Brush("Pine", "Pine", 4.5f, 0.8f, 1.3f, 38), Brush("Oak", "Oak", 6, 0.8f, 1.2f, 32), Brush("Birch", "Birch", 3.5f, 0.8f, 1.3f, 35), Brush("Bush", "Bush", 1.8f, 0.7f, 1.4f, 42)],
            })).Get<PaintedInstances>()!;
        }
        var trees = Enumerable.Range(0, layer.Palette.Count).Where(i => IsPlant(layer.Palette[i])).ToArray();
        var waters = _editor.Scenes.Active.All().Select(e => e.Get<Water>()).OfType<Water>().Where(w => w.Enabled).ToList();
        var rivers = _editor.Scenes.Active.All().Select(e => e.Get<River>()).OfType<River>().Where(r => r.Enabled).ToList();
        var flowing = FlowingWater.In(_editor.Scenes.Active).Waters;
        var roads = _editor.Scenes.Active.All().Select(e => e.Get<Road>()).OfType<Road>().Where(r => r.Enabled).ToList();
        var ground = new GrowingGround(terrain, waters.Where(w => w is not WaterBody).Select(w => (float?)w.Level).FirstOrDefault());
        // Nor inside buildings, wrecks and other solid things standing about.
        var solid = _editor.Scenes.Active.All().Where(e => e.IsActiveInHierarchy() && e.Get<MeshRenderer>() is { Enabled: true, Model: not null })
            .Select(SceneRenderer.WorldBounds).Where(b => b.Size.X * b.Size.Z > 4).ToList();
        var retained = new ScatterData();
        if (!ReplacePaintedPlants)
            retained.AddRange(layer.Items.Items.Where(t => !t.ForestGenerated && (uint)t.Brush < layer.Palette.Count && IsPlant(layer.Palette[t.Brush])));
        var clearance = layer.Palette.Select(b => Math.Clamp(b.Spacing, .5f, 12)).ToArray();
        bool Open(Vector2 p)
        {
            if (ground.At(p) is not { } g) return false;
            var at = new Vector3(p.X, g.Height, p.Y);
            if (retained.Count > 0)
                foreach (int index in retained.Near(at, 12))
                {
                    var tree = retained.Items[index];
                    float gap = clearance[tree.Brush];
                    if (Vector2.DistanceSquared(p, new(tree.Position.X, tree.Position.Z)) < gap * gap) return false;
                }
            return !waters.Any(w => w is WaterBody body && g.Height < body.Level + 0.2f && body.Contains(at with { Y = body.Level - 0.05f }))
                && !rivers.Any(r => r.Contains(at)) && !FlowingWater.Covers(flowing, at) && !roads.Any(r => r.Contains(at, includeShoulder: true))
                && !solid.Any(b => p.X > b.Center.X - b.Size.X / 2 - 1 && p.X < b.Center.X + b.Size.X / 2 + 1 && p.Y > b.Center.Z - b.Size.Z / 2 - 1 && p.Y < b.Center.Z + b.Size.Z / 2 + 1);
        }
        var grown = ForestSimulation.Grow(ground, [.. trees.Select(i => PlantSpecies.For(layer.Palette[i]))], ForestYears, ForestFounders, Seed, Open);

        var random = new RandomStream((uint)Seed);
        var added = new List<ScatterInstance>(grown.Count);
        foreach (var plant in grown)
        {
            var brush = trees[plant.Species];
            if (ground.At(plant.At) is not { } g) continue;
            var placed = layer.Palette[brush].Place(brush, new Vector3(plant.At.X, g.Height, plant.At.Y), Vector3.UnitY, random);
            var y = terrain.HeightAt(new Vector3(plant.At.X, 0, plant.At.Y)) - layer.Palette[brush].Sink * placed.Scale;
            added.Add(placed with { Position = placed.Position with { Y = y }, Scale = placed.Scale * (0.35f + 0.65f * plant.Grown) });
        }
        var stand = new ScatterData();
        stand.AddRange(added);
        stand.AddRange(retained.Items);
        added = StandCanopy.Bake(stand, layer.Palette).Items.Take(added.Count)
            .Select(t => t with { ForestGenerated = true }).ToList();
        var removed = layer.Items.Items.Where(i => (ReplacePaintedPlants || i.ForestGenerated) && i.Brush >= 0 && i.Brush < layer.Palette.Count && IsPlant(layer.Palette[i.Brush])).ToList();
        NatureTools.EnsureFile(_editor, layer);
        var target = layer;
        void Swap(List<ScatterInstance> add, List<ScatterInstance> remove)
        {
            target.Apply(add, remove);
            target.Save();
            _editor.Scenes.MarkDirty();
        }
        _editor.Undo.Execute("Grow Forest", () => Swap(added, removed), () => Swap(removed, added));
        Seed++;
        Report = $"{added.Count:N0} plants after {ForestYears} years. Kept {retained.Count:N0} painted plants.";
        ReplacePaintedPlants = false;
        return added.Count;
    }

    /// <summary>Sets the scene's grass (one over the terrain is made if there is none) to grow in colonies that spread.</summary>
    public Grass GrowMeadows(Geewiz.Terrain terrain)
    {
        var grass = _editor.Scenes.Active.All().Select(e => e.Get<Grass>()).FirstOrDefault(g => g is not null)
            ?? OnLand(TerrainLayout.Grasses, "Grass", e =>
            {
                e.Transform.Position = terrain.Entity!.Transform.WorldPosition();
                e.Add(new Grass { Area = new Vector2(terrain.Size.X, terrain.Size.Z) });
            }).Get<Grass>()!;
        var before = grass.Clustering;
        var after = GrassClustering;
        _editor.Undo.Execute("Grow Meadows", () => { grass.Clustering = after; _editor.Scenes.MarkDirty(); }, () => { grass.Clustering = before; _editor.Scenes.MarkDirty(); });
        return grass;
    }

    /// <summary>Takes a point out of a path (which keeps at least two).</summary>
    public bool DeletePoint(Spline spline, int index)
    {
        if (spline.Points.Count <= 2 || index < 0 || index >= spline.Points.Count) return false;
        var before = spline.Points.ToList();
        spline.Points.RemoveAt(index);
        RecordPoints(spline, "Delete Path Point", before);
        return true;
    }
}
