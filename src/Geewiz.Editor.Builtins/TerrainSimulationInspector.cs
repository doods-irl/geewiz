using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

/// <summary>What the simulation preview shows: the finished ground, or one of the maps it was worked out from.</summary>
public enum SimulationView { Result, Height, Rivers, Wetness, Sediment, Slope, Soil, Moisture, Temperature, Region, Hardness, Exposure, Sun, Habitat, Canopy }

/// <summary>
/// The "Simulate" section of the Terrain Inspector: land made by simulating erosion rather than by drawing a heightmap. Pick a style, run it on a background
/// job (the editor stays usable, with progress and Cancel), look at the result and the maps it made, and Apply it as one undo step. The settings and the
/// last result belong to each terrain, so two terrains don't share a half-finished run.
/// </summary>
public static class TerrainSimulationInspector
{
    /// <summary>One terrain's settings, run and result.</summary>
    public sealed class State
    {
        /// <summary>Add lakes after a result is applied, and what to run then (the Terrain tab sets both).</summary>
        public bool AddLakes = true;
        public Action? Applied;

        public TerrainStyle Style = TerrainStyle.Hills;
        public TerrainSimulationSettings Settings = TerrainSimulationSettings.For(TerrainStyle.Hills, 1);
        public TerrainMaterialSet Materials = TerrainPresets.Materials(TerrainStyle.Hills);
        public bool Paint = true;
        public SimulationView View;
        public bool Initialised;

        /// <summary>The style chosen (a name in the style library), what is typed to save it under, and how many times its paint rules have been edited (for the preview).</summary>
        public string StyleName = "Hills";
        public string? StyleNameField;
        public int MaterialRevision;

        public Job<TerrainSimulationResult>? Job;
        public volatile float Progress;
        public volatile string Step = "";
        public TerrainSimulationResult? Result;

        // Final detail: the simulation is coarse, the terrain it is applied to can be much finer (built tile by tile on a background job).
        public int Output;
        public float DetailAmount = 1;
        public float RiverDepth = 3;
        public Job<TerrainDetailResult>? DetailJob;

        // Reworking one region of the terrain: where (as shares of its width), how big, how long the rain works.
        public float RegionX = .5f, RegionZ = .5f, RegionMetres = 600, RegionRounds = 10;
        public Job<TerrainSimulationResult>? RegionJob;
        public TerrainRegion? Region;
        public Texture? Preview;
        public object? PreviewKey;
        public int Runs;
    }

    static readonly ConditionalWeakTable<Terrain, State> States = [];

    public static State StateOf(Terrain terrain) => States.GetValue(terrain, _ => new());

    static readonly string[] StyleNames = ["Hills", "Mountains", "Canyon desert", "Islands"];
    static readonly int[] Resolutions = [129, 257, 513, 1025];
    static readonly string[] ResolutionNames = ["129 (quick look)", "257", "513", "1025 (large, saved as tiles)"];
    static readonly int[] OutputResolutions = [0, 1025, 2049, 4097];
    static readonly string[] OutputNames = ["Same as the simulation", "1025", "2049", "4097 (very large)"];
    static readonly string[] ViewNames = ["Result", "Height", "Rivers and lakes", "Wetness", "Sediment", "Slope", "Soil depth", "Rainfall", "Temperature", "Region and playable area", "Rock hardness", "Exposed rock", "Sun exposure", "Plant habitat", "Tree canopy"];

    // Preserve contrast across kilometre-scale windows. The default scene fog targets much shorter views.
    public static float RegionalFogScale(Vector3 size) => Math.Clamp(9000 / Math.Max(1,Math.Max(size.X,size.Z)),1,6);

