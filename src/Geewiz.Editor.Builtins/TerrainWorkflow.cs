using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>One step of making a terrain, in the order they are done.</summary>
/// <param name="Goal">What the step is for, in a line, shown at its top.</param>
/// <param name="Optional">Plenty of finished terrains go without it.</param>
public sealed record TerrainStep(DesignMode Mode, string Label, string Goal, bool Optional = false);

/// <summary>What a scene's terrain has so far: a few words for each step that has something to show, null for one that hasn't.</summary>
public sealed record TerrainProgress(IReadOnlyDictionary<DesignMode, string?> Notes, bool Blank)
{
    public string? this[DesignMode mode] => Notes.GetValueOrDefault(mode);
}

/// <summary>
/// The Terrain tab from start to finish: its steps and how far a terrain has come. Each step works on what the ones before it left: roads follow the finished ground, plants keep off
/// roads and buildings. Nothing is locked, and going back is always all right.
/// </summary>
public static class TerrainWorkflow
{
    public static readonly IReadOnlyList<TerrainStep> Steps =
    [
        new(DesignMode.Start, "Start", "Choose what kind of land to begin with."),
        new(DesignMode.Shape, "Shape", "Raise, lower and carve the land until it has the form you want."),
        new(DesignMode.Water, "Water", "Let rivers run and fill lakes. They follow the shape of the land.", Optional: true),
        new(DesignMode.Roads, "Roads", "Lead roads over the finished ground.", Optional: true),
        new(DesignMode.Build, "Buildings", "Lay out walls, streets and settlements from your own models.", Optional: true),
        new(DesignMode.Paint, "Ground", "Cover the land with grass, rock, sand and snow."),
        new(DesignMode.Plants, "Plants", "Grow forest and meadow. They keep off water, roads and buildings.", Optional: true),
        new(DesignMode.Beyond, "Horizon", "Decide what is seen past the terrain's edges.", Optional: true),
        new(DesignMode.Finish, "Finish", "Check that the land is ready to play on."),
    ];

    public static int IndexOf(DesignMode mode)
    {
        for (var i = 0; i < Steps.Count; i++)
            if (Steps[i].Mode == mode) return i;
        return 0;
    }

    sealed record Ground(int Version, int Layers, float Low, float High, int Covering) { public int Seen = Version; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Terrain, Ground> Grounds = [];

    /// <summary>
    /// The ground's lowest and highest point and how many layers cover some of it. It reads every point, so not again until the ground has changed and then stayed as it is from one
    /// look to the next: never in the middle of a brush stroke. <paramref name="now"/> has it read at once.
    /// </summary>
    static Ground GroundOf(Terrain terrain, bool now)
    {
        if (Grounds.TryGetValue(terrain, out var known) && known.Layers == terrain.Layers.Count)
        {
            if (known.Version == terrain.Version) return known;
            if (!now && known.Seen != terrain.Version) { known.Seen = terrain.Version; return known; }
        }
        var (low, high) = Range(terrain);
        var ground = new Ground(terrain.Version, terrain.Layers.Count, low, high, terrain.Coverage().Take(terrain.Layers.Count).Count(c => c > 0.005f));
        Grounds.AddOrUpdate(terrain, ground);
        return ground;
    }

    /// <summary>What there is of each step's work in the scene. The panel asks now and then, not every frame.</summary>
    /// <param name="now">Whether a change to the ground must be in it already (see <see cref="GroundOf"/>).</param>
    public static TerrainProgress Measure(Scene scene, Terrain terrain, bool now = true)
    {
        var notes = new Dictionary<DesignMode, string?>();
        int rivers = 0, lakes = 0, roads = 0, models = 0, fields = 0;
        long plants = 0, rocks = 0;
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var component in entity.Components)
                switch (component)
                {
                    case River { Enabled: true }: rivers++; break;
                    case Geewiz.Water { Enabled: true }: lakes++; break;
                    case Road { Enabled: true }: roads++; break;
                    case MeshRenderer { Enabled: true, Model: not null }: models++; break;
                    case PaintedInstances { Enabled: true } layer when entity.Name is LivingLandStones.RocksName or LivingLandStones.RubbleName: rocks += layer.Items.Count; break;
                    case PaintedInstances { Enabled: true } layer when entity.Name != LivingLandStones.DeadwoodName: plants += layer.Items.Count; break;
                    case Grass or GroundCover: fields++; break;
                }
        }
        var (_, _, low, high, covering) = GroundOf(terrain, now);
        var level = high - low < 0.01f;
        var blank = level && covering <= 1;

