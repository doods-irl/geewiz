using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Terrain tab's tool column: which terrain, the steps of making one down the left (see <see cref="TerrainWorkflow"/>), the controls of the one showing, and Back and Next at its foot.
/// What a step mostly needs is in plain sight; the rest is under More.
/// </summary>
[Panel("Terrain Tools", Id = "geewiz.terrain.tools", Zone = DockZone.Floating, Menu = "Window/Terrain Tools", MenuOrder = 30, Width = 440, Height = 700)]
public sealed class TerrainToolsPanel : EditorPanel
{
    static readonly string[] BuildTools = ["Select", "Wall", "Street", "Area"];
    static readonly string[] Brushes = ["Raise", "Lower", "Smooth", "Flatten"];
    static readonly string[] Stamps = ["Mountain", "Mesa", "Crater"];
    static readonly string[] Lines = ["Ridge", "Valley"];
    static readonly string[] WaterTools = ["Select", "Spring", "Draw river", "Add lake"];
    static readonly string[] RoadTools = ["Select", "Find route", "Draw road"];

    readonly MemberEditor _members = new();

    protected override void OnGui(Gui gui)
    {
        var design = TerrainDesign.Of(Editor);
        var terrain = design.Terrain;
        if (terrain is not null)
        {
            var terrains = Editor.Scenes.Active.All().Where(e => e.Get<Terrain>() is not null).ToList();
            if (terrains.Count > 1)
            {
                var index = Math.Max(0, terrains.IndexOf(terrain.Entity!));
                if (gui.Dropdown("Terrain", ref index, terrains.Select(e => e.Name).ToArray())) { Editor.Selection.Select((object)terrains[index]); terrain = terrains[index].Get<Terrain>()!; }
            }
            else gui.Text($"{terrain.Entity!.Name} · {TerrainWorkflow.Distance(terrain.Size.X)} × {TerrainWorkflow.Distance(terrain.Size.Z)}", TextTone.Muted);
            Collect(design, terrain);
        }

        var steps = TerrainWorkflow.Steps;
        var progress = terrain is null ? null : design.Progress(terrain);
        var making = terrain is not null && LivingLandInspector.StateOf(terrain) is { Job: not null, ApplyWhenDone: true };
        var at = TerrainWorkflow.IndexOf(design.Mode);
        using var content = gui.SideNav("terrain", ref at, [.. steps.Select((s, i) => Item(s, i, terrain is not null && !making, progress))]);
        var step = steps[at];
        design.Mode = step.Mode;
        gui.Heading(step.Label);
        gui.Paragraph(step.Goal, TextTone.Muted);
        gui.Space();

        using (gui.ScrollArea("##step" + step.Mode, -FooterHeight))
        {
            if (step.Mode == DesignMode.Start) TerrainStartPage.Draw(gui, Editor, design, terrain);
            else if (terrain is null)
            {
                gui.Paragraph("There is no land yet. The first step makes it.");
                if (gui.Button("Go to Start")) design.Mode = DesignMode.Start;
            }
            else
                switch (step.Mode)
                {
                    case DesignMode.Shape: Shape(gui, design, terrain); break;
                    case DesignMode.Water: Water(gui, design); break;
                    case DesignMode.Roads: Roads(gui, design); break;
                    case DesignMode.Build: Build(gui, design); break;
                    case DesignMode.Paint: Paint(gui, design, terrain); break;
                    case DesignMode.Plants: Plants(gui, design, terrain); break;
                    case DesignMode.Beyond: Beyond(gui, terrain); break;
                    case DesignMode.Finish: Finish(gui, design, terrain, progress!); break;
                }
        }
        if (design.Mode == step.Mode) Footer(gui, design, at, making ? "The land is still being made" : terrain is null ? "Make the land first" : null);
        if (design.Terrain is null) TerrainTools.Active = false;
        else design.SyncBrush();
    }

    const float FooterHeight = 44;

    static NavItem Item(TerrainStep step, int index, bool any, TerrainProgress? progress)
    {
        var note = any ? progress?[step.Mode] : null;
        var tip = step.Goal + (note is not null ? $" So far: {note}." : step.Optional ? " Skip it if you don't want any." : "");
        return new(step.Label, null, !any && index > 0 ? TextTone.Muted : TextTone.Normal, tip, index + 1, note is not null);
    }

    /// <summary>Takes what finished in the background, whichever step is showing: land may be made while another one is worked on.</summary>
    void Collect(TerrainDesign design, Terrain terrain)
    {
        var simulation = TerrainSimulationInspector.StateOf(terrain);
        simulation.Applied = () => { if (simulation.AddLakes) design.AddLakes(terrain); };
        TerrainSimulationInspector.Poll(Editor, terrain, simulation);
        TerrainErosionInspector.Collect(Editor, terrain, TerrainErosionInspector.StateOf(terrain));
        if (LivingLandInspector.Poll(Editor, terrain, LivingLandInspector.StateOf(terrain))) design.Changed();
    }

    /// <summary>Back and Next, by name, so it is always clear what comes after this.</summary>
    static void Footer(Gui gui, TerrainDesign design, int at, string? wait)
    {
        var steps = TerrainWorkflow.Steps;
        gui.Separator();
        if (at > 0)
        {
            if (gui.Button("Back##stepBack")) design.Mode = steps[at - 1].Mode;
            gui.Tooltip(steps[at - 1].Label);
        }
        if (at + 1 >= steps.Count) return;
        if (at > 0) gui.SameLine();
        using (gui.Disabled(wait is not null))
            if (gui.Button($"Next: {steps[at + 1].Label}##stepNext")) design.Mode = steps[at + 1].Mode;
        gui.Tooltip(wait ?? steps[at + 1].Goal);
    }