    static void DrawProvince(Gui gui, TerrainSimulationSettings s)
    {
        bool enabled = s.Province != null;
        if (gui.Toggle("Regional landscape", ref enabled))
        {
            bool coast = s.Style == TerrainStyle.Islands;
            s.Province = enabled ? new TerrainProvince { Island = coast, Relief = coast ? 210 : 1750,
                IslandRadius = s.Size.X * .42f, Seed = s.Seed } : null;
            if (enabled && !coast) s.Size = new(s.Size.X, Math.Max(700, s.Size.Y), s.Size.Z);
            if (enabled && s.Size.X < 400 && s.Size.Z < 400)
            {
                s.Size = TerrainSimulationSettings.For(coast ? TerrainStyle.Islands : TerrainStyle.Mountains).Size;
                if (coast) s.Province = s.Province! with { IslandRadius = 1050 };
            }
        }
        gui.Tooltip("Bake a playable window in a larger region. Apply also adds cliff blocks, loose rocks, trees and distant terrain.");
        if (s.Province is not { } p || !gui.Section("Regional controls", defaultOpen: false)) return;
        float Slide(string label, float value, float min, float max)
        {
            gui.Slider(label, ref value, min, max);
            return value;
        }
        int scatter = p.ScatterSeed;
        gui.IntField("Placement seed", ref scatter);
        int seed = p.Seed;
        gui.IntField("Region seed", ref seed);
        bool island = p.Island;
        if (gui.Toggle("Island coastline", ref island))
        {
            s.SeaLevel = island ? .18f : 0;
            p = p with { Relief = island ? 210 : 1750 };
            s.Size = new(s.Size.X, island ? 240 : 700, s.Size.Z);
        }
        float span = Slide("Region width (km)", p.Span/1000, 12, 80)*1000;
        var east = Math.Max(0, (span-s.Size.X)*.5f);
        var north = Math.Max(0, (span-s.Size.Z)*.5f);
        p = p with
        {
            ScatterSeed = scatter, Seed = seed, Span = span, Island = island,
            East = Math.Clamp(Slide("East (m)",p.East,-east,east),-east,east),
            North = Math.Clamp(Slide("North (m)",p.North,-north,north),-north,north),
            Relief = Slide(island ? "Island relief (m)" : "Range relief (m)", p.Relief,100,island ? 1200 : 5000),
            IslandRadius = island ? Slide("Island radius (m)",p.IslandRadius,60,6000) : p.IslandRadius
        };
        gui.Paragraph("Run Simulate and choose Region and playable area to see where the window falls. Raise Height if peaks flatten.", TextTone.Muted);
        if (gui.Section("Rock and vegetation", defaultOpen: false))
        {
            bool solid = p.SolidOutcrops;
            gui.Toggle("Solid cliff ledges", ref solid);
            gui.Tooltip("Add collision for exposed bedrock with terrain physics. Loose scree stays decorative.");
            p = p with
            {
                SolidOutcrops = solid,
                LedgeScale = Slide("Ledge scale",p.LedgeScale,.5f,2),
                Strike = Slide("Bed strike (degrees)",p.Strike,-180,180),
                Dip = Slide("Bed dip (degrees)",p.Dip,-45,45),
                BedThickness = Slide("Bed thickness (m)",p.BedThickness,2,150),
                RidgeIncision = p.Island ? p.RidgeIncision : Slide("Ridge incision",p.RidgeIncision,0,1),
                FaultThrow = Slide("Fault throw (m)",p.FaultThrow,-150,150),
                BlockDensity = Slide("Outcrop density",p.BlockDensity,0,1),
                Treeline = Slide("Treeline elevation (m)",p.Treeline,0,5000),
                Vegetation = Slide("Plant density",p.Vegetation,0,2)
            };
        }
        s.Province = p;
    }

