using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>The open project's settings (physics, input, graphics), saved to ProjectSettings/ as they change.</summary>
[Panel("Project Settings", Id = "geewiz.projectSettings", Zone = DockZone.Floating, Menu = "Edit/Project Settings...", MenuOrder = 200, Width = 560, Height = 520)]
public sealed class ProjectSettingsPanel : EditorPanel
{
    static readonly Tab[] Pages = [new("Physics"), new("Input"), new("Graphics"), new("Audio"), new("Platform"), new("Colours")];

    readonly MemberEditor _members = new();
    [Persist] int _page;

    string? _physicsSaved, _inputSaved, _graphicsSaved;
    PhysicsSettings? _physicsWatched;
    InputSettings? _inputWatched;
    GraphicsSettings? _graphicsWatched;
    AudioSettings? _audioWatched;
    string? _audioSaved;
    PlatformSettings? _platformWatched;
    string? _platformSaved;

    /// <summary>Waiting for a key: (action, binding, part of a composite binding; -1 adds a new binding).</summary>
    (InputAction Action, int Binding, int Part)? _listening;

    protected override void OnGui(Gui gui)
    {
        if (Editor.Project.Root is not { } root)
        {
            gui.Paragraph("Open a project to change its settings.", TextTone.Muted);
            return;
        }

        gui.Tabs("##pages", Pages, ref _page, closable: false);
        using (gui.LabelsOnLeft(0.4f))
        {
            if (_page == 0) DrawPhysics(gui);
            else if (_page == 1) DrawInput(gui);
            else if (_page == 2) DrawGraphics(gui);
            else if (_page == 3) DrawAudio(gui);
            else if (_page == 4) DrawPlatform(gui);
            else ColourSettings.Draw(gui, Editor, root);
        }
        SaveChanges(root);
    }

    // ---------------------------------------------------------------- saving

    /// <summary>Saves whichever settings changed (edits, undo, redo), and notices settings replaced by a project switch.</summary>
    void SaveChanges(string root)
    {
        if (!ReferenceEquals(Physics.Settings, _physicsWatched)) (_physicsWatched, _physicsSaved) = (Physics.Settings, Physics.Settings.ToJson());
        if (!ReferenceEquals(Input.Settings, _inputWatched)) (_inputWatched, _inputSaved) = (Input.Settings, Input.Settings.ToJson());

        var physics = Physics.Settings.ToJson();
        if (physics != _physicsSaved) _physicsSaved = Save(() => Physics.Settings.Save(root), PhysicsSettings.File, physics);
        var input = Input.Settings.ToJson();
        if (input != _inputSaved) _inputSaved = Save(() => Input.Settings.Save(root), InputSettings.File, input);
        if (!ReferenceEquals(GraphicsSettings.Current, _graphicsWatched)) (_graphicsWatched, _graphicsSaved) = (GraphicsSettings.Current, GraphicsSettings.Current.ToJson());
        var graphics = GraphicsSettings.Current.ToJson();
        if (graphics != _graphicsSaved) _graphicsSaved = Save(() => GraphicsSettings.Current.Save(root), GraphicsSettings.File, graphics);
        if (!ReferenceEquals(AudioSettings.Current, _audioWatched)) (_audioWatched, _audioSaved) = (AudioSettings.Current, AudioSettings.Current.ToJson());
        var audio = AudioSettings.Current.ToJson();
        if (audio != _audioSaved) _audioSaved = Save(() => AudioSettings.Current.Save(root), AudioSettings.File, audio);
        if (!ReferenceEquals(PlatformSettings.Current, _platformWatched)) (_platformWatched, _platformSaved) = (PlatformSettings.Current, PlatformSettings.Current.ToJson());
        var platform = PlatformSettings.Current.ToJson();
        if (platform != _platformSaved)
        {
            _platformSaved = Save(() => PlatformSettings.Current.Save(root), PlatformSettings.File, platform);
            Platform.Use(null);   // a changed backend or game id: made again when next used
        }
    }

    // ---------------------------------------------------------------- platform services