        notes[DesignMode.Start] = $"{Distance(terrain.Size.X)} wide";
        notes[DesignMode.Shape] = level ? null : Together($"{high - low:0} m of relief", rocks > 0 ? $"{rocks:N0} rocks" : null);
        notes[DesignMode.Water] = Together(Count(rivers, "river", "rivers"), Count(lakes, "lake or sea", "lakes and seas"));
        notes[DesignMode.Roads] = Count(roads, "road", "roads");
        notes[DesignMode.Build] = Count(models, "model", "models");
        notes[DesignMode.Paint] = covering > 1 ? $"{covering} kinds of ground" : null;
        notes[DesignMode.Plants] = Together(plants > 0 ? $"{plants:N0} plants" : null, fields > 0 ? "undergrowth" : null);
        notes[DesignMode.Beyond] = terrain.ContinueBeyondEdges ? "goes on to the horizon" : null;
        notes[DesignMode.Finish] = !blank && Checks(scene, terrain).All(c => c.Fine) ? "ready" : null;
        return new(notes, blank);
    }

    static string? Count(int n, string one, string many) => n == 0 ? null : n == 1 ? $"1 {one}" : $"{n:N0} {many}";
    static string? Together(params string?[] parts) => string.Join(", ", parts.Where(p => p is not null)) is { Length: > 0 } all ? all : null;
    public static string Distance(float metres) => metres >= 1000 ? $"{metres / 1000:0.#} km" : $"{metres:0} m";

    /// <summary>The lowest and highest ground. Every point up to 1,025 a side, and evenly spread ones on larger terrains.</summary>
    static (float Low, float High) Range(Terrain terrain)
    {
        var (n, step) = (terrain.Resolution, Math.Max(1, (terrain.Resolution - 1) / 1024));
        var (low, high) = (float.MaxValue, float.MinValue);
        for (var z = 0; z < n; z += step)
            for (var x = 0; x < n; x += step)
            {
                var h = terrain.HeightAtGrid(x, z);
                low = MathF.Min(low, h);
                high = MathF.Max(high, h);
            }
        return (low, high);
    }

    /// <summary>One thing a terrain needs before it can be played on.</summary>
    /// <param name="Fix">What the button that puts it right says, and does; null when the text says what to do.</param>
    public sealed record Check(string Good, string Missing, bool Fine, string? Fix = null, Action<IEditorContext, Terrain>? Mend = null);

    public static IReadOnlyList<Check> Checks(Scene scene, Terrain terrain) =>
    [
        new("There is sunlight", "There is no sun, so the land is dark", scene.Active<Light>().Any(l => l is { Enabled: true, Kind: LightType.Directional }),
            "Use Natural Light", (editor, _) => LivingLandDressing.Light(editor)),
        new("A camera looks at it", "There is no camera to see the game through", scene.Active<Camera>().Any(), "Add a Camera", (editor, land) => AddCamera(editor, land)),
        new("Things can stand on it", "It isn't solid: whatever is put on it falls through", terrain.Collide, "Make It Solid", (editor, land) =>
            editor.Undo.Execute("Make Terrain Solid", () => { land.Collide = true; editor.Scenes.MarkDirty(); }, () => { land.Collide = false; editor.Scenes.MarkDirty(); })),
    ];

    /// <summary>A camera at eye height over the middle of the land, looking level.</summary>
    static void AddCamera(IEditorContext editor, Terrain terrain)
    {
        var at = terrain.Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        at.Y = terrain.HeightAt(at) + 1.7f;
        editor.Scenes.CreateEntity("Main Camera", null, e => { e.Transform.Position = at; e.Add(new Camera()); });
    }
}