    public static void Draw(Gui gui, IEditorContext editor, Terrain terrain)
    {
        if (!gui.Section("Simulate", defaultOpen: false)) return;
        var state = StateOf(terrain);
        if (!state.Initialised)
        {
            if (terrain.Landscape?.Recipe is { } recipe)
            {
                state.Settings = recipe.Clone();
                state.Style = recipe.Style;
                state.StyleName = StyleNames[(int)recipe.Style];
                state.Materials = TerrainPresets.Materials(recipe.Style);
            }
            state.Settings.Size = terrain.Size;
            state.Initialised = true;
        }
        Poll(editor, terrain, state);
        var running = state.Job is { IsDone: false } || state.DetailJob is { IsDone: false } || state.RegionJob is { IsDone: false };
        var s = state.Settings;

        gui.Paragraph("Grows land by simulating rain and rock: valleys, rivers and cliffs appear where water would cut them, and the paint follows from what was made.", TextTone.Muted);

        using (gui.Disabled(running))
        {
            TerrainStyleEditor.DrawPicker(gui, editor, state);
            s = state.Settings;
            DrawProvince(gui, s);
            if (s.Province != null || terrain.Landscape != null)
            {
                if (gui.Button("Use atmospheric distance##regionalFog"))
                {
                    var environment = editor.Scenes.Active.Environment;
                    var before = (environment.Sky,environment.Fog,environment.AtmosphereFogScale);
                    float scale = RegionalFogScale(s.Size);
                    void Set(SkyMode sky, FogMode fog,float thickness)
                    {
                        (environment.Sky,environment.Fog,environment.AtmosphereFogScale) = (sky,fog,thickness);
                        editor.Scenes.MarkDirty();
                    }
                    editor.Undo.Execute("Use atmospheric distance", () => Set(SkyMode.Physical,FogMode.Atmosphere,scale),
                        () => Set(before.Sky,before.Fog,before.AtmosphereFogScale));
                }
                gui.Tooltip("Switch to physical sky with air thickness scaled to the playable area. Adjust fog scale in Environment.");
            }

            var seedValue = s.Seed;
            if (gui.IntField("Seed##sim", ref seedValue)) s.Seed = seedValue;
            gui.Tooltip("Every seed is its own land; the same seed gives the same land");

            var resolution = Math.Max(0, Array.IndexOf(Resolutions, Resolutions.MinBy(r => Math.Abs(r - s.Resolution))));
            if (gui.Dropdown("Detail", ref resolution, ResolutionNames)) s.Resolution = Resolutions[resolution];
            gui.Tooltip("Grid points along a side. More is finer and takes longer: a few seconds for the largest");

            var output = Math.Clamp(state.Output, 0, OutputNames.Length - 1);
            if (gui.Dropdown("Final detail", ref output, OutputNames)) state.Output = output;
            gui.Tooltip("How many points the terrain has when you Apply. Bigger than the simulation's Detail: the land is smoothly enlarged, and small crags, bumps and river beds are added tile by tile on a background job");
            if (OutputResolutions[state.Output] > s.Resolution)
            {
                var amount = state.DetailAmount;
                if (gui.Slider("Fine detail", ref amount, 0, 3)) state.DetailAmount = amount;
                gui.Tooltip("How rough the added detail is: 0 is smooth land, 1 natural crags (steep ground gets the most), more is craggier");
                var riverDepth = state.RiverDepth;
                if (gui.Slider("River bed (m)", ref riverDepth, 0, 20)) state.RiverDepth = riverDepth;
                gui.Tooltip("How deep the biggest rivers are cut into the fine ground along the simulated river paths");
            }

            var width = s.Size.X;
            if (gui.Slider("Size (m)", ref width, 50, 8000)) s.Size = new Vector3(width, s.Size.Y, width);
            gui.Tooltip("How far the land stretches along each side");
            var height = s.Size.Y;
            if (gui.Slider("Height (m)", ref height, 5, 1500)) s.Size = new Vector3(s.Size.X, height, s.Size.Z);
            gui.Tooltip("The difference between the lowest ground and the highest peak");

            var rounds = s.Iterations;
            if (gui.Slider("Erosion rounds", ref rounds, 0, 60)) s.Iterations = rounds;
            gui.Tooltip("How long the rain works. More cuts deeper, more branched valleys; zero keeps the starting shape");
            var cutting = s.Erodibility;
            if (gui.Slider("River cutting", ref cutting, 0.1f, 6)) s.Erodibility = cutting;
            gui.Tooltip("How easily rivers cut the rock: higher makes deep valleys and sharp ridges");
            var rain = s.Rain;
            if (gui.Slider("Rain", ref rain, 0.2f, 3)) s.Rain = rain;
            gui.Tooltip("How wet it is. Wetter land has more and bigger rivers");
            var wind = s.WindDegrees;
            if (gui.Slider("Wind direction", ref wind, 0, 360)) s.WindDegrees = wind;
            gui.Tooltip("Which way the wind blows: ranges are wet on the side it comes from and dry behind them");
            var sea = s.SeaLevel;
            if (gui.Slider("Sea level", ref sea, 0, 0.6f)) s.SeaLevel = sea;
            gui.Tooltip("How much of the height range is under water");
            gui.Toggle("Paint from the land", ref state.Paint);
            gui.Tooltip("Also paints the ground: rock where it's steep, grass where soil is deep, sand along rivers, snow where it's cold. Off keeps the current paint");
            TerrainStyleEditor.DrawAdvanced(gui, state);
        }

        if (running)
        {
            gui.Text($"{state.Step}  {state.Progress:P0}");
            if (gui.Button("Cancel##simCancel")) { state.Job?.Cancel(); state.DetailJob?.Cancel(); state.RegionJob?.Cancel(); }
        }
        else
        {
            if (gui.Button("Simulate##simRun")) Start(state);
            gui.Tooltip("Runs in the background; you can keep working");
            gui.SameLine();
            if (gui.Button("Random Seed##simSeed")) s.Seed = Random.Shared.Next(1, 99999);
            gui.Tooltip("Tries another land: the same seed always gives the same land");
        }

        if (state.Result is { } result)
        {
            var view = (int)state.View;
            if (result.Landscape is { } land)
            {
                gui.Text($"{land.Blocks.Length:N0} rocks, {land.Trees.Length:N0} trees");
                if (land.Province.Island) gui.Paragraph($"For the sea, place a Water surface {result.SeaLevel*result.Size.Y:F1} m above the terrain base.", TextTone.Muted);
            }
            else if (view >= (int)SimulationView.Region) state.View = (SimulationView)(view = 0);
            if (gui.Dropdown("Show", ref view, result.Landscape == null ? ViewNames[..(int)SimulationView.Region] : ViewNames)) state.View = (SimulationView)view;
            var box = gui.Canvas("##simPreview", 160);
            var (min, max) = TerrainMap.Fit(box, result.Size);
            gui.OverlayTexture(Preview(state), min, max);
            gui.OverlayRect(min, max, new Vector4(1, 1, 1, 0.25f), thickness: 1);

            using (gui.Disabled(running))
            {
                if (gui.Button("Apply##simApply")) Apply(editor, terrain, state);
                gui.Tooltip(state.Paint ? "Replaces the ground and its paint with this (one undo step)" : "Replaces the ground with this (one undo step); the paint is left as it is");
            }
            gui.Text($"{result.Resolution} × {result.Resolution} points, {result.Size.X:0} m wide, {result.Size.Y:0} m tall", TextTone.Muted);
            if (result.Resolution > Terrain.MaxResolution) gui.Text($"A terrain holds {Terrain.MaxResolution} points a side, so this is sampled down.", TextTone.Muted);
        }

        using (gui.Disabled(running)) TerrainStyleEditor.DrawMaterials(gui, state);
        using (gui.Disabled(running)) TerrainStyleEditor.DrawSave(gui, editor, state);

        DrawRegion(gui, editor, terrain, state, running);
    }