    void Finish(Gui gui, TerrainDesign design, Terrain terrain, TerrainProgress progress)
    {
        foreach (var check in TerrainWorkflow.Checks(Editor.Scenes.Active, terrain))
        {
            gui.Callout(check.Fine ? check.Good : check.Missing, check.Fine ? TextTone.Success : TextTone.Warning);
            if (check.Fine || check.Fix is null) continue;
            if (gui.Button(check.Fix)) { check.Mend?.Invoke(Editor, terrain); design.Changed(); }
        }
        gui.Space();
        if (gui.Section("What you have made"))
            using (gui.Table("##made", 2))
                foreach (var step in TerrainWorkflow.Steps)
                {
                    if (step.Mode == DesignMode.Finish) continue;
                    gui.NextCell();
                    gui.Text(step.Label, TextTone.Muted);
                    gui.NextCell();
                    gui.Paragraph(progress[step.Mode] ?? (step.Optional ? "none" : "not done yet"));
                }
        if (gui.Section("Light and air"))
        {
            gui.Paragraph("A clear afternoon: sun, sky, clouds and haze that suit open country. Replaces the scene's own sky, fog and sun settings.", TextTone.Muted);
            if (gui.Button("Use Natural Light##finishLight")) LivingLandDressing.Light(Editor);
        }
        gui.Space();
        if (Editor.Commands.Find("play.toggle") is { } play && gui.Button("Play")) play.Execute();
        gui.SameLine();
        if (Editor.Commands.Find("file.save") is { } save && gui.Button("Save")) save.Execute();
        gui.SameLine();
        if (Editor.Commands.Find("workspace.scene") is { } scene && gui.Button("Open in Scene")) scene.Execute();
        gui.Tooltip("Carry on in the Scene tab: place a player, models and everything else");
    }

    void Shape(Gui gui, TerrainDesign design, Terrain terrain)
    {
        var shape = design.Shape;
        var brush = shape <= ShapeTool.Flatten && !design.Moving ? (int)shape : -1;
        gui.Text("Brush (drag)", TextTone.Muted);
        gui.NextItemWidth(gui.AvailableWidth);
        if (gui.Segmented("##brush", ref brush, Brushes) && brush >= 0) design.Shape = (ShapeTool)brush;
        if (design.BrushTool && design.Moving) gui.Paragraph("Dragging moves the map. Pick a brush to sculpt.", TextTone.Muted);
        var stamp = shape is >= ShapeTool.Mountain and <= ShapeTool.Crater ? shape - ShapeTool.Mountain : -1;
        gui.Text("Landform (click)", TextTone.Muted);
        gui.NextItemWidth(gui.AvailableWidth);
        if (gui.Segmented("##stamp", ref stamp, Stamps) && stamp >= 0) design.Shape = ShapeTool.Mountain + stamp;
        var line = shape >= ShapeTool.Ridge ? shape - ShapeTool.Ridge : -1;
        gui.Text("Drawn along a line", TextTone.Muted);
        gui.NextItemWidth(gui.AvailableWidth);
        if (gui.Segmented("##line", ref line, Lines) && line >= 0) design.Shape = ShapeTool.Ridge + line;
        gui.Separator();

        if (design.Shape <= ShapeTool.Flatten)
        {
            gui.Slider("Size (m)##brush", ref design.BrushSize, 2, 400);
            var strength = TerrainTools.Strength;
            if (gui.Slider("Strength", ref strength, 0.02f, 1)) TerrainTools.Strength = strength;
            var hardness = TerrainTools.Hardness;
            if (gui.Slider("Hardness", ref hardness, 0, 0.95f)) TerrainTools.Hardness = hardness;
            gui.Tooltip("How sharp the brush's edge is");
        }
        else
        {
            gui.Slider("Reach (m)", ref design.StampWidth, 20, 800);
            gui.Tooltip("How far it spreads to either side");
            gui.Slider(design.Shape is ShapeTool.Valley or ShapeTool.Crater ? "Depth (m)" : "Height (m)", ref design.StampHeight, 2, 300);
            gui.Slider("Ruggedness", ref design.Ruggedness, 0, 1);
            gui.Paragraph(design.Drawing
                ? "Click points along it on the map, then Finish (or double-click the last point)."
                : "Click on the map where it should stand.", TextTone.Muted);
        }
        LineControls(gui, design);
        gui.Space();
        // Weather softens what the brushes and landforms leave, so it comes after them.
        TerrainErosionInspector.Draw(gui, Editor, terrain);
    }

    static void LineControls(Gui gui, TerrainDesign design)
    {
        if (!design.Drawing) return;
        gui.Text($"{design.Pending.Count} point{(design.Pending.Count == 1 ? "" : "s")}", TextTone.Accent);
        using (gui.Disabled(design.Pending.Count < 2))
            if (gui.Button("Finish")) design.Finish();
        gui.SameLine();
        using (gui.Disabled(design.Pending.Count == 0))
        {
            if (gui.Button("Undo Point")) design.Pending.RemoveAt(design.Pending.Count - 1);
            gui.SameLine();
            if (gui.Button("Cancel")) design.Pending.Clear();
        }
    }

    void Paint(Gui gui, TerrainDesign design, Terrain terrain)
    {
        TerrainInspector.DrawAutoPaint(gui, Editor, terrain, open: design.Progress(terrain)[DesignMode.Paint] is null);
        gui.Space();
        gui.Paragraph("Or by hand: pick a kind of ground, then drag.", TextTone.Muted);
        var painting = design.Moving ? 0 : 1;
        gui.NextItemWidth(gui.AvailableWidth);
        if (gui.Segmented("##paintDrag", ref painting, ["Move the view", "Paint"])) design.Moving = painting == 0;
        gui.Slider("Size (m)##brush", ref design.BrushSize, 2, 400);
        var strength = TerrainTools.Strength;
        if (gui.Slider("Strength", ref strength, 0.02f, 1)) TerrainTools.Strength = strength;
        var hardness = TerrainTools.Hardness;
        if (gui.Slider("Hardness", ref hardness, 0, 0.95f)) TerrainTools.Hardness = hardness;
        var layer = TerrainTools.PaintLayer;
        TerrainInspector.DrawLayers(gui, Editor, terrain, _members);
        if (layer != TerrainTools.PaintLayer) design.Moving = false;        // picked something to paint with
    }