    /// <summary>Which store, the achievements and leaderboards (the store's own pages must have the same ids), and this computer's progress.</summary>
    void DrawPlatform(Gui gui)
    {
        var settings = PlatformSettings.Current;
        _members.DrawAll(gui, Editor, settings);
        if (settings.Backend == PlatformBackend.Steam && Platform.Name != "Steam")
            gui.Text("Steam isn't running for this game, so progress is kept on this computer (the Console says why: usually steam_api missing from the project's Steam/ folder, or the Steam client not running).", TextTone.Warning);
        if (settings.Backend == PlatformBackend.Steam)
            gui.Paragraph("Steam needs the same achievement ids and leaderboard names in the app's Steamworks settings. Leaderboard scores are whole numbers there.", TextTone.Muted);
        foreach (var problem in PlatformProblems(settings)) gui.Callout(problem, TextTone.Warning);
        if (settings.Backend == PlatformBackend.Steam) DrawSteam(gui, settings);
        gui.Space();
        using (gui.Bold()) gui.Text($"Progress on this computer ({Platform.Name})");
        if (settings.Achievements.Count == 0) gui.Text("No achievements yet: add them above.", TextTone.Muted);
        foreach (var a in Achievements.All)
        {
            var progress = a.Definition.Goal > 0 && !a.Unlocked ? $"  {a.Progress:0.##} / {a.Definition.Goal:0.##}" : "";
            using var id = gui.Id(a.Id.GetHashCode());
            if (gui.Button(a.Unlocked ? "Lock" : "Unlock")) { if (a.Unlocked) Achievements.Reset(a.Id); else Achievements.Unlock(a.Id); }
            gui.Tooltip(a.Unlocked ? "For testing: the player hasn't got it any more" : "For testing: as if the player had earned it");
            gui.SameLine();
            gui.Text($"{(a.Unlocked ? "✓" : "·")} {a.Definition.Name} ({a.Id}){progress}", a.Unlocked ? TextTone.Success : TextTone.Muted);
        }
        if (settings.Achievements.Count > 0 && gui.Button("Lock All Achievements Again##platform")) Achievements.Reset();
        gui.Tooltip("For testing: locks every achievement and clears their progress on this computer.");
        gui.Space();
        gui.Paragraph($"Saved in {PlatformSettings.File}. Code uses the ids: Achievements.Unlock(\"{settings.Achievements.FirstOrDefault()?.Id ?? "FIRST_STEPS"}\").", TextTone.Muted);
    }

