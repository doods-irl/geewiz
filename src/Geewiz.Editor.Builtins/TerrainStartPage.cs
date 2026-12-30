using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>What a terrain begins as.</summary>
public enum LandKind { Mountains, Hills, Island, Drylands, Flat, Heightmap }

/// <summary>
/// The Terrain tab's first step: pick a kind of land, say how big, press one button. The four natural kinds are made by <see cref="LivingLand"/>; the rest of its settings, and the other
/// ways of making land, are under More.
/// </summary>
public static class TerrainStartPage
{
    static readonly (string Name, string About)[] Kinds =
    [
        ("Mountains", "Ranges and deep valleys"),
        ("Hills", "Rolling, green and wooded"),
        ("Island", "High ground with sea all round"),
        ("Drylands", "Mesas, sand and dry gullies"),
        ("Flat", "Level ground to shape yourself"),
        ("Heightmap", "The heights from an image"),
    ];

    static readonly string[] Qualities = ["Quick", "Good", "Fine"];
    static readonly (int Resolution, int Finish)[] Made = [(129, 0), (257, 1), (513, 1)];
    static readonly int[] FlatResolutions = [257, 513, 1025];

    static bool Natural(LandKind kind) => kind <= LandKind.Drylands;

    /// <summary>Draws the step. <paramref name="terrain"/> is null in a scene that has none yet: the button makes it.</summary>
    public static void Draw(Gui gui, IEditorContext editor, TerrainDesign design, Terrain? terrain)
    {
        var land = terrain ?? design.Draft;
        var state = LivingLandInspector.StateOf(land);
        var s = state.Settings;
        var running = state.Job is not null;
        var fresh = terrain is null || design.Progress(terrain).Blank;

        using (gui.Disabled(running))
        {
            foreach (var kind in Enum.GetValues<LandKind>())
            {
                if (gui.CanvasButton($"land{kind}", 40, design.Land == kind) && design.Land != kind)
                {
                    design.Land = kind;
                    if (Natural(kind) && s.Start != (LivingLandStart)kind) s = state.Settings = Suited((LivingLandStart)kind, s);
                }
                Card(gui, kind);
            }
            gui.Space();

            if (Natural(design.Land))
            {
                if (s.Start != (LivingLandStart)design.Land) s = state.Settings = Suited((LivingLandStart)design.Land, s);
                var width = s.Width;
                if (gui.Slider("Size (m)##start", ref width, 300, 8000)) s.Width = MathF.Round(width / 50) * 50;
                gui.Tooltip("How far the land stretches along each side");
                var relief = s.Relief;
                if (gui.Slider("Height (m)##start", ref relief, 20, 1500)) s.Relief = relief;
                gui.Tooltip("How much height the land starts with, before rain wears it down");
                var rocks = s.Rocks;
                if (gui.Slider("Rocks##start", ref rocks, 0, 2)) s.Rocks = rocks;
                gui.Tooltip("How much rock the land sheds as it wears down: blocks under the cliffs they fell from, boulders in rivers, crags where the soil is thin. 0 for none");
                var quality = Array.FindIndex(Made, m => m == (s.Resolution, state.Finish));
                gui.Text("Quality", TextTone.Muted);
                gui.NextItemWidth(gui.AvailableWidth);
                if (gui.Segmented("##quality", ref quality, Qualities) && quality >= 0) (s.Resolution, state.Finish) = Made[quality];
                gui.Tooltip("Try a few seeds at Quick, then make the one you like at Good or Fine. Each step takes several times as long as the last");
                var seed = s.Seed;
                gui.NextItemWidth(80);
                if (gui.IntField("Seed##start", ref seed)) s.Seed = seed;
                gui.Tooltip("Every seed is its own land; the same seed gives the same land");
                gui.SameLine();
                if (gui.Button("New Seed##start")) s.Seed = Random.Shared.Next(1, 99999);
                gui.Toggle("Rivers##start", ref state.Rivers);
                gui.SameLine();
                gui.Toggle("Trees##start", ref state.Trees);
                if (design.Land != LandKind.Island)
                {
                    gui.SameLine();
                    gui.Toggle("Horizon##start", ref state.Beyond);
                    gui.Tooltip("Carries the country on past the edges, to look at rather than walk on");
                }
            }
            else
            {
                gui.Slider("Size (m)##start", ref design.PlainWidth, 50, 8000);
                gui.Slider("Height (m)##start", ref design.PlainHeight, 5, 1500);
                gui.Tooltip(design.Land == LandKind.Flat ? "The highest it can be raised to. The ground begins a quarter of the way up, so there is room to dig" : "How high the white of the image stands");
                gui.Text("Quality", TextTone.Muted);
                gui.NextItemWidth(gui.AvailableWidth);
                gui.Segmented("##quality", ref design.PlainQuality, Qualities);
                gui.Tooltip("How fine a shape the ground can hold");
                if (design.Land == LandKind.Heightmap)
                {
                    var name = design.Heightmap is { } path ? Path.GetFileName(path) : null;
                    var slot = gui.Slot("Image", name, AssetSlots.ImageToUse(editor, "Choose or drop an image to use as heights", "Drop the image to use as heights", "Black is low, white is high"));
                    if (slot.Chosen is { } chosen) design.Heightmap = chosen;
                    else if (slot.Cleared) design.Heightmap = null;
                }
            }
        }

        gui.Space();
        if (running)
        {
            gui.Meter("Making it", state.Progress, state.Step);
            if (gui.Button("Cancel##start")) state.Job!.Cancel();
        }
        else if (Natural(design.Land))
        {
            if (gui.Button(fresh ? "Make This Land" : "Try This Land")) {
                design.Changed();     // whether there is work to lose has to be right at this moment
                MakeNatural(editor, design, terrain, terrain is null || design.Progress(terrain).Blank);
            }
            gui.Tooltip(fresh ? "Runs in the background. The land appears when it is done" : "Runs in the background and shows it here. Your land is not changed until you say so");
            if (!fresh && state.Result is not null && state.Used != state.Runs) Offer(gui, editor, terrain!, state);
        }
        else
        {
            using (gui.Disabled(design.Land == LandKind.Heightmap && design.Heightmap is null))
                if (gui.Button(fresh ? "Make This Land" : "Replace the Ground")) MakePlain(editor, design, terrain);
            if (!fresh) gui.Tooltip("Replaces this terrain's ground (Undo brings it back). Rivers, roads and plants stay where they are");
        }
        if (state.Report is { } report && !running) gui.Paragraph(report, TextTone.Muted);

        if (terrain is null || !gui.Section("More ways to make land##start", defaultOpen: false)) return;
        gui.Paragraph("Every setting there is. Living Land is what the kinds above are made with.", TextTone.Muted);
        LivingLandInspector.Draw(gui, editor, terrain);
        var simulation = TerrainSimulationInspector.StateOf(terrain);
        TerrainSimulationInspector.Draw(gui, editor, terrain);
        gui.Toggle("Lakes after Simulate, where water collects", ref simulation.AddLakes);
    }