    void Water(Gui gui, TerrainDesign design)
    {
        if (design.Terrain is { } rained && gui.Section("Rivers from rain"))
        {
            gui.Paragraph("Rain finds its own way: streams gather, join, cut their beds, fill hollows and run out into the sea.", TextTone.Muted);
            FlowingWaterInspector.Controls(gui, Editor, rained, _members);
        }
        gui.Separator();
        gui.Paragraph("Or place water by hand:", TextTone.Muted);
        var tool = (int)design.Water;
        gui.NextItemWidth(gui.AvailableWidth);
        if (gui.Segmented("##waterTool", ref tool, WaterTools)) design.Water = (WaterTool)tool;
        if (design.Water == WaterTool.Spring)
        {
            gui.Paragraph("Click where water rises. It finds its own way down: filling hollows, meandering on the flat, widening as valleys feed it.", TextTone.Muted);
            gui.Slider("Water", ref design.WaterAmount, 0.2f, 5);
            gui.Tooltip("How much flows: widths and depths follow from it and from how steep and narrow each stretch is");
            gui.Slider("Meander", ref design.Meander, 0, 1);
            gui.Toggle("Make lakes of the hollows", ref design.FillHollows);
            if (gui.Section("More##spring", defaultOpen: false))
            {
                gui.Slider("Source (m)", ref design.SourceWidth, 1, 20);
                gui.Tooltip("How wide the river is where it rises");
                gui.Slider("Depth (m)", ref design.RiverDepth, 0.3f, 10);
                gui.Slider("Branching", ref design.Branching, 0, 1);
                gui.Tooltip("How small a stream still gets a bed of its own where it joins: 0 the main river only. A river reaching the sea over flat ground splits into a delta");
                gui.Slider("Erosion", ref design.Erosion, 0, 1);
                gui.Tooltip("How long the water has worked on the land: gullies cut back, banks round off, fans build where it slows. It changes the terrain");
                gui.Toggle("Cut its channel", ref design.CarveRivers);
            }
            if (design.Report is { } report) gui.Paragraph(report, TextTone.Accent);
        }
        else if (design.Water == WaterTool.River)
        {
            gui.Slider("Width (m)", ref design.RiverWidth, 2, 80);
            gui.Slider("Depth (m)", ref design.RiverDepth, 0.3f, 10);
            gui.Toggle("Cut its channel", ref design.CarveRivers);
            if (design.CarveRivers) gui.Slider("Banks (m)", ref design.RiverBank, 1, 40);
            gui.Paragraph("Click from the source downstream, then Finish (or double-click).", TextTone.Muted);
        }
        else if (design.Water == WaterTool.Lake)
        {
            gui.Slider("Depth (m)", ref design.LakeDepth, 1, 30);
            gui.Paragraph("Click in a hollow to fill it. On open ground a basin is dug.", TextTone.Muted);
        }
        LineControls(gui, design);
        gui.Separator();
        if (gui.Button("Fill Lakes") && design.Terrain is { } land) design.AddLakes(land);
        gui.Tooltip("Fills hollows as far as the rain on their catchments would, and digs a few where water gathers on level ground. Replaces lakes made this way before");
        gui.SameLine();
        gui.Text("wherever rain would collect", TextTone.Muted);
        if (gui.Section("More##lakes", defaultOpen: false))
        {
            gui.Slider("Rainfall", ref design.Rain, 0.05f, 1);
            gui.Slider("Most lakes", ref design.MostLakes, 1, 20);
        }
        gui.Separator();
        List(gui, design, "Rivers", design.Lines());
        List(gui, design, "Lakes and seas", Editor.Scenes.Active.All().Where(e => e.Get<Water>() is not null));
    }

    void Roads(Gui gui, TerrainDesign design)
    {
        var tool = (int)design.Road;
        gui.NextItemWidth(gui.AvailableWidth);
        if (gui.Segmented("##roadTool", ref tool, RoadTools)) design.Road = (RoadTool)tool;
        if (design.Road != RoadTool.Select)
        {
            var routing = design.Road == RoadTool.Route;
            gui.Paragraph(!routing ? "Click along the route, then Finish (or double-click)."
                : design.Pending.Count == 0 ? "Click where the road starts." : "Now click where it should get to.", TextTone.Muted);
            if (gui.Dropdown("Road preset", ref design.RoadPreset, RoadPresets.Names))
                design.RoadWidth = RoadPresets.DefaultWidth(design.RoadPreset);
            gui.Slider("Width (m)", ref design.RoadWidth, 2, 30);
            if (routing)
            {
                gui.Slider("Max grade (%)", ref design.MaxGradePercent, 2, 25);
                gui.Tooltip("The road never climbs more steeply than this; where the ground is steeper it traverses and switches back");
                if (design.Report is { } report) gui.Paragraph(report, TextTone.Accent);
            }
            if (gui.Section("More##road", defaultOpen: false))
            {
                if (routing)
                {
                    gui.Slider("Cut and fill (m)", ref design.Earthworks, 0, 20);
                    gui.Tooltip("How deep it may cut or high it may build up: more goes straighter over bumps");
                }
                gui.Toggle("Shape the land to it", ref design.GradeRoads);
                gui.Tooltip("Off: only the ground right beside the road is eased, just enough that it never comes through");
                gui.Toggle("Join to roads it meets", ref design.JoinRoads);
                gui.Tooltip("An end or a crossing becomes a proper junction; a stretch laid along another road is taken out");
                gui.Slider("Surface fade (m)", ref design.RoadFade, 0, 40);
                gui.Tooltip("Blend the road into the next surface at a shared end or junction. Zero makes a hard seam.");
            }
        }
        LineControls(gui, design);
        gui.Separator();
        if (design.Road == RoadTool.Select)
        {
            if (gui.Button("Connect All Roads")) design.ConnectRoads();
            gui.Tooltip("Mends roads that overlap, cross or stop just short of each other: junctions, squared approaches, bridges over water (one undo step)");
            if (design.Report is { } connected) gui.Paragraph(connected, TextTone.Accent);
        }
        List(gui, design, "Roads", design.Lines());
    }