    /// <summary>Takes whatever has finished: a result to look at, the fine ground or a reworked region.</summary>
    public static void Poll(IEditorContext editor, Terrain terrain, State state)
    {
        Collect(state);
        CollectDetail(editor, terrain, state);
        CollectRegion(editor, terrain, state);
    }

    // ---------------------------------------------------------------- reworking a region

    static void DrawRegion(Gui gui, IEditorContext editor, Terrain terrain, State state, bool running)
    {
        gui.Separator();
        gui.Text("Rework a region", TextTone.Accent);
        gui.Paragraph("Runs the erosion again on one square of this terrain, with the land around it as its fixed edge; the rest is left alone.", TextTone.Muted);

        var box = gui.Canvas("##regionMap", 130);
        var (min, max) = TerrainMap.Fit(box, terrain.Size);
        gui.OverlayTexture(TerrainMap.Image(terrain, MapView.Both), min, max);
        gui.OverlayRect(min, max, new Vector4(1, 1, 1, 0.25f), thickness: 1);
        // The square that will be reworked, and the window around it where the change fades out.
        var half = state.RegionMetres / 2 / MathF.Max(terrain.Size.X, 1);
        var span = max - min;
        var core0 = min + span * new Vector2(Math.Max(0, state.RegionX - half), Math.Max(0, state.RegionZ - half));
        var core1 = min + span * new Vector2(Math.Min(1, state.RegionX + half), Math.Min(1, state.RegionZ + half));
        gui.OverlayRect(core0, core1, new Vector4(1, 0.85f, 0.25f, 1), thickness: 2);

        using (gui.Disabled(running))
        {
            var x = state.RegionX * 100;
            if (gui.Slider("Region across (%)", ref x, 0, 100)) state.RegionX = x / 100;
            var z = state.RegionZ * 100;
            if (gui.Slider("Region down (%)", ref z, 0, 100)) state.RegionZ = z / 100;
            var metres = state.RegionMetres;
            var most = MathF.Max(terrain.Size.X * .66f, TerrainRegion.MinCells * terrain.CellSize.X);
            if (gui.Slider("Region size (m)", ref metres, TerrainRegion.MinCells * terrain.CellSize.X, most)) state.RegionMetres = metres;
            gui.Tooltip("The width of the square that is fully reworked; the change fades out over a margin of a quarter of it on each side");
            var rounds = state.RegionRounds;
            if (gui.Slider("Rounds##region", ref rounds, 1, 40)) state.RegionRounds = rounds;
            gui.Tooltip("How long the rain works on the region. Each round wears it a little more; the land is already eroded, so a few is plenty");
            if (gui.Button("Rework Region##regionRun")) StartRegion(terrain, state);
            gui.Tooltip(state.Paint ? "Runs the erosion again here and repaints it (one undo step); settings above (style, rain, river cutting) apply" : "Runs the erosion again here (one undo step); the paint is left as it is");
        }
    }