    /// <summary>Settings that suit a kind of land, keeping how big and how fine it was to be.</summary>
    static LivingLandSettings Suited(LivingLandStart start, LivingLandSettings was)
    {
        var s = LivingLandSettings.For(start, was.Seed);
        (s.Resolution, s.Width, s.Rocks) = (was.Resolution, was.Width, was.Rocks);
        return s;
    }

    /// <summary>A result for land that already has something on it: shown, and used only when asked.</summary>
    static void Offer(Gui gui, IEditorContext editor, Terrain terrain, LivingLandInspector.State state)
    {
        var (min, max) = TerrainMap.Fit(gui.Canvas("##startPreview", 200), state.Result!.Map.Size);
        gui.OverlayTexture(LivingLandInspector.Preview(state), min, max);
        if (gui.Button("Use This Land")) LivingLandInspector.Apply(editor, terrain, state);
        gui.Tooltip("Replaces this terrain's ground, and any rivers and plants made with it before (Undo brings them back)");
        gui.SameLine();
        if (gui.Button("Add Beside")) LivingLandInspector.AddAsNew(editor, terrain, state);
        gui.Tooltip("Makes another terrain next to this one, which stays as it is");
    }

    /// <summary>Starts making a natural land. On blank ground there is nothing to lose, so it goes straight on when it is done.</summary>
    public static void MakeNatural(IEditorContext editor, TerrainDesign design, Terrain? terrain, bool fresh)
    {
        var land = terrain ?? Place(editor, design);
        var state = LivingLandInspector.StateOf(land);
        LivingLandInspector.Start(land, state, editor.Project.Root ?? Textures.ProjectRoot);
        state.ApplyWhenDone = fresh;
    }