    void Build(Gui gui, TerrainDesign design)
    {
        var kits = SettlementBuilder.Kits(Editor);
        var kit = design.LoadedKit();
        if (kits.Count > 0)
        {
            var index = Math.Max(0, kits.ToList().IndexOf(design.Kit!));
            if (gui.Dropdown("Kit", ref index, kits.Select(k => Path.GetFileNameWithoutExtension(k)).ToArray())) { design.Kit = kits[index]; kit = design.LoadedKit(); }
        }
        else gui.Paragraph("A kit sorts a folder of models into walls, buildings, props and vehicles.", TextTone.Muted);
        var folders = SettlementBuilder.ModelFolders(Editor);
        if (folders.Count > 0)
        {
            var folder = -1;
            if (gui.FlyoutDropdown("##newKit", "New kit from folder…", ref folder, folders.Select(f => new FlyoutItem(Path.GetDirectoryName(f)?.Replace('\\', '/') ?? "Assets", Path.GetFileName(f))).ToList()) && folder >= 0)
                design.Kit = SettlementBuilder.MakeKit(Editor, folders[folder]) ?? design.Kit;
        }
        if (kit is null) return;
        gui.Separator();

        var tool = (int)design.Build;
        gui.NextItemWidth(gui.AvailableWidth);
        if (gui.Segmented("##buildTool", ref tool, BuildTools)) design.Build = (BuildTool)tool;
        switch (design.Build)
        {
            case BuildTool.Wall:
                gui.Paragraph("Click along the line, then Finish. It stops for roads and water.", TextTone.Muted);
                gui.Toggle("Close the loop", ref design.CloseWall);
                gui.Slider("Gate (m)", ref design.Gate, 0, 30);
                gui.Tooltip("A gap in the middle of the first stretch");
                gui.Slider("Askew", ref design.Jitter, 0, 1);
                WallChoice(gui, design, kit);
                Pieces(gui, design, kit, KitRole.Wall);
                break;
            case BuildTool.Street:
                gui.Paragraph("Click along the street, then Finish. Buildings face it.", TextTone.Muted);
                gui.Toggle("Lay the road", ref design.LayStreet);
                gui.Slider("Street width (m)", ref design.StreetWidth, 3, 20);
                gui.Slider("Setback (m)", ref design.Setback, 0, 20);
                gui.Slider("Spacing (m)", ref design.BuildingGap, 0, 30);
                gui.Tooltip("About how far apart neighbouring buildings stand");
                gui.Toggle("Both sides", ref design.BothSides);
                gui.Slider("Clutter", ref design.ClutterDensity, 0, 2);
                Fronts(gui, design, kit);
                Pieces(gui, design, kit, KitRole.Building);
                Pieces(gui, design, kit, KitRole.Prop);
                break;
            case BuildTool.Area:
                gui.Paragraph("Click round the area's corners, then Finish.", TextTone.Muted);
                gui.Toggle("Wall round it", ref design.WallRound);
                if (design.WallRound) gui.Slider("Gate (m)", ref design.Gate, 0, 30);
                gui.Toggle("In rows", ref design.Orderly);
                gui.Tooltip("Rows squared to the longest side (a military camp); off: where they fit (a shanty town)");
                gui.Slider("Spacing (m)", ref design.BuildingGap, 0, 30);
                gui.Tooltip("About how far apart neighbouring buildings stand");
                gui.Slider("Clutter", ref design.ClutterDensity, 0, 2);
                Fronts(gui, design, kit);
                Pieces(gui, design, kit, KitRole.Building);
                Pieces(gui, design, kit, KitRole.Prop);
                if (design.WallRound) { WallChoice(gui, design, kit); Pieces(gui, design, kit, KitRole.Wall); }
                break;
        }
        if (design.Build != BuildTool.Select && gui.Section("More##build", defaultOpen: false))
        {
            gui.Toggle("Level pads", ref design.LevelPads);
            gui.Toggle("Solid (colliders)", ref design.Solid);
        }
        LineControls(gui, design);
        if (design.Report is { } report) gui.Paragraph(report, TextTone.Accent);

        var road = Editor.Selection.Objects.OfType<Entity>().FirstOrDefault(e => e.Get<Road>() is not null);
        if (road is not null && gui.Button("Strew wrecks along " + road.Name)) design.StrewVehicles(road, 40);
    }

    static readonly string[] FrontNames = ["+Z", "+X", "-Z", "-X"];

    /// <summary>Which way the kit's buildings' fronts face (packs differ), for all of them at once.</summary>
    void Fronts(Gui gui, TerrainDesign design, ModelKit kit)
    {
        var buildings = kit.Of(KitRole.Building).ToList();
        if (buildings.Count == 0) return;
        var most = buildings.GroupBy(p => ((int)MathF.Round(p.FrontYaw / 90) % 4 + 4) % 4).MaxBy(g => g.Count())!.Key;
        if (!gui.Dropdown("Fronts face", ref most, FrontNames) || design.Kit is not { } path) return;
        foreach (var piece in buildings) piece.FrontYaw = most * 90;
        SettlementBuilder.Save(Editor, path, kit);
    }

    static void WallChoice(Gui gui, TerrainDesign design, ModelKit kit)
    {
        var walls = kit.Of(KitRole.Wall).Where(p => p.Use).ToList();
        if (walls.Count < 2) return;
        var (one, _, _) = design.Walls(kit);
        var index = design.WallPiece == TerrainDesign.Mixed ? walls.Count : Math.Max(0, walls.FindIndex(p => one.Count == 1 && p.Model == one[0].Model));
        if (gui.Dropdown("Built of", ref index, walls.Select(p => p.Name).Append("Mixed").ToArray())) design.WallPiece = index == walls.Count ? TerrainDesign.Mixed : walls[index].Model;
    }