    /// <summary>Reads the ground for the chosen square and starts the simulation on a background job.</summary>
    public static void StartRegion(Terrain terrain, State state)
    {
        if (state.RegionJob is { IsDone: false }) return;
        var template = Clone(state.Settings);
        template.Iterations = (int)state.RegionRounds;
        var region = TerrainRegion.Prepare(terrain, (state.RegionX - .5f) * terrain.Size.X, (state.RegionZ - .5f) * terrain.Size.Z, state.RegionMetres, template);
        state.Region = region;
        state.Progress = 0;
        state.Step = "Reworking the region";
        state.RegionJob = Jobs.Run(token => region.Run((p, step) => { state.Progress = p; state.Step = step; }, token));
    }

    /// <summary>Puts a finished region on the terrain as one undo step.</summary>
    static void CollectRegion(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.RegionJob is not { IsDone: true } job) return;
        state.RegionJob = null;
        var region = state.Region;
        state.Region = null;
        if (job.IsFaulted) { Core.Log.Error($"Reworking the region failed: {job.Error?.Message}"); return; }
        if (job.IsCanceled || region is null) return;
        TerrainInspector.Change(editor, terrain, "Rework Terrain Region", () => region.Apply(terrain, job.Result, state.Paint ? state.Materials : null));
    }

    // ---------------------------------------------------------------- final detail

    /// <summary>Builds the finer terrain on a background job.</summary>
    static void StartDetail(State state, TerrainSimulationResult result)
    {
        if (state.DetailJob is { IsDone: false }) return;
        var settings = new TerrainDetailSettings { Resolution = OutputResolutions[state.Output], Seed = state.Settings.Seed, Detail = state.DetailAmount, RiverDepth = state.RiverDepth };
        var materials = state.Paint ? state.Materials.Clone() : null; // a copy: the rules can be edited while it builds
        state.Progress = 0;
        state.Step = "Adding detail";
        state.DetailJob = Jobs.Run(token => TerrainDetailer.Build(result, materials, settings, 4, (p, step) => { state.Progress = p; state.Step = step; }, token));
    }

    /// <summary>Puts a finished fine terrain on the terrain as one undo step.</summary>
    static void CollectDetail(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.DetailJob is not { IsDone: true } job) return;
        state.DetailJob = null;
        if (job.IsFaulted) { Core.Log.Error($"Adding detail failed: {job.Error?.Message}"); return; }
        if (job.IsCanceled) return;
        TerrainInspector.Change(editor, terrain, "Simulate Terrain", () => terrain.ApplyDetailed(job.Result));
        state.Applied?.Invoke();
    }

    /// <summary>Starts a run on a background job.</summary>
    public static void Start(State state)
    {
        if (state.Job is { IsDone: false }) return;
        var settings = Clone(state.Settings);
        state.Progress = 0;
        state.Step = "Starting";
        state.Job = Jobs.Run(token => TerrainSimulator.Run(settings, (p, step) => { state.Progress = p; state.Step = step; }, token));
    }

    /// <summary>Takes a finished run's result (done on the main thread, as the editor draws).</summary>
    public static void Collect(State state)
    {
        if (state.Job is not { IsDone: true } job) return;
        state.Job = null;
        if (job.IsFaulted) { Core.Log.Error($"The terrain simulation failed: {job.Error?.Message}"); return; }
        if (job.IsCanceled) return;
        state.Result = job.Result;
        state.Runs++;
    }

    /// <summary>Puts the result on the terrain as one undo step.</summary>
    public static void Apply(IEditorContext editor, Terrain terrain, State state)
    {
        if (state.Result is not { } result) return;
        if (OutputResolutions[Math.Clamp(state.Output, 0, OutputResolutions.Length - 1)] > result.Resolution) { StartDetail(state, result); return; }
        TerrainInspector.Change(editor, terrain, "Simulate Terrain", () => terrain.ApplySimulation(result, state.Paint ? state.Materials : null, applyLayers: true));
        state.Applied?.Invoke();
    }

    static TerrainSimulationSettings Clone(TerrainSimulationSettings s) => s.Clone();

    // ---------------------------------------------------------------- the preview

    static Texture Preview(State state)
    {
        var key = (state.Runs, state.View, state.MaterialRevision);
        if (state.Preview is not null && Equals(state.PreviewKey, key)) return state.Preview;
        var pixels = Pixels(state.Result!, state.Materials, state.View, TerrainMap.Resolution);
        if (state.Preview is null) state.Preview = new Texture("simulation preview", TerrainMap.Resolution, TerrainMap.Resolution, pixels);
        else { Buffer.BlockCopy(pixels, 0, state.Preview.Pixels, 0, pixels.Length); state.Preview.Touch(); }
        state.PreviewKey = key;
        return state.Preview;
    }

    /// <summary>The preview as RGBA bytes, <paramref name="size"/> pixels square, lit like the terrain map.</summary>
    public static byte[] Pixels(TerrainSimulationResult map, TerrainMaterialSet materials, SimulationView view, int size)
    {
        var pixels = new byte[size * size * 4];
        if (view == SimulationView.Region && map.Landscape is { } region)
        {
            var p = region.Province;
            var sampler = new TerrainGeology(p);
            float step = p.Span/size;
            for (int i=0; i<size*size; ++i)
            {
                float x = (i%size+.5f)*step-p.Span*.5f, z = (i/size+.5f)*step-p.Span*.5f;
                float h = sampler.Height(x,z);
                float shade = Math.Clamp(.72f + (sampler.Height(x+step,z+step)-h)/step*.55f,.22f,1);
                float edge = Math.Max(Math.Abs(x-p.East)-map.Size.X*.5f, Math.Abs(z-p.North)-map.Size.Z*.5f);
                var tint = Math.Abs(edge)<step ? new Vector3(255,184,56) :
                    h<map.SeaLevel*map.Size.Y ? new Vector3(47,94,130) :
                    Vector3.Lerp(new(90,136,90), new(240,236,225),Math.Clamp(h/p.Relief,0,1))*shade;
                pixels[4*i]=(byte)tint.X;
                pixels[4*i+1]=(byte)tint.Y;
                pixels[4*i+2]=(byte)tint.Z;
                pixels[4*i+3]=255;
            }
            return pixels;
        }
        var n = map.Resolution;
        var light = Vector3.Normalize(new Vector3(-1f, 1.6f, -1f));
        float[][]? weights = view == SimulationView.Result ? materials.Evaluate(map, size, Math.Max(4, materials.Layers.Count)) : null;
        var tints = materials.Layers.Select(l => new Vector3(l.Color.X, l.Color.Y, l.Color.Z)).ToArray();
        float cellX = map.Size.X / (n - 1), cellZ = map.Size.Z / (n - 1);
        for (var py = 0; py < size; py++)
            for (var px = 0; px < size; px++)
            {
                float gx = (px + .5f) / size * (n - 1), gz = (py + .5f) / size * (n - 1);
                var dx = (map.Height.Sample(gx + 1, gz) - map.Height.Sample(gx - 1, gz)) * map.Size.Y / (2 * cellX);
                var dz = (map.Height.Sample(gx, gz + 1) - map.Height.Sample(gx, gz - 1)) * map.Size.Y / (2 * cellZ);
                var shade = TerrainMap.Shade(dx, dz, light);
                Vector3 colour;
                switch (view)
                {
                    case SimulationView.Result:
                        colour = Vector3.Zero;
                        for (var l = 0; l < weights!.Length && l < tints.Length; l++) colour += tints[l] * weights[l][py * size + px];
                        break;
                    case SimulationView.Height:
                        colour = TerrainMap.HeightColor(map.Height.Sample(gx, gz));
                        break;
                    case SimulationView.Rivers:
                    {
                        var land = TerrainMap.HeightColor(map.Height.Sample(gx, gz)) * .55f;
                        var water = Math.Clamp(Math.Max(map.River.Sample(gx, gz), map.Water.Sample(gx, gz) > 0 ? 1 : 0), 0, 1);
                        colour = Vector3.Lerp(land, new Vector3(.2f, .5f, .9f), water);
                        break;
                    }
                    default:
                    {
                        var (field, low, high) = view switch
                        {
                            SimulationView.Hardness => (map.Mask(TerrainMask.Hardness),0f,1f),
                            SimulationView.Exposure => (map.Mask(TerrainMask.RockExposure),0f,1f),
                            SimulationView.Sun => (map.Mask(TerrainMask.SolarExposure),0f,1f),
                            SimulationView.Canopy => (map.Mask(TerrainMask.Canopy),0f,1f),
                            SimulationView.Habitat => (map.Mask(TerrainMask.Habitat),0f,1f),
                            SimulationView.Wetness => (map.Wetness, 0f, 1f),
                            SimulationView.Sediment => (map.Sediment, 0f, 1f),
                            SimulationView.Slope => (map.Slope, 0f, 60f),
                            SimulationView.Soil => (map.SoilDepth, 0f, 1f),
                            SimulationView.Moisture => (map.Moisture, 0f, 1f),
                            _ => (map.Temperature, -10f, 35f),
                        };
                        var t = Math.Clamp((field.Sample(gx, gz) - low) / (high - low), 0, 1);
                        colour = Vector3.Lerp(new Vector3(.1f, .12f, .25f), new Vector3(.95f, .85f, .4f), t);
                        shade = .6f + (shade - .6f) * .5f;
                        break;
                    }
                }
                var i = (py * size + px) * 4;
                pixels[i] = (byte)Math.Clamp(colour.X * shade * 255, 0, 255);
                pixels[i + 1] = (byte)Math.Clamp(colour.Y * shade * 255, 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(colour.Z * shade * 255, 0, 255);
                pixels[i + 3] = 255;
            }
        return pixels;
    }
}