    /// <summary>What is wrong with the achievements and leaderboards as they are written down.</summary>
    public static IEnumerable<string> PlatformProblems(PlatformSettings settings)
    {
        foreach (var twice in settings.Achievements.GroupBy(a => a.Id.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) yield return $"{twice.Count()} achievements have the id {twice.Key}: only the first is ever unlocked.";
        foreach (var a in settings.Achievements)
        {
            if (a.Id.Trim().Length == 0) yield return $"The achievement {a.Name} has no id.";
            else if (a.Id.Any(char.IsWhiteSpace)) yield return $"The id \"{a.Id}\" has a space in it: stores don't take those.";
            if (a.Goal <= 0 && a.Stat.Trim().Length > 0) yield return $"{a.Name} counts {a.Stat}, but has no Goal to reach.";
        }
        foreach (var twice in settings.Leaderboards.GroupBy(b => b.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) yield return $"{twice.Count()} leaderboards are called {twice.Key}.";
        foreach (var dlc in settings.Dlc.Where(d => settings.Backend == PlatformBackend.Steam && d.SteamAppId <= 0)) yield return $"{dlc.Name} has no Steam App Id, so Steam can't be asked about it.";
    }

    string? _steamSays, _uploadCommand;

    /// <summary>Whether Steam knows the same achievements, and the files for uploading a build.</summary>
    void DrawSteam(Gui gui, PlatformSettings settings)
    {
        if (Platform.Name == "Steam" && gui.Button("Compare With Steam##platform"))
        {
            var theirs = Platform.Backend.KnownAchievements ?? [];
            var ours = settings.Achievements.Select(a => a.Id).ToList();
            var (missing, extra) = (ours.Except(theirs, StringComparer.Ordinal).ToList(), theirs.Except(ours, StringComparer.Ordinal).ToList());
            _steamSays = missing.Count + extra.Count == 0 ? $"Steam has the same {ours.Count} achievements."
                : string.Join(" ", new[] { missing.Count > 0 ? $"Not on Steam: {string.Join(", ", missing)}." : "", extra.Count > 0 ? $"Only on Steam: {string.Join(", ", extra)}." : "" }.Where(t => t.Length > 0));
        }
        if (_steamSays is not null) gui.Paragraph(_steamSays, TextTone.Muted);
        if (Editor.Project.Root is not { } root) return;
        gui.Space();
        using (gui.Bold()) gui.Text("Uploading a build");
        var build = BuildFolder(root);
        if (SteamUpload.Problem(settings, build) is { } problem) { gui.Paragraph(problem, TextTone.Muted); return; }
        if (gui.Button("Write the Upload Files##platform"))
        {
            try { _uploadCommand = SteamUpload.Write(settings, build, Path.Combine(root, "Builds", "Steam"), $"{Path.GetFileName(build)} {DateTime.Now:yyyy-MM-dd HH:mm}").Command; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Log.Error($"Couldn't write the Steam upload files: {e.Message}"); }
        }
        gui.Tooltip("Makes the script that Valve's steamcmd uploads the last build with. Nothing is sent from here");
        if (_uploadCommand is null) return;
        gui.Paragraph($"In a terminal, with your Steam build account's name: {_uploadCommand}", TextTone.Muted);
        if (gui.Button("Copy the Command##platform")) gui.SetClipboard(_uploadCommand);
    }

    /// <summary>Where Build Game put the last build: the newest folder in Builds with its mark in it.</summary>
    static string BuildFolder(string root)
    {
        var builds = Path.Combine(root, "Builds");
        return (Directory.Exists(builds) ? Directory.EnumerateDirectories(builds).Where(d => File.Exists(Path.Combine(d, ".geewiz-build"))).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault() : null) ?? Path.Combine(builds, "none");
    }

    static string Save(Action save, string file, string json)
    {
        try { save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"Couldn't save {file}: {e.Message}"); }
        return json; // don't retry every frame
    }

    // ---------------------------------------------------------------- physics

    void DrawPhysics(Gui gui)
    {
        var settings = Physics.Settings;
        _members.DrawAll(gui, Editor, settings);
        DrawLayers(gui, settings);
        gui.Space();
        gui.Paragraph($"Saved in {PhysicsSettings.File}. Changes apply the next time you press Play.", TextTone.Muted);
        if (gui.Button("Reset to Defaults##physics"))
        {
            var before = settings.Clone();
            var defaults = new PhysicsSettings();
            Editor.Undo.Execute("Reset Physics Settings", () => CopyPhysics(defaults, settings), () => CopyPhysics(before, settings));
        }
    }

    // ---------------------------------------------------------------- layers

    void ChangePhysics(string name, Action<PhysicsSettings> change, bool merge = false)
    {
        var settings = Physics.Settings;
        var before = settings.Clone();
        change(settings);
        var after = settings.Clone();
        Editor.Undo.Record(new UndoableAction(name, () => CopyPhysics(after, settings), () => CopyPhysics(before, settings)));
        if (!merge) Editor.Undo.BreakMerge();
    }

    /// <summary>Names for layers 1 to 31 (an object is on one of 32, and "Default" is 0), and which pairs of them collide.</summary>
    void DrawLayers(Gui gui, PhysicsSettings settings)
    {
        gui.Space();
        gui.Heading("Layers");
        gui.Paragraph("Each object is on a layer (chosen under its name). Name the ones you use; scripts can too: Layers.Mask(\"Ground\").", TextTone.Muted);
        foreach (var (layer, current) in settings.LayerNames.ToList())
        {
            using var id = gui.Id(layer);
            var name = current;
            gui.NextItemWidth(-60);
            if (gui.TextField($"Layer {layer}##name", ref name, 32) && name != current)
                ChangePhysics("Rename Layer", s => s.LayerNames[layer] = name, merge: true);
            gui.SameLine();
            if (gui.Button("×##remove"))
            {
                ChangePhysics("Remove Layer", s => s.LayerNames.Remove(layer));
                break;
            }
            gui.Tooltip("Remove the name (objects on it stay on layer " + layer + ")");
        }
        if (gui.Button("Add Layer##addLayer") && Enumerable.Range(1, Layers.Count - 1).FirstOrDefault(n => !settings.LayerNames.ContainsKey(n)) is var free and > 0)
            ChangePhysics("Add Layer", s => s.LayerNames[free] = $"Layer {free}");

        // Which pairs collide: a triangle, so each pair is there once. Layers that aren't named aren't listed (they collide with everything unless a script's mask says otherwise).
        var listed = new List<int> { 0 };
        listed.AddRange(settings.LayerNames.Keys);
        if (listed.Count < 2) return;
        gui.Space();
        gui.Heading("Collisions");
        gui.Paragraph("Tick the pairs that collide. Pairs left unticked pass through each other, send no hits and no trigger events.", TextTone.Muted);
        using var table = gui.Table("##layerMatrix", listed.Count + 1);
        gui.NextCell();
        foreach (var column in listed)
        {
            gui.NextCell();
            gui.Text(column.ToString(), TextTone.Muted);
            gui.Tooltip(Layers.Name(column));
        }
        for (var row = 0; row < listed.Count; row++)
        {
            gui.NextCell();
            gui.Text($"{listed[row]}  {Layers.Name(listed[row])}");
            for (var column = 0; column < listed.Count; column++)
            {
                gui.NextCell();
                if (column > row) continue;
                var (a, b) = (listed[row], listed[column]);
                var collides = settings.Collides(a, b);
                if (gui.Toggle($"##c{a}-{b}", ref collides)) ChangePhysics("Change Layer Collision", s => s.SetCollides(a, b, collides));
                gui.Tooltip($"{Layers.Name(a)} and {Layers.Name(b)}: {(collides ? "collide" : "pass through each other")}");
            }
        }
    }

    static void CopyPhysics(PhysicsSettings from, PhysicsSettings to)
    {
        to.Gravity = from.Gravity;
        to.StepsPerSecond = from.StepsPerSecond;
        to.MaxStepsPerFrame = from.MaxStepsPerFrame;
        to.SolverIterations = from.SolverIterations;
        to.LayerNames = new SortedDictionary<int, string>(from.LayerNames);
        to.NoCollision = [.. from.NoCollision.Select(p => p.ToArray())];
    }

    // ---------------------------------------------------------------- graphics

    static readonly string[] CascadeNames = ["1 (one map)", "2", "3", "4"];
    static readonly string[] SkyResolutionNames = ["Quarter (fastest)", "Half", "Full"];
    static readonly string[] FogQualityNames = ["Low (24 steps)", "Medium (40)", "High (64)"];
    static readonly string[] CloudQualityNames = ["Low (48 steps)", "Medium (96)", "High (128)"];
    static readonly string[] FilterNames = ["Low (2 × 2 samples)", "Medium (4 × 4)", "High (6 × 6)"];

    void DrawGraphics(Gui gui)
    {
        var settings = GraphicsSettings.Current;
        gui.Heading("Level of detail");
        gui.Paragraph("Over everything's own settings: turn these down for slower machines, up for a prettier picture.", TextTone.Muted);
        void Scale(string label, float value, Action<GraphicsSettings, float> set, float low, float high, string tip)
        {
            var v = value;
            if (gui.Slider(label, ref v, low, high)) ChangeGraphics("Change " + label, s => set(s, v), merge: true);
            gui.Tooltip(tip);
        }
        Scale("Vegetation distance", settings.VegetationDistance, (s, v) => s.VegetationDistance = v, 0.25f, 3, "How far grass, flowers and ground cover are drawn");
        Scale("Vegetation density", settings.VegetationDensity, (s, v) => s.VegetationDensity = v, 0.1f, 2, "How thick they grow");
        Scale("Tree detail", settings.TreeDetail, (s, v) => s.TreeDetail = v, 0.25f, 4, "How far out trees keep their detail before simpler meshes and billboards");
        Scale("Water detail", settings.WaterDetail, (s, v) => s.WaterDetail = v, 0.25f, 3, "How fine the water surface's grid is");

        gui.Heading("Main light shadows");
        gui.Paragraph("The directional light's shadow is split into cascades: detail levels by distance. Each has the same " +
            "pixels, so near ones are sharp and far ones cover more ground. Neighbours blend into each other.", TextTone.Muted);

        var cascades = settings.CascadeCount - 1;
        if (gui.Dropdown("Cascades", ref cascades, CascadeNames)) ChangeGraphics("Change Shadow Cascades", s => s.ShadowCascades = cascades + 1);

        // Each split as a percentage of the light's shadow distance, kept in order.
        var ends = settings.CascadeEnds();
        for (var i = 0; i < settings.CascadeCount - 1; i++)
        {
            var percent = ends[i] * 100;
            var min = i == 0 ? 1f : ends[i - 1] * 100 + 1;
            var max = 100f - (settings.CascadeCount - 1 - i);
            var index = i;
            if (gui.Slider($"Cascade {i + 1} ends at (%)", ref percent, min, max))
                ChangeGraphics("Change Cascade Split", s => SetSplit(s, index, percent / 100), merge: true);
        }
        DrawCascadeBar(gui, ends);

        var blend = settings.CascadeBlend * 100;
        if (gui.Slider("Blend between cascades (%)", ref blend, 0, 50)) ChangeGraphics("Change Cascade Blend", s => s.CascadeBlend = blend / 100, merge: true);
        gui.Tooltip("How much of each cascade fades into the next, so the change in detail isn't a line");
        var fade = settings.ShadowFadeOut * 100;
        if (gui.Slider("Fade out at the end (%)", ref fade, 0, 50)) ChangeGraphics("Change Shadow Fade", s => s.ShadowFadeOut = fade / 100, merge: true);
        gui.Tooltip("Shadows fade away over this much of the shadow distance instead of stopping at a line");
        var filter = (int)settings.SoftShadowFilter;
        if (gui.Dropdown("Soft shadow quality", ref filter, FilterNames)) ChangeGraphics("Change Soft Shadow Quality", s => s.SoftShadowFilter = (ShadowFilter)filter);
        gui.Tooltip("Samples per pixel for soft shadows. Cascades 3 and 4 always use 2 × 2: detail can't be seen that far away");
        gui.Paragraph("The shadow distance and resolution are on the light (its Shadows settings).", TextTone.Muted);

        gui.Space();
        gui.Heading("Point, spot, area and mesh light shadows");
        var lod = settings.LocalShadowLodDistance;
        if (gui.FloatField("Lower detail beyond (m)", ref lod, 0.5f)) ChangeGraphics("Change Local Shadow LOD", s => s.LocalShadowLodDistance = MathF.Max(0, lod), merge: true);
        gui.Tooltip("Lights farther than this from the camera get half-size shadow maps, and a quarter beyond twice this. 0: always full size");

        gui.Space();
        gui.Heading("Resolution");
        var scale = settings.RenderScale * 100;
        if (gui.Slider("Render scale (%)", ref scale, 25, 100)) ChangeGraphics("Change Render Scale", s => s.RenderScale = scale / 100, merge: true);
        gui.Tooltip("The game is drawn at this share of the window's pixels and stretched to fit: lower is faster, higher is sharper. Applies to a built game and the Game view at Free Aspect");
        var adaptive = settings.AdaptiveResolution;
        if (gui.Toggle("Adapt in built games", ref adaptive)) ChangeGraphics("Change Adaptive Resolution", s => s.AdaptiveResolution = adaptive);
        gui.Tooltip("A built game draws fewer pixels (down to 40% of the window) while it can't keep 60 frames a second, and more again when there's room");
        var hides = settings.OcclusionCulling;
        if (gui.Toggle("Leave out what is hidden", ref hides)) ChangeGraphics("Change Occlusion Culling", s => s.OcclusionCulling = hides);
        gui.Tooltip("Things wholly behind walls, hills and other solid things aren't drawn. They still cast shadows. The Profiler counts them as Hidden behind things");

        gui.Space();
        gui.Heading("Sky and clouds");
        var resolution = (int)settings.SkyResolution;
        if (gui.Dropdown("Sky resolution", ref resolution, SkyResolutionNames)) ChangeGraphics("Change Sky Resolution", s => s.SkyResolution = (SkyResolution)resolution);
        gui.Tooltip("The atmosphere and clouds are worked out at this fraction of the view and smoothly stretched; suns and moons stay sharp");
        var quality = (int)settings.CloudQuality;
        if (gui.Dropdown("Cloud quality", ref quality, CloudQualityNames)) ChangeGraphics("Change Cloud Quality", s => s.CloudQuality = (CloudQuality)quality);
        gui.Tooltip("Samples through the clouds per pixel: more is smoother and less grainy");
        var temporal = settings.TemporalClouds;
        if (gui.Toggle("Temporal clouds", ref temporal)) ChangeGraphics("Change Temporal Clouds", s => s.TemporalClouds = temporal);
        gui.Tooltip("Combine cloud samples across frames to smooth grain. Uses extra video memory at the selected sky resolution.");
        var quarter = settings.LowResolutionReflections;
        if (gui.Toggle("Quarter-resolution water reflections", ref quarter)) ChangeGraphics("Change Water Reflection Resolution", s => s.LowResolutionReflections = quarter);
        gui.Tooltip("Use a quarter of the view width and height instead of half for planar reflections. Best for rippled water.");
        var fogQuality = (int)settings.FogQuality;
        if (gui.Dropdown("Volumetric fog quality", ref fogQuality, FogQualityNames)) ChangeGraphics("Change Fog Quality", s => s.FogQuality = (FogQuality)fogQuality);
        gui.Tooltip("Samples through the fog per pixel (Volume > Volumetric Fog): more makes smoother light shafts");

        gui.Space();
        gui.Paragraph($"Saved in {GraphicsSettings.File}. Changes show straight away.", TextTone.Muted);
        if (gui.Button("Reset to Defaults##graphics")) ChangeGraphics("Reset Graphics Settings", s => s.CopyFrom(new GraphicsSettings()));
    }

    static void SetSplit(GraphicsSettings settings, int index, float value)
    {
        if (index == 0) settings.CascadeSplit1 = value;
        else if (index == 1) settings.CascadeSplit2 = value;
        else settings.CascadeSplit3 = value;
        // Keep the ones after it in order.
        var ends = settings.CascadeEnds();
        (settings.CascadeSplit1, settings.CascadeSplit2, settings.CascadeSplit3) =
            (ends.Length > 1 ? ends[0] : settings.CascadeSplit1, ends.Length > 2 ? ends[1] : settings.CascadeSplit2, ends.Length > 3 ? ends[2] : settings.CascadeSplit3);
    }

    /// <summary>Each cascade's share of the shadow distance, e.g. "1: 0–7%  ·  2: 7–20%  ·  …".</summary>
    static void DrawCascadeBar(Gui gui, float[] ends)
    {
        var start = 0f;
        var parts = new List<string>();
        for (var i = 0; i < ends.Length; i++)
        {
            parts.Add($"{i + 1}: {start * 100:0.#}–{ends[i] * 100:0.#}%");
            start = ends[i];
        }
        gui.Text(string.Join("  ·  ", parts), TextTone.Muted);
        gui.Tooltip("Each cascade's slice of the light's shadow distance, nearest first");
    }

    void ChangeGraphics(string name, Action<GraphicsSettings> change, bool merge = false)
    {
        var settings = GraphicsSettings.Current;
        var before = settings.Clone();
        change(settings);
        var after = settings.Clone();
        Editor.Undo.Record(new UndoableAction(name, () => settings.CopyFrom(after), () => settings.CopyFrom(before)));
        if (!merge) Editor.Undo.BreakMerge();
    }

    // ---------------------------------------------------------------- audio

    void DrawAudio(Gui gui)
    {
        var settings = AudioSettings.Current;
        gui.Paragraph("Every sound plays on a bus; the bus's volume (and mute) applies to all of them. Audio Sources pick their bus; " +
            "scripts can change a bus for the running game with Audio.SetBusVolume(\"Music\", 0.5f).", TextTone.Muted);
        var master = settings.MasterVolume;
        if (gui.Slider("Master volume", ref master, 0, 1)) ChangeAudio("Change Master Volume", s => s.MasterVolume = master, merge: true);

        gui.Space();
        gui.Heading("Buses");
        for (var i = 0; i < settings.Buses.Count; i++)
        {
            using var id = gui.Id(i);
            var bus = settings.Buses[i];
            var index = i;
            var name = bus.Name;
            gui.NextItemWidth(130);
            if (gui.TextField("##name", ref name, 40) && name != bus.Name) ChangeAudio("Rename Bus", s => s.Buses[index].Name = name, merge: true);
            gui.SameLine();
            var volume = bus.Volume;
            gui.NextItemWidth(130);
            if (gui.Slider("##volume", ref volume, 0, 1)) ChangeAudio("Change Bus Volume", s => s.Buses[index].Volume = volume, merge: true);
            gui.SameLine();
            var mute = bus.Mute;
            if (gui.Toggle("Mute", ref mute)) ChangeAudio("Mute Bus", s => s.Buses[index].Mute = mute);
            gui.SameLine();
            if (gui.Button("×##remove"))
            {
                ChangeAudio("Remove Bus", s => s.Buses.RemoveAt(index));
                break;
            }
            gui.Tooltip("Remove this bus (sounds still using its name play at full volume)");
        }
        if (gui.Button("Add Bus")) ChangeAudio("Add Bus", s => s.Buses.Add(new AudioBus { Name = UniqueBusName(s) }));

        gui.Space();
        gui.Paragraph($"Saved in {AudioSettings.File}. Changes apply straight away.", TextTone.Muted);
        if (gui.Button("Reset to Defaults##audio")) ChangeAudio("Reset Audio Settings", s => s.CopyFrom(new AudioSettings()));
    }

    static string UniqueBusName(AudioSettings settings)
    {
        for (var n = 1; ; n++)
            if (settings.Bus($"Bus {n}") is null) return $"Bus {n}";
    }

    void ChangeAudio(string name, Action<AudioSettings> change, bool merge = false)
    {
        var settings = AudioSettings.Current;
        var before = settings.Clone();
        change(settings);
        var after = settings.Clone();
        Editor.Undo.Record(new UndoableAction(name, () => settings.CopyFrom(after), () => settings.CopyFrom(before)));
        if (!merge) Editor.Undo.BreakMerge();
    }

    // ---------------------------------------------------------------- input

    static readonly string[] TypeNames = Enum.GetNames<InputActionType>();

    void DrawInput(Gui gui)
    {
        var settings = Input.Settings;
        gui.Paragraph("Scripts ask for actions by name: Input.Pressed(\"Jump\"), Input.Vector(\"Move\"), Input.Axis(\"Zoom\"). " +
            "Each binding can drive the action; the strongest wins.", TextTone.Muted);
        DrawGamepads(gui, settings);
        if (_listening is not null) Listen(gui);

        if (File.Exists(Controls.File) && !Editor.PlayMode.IsPlaying)
        {
            gui.Paragraph("This computer has a player's own controls for this game (picked in its controls menu). They come before what is set here, while playing.", TextTone.Muted);
            if (gui.Button("Forget Them##controls")) File.Delete(Controls.File);
        }
        if (File.Exists(PlayerSettings.File) && !Editor.PlayMode.IsPlaying)
        {
            gui.Paragraph("This computer has a player's own settings for this game (volumes, subtitles, graphics: picked in its settings menu). They come before the project's, while playing.", TextTone.Muted);
            if (gui.Button("Forget Them##preferences")) File.Delete(PlayerSettings.File);
        }

        for (var i = 0; i < settings.Actions.Count; i++)
        {
            using var id = gui.Id(i);
            if (!DrawAction(gui, settings, settings.Actions[i])) break; // the list changed
        }

        gui.Space();
        if (gui.Button("Add Action")) Change("Add Input Action", s => s.Actions.Add(new InputAction { Name = UniqueName(s, "New Action") }));
        gui.SameLine();
        if (gui.Button("Reset to Defaults##input")) Change("Reset Input Actions", s => s.Actions = InputSettings.Defaults());
        gui.Paragraph($"Saved in {InputSettings.File}; used the next time you press Play.", TextTone.Muted);
    }

    /// <returns>False when the action list changed.</returns>
    bool DrawAction(Gui gui, InputSettings settings, InputAction action)
    {
        var open = gui.Section($"{action.Name}  ({action.Type.ToString().ToLowerInvariant()})##action", out var closed);
        if (closed)
        {
            var index = settings.Actions.IndexOf(action);
            Change($"Remove {action.Name}", s => s.Actions.RemoveAt(index));
            return false;
        }
        if (!open) return true;
        using var indent = gui.Indent();

        var name = action.Name;
        if (gui.TextField("Name", ref name, 64) && name.Trim().Length > 0)
        {
            var index = settings.Actions.IndexOf(action);
            var newName = name.Trim();
            Change("Rename Input Action", s => s.Actions[index].Name = newName, merge: true);
        }
        if (settings.Actions.Count(a => string.Equals(a.Name, action.Name, StringComparison.OrdinalIgnoreCase)) > 1)
            gui.Text("Another action has this name: scripts get the first one.", TextTone.Warning);

        var type = (int)action.Type;
        if (gui.Dropdown("Type", ref type, TypeNames))
        {
            var index = settings.Actions.IndexOf(action);
            Change("Change Input Action Type", s => s.Actions[index].Type = (InputActionType)type);
        }

        var at = settings.Actions.IndexOf(action);
        var groupName = action.Group;
        if (gui.TextField("Group", ref groupName, 40)) Change("Change Input Group", s => s.Actions[at].Group = groupName.Trim(), merge: true);
        gui.Tooltip("What it belongs to, such as On Foot or Driving. Input.OnlyGroup(\"Driving\") switches groups; the same key can do different things in different ones. Empty: always on");
        if (action.Type == InputActionType.Button)
        {
            var toggle = action.Toggle;
            if (gui.Toggle("Stays On", ref toggle)) Change("Change Input Toggle", s => s.Actions[at].Toggle = toggle);
            gui.Tooltip("One press switches it on and the next off, instead of holding it");
        }
        var players = action.CanRebind;
        if (gui.Toggle("Players Can Change It", ref players)) Change("Change Input Rebinding", s => s.Actions[at].CanRebind = players);
        gui.Tooltip("Whether it is in the controls menu");
        gui.Text($"Now: {Input.Describe(action, InputDevices.Frame)}", TextTone.Muted);
        gui.Tooltip("Press its keys to try it");

        for (var b = 0; b < action.Bindings.Count; b++)
        {
            using var bid = gui.Id($"binding{b}");
            if (!DrawBinding(gui, settings, action, b)) return false;
        }
        DrawAddBinding(gui, settings, action);
        return true;
    }

    /// <returns>False when the bindings changed.</returns>
    bool DrawBinding(Gui gui, InputSettings settings, InputAction action, int index)
    {
        var binding = action.Bindings[index];
        var parts = binding.Split('|');
        string[] labels = parts.Length switch { 2 => ["−", "+"], 4 => ["Up", "Down", "Left", "Right"], _ => [""] };
        gui.FieldLabel(parts.Length == 1 ? "Binding" : action.Type == InputActionType.Vector ? "Keys" : "Keys (− / +)");
        for (var p = 0; p < parts.Length; p++)
        {
            gui.SameLine();
            var listening = _listening is { } l && l.Action == action && l.Binding == index && l.Part == p;
            var text = listening ? "press…" : labels[p].Length > 0 ? $"{labels[p]}: {parts[p]}" : parts[p];
            if (gui.Button($"{text}##part{p}"))
            {
                if (InputControls.KindOf(InputControls.Last(parts[p])) == InputControlKind.Button && !parts[p].StartsWith("Mouse ", StringComparison.Ordinal)) StartListening(action, index, p);
                else Log.Info($"{parts[p]} isn't a key: remove this binding and add another to change it.");
            }
            gui.Tooltip("Click, then press a key or gamepad button. Hold Shift, Control, Alt or a bumper with it for both at once");
        }
        gui.SameLine();
        if (gui.Button("×##remove"))
        {
            var actionIndex = settings.Actions.IndexOf(action);
            Change($"Remove {InputControls.Describe(binding)} Binding", s => s.Actions[actionIndex].Bindings.RemoveAt(index));
            return false;
        }
        gui.Tooltip("Remove this binding");
        if (parts.Any(part => !part.Split('+').All(InputControls.Exists))) gui.Text($"\"{binding}\" isn't a control Geewiz knows.", TextTone.Warning);
        else if (!Editor.PlayMode.IsPlaying)
        {
            // The same key twice where both could be on.
            var pad = binding.StartsWith("Gamepad ", StringComparison.Ordinal);
            var which = action.Bindings.Take(index).Count(b => b.StartsWith("Gamepad ", StringComparison.Ordinal) == pad);
            for (var p = 0; p < parts.Length; p++)
                if (Controls.Clashes(new(action.Name, pad ? InputDevice.Gamepad : InputDevice.KeyboardMouse, parts.Length == 1 ? -1 : p, which), parts[p]) is { Count: > 0 } clashes)
                    gui.Text($"{Input.Label(parts[p])} is also {string.Join(" and ", clashes.Select(Controls.Name).Distinct())}.", TextTone.Warning);
        }
        return true;
    }

    void DrawAddBinding(Gui gui, InputSettings settings, InputAction action)
    {
        // What makes sense for the action's type: keys to press, key pairs/quartets, and analog controls.
        var options = new List<(string Label, Action Choose)> { ("Add Binding...", () => { }) };
        options.Add(("Press a key or gamepad button", () => StartListening(action, -1, 0)));
        var actionIndex = settings.Actions.IndexOf(action);
        void Add(string binding) => Change($"Add {InputControls.Describe(binding)} Binding", s => s.Actions[actionIndex].Bindings.Add(binding));
        if (action.Type == InputActionType.Vector)
        {
            options.Add(("Keys for each direction (W/S/A/D)", () => Add("W|S|A|D")));
            options.Add(("Arrow keys", () => Add("Up|Down|Left|Right")));
            foreach (var stick in new[] { InputControls.LeftStick, InputControls.RightStick, InputControls.MouseDelta })
                options.Add((stick, () => Add(stick)));
        }
        else if (action.Type == InputActionType.Axis)
        {
            options.Add(("Two keys, − and + (S/W)", () => Add("S|W")));
            foreach (var axis in InputControls.All.Where(c => InputControls.KindOf(c) == InputControlKind.Axis))
                options.Add((axis, () => Add(axis)));
        }
        else
        {
            foreach (var mouse in new[] { InputControls.MouseLeft, InputControls.MouseRight, InputControls.MouseMiddle, InputControls.MouseBack, InputControls.MouseForward, InputControls.ScrollUp, InputControls.ScrollDown, InputControls.LeftTrigger, InputControls.RightTrigger })
                options.Add((mouse, () => Add(mouse)));
        }

        var choice = 0;
        gui.NextItemWidth(-1);
        if (gui.Dropdown("##addBinding", ref choice, [.. options.Select(o => o.Label)]) && choice > 0) options[choice].Choose();
        if (_listening is { Binding: -1 } l && l.Action == action) gui.Text("Press a key or gamepad button…", TextTone.Success);
    }

    void StartListening(InputAction action, int binding, int part)
    {
        _listening = (action, binding, part);
        _ear = new ControlEar(combinations: true, c => !c.StartsWith("Mouse ", StringComparison.Ordinal) && InputControls.KindOf(c) == InputControlKind.Button || c is InputControls.LeftTrigger or InputControls.RightTrigger);
        InputDevices.Listening = true; // editor shortcuts leave keys alone meanwhile
    }

    ControlEar? _ear;
    InputFrame? _heard;

    void StopListening()
    {
        _ear = null;
        _listening = null;
        InputDevices.Listening = false;
    }

    /// <summary>While listening: the next key or gamepad button pressed becomes the binding (or that part of it).</summary>
    void Listen(Gui gui)
    {
        if (_listening is not { } listening) return;
        gui.Text($"Press a key or gamepad button for {listening.Action.Name}…", TextTone.Success);
        gui.SameLine();
        if (gui.Button("Cancel##listen")) { StopListening(); return; }
        if (ReferenceEquals(_heard, InputDevices.Frame)) return;    // drawn twice in one frame
        _heard = InputDevices.Frame;
        if (_ear?.Hear(_heard) is not { } control) return;

        var actionIndex = Input.Settings.Actions.IndexOf(listening.Action);
        StopListening();
        if (actionIndex < 0) return;
        if (listening.Binding < 0)
        {
            Change($"Add {control} Binding", s => s.Actions[actionIndex].Bindings.Add(control));
            return;
        }
        var bindingIndex = listening.Binding;
        Change($"Bind {control}", s =>
        {
            var parts = s.Actions[actionIndex].Bindings[bindingIndex].Split('|');
            parts[Math.Min(listening.Part, parts.Length - 1)] = control;
            s.Actions[actionIndex].Bindings[bindingIndex] = string.Join('|', parts);
        });
    }

    static string UniqueName(InputSettings settings, string name)
    {
        var candidate = name;
        for (var n = 2; settings.Find(candidate) is not null; n++) candidate = $"{name} {n}";
        return candidate;
    }

    /// <summary>Changes the input settings undoably: the whole set is snapshotted before and after.</summary>
    /// <summary>The plugged-in gamepads by name, and how far a stick must move before it counts.</summary>
    void DrawGamepads(Gui gui, InputSettings settings)
    {
        var pads = InputDevices.Gamepads;
        gui.Text(pads.Count == 0 ? "No gamepad connected (gamepad bindings still work when one is)."
            : string.Join("\n", pads.Select(p => $"Gamepad {p.Slot + 1}: {(p.Name.Length == 0 ? "Unnamed gamepad" : p.Name)}" + (p.Kind == GamepadKind.Generic ? "" : $" ({p.Kind})"))), TextTone.Muted);
        var deadZone = settings.StickDeadZone;
        if (gui.Slider("Stick dead zone", ref deadZone, 0, 0.5f)) Change("Change Stick Dead Zone", s => s.StickDeadZone = deadZone, merge: true);
        gui.Tooltip("How far a stick has to move before it counts. Raise it if a worn stick drifts.");
        var edge = settings.StickEdge;
        if (gui.Slider("Stick edge", ref edge, 0.6f, 1)) Change("Change Stick Edge", s => s.StickEdge = edge, merge: true);
        gui.Tooltip("How far a stick has to go to count as pushed all the way. Lower it for sticks that don't quite get there.");
        var curve = settings.StickCurve;
        if (gui.Slider("Stick curve", ref curve, 0.5f, 3)) Change("Change Stick Curve", s => s.StickCurve = curve, merge: true);
        gui.Tooltip("1: even. More: gentle near the middle, for careful aiming.");
        var twice = settings.DoubleTapSeconds;
        if (gui.Slider("Double tap within", ref twice, 0.1f, 0.8f)) Change("Change Double Tap", s => s.DoubleTapSeconds = twice, merge: true);
        gui.Tooltip("Seconds between two presses for Input.DoubleTapped.");
        var mouseTouch = settings.MouseAsTouch;
        if (gui.Toggle("Mouse acts as a finger", ref mouseTouch)) Change(mouseTouch ? "Mouse Acts As A Finger" : "Mouse Doesn't Act As A Finger", s => s.MouseAsTouch = mouseTouch);
        gui.Tooltip("The left button counts as a touch for Input.Touches and Gestures. In the Game view, hold Alt for a second finger mirrored about the middle (pinch, twist) or Alt+Shift for one beside it (two-finger drag).");
    }

    void Change(string name, Action<InputSettings> change, bool merge = false)
    {
        var settings = Input.Settings;
        var before = settings.Clone();
        change(settings);
        var after = settings.Clone();
        Editor.Undo.Record(new UndoableAction(name,
            () => settings.CopyFrom(after), () => settings.CopyFrom(before)));
        if (!merge) Editor.Undo.BreakMerge();
    }

    protected override void OnClose() => StopListening();
}