    /// <summary>Which of a kit's pieces of a role are used: a section of switches, saved back to the kit file as they're flipped.</summary>
    void Pieces(Gui gui, TerrainDesign design, ModelKit kit, KitRole role)
    {
        var pieces = kit.Of(role).ToList();
        if (!gui.Section($"{role} pieces ({pieces.Count(p => p.Use)} of {pieces.Count})##{role}", defaultOpen: false)) return;
        var changed = false;
        if (gui.Button($"All##{role}")) { foreach (var p in pieces) p.Use = true; changed = true; }
        gui.SameLine();
        if (gui.Button($"None##{role}")) { foreach (var p in pieces) p.Use = false; changed = true; }
        foreach (var piece in pieces)
        {
            var use = piece.Use;
            if (!gui.Toggle(piece.Name + "##" + piece.Model, ref use)) continue;
            piece.Use = use;
            changed = true;
        }
        if (changed && design.Kit is { } path) SettlementBuilder.Save(Editor, path, kit);
    }

    void Plants(Gui gui, TerrainDesign design, Terrain terrain)
    {
        gui.Text("Forest", TextTone.Muted);
        gui.Slider("Density", ref design.ForestFounders, 5, 300);
        gui.Tooltip("How many trees to the square kilometre it begins with. They take root where the ground suits them");
        gui.Slider("Years", ref design.ForestYears, 5, 80);
        gui.Tooltip("How long it spreads by seed, into groves by kind with gaps and clearings: longer closes the stands up");
        if (gui.Button("Grow Forest")) design.GrowForest(terrain);
        gui.Tooltip(design.TreeLayer is { Entity: { } e } ? $"Regrow the simulated forest on {e.Name}" : "Makes a Forest of pine, oak, birch and bush");
        if (gui.Section("More##forest", defaultOpen: false))
        {
            gui.IntField("Seed", ref design.Seed);
            gui.Toggle("Replace painted plants on next growth", ref design.ReplacePaintedPlants);
            gui.Tooltip("Older forests have no origin tags and count as painted. Leave this off to preserve them.");
        }
        gui.Separator();
        gui.Text("Grass", TextTone.Muted);
        gui.Slider("Clustering", ref design.GrassClustering, 0, 1);
        if (gui.Button("Grow Meadows")) design.GrowMeadows(terrain);
        gui.Tooltip("Grass in colonies that spread over damp, gentle ground and thin under trees");
        if (terrain.Entity is { } owner)
        {
            bool grass = owner.Get<Grass>() == null, cover = owner.Get<GroundCover>() == null;
            if (grass || cover)
            {
                var label = terrain.Landscape != null ? "Add regional ground cover" : "Add meadow and ground cover";
                if (gui.Button(label))
                {
                    using var group = Editor.Undo.BeginGroup(label);
                    if (grass) Editor.Scenes.AddComponent(owner, TerrainUnderstory.Meadow(terrain));
                    if (cover) Editor.Scenes.AddComponent(owner, TerrainUnderstory.Floor(terrain));
                }
                gui.Tooltip("Adds missing Grass and Ground Cover components here. Streams flowers, grass, ferns, stones and litter around the camera.");
            }
            if (!owner.SelfAndDescendants().Any(e => e.Get<GroundCover>() is { } plants && plants.Layers.Any(l => l.Kind == CoverKind.Cattails)))
            {
                if (gui.Button("Add Marsh Plants")) SceneCommands.CreateMarsh(Editor, owner);
                gui.Tooltip("Cattails, rushes, sedge, ferns and water lilies on the wet ground beside every river and lake of this terrain. They follow the water when it changes");
            }
            if (!grass && !cover) gui.Paragraph("Edit Grass and Ground Cover on this terrain to adjust density and draw distance.", TextTone.Muted);
        }
        if (design.Report is { } report) gui.Paragraph(report, TextTone.Accent);
    }

    Entity? _listAnchor;