    /// <summary>Makes level ground, or ground from an image, as one undo step.</summary>
    public static void MakePlain(IEditorContext editor, TerrainDesign design, Terrain? terrain)
    {
        Texture? image = null;
        if (design.Land == LandKind.Heightmap && (design.Heightmap is not { } path || (image = Textures.Load(path)) is null)) return;
        void Lay(Terrain land)
        {
            land.Size = new Vector3(design.PlainWidth, design.PlainHeight, design.PlainWidth);
            land.Resolution = FlatResolutions[Math.Clamp(design.PlainQuality, 0, FlatResolutions.Length - 1)];
            if (image is not null) land.ImportHeightmap(image);
            else land.Flatten(design.PlainHeight / 4);
        }
        if (terrain is null) { Lay(design.Draft); Place(editor, design); }
        else TerrainInspector.Change(editor, terrain, image is null ? "Make Flat Land" : "Import Heightmap", () => Lay(terrain));
    }

    /// <summary>Puts the terrain being set up into the scene, in the middle of the world.</summary>
    static Terrain Place(IEditorContext editor, TerrainDesign design)
    {
        var land = design.TakeDraft();
        var entity = editor.Scenes.CreateEntity("Terrain", null, e => e.Add(land));
        editor.Selection.Select((object)entity);
        return land;
    }

    // ---------------------------------------------------------------- the cards

    static readonly Vector4 Sky = new(0.36f, 0.5f, 0.62f, 1), Far = new(0.45f, 0.52f, 0.56f, 1);

    /// <summary>A small picture of the kind of land, its name and what it is like, over the button just drawn.</summary>
    static void Card(Gui gui, LandKind kind)
    {
        var (min, max) = (new Vector2(5, 5), new Vector2(57, 35));
        gui.OverlayRect(min, max, Sky, 3);
        void Land(Vector4 colour, params ReadOnlySpan<float> heights)
        {
            // From left to right, each height a share of the picture; drawn as strips, since an outline of peaks isn't convex.
            for (var i = 0; i + 1 < heights.Length; i++)
            {
                float a = min.X + (max.X - min.X) * i / (heights.Length - 1), b = min.X + (max.X - min.X) * (i + 1) / (heights.Length - 1);
                gui.OverlayQuad(new(a, max.Y - heights[i] * 30), new(b, max.Y - heights[i + 1] * 30), new(b, max.Y), new(a, max.Y), colour);
            }
        }
        switch (kind)
        {
            case LandKind.Mountains: Land(Far, .3f, .75f, .45f, .9f, .5f, .7f, .35f); Land(new(.3f, .36f, .3f, 1), .15f, .3f, .6f, .25f, .4f, .2f, .3f); break;
            case LandKind.Hills: Land(new(.42f, .56f, .4f, 1), .4f, .52f, .56f, .48f, .42f, .5f, .55f); Land(new(.29f, .45f, .25f, 1), .22f, .2f, .28f, .36f, .38f, .3f, .2f); break;
            case LandKind.Island: Land(new(.33f, .47f, .27f, 1), .15f, .15f, .4f, .62f, .5f, .15f, .15f); Land(new(.16f, .36f, .52f, 1), .24f, .24f, .24f, .24f); break;
            case LandKind.Drylands: Land(new(.7f, .45f, .3f, 1), .2f, .2f, .65f, .65f, .22f, .22f, .5f, .5f, .2f); Land(new(.82f, .66f, .42f, 1), .2f, .25f, .2f, .14f, .2f); break;
            case LandKind.Flat: Land(new(.36f, .48f, .3f, 1), .32f, .32f); break;
            case LandKind.Heightmap:
                for (var i = 0; i < 6; i++)
                {
                    var shade = .12f + i * .16f;
                    var inset = new Vector2(i * 4.2f, i * 2.4f);
                    gui.OverlayRect(min + inset, max - inset, new Vector4(shade, shade, shade, 1), 3);
                }
                break;
        }
        gui.OverlayText(new Vector2(66, 4), Kinds[(int)kind].Name, new Vector4(1, 1, 1, .94f));
        gui.OverlayText(new Vector2(66, 22), Kinds[(int)kind].About, new Vector4(1, 1, 1, .55f), 13);
    }
}