    /// <summary>A list of the scene's rivers, roads or lakes: click one, Cmd/Ctrl-click to add or take away, Shift-click for everything from the last one to this.</summary>
    void List(Gui gui, TerrainDesign design, string heading, IEnumerable<Entity> entities)
    {
        var all = entities.ToList();
        gui.Text($"{heading} ({all.Count})", TextTone.Muted);
        foreach (var entity in all)
        {
            using var id = gui.Id(entity.Id.ToString());
            if (!gui.Selectable(entity.Name, Editor.Selection.Objects.Contains(entity))) continue;
            var from = _listAnchor is not null ? all.IndexOf(_listAnchor) : -1;
            if (gui.Modifiers.HasFlag(KeyModifiers.Shift) && from >= 0)
            {
                var to = all.IndexOf(entity);
                var between = all.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1);
                if (to < from) between.Reverse();
                Editor.Selection.Select(between.Cast<object>().ToList());
                continue;
            }
            if (gui.Modifiers.HasFlag(KeyModifiers.Primary)) Editor.Selection.Toggle(entity);
            else Editor.Selection.Select((object)entity);
            _listAnchor = entity;
        }
        var chosen = Editor.Selection.Objects.OfType<Entity>().Where(all.Contains).ToList();
        if (chosen.Count == 0) return;
        if (gui.Button(chosen.Count == 1 ? "Delete " + chosen[0].Name : $"Delete {chosen.Count} selected")) Editor.Scenes.Delete(chosen);
        if (chosen.Count == 1 && chosen[0].Get<Spline>() is not null)
            gui.Paragraph("Drag its points on the map. Delete removes the one under the pointer. Its other settings are in the Scene tab's Inspector.", TextTone.Muted);
    }

    static readonly string[] Geographies = ["Like the terrain", "Mountains", "Hills", "Plains", "Mesas", "Coast"];
    float _mend = 60;

    void Beyond(Gui gui, Terrain terrain)
    {
        var all = ReflectionInspector.Members(typeof(Terrain)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => _members.Draw(gui, Editor, terrain, all[name], min: min, max: max);

        Field(nameof(Terrain.ContinueBeyondEdges));
        if (!terrain.ContinueBeyondEdges) gui.Paragraph("Carry the land on to the horizon, joined to this terrain.", TextTone.Muted);
        else if (terrain.Landscape is { } landscape)
        {
            gui.Paragraph("The horizon follows the baked region. Change its relief and location in Start, under More ways to make land.", TextTone.Muted);
            Field(nameof(Terrain.BeyondDistance), 100, landscape.Province.Span * .5f);
        }
        else
        {
            var kind = (int)terrain.BeyondGeography;
            if (gui.Dropdown("Geography", ref kind, Geographies))
            {
                var before = terrain.BeyondGeography;
                var after = (LandGeography)kind;
                Editor.Undo.Execute("Change Geography", () => { terrain.BeyondGeography = after; Editor.Scenes.MarkDirty(); }, () => { terrain.BeyondGeography = before; Editor.Scenes.MarkDirty(); });
            }
            if (terrain.BeyondGeography != LandGeography.LikeTheTerrain)
            {
                Field(nameof(Terrain.BeyondRelief), 0, 2000);
                gui.Tooltip("How tall its features are, in metres. 0: about as tall as this terrain");
                Field(nameof(Terrain.BeyondFeature), 300, 12000);
                gui.Tooltip("How wide a mountain, hill or mesa is, in metres");
                Field(nameof(Terrain.BeyondDirection), -180, 180);
                gui.Tooltip("Which way the ranges run, or which way the sea lies");
                Field(nameof(Terrain.BeyondSeed), 1, 999);
            }
            if (gui.Section("More##beyond", defaultOpen: false))
            {
                Field(nameof(Terrain.BeyondVariation), 0, 1);
                Field(nameof(Terrain.BeyondDetail), 0, 20000);
                gui.Tooltip("How far past the edges the land keeps its full shape; over the same distance again it sinks away");
                Field(nameof(Terrain.BeyondFarRelief), 0, 1);
                gui.Tooltip("How much relief is left far off: 0 dead flat to the horizon");
                Field(nameof(Terrain.BeyondDistance), 5000, 150000);
                gui.Tooltip("Where the land ends, in metres: the horizon");
            }
            gui.Paragraph("The dimmer land on the map is scenery only. All the Land shows the whole of it.", TextTone.Muted);
        }

        gui.Space();
        if (!gui.Section("Mend the join", defaultOpen: false)) return;
        gui.Slider("Border (m)", ref _mend, 5, MathF.Max(MathF.Min(terrain.Size.X, terrain.Size.Z) * 0.2f, 20));
        if (gui.Button("Mend Edges")) TerrainInspector.Change(Editor, terrain, "Mend Edges", () => TerrainLandforms.MendEdges(terrain, _mend));
        gui.Tooltip("Rebuilds the terrain's border from the land inside it, for land made with a groove round its edge (newly generated land has none)");
    }
}

/// <summary>
/// The Terrain tab's map: the land from above, terrain and what it carries on into. Dragging moves it, unless a brush is
/// picked (then right- or middle-drag does, or Move at the top); a click works the current tool. Scroll zooms; F shows the whole terrain. Double-click with no tool looks there in the 3D view.
/// </summary>
[Panel("Terrain Map", Id = "geewiz.terrain.map", Zone = DockZone.Floating, Menu = "Window/Terrain Map", MenuOrder = 31, Width = 700, Height = 700)]
public sealed class TerrainMapPanel : EditorPanel
{
    readonly DesignMap.Picture _picture = new();
    MapFrame _frame;
    (Terrain, Vector3)? _framed, _shown;      // what was brought into view, and how big it was: land made afresh is shown whole again
    bool _contours = true;
    (Entity Entity, int Index, List<Vector3> Before)? _dragging;

    // The left button is down on the map: where it went down, the place that was under it, and whether it has moved far enough to be a drag rather than a click.
    (Vector2 At, Vector2 World, bool Moved)? _press;

    /// <summary>What the map shows now.</summary>
    public MapFrame Frame => _frame;

    protected override void OnGui(Gui gui)
    {
        var design = TerrainDesign.Of(Editor);
        if (design.Terrain is not { Entity: { } entity } terrain)
        {
            gui.Paragraph("Your land will be drawn here. Pick a kind of land on the left, then press Make This Land.", TextTone.Muted);
            return;
        }
        // On first showing a terrain: select it (so its brush works in the 3D view too) and bring that view's camera to it.
        var whole = (terrain, terrain.Size);
        if (_shown != whole)
        {
            _shown = whole;
            if (!Editor.Selection.Objects.OfType<Entity>().Any(e => e.Get<Terrain>() is not null)) Editor.Selection.Select((object)entity);
            if (Editor.Panels.OpenPanels.OfType<SceneViewPanel>().FirstOrDefault() is { } view) view.FrameSelected();
            else _shown = null;   // the 3D view isn't there yet: try again
        }

        var wholeTerrain = gui.Button("Terrain");
        gui.SameLine();
        var wholeLand = false;
        if (terrain.ContinueBeyondEdges) { wholeLand = gui.Button("All the Land"); gui.SameLine(); }
        gui.Toggle("Contours", ref _contours);
        if (design.BrushTool)
        {
            var drag = design.Moving ? 0 : 1;
            gui.SameLine();
            gui.NextItemWidth(170);
            if (gui.Segmented("##mapDrag", ref drag, ["Move", design.Mode == DesignMode.Paint ? "Paint" : design.Shape.ToString()])) design.Moving = drag == 0;
            gui.Tooltip("What dragging on the map does. While a brush is on, right-drag, middle-drag or Space and drag still move the map");
        }

        var available = gui.AvailableSize;
        var height = MathF.Max(available.Y - 4, 120);
        var size = gui.Canvas("##terrainDesignMap", height);
        var input = gui.CanvasInteraction;

        var middle = entity.Transform.WorldPosition();
        var centre = new Vector2(middle.X, middle.Z);
        if (_framed != whole || _frame.MetresPerPixel <= 0 || wholeTerrain || input.Keys.HasFlag(CanvasKeys.Frame))
        {
            _frame = MapFrame.Showing(centre, MathF.Max(terrain.Size.X, terrain.Size.Z) * 1.25f, size);
            _framed = whole;
        }
        if (wholeLand) _frame = MapFrame.Showing(centre, terrain.Beyond.Extent * 2, size);
        _frame = _frame with { Size = size };

        Handle(design, input);
        DesignMap.Update(_picture, Editor.Scenes.Active, _frame, _contours);
        Draw(gui, design, terrain, input);
    }

    /// <summary>Pans, zooms and works the tool from the pointer.</summary>
    void Handle(TerrainDesign design, CanvasInput input)
    {
        if (input.Hovered && input.Scroll != 0) _frame = _frame.Zoomed(MathF.Pow(0.85f, input.Scroll), input.MousePosition);
        if (input.MiddleDown || input.RightDown || input.LeftDown && input.SpaceHeld)
        {
            _frame = _frame with { Centre = _frame.Centre - input.MouseDelta * _frame.MetresPerPixel };
            TerrainTools.Stroke(Editor, null, false, false);
            _press = null;
            return;
        }

        var world = _frame.ToWorld(input.MousePosition);
        if (input.Keys.HasFlag(CanvasKeys.Cancel)) design.Pending.Clear();

        if (design.Brushing)
        {
            design.SyncBrush();
            (Terrain, Vector3)? hover = null;
            if (input.Hovered && design.Terrain is { } terrain)
            {
                var point = design.OnGround(world);
                if (terrain.Contains(point)) hover = (terrain, point);
            }
            TerrainTools.Stroke(Editor, hover, input.LeftDown && !input.SpaceHeld, false);
            _press = null;
            return;
        }

        // Dragging a point of a river or road.
        if (_dragging is { } drag)
        {
            if (drag.Entity.Get<Spline>() is { } spline)
            {
                if (input.LeftDown) design.MovePoint(spline, drag.Index, world);
                else
                {
                    design.RecordPoints(spline, "Move Path Point", drag.Before);
                    if (!drag.Before.SequenceEqual(spline.Points)) design.BedAgain(drag.Entity);
                    _dragging = null;
                }
            }
            else _dragging = null;
            return;
        }

        var under = input.Hovered ? PointUnder(design, input.MousePosition) : null;
        if (input.Keys.HasFlag(CanvasKeys.Delete) && under is { } doomed && doomed.Entity.Get<Spline>() is { } path) design.DeletePoint(path, doomed.Index);

        if (input.LeftDoubleClicked && design.Drawing) { design.Finish(); _press = null; return; }
        if (!input.LeftPressed)
        {
            if (_press is not { } press) return;
            if (!press.Moved && Vector2.Distance(input.MousePosition, press.At) > 4) press.Moved = true;
            if (press.Moved) _frame = _frame with { Centre = _frame.Centre + press.World - _frame.ToWorld(input.MousePosition) };   // the place that was taken hold of stays under the pointer
            _press = input.LeftDown ? press : null;
            if (!input.LeftDown && !press.Moved && !design.BrushTool) design.Click(design.OnGround(press.World));
            return;
        }
        if (design.Pending.Count == 0 && under is { } hit && hit.Entity.Get<Spline>() is { } picked)
        {
            Editor.Selection.Select((object)hit.Entity);
            _dragging = (hit.Entity, hit.Index, picked.Points.ToList());
            return;
        }
        _press = (input.MousePosition, world, false);      // a click if it is let go here, moving the map if it is dragged
    }

    /// <summary>The path point of the mode's rivers or roads within a few pixels of a place on the canvas.</summary>
    (Entity Entity, int Index)? PointUnder(TerrainDesign design, Vector2 at)
    {
        (Entity, int)? best = null;
        var nearest = 9f;
        foreach (var entity in design.Lines())
        {
            var spline = entity.Get<Spline>()!;
            for (var i = 0; i < spline.Points.Count; i++)
            {
                var d = Vector2.Distance(_frame.ToCanvas(spline.WorldPoint(i)), at);
                if (d < nearest) (nearest, best) = (d, (entity, i));
            }
        }
        return best;
    }

    void Draw(Gui gui, TerrainDesign design, Terrain terrain, CanvasInput input)
    {
        if (_picture.Image is { } image)
        {
            // Drawn where the part of the world it shows is now, so panning and zooming stay smooth between redraws.
            var of = _picture.Frame;
            gui.OverlayTexture(image, _frame.ToCanvas(of.ToWorld(Vector2.Zero)), _frame.ToCanvas(of.ToWorld(of.Size)));
        }

        // The terrain's footprint: what can be edited.
        var half = new Vector2(terrain.Size.X, terrain.Size.Z) / 2;
        var world = terrain.Entity!.Transform.WorldMatrix();
        var corners = new[] { new Vector2(-half.X, -half.Y), new Vector2(half.X, -half.Y), new Vector2(half.X, half.Y), new Vector2(-half.X, half.Y) }
            .Select(c => _frame.ToCanvas(Vector3.Transform(new Vector3(c.X, 0, c.Y), world))).ToArray();
        gui.OverlayPolyline(corners, new Vector4(1, 1, 1, 0.55f), closed: true, thickness: 1.2f);

        var scene = Editor.Scenes.Active;
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<Spline>() is not { Points.Count: >= 2 } spline) continue;
            var river = entity.Get<River>();
            var road = entity.Get<Road>();
            if (river is null && road is null) continue;
            var chosen = Editor.Selection.Objects.Contains(entity);
            var samples = Math.Clamp(spline.Spans * 16, 16, 400);
            var line = Enumerable.Range(0, samples + 1).Select(i => _frame.ToCanvas(spline.Evaluate(i / (float)samples))).ToArray();
            var colour = river is not null ? new Vector4(0.3f, 0.72f, 1f, 0.95f) : new Vector4(0.93f, 0.86f, 0.62f, 0.95f);
            var thickness = Math.Clamp((river?.Width ?? road!.Width) / _frame.MetresPerPixel, 2f, 60f);
            if (chosen) gui.OverlayPolyline(line, new Vector4(1, 1, 1, 0.9f), thickness: thickness + 3);
            gui.OverlayPolyline(line, colour, thickness: thickness);
            var editing = river is not null ? design.Mode == DesignMode.Water : design.Mode == DesignMode.Roads;
            if (!editing || !chosen) continue;      // only the one being worked on shows its points: a river system has hundreds
            for (var i = 0; i < spline.Points.Count; i++)
            {
                var at = _frame.ToCanvas(spline.WorldPoint(i));
                gui.OverlayCircle(at, 4.5f, new Vector4(0.06f, 0.07f, 0.08f, 1), filled: true);
                gui.OverlayCircle(at, 4.5f, chosen ? new Vector4(1, 1, 1, 1) : colour, thickness: 1.6f);
            }
        }

        // What stands on the land: each model's footprint, once there's room to see it.
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || entity.Get<MeshRenderer>() is not { Enabled: true, Model: not null } renderer) continue;
            var box = renderer.Mesh().Bounds;
            if (MathF.Max(box.Size.X, box.Size.Z) / _frame.MetresPerPixel < 3) continue;
            var matrix = renderer.DrawMatrix();
            var low = box.Center - box.Size / 2;
            var high = box.Center + box.Size / 2;
            var print = new[] { new Vector3(low.X, 0, low.Z), new Vector3(high.X, 0, low.Z), new Vector3(high.X, 0, high.Z), new Vector3(low.X, 0, high.Z) }
                .Select(c => _frame.ToCanvas(Vector3.Transform(c, matrix))).ToArray();
            if (print.All(c => c.X < 0 || c.Y < 0 || c.X > _frame.Size.X || c.Y > _frame.Size.Y)) continue;
            gui.OverlayQuad(print[0], print[1], print[2], print[3], new Vector4(0.86f, 0.82f, 0.74f, 0.85f));
            gui.OverlayPolyline(print, Editor.Selection.Objects.Contains(entity) || entity.Parent is { } parent && Editor.Selection.Objects.Contains(parent) ? new Vector4(1, 1, 1, 1) : new Vector4(0.1f, 0.08f, 0.06f, 0.9f), closed: true, thickness: 1);
        }

        // The line being drawn, and on to the pointer.
        if (design.Pending.Count > 0)
        {
            var points = design.Pending.Select(p => _frame.ToCanvas(p)).ToList();
            if (input.Hovered) points.Add(input.MousePosition);
            var accent = new Vector4(1f, 0.72f, 0.25f, 1);
            if (design.Mode == DesignMode.Shape)
                gui.OverlayPolyline(points.ToArray(), accent with { W = 0.22f }, thickness: Math.Clamp(design.StampWidth * 2 / _frame.MetresPerPixel, 2, 300));
            gui.OverlayPolyline(points.ToArray(), accent, closed: design.Mode == DesignMode.Build && (design.Build == BuildTool.Area || design.Build == BuildTool.Wall && design.CloseWall), thickness: 2);
            foreach (var p in points.Take(design.Pending.Count)) gui.OverlayCircle(p, 4, accent, filled: true);
        }

        foreach (var entity in scene.All())
            if (entity.IsActiveInHierarchy() && entity.Get<Camera>() is not null)
            {
                var at = _frame.ToCanvas(entity.Transform.WorldPosition());
                var forward = entity.Transform.Forward();
                var way = new Vector2(forward.X, forward.Z);
                way = way.LengthSquared() > 1e-6f ? Vector2.Normalize(way) : -Vector2.UnitY;
                var across = new Vector2(-way.Y, way.X);
                gui.OverlayTriangle(at + way * 11, at - way * 5 + across * 6, at - way * 5 - across * 6, new Vector4(1, 0.45f, 0.3f, 0.95f));
            }

        // What the tool would reach, under the pointer.
        if (input.Hovered)
        {
            var radius = design.Brushing ? design.BrushSize
                : design.Mode == DesignMode.Shape && !design.BrushTool && !design.Drawing ? design.StampWidth : 0;
            if (radius > 0) gui.OverlayCircle(input.MousePosition, radius / _frame.MetresPerPixel, new Vector4(1, 0.78f, 0.3f, 0.95f), thickness: 1.6f);
            var under = design.OnGround(_frame.ToWorld(input.MousePosition));
            var readout = $"{under.X:0}, {under.Z:0} m · {under.Y:0.#} m high";
            gui.OverlayRect(new Vector2(8, 8), new Vector2(18 + gui.MeasureText(readout, 13).X, 28), new Vector4(0, 0, 0, 0.55f), 3);
            gui.OverlayText(new Vector2(13, 10), readout, new Vector4(1, 1, 1, 0.85f), 13);
        }

        var length = DesignMap.ScaleLength(_frame.MetresPerPixel);
        var pixels = length / _frame.MetresPerPixel;
        var from = new Vector2(12, _frame.Size.Y - 16);
        gui.OverlayLine(from, from + new Vector2(pixels, 0), new Vector4(1, 1, 1, 0.9f), 2);
        gui.OverlayLine(from + new Vector2(0, -4), from + new Vector2(0, 4), new Vector4(1, 1, 1, 0.9f), 2);
        gui.OverlayLine(from + new Vector2(pixels, -4), from + new Vector2(pixels, 4), new Vector4(1, 1, 1, 0.9f), 2);
        gui.OverlayText(from + new Vector2(0, -19), length >= 1000 ? $"{length / 1000:0.#} km" : $"{length:0.#} m", new Vector4(1, 1, 1, 0.85f), 13);
    }
}
