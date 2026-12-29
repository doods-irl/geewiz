using System.Numerics;
using System.Reflection;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// How the open scene is lit and seen, one page at a time from the bar down the left: its camera, sun, global volume, weather and director, then its sky, clouds, wind, ambient light and
/// fog (saved with the scene). Only the settings that apply are shown.
/// </summary>
[Panel("Environment", Id = "geewiz.environment", Zone = DockZone.Floating, Menu = "Window/Environment", MenuOrder = 16, Width = 560, Height = 560)]
public sealed class EnvironmentPanel : EditorPanel
{
    readonly MemberEditor _members = new();
    readonly MemberEditor _parts = new();
    EnvironmentSettings? _inspected;
    Component? _part;
    int _page;

    protected override void OnGui(Gui gui)
    {
        var environment = Editor.Scenes.Active.Environment;
        if (!ReferenceEquals(environment, _inspected))
        {
            _members.Reset();
            _inspected = environment;
        }
        var all = ReflectionInspector.Members(typeof(EnvironmentSettings)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => _members.Draw(gui, Editor, environment, all[name], min: min, max: max);

        var scene = Editor.Scenes.Active;
        var camera = Camera.MainIn(scene);
        var sun = scene.Active<ILightSource>().FirstOrDefault(l => l.Enabled && l.Kind == LightType.Directional);
        var volume = scene.Active<Volume>().Where(v => v.Enabled && v.IsGlobal).MaxBy(v => v.Priority);
        var weather = Weather.Of(scene);
        var director = EnvironmentDirector.Of(scene);
        TextTone Has(object? part, TextTone without = TextTone.Muted) => part is null ? without : TextTone.Normal;
        NavItem[] pages =
        [
            new("Presets", "Scene", Tooltip: "Ready-made skies, and what this scene still needs"),
            new("Camera", "Scene", Has(camera, TextTone.Warning), "The camera the game is seen through"),
            new("Sun", "Scene", Has(sun, TextTone.Warning), "Time of day and the main directional light"),
            new("Global Volume", "Scene", Has(volume), "Exposure, colour, bloom and the other effects over the whole picture"),
            new("Weather", "Scene", Has(weather), "Rain, snow, wetness and storms"),
            new("Director", "Scene", Has(director), "Blends between environment presets while playing"),
            new("Sky", "Environment"),
            new("Clouds", "Environment"),
            new("Wind", "Environment"),
            new("Ambient Light", "Environment"),
            new("Fog", "Environment"),
        ];
        _page = Math.Clamp(_page, 0, pages.Length - 1);
        using var content = gui.SideNav("environment", ref _page, pages);
        var page = pages[_page].Label;
        gui.Heading(page);
        if (pages[_page].Group == "Environment" || page == "Sun") DrawDrivers(gui, weather, director);

        if (page == "Presets")
        {
            gui.Text(scene.Name, TextTone.Muted);
            if (camera is null) gui.Paragraph("No active camera. Add one under Camera to see this scene in Game view.", TextTone.Warning);
            else if (camera.Clear != CameraClear.Sky) gui.Paragraph("The main camera clears to colour. Set its Clear to Sky to see the sky and clouds.", TextTone.Warning);
            if (sun is null) gui.Paragraph("No directional light. Add one under Sun for sunlight and time of day.", TextTone.Warning);
            DrawDrivers(gui, weather, director);
            int columns=gui.AvailableWidth>=420 ? 4 : gui.AvailableWidth>=310 ? 3 : gui.AvailableWidth>=220 ? 2 : 1;
            for (var i = 0; i < Presets.Length; i++)
            {
                if (i%columns!=0) gui.SameLine();
                var (name, apply) = Presets[i];
                if (gui.Button(name)) ApplyPreset(environment, name, apply);
            }
            gui.Paragraph("Each one sets the sky, ambient light, fog and clouds together, as one undo step.", TextTone.Muted);
            return;
        }

        using var labels = gui.LabelsOnLeft(0.42f);
        if (page == "Sky")
        {
            Field(nameof(EnvironmentSettings.Sky));
            if (environment.Sky == SkyMode.Gradient)
            {
                Field(nameof(EnvironmentSettings.SkyTop));
                Field(nameof(EnvironmentSettings.SkyHorizon));
                Field(nameof(EnvironmentSettings.SkyGround));
                Field(nameof(EnvironmentSettings.HorizonSharpness), 0.5f, 10);
            }
            else if (environment.Sky == SkyMode.Physical) DrawPhysicalSky(gui, environment, Field);
            else Field(nameof(EnvironmentSettings.SkyColor));
            gui.Paragraph("Cameras show the sky unless their Clear is set to Color. Directional lights show as suns and moons: " +
                "their size, glow and colour are in each light's Inspector (In Sky).", TextTone.Muted);
        }

        if (page == "Clouds")
        {
            Field(nameof(EnvironmentSettings.Clouds));
            if (environment.Clouds)
            {
                Field(nameof(EnvironmentSettings.CloudCoverage), 0, 1);
                Field(nameof(EnvironmentSettings.CloudDensity), 0, 4);
                Field(nameof(EnvironmentSettings.CloudBase), 100, 8000);
                Field(nameof(EnvironmentSettings.CloudThickness), 100, 6000);
                Field(nameof(EnvironmentSettings.CloudSize), 500, 30000);
                Field(nameof(EnvironmentSettings.CloudDetail), 0, 1);
                Field(nameof(EnvironmentSettings.CloudLayering), 0, 1);
                Field(nameof(EnvironmentSettings.CloudMiddle), 0, 1);
                Field(nameof(EnvironmentSettings.CloudHigh), 0, 1);
                Field(nameof(EnvironmentSettings.CloudSilverLining), 0, 0.9f);
                Field(nameof(EnvironmentSettings.CloudShadows));
                if (environment.CloudShadows) Field(nameof(EnvironmentSettings.CloudShadowStrength), 0, 1);
                gui.Paragraph("3D clouds lit by the main light, drifting with the wind (see Wind); their shadows sweep across the scene. " +
                    "Quality and sky resolution are in Edit > Project Settings > Graphics.", TextTone.Muted);
            }
        }

        if (page == "Wind")
        {
            Field(nameof(EnvironmentSettings.WindDirection), -180, 180);
            Field(nameof(EnvironmentSettings.WindSpeed), 0, 100);
            Field(nameof(EnvironmentSettings.WindStrength), 0, 3);
            Field(nameof(EnvironmentSettings.WindGustiness), 0, 1);
            gui.Paragraph("One wind moves the clouds and sways foliage: shaders with a vertex block (the built-in Foliage) read its strength and gusts; Direction and Speed also drift the clouds.", TextTone.Muted);
        }

        if (page == "Sun")
        {
            Field(nameof(EnvironmentSettings.SunFromTimeOfDay));
            if (environment.SunFromTimeOfDay)
            {
                Field(nameof(EnvironmentSettings.TimeOfDay), 0, 24);
                Field(nameof(EnvironmentSettings.Latitude), -90, 90);
                Field(nameof(EnvironmentSettings.DayOfYear), 1, 365);
                Field(nameof(EnvironmentSettings.NorthHeading), -180, 180);
                var way = Atmosphere.SunDirection(environment.TimeOfDay, environment.Latitude, environment.DayOfYear, environment.NorthHeading);
                var elevation = float.RadiansToDegrees(MathF.Asin(Math.Clamp(way.Y, -1, 1)));
                gui.Text($"Sun {elevation:0.#}° above the horizon{(elevation is > -1 and < 10 ? "  ·  golden hour" : elevation < -1 ? "  ·  night" : "")}.",
                    elevation is > -1 and < 10 ? TextTone.Warning : TextTone.Muted);
                gui.Paragraph("The main directional light turns to match; scripts can animate Scene.Environment.TimeOfDay.", TextTone.Muted);
            }
            else if (sun?.Entity is { } light)
            {
                _parts.Draw(gui, Editor, light.Transform, ReflectionInspector.Members(typeof(Transform)).First(m => m.Name == nameof(Transform.Rotation)));
                gui.Tooltip("Which way the light points: X is how high the sun stands, Y is where around the horizon");
            }
            gui.Separator();
            DrawNaturalSun(gui, scene, sun as Light);
            Part(gui, sun as Component, "sun", () => Editor.Scenes.CreateEntity("Sun", setup: e =>
            {
                e.Transform.Rotation = new(-40, 30, 0);
                var added = new Light();
                if (environment.Sky == SkyMode.Physical) NaturalLook.Sun(added);     // (under the sky's own light, a sun as strong as the sun is)
                e.Add(added);
            }));
        }

        if (page == "Camera")
            Part(gui, camera, "camera", () => Editor.Scenes.CreateEntity("Main Camera", setup: e => { e.Transform.Position = new(0, 2, 6); e.Add(new Camera()); }));
        if (page == "Global Volume")
            Part(gui, volume, "global volume", () => SceneCommands.CreateVolume(Editor, true));
        if (page == "Weather")
            Part(gui, weather, "weather", () => Editor.Scenes.CreateEntity("Weather", setup: e => e.Add(new Weather())));
        if (page == "Director")
            Part(gui, director, "director", () => Editor.Scenes.CreateEntity("Environment Director", setup: e => e.Add(new EnvironmentDirector())));

        if (page == "Ambient Light")
        {
            Field(nameof(EnvironmentSettings.Ambient));
            if (environment.Ambient == AmbientMode.Color) Field(nameof(EnvironmentSettings.AmbientColor));
            Field(nameof(EnvironmentSettings.AmbientIntensity), 0, 2);
            Field(nameof(EnvironmentSettings.LandscapeBounce), 0, 2);
            gui.Tooltip("Regional terrain and crown bounce. Requires terrain shadows. Zero disables the field.");
            Field(nameof(EnvironmentSettings.CanopyShade), 0, 1);
            gui.Tooltip("How much painted trees keep the sky's light from what is under and in them. Zero lights the floor of a wood as brightly as an open field.");
            if (environment.Ambient == AmbientMode.Sky) Field(nameof(EnvironmentSettings.DirectionalAmbient), 0, 1);
            if (environment.Ambient == AmbientMode.Sky && environment.Sky == SkyMode.Physical)
            {
                Field(nameof(EnvironmentSettings.PhysicalSkyLight));
                if (environment.PhysicalSkyLight)
                    gui.Paragraph("The sky lights shadowed sides as much as the atmosphere says, against the sun: intensity 1 is physical. Haze brightens the sky's light and dims the sun's.", TextTone.Muted);
            }
            gui.Paragraph(environment.Ambient == AmbientMode.Sky
                ? environment.DirectionalAmbient > 0 && environment.Sky != SkyMode.Color
                    ? "Shadowed sides take the sky's light from the way they face: warm towards a sunset, cool away from it, the ground's bounce below."
                    : "Shadowed sides facing up take the sky's colour; facing down, the ground's."
                : "One colour fills all shadowed sides.", TextTone.Muted);
        }

        if (page == "Fog")
        {
            Field(nameof(EnvironmentSettings.Fog));
            if (environment.Fog != FogMode.Off)
            {
                Field(nameof(EnvironmentSettings.FogMatchesSky));
                if (!environment.FogMatchesSky) Field(nameof(EnvironmentSettings.FogColor));
                if (environment.Fog == FogMode.Linear)
                {
                    Field(nameof(EnvironmentSettings.FogStart), 0, 200);
                    Field(nameof(EnvironmentSettings.FogEnd), 1, 500);
                }
                else if (environment.Fog == FogMode.Falloff)
                {
                    Field(nameof(EnvironmentSettings.FogStart));
                    gui.Tooltip("How far from the camera the fog begins, in metres");
                    Field(nameof(EnvironmentSettings.FogEnd));
                    gui.Tooltip("Where the falloff's far end is, in metres. Everything beyond has as much fog as there");
                    var (from, to) = (MathF.Max(environment.FogStart, 0), MathF.Max(environment.FogEnd, environment.FogStart + .01f));
                    _members.Draw(gui, Editor, environment, all[nameof(EnvironmentSettings.FogFalloff)], custom: MemberEditor.Falloff(gui, "Falloff", from, to, "m"));
                }
                else if (environment.Fog == FogMode.Atmosphere)
                {
                    Field(nameof(EnvironmentSettings.AtmosphereFogScale), 1, 1000);
                    if (environment.Sky == SkyMode.Physical)
                        Field(nameof(EnvironmentSettings.AerialPerspectiveLut));
                    if (environment.Sky != SkyMode.Physical)
                        gui.Text("Atmosphere fog takes its colours from the Physical sky; with this sky it's plain exponential fog.", TextTone.Warning);
                }
                else
                {
                    Field(nameof(EnvironmentSettings.FogDensity), 0.001f, 0.3f);
                    Field(nameof(EnvironmentSettings.FogHeight), 0, 2000);
                    gui.Tooltip("How high the fog reaches (metres): thickest at the floor, thinning upwards, so the sky clears overhead. 0: the same all the way up");
                    if (environment.FogHeight > 0) Field(nameof(EnvironmentSettings.FogFloor), -500, 3000);
                }
            }
        }
    }

    /// <summary>One of the scene's own parts, edited here as in the Inspector, or a button that adds it.</summary>
    void Part(Gui gui, Component? part, string what, Func<Entity> create)
    {
        if (part?.Entity is not { } entity)
        {
            gui.Paragraph($"This scene has no {what}.", TextTone.Muted);
            using (gui.Disabled(Editor.PlayMode.State != PlayState.Editing))
                if (gui.Button($"Add {what}")) Editor.Selection.Select((object)create());
            return;
        }
        if (!ReferenceEquals(part, _part)) { _parts.Reset(); _part = part; }
        gui.Text(entity.Name, TextTone.Muted);
        gui.SameLine();
        if (gui.Button("Select")) { Editor.Selection.Select((object)entity); Editor.Panels.Open("geewiz.inspector"); }
        gui.Tooltip("Selects it in the scene, to move it or see everything on it in the Inspector");
        EntityInspector.DrawComponent(gui, Editor, part, _parts);
    }

    /// <summary>What keeps a physical sky's sun from looking like one: shadows that stop short or let sunlight through, and a strength its sky does not have. One button puts it right.</summary>
    void DrawNaturalSun(Gui gui, Scene scene, Light? sun)
    {
        if (sun is null || scene.Environment.Sky != SkyMode.Physical) return;
        var natural = new Light();
        NaturalLook.Sun(natural);
        var land = scene.Active<Terrain>().Where(t => t.Enabled).Select(t => MathF.Max(t.Size.X, t.Size.Z)).DefaultIfEmpty(0).Max();
        var wrong = new List<string>();
        if (sun.Shadows == ShadowMode.None) wrong.Add("it casts no shadows");
        else
        {
            if (land > 0 && sun.ShadowDistance < MathF.Min(land / 4, 120)) wrong.Add($"its shadows are fine only near the camera (Shadow Distance {sun.ShadowDistance:0} m)");
            if (sun.ShadowStrength < .97f) wrong.Add($"{1 - sun.ShadowStrength:P0} of its light leaks into the shade");
        }
        if (sun.Intensity > natural.Intensity * 1.5f) wrong.Add($"it is {sun.Intensity / natural.Intensity:0.0} times as strong as daylight");
        if (wrong.Count == 0) return;
        gui.Paragraph("This sun won't look natural: " + string.Join(", and ", wrong) + ".", TextTone.Warning);
        if (gui.Button("Make It Natural"))
        {
            var (before, after) = (Look(sun), Look(natural));
            void Set((Vector4, float, ShadowMode, float, float, ShadowResolution) look)
            {
                (sun.Color, sun.Intensity, sun.Shadows, sun.ShadowStrength, sun.ShadowDistance, sun.ShadowResolution) = look;
                Editor.Scenes.MarkDirty();
            }
            Set(after);
            Editor.Undo.Record(new UndoableAction("Natural Sun", () => Set(after), () => Set(before)));
        }
        gui.Tooltip("Daylight's own strength and colour, with full, fine shadows, as in a new Living Land");
        gui.Separator();
        static (Vector4, float, ShadowMode, float, float, ShadowResolution) Look(Light l) => (l.Color, l.Intensity, l.Shadows, l.ShadowStrength, l.ShadowDistance, l.ShadowResolution);
    }

    static void DrawDrivers(Gui gui, Weather? weather, EnvironmentDirector? director)
    {
        var drivers = new List<string>();
        if (director is not null) drivers.Add($"Director ({director.Preset})");
        if (weather is not null) drivers.Add($"Weather ({weather.Preset})");
        if (drivers.Count > 0) gui.Paragraph("At Play, " + string.Join(" and ", drivers) + " can override these settings.", TextTone.Warning);
    }

    /// <summary>The physical sky's layers: brightness, the planet, air, haze, ozone and the ground.</summary>
    static void DrawPhysicalSky(Gui gui, EnvironmentSettings environment, Action<string, float?, float?> field)
    {
        void Field(string name, float? min = null, float? max = null) => field(name, min, max);
        Field(nameof(EnvironmentSettings.Exposure), -4, 4);
        Field(nameof(EnvironmentSettings.SkyViewLut));
        Field(nameof(EnvironmentSettings.AtmosphericRefraction));
        gui.Text("Air (blue sky, red sunsets)", TextTone.Muted);
        Field(nameof(EnvironmentSettings.AirDensity), 0, 5);
        Field(nameof(EnvironmentSettings.AirColor));
        Field(nameof(EnvironmentSettings.AirHeight), 1, 30);
        gui.Text("Haze (glow around the sun, pale horizon)", TextTone.Muted);
        Field(nameof(EnvironmentSettings.Haze), 0, 20);
        Field(nameof(EnvironmentSettings.HazeHeight), 0.1f, 10);
        Field(nameof(EnvironmentSettings.HazeForwardScattering), 0, 0.95f);
        gui.Text("Ozone (keeps twilight blue)", TextTone.Muted);
        Field(nameof(EnvironmentSettings.Ozone), 0, 5);
        Field(nameof(EnvironmentSettings.OzoneAltitude), 0, 80);
        Field(nameof(EnvironmentSettings.OzoneThickness), 1, 80);
        gui.Text("Planet", TextTone.Muted);
        Field(nameof(EnvironmentSettings.PlanetRadius), 10, 20000);
        Field(nameof(EnvironmentSettings.AtmosphereThickness), 5, 300);
        Field(nameof(EnvironmentSettings.GroundColor));
        Field(nameof(EnvironmentSettings.MultipleScattering), 0, 1);
        Field(nameof(EnvironmentSettings.NightSky));
        gui.Paragraph("Sunlight scatters through the air layers around a round planet: the same sums colour the main light " +
            "(gold, then red, near the horizon) and the ambient light.", TextTone.Muted);
    }

    // ---------------------------------------------------------------- presets

    static Vector4 C(float r, float g, float b) => new(r, g, b, 1);

    static readonly (string Name, Action<EnvironmentSettings> Apply)[] Presets =
    [
        ("Outdoor", e =>
        {
            (e.Sky,e.Exposure,e.Haze,e.SunFromTimeOfDay,e.TimeOfDay)=(SkyMode.Physical,0,1.5f,true,15);
            (e.PhysicalSkyLight,e.Ambient,e.AmbientIntensity,e.DirectionalAmbient)=(true,AmbientMode.Sky,1,1);
            (e.Fog,e.AtmosphereFogScale,e.FogMatchesSky)=(FogMode.Atmosphere,1,true);
            (e.SkyViewLut,e.AerialPerspectiveLut)=(true,true);
            (e.Clouds,e.CloudCoverage,e.CloudDensity,e.CloudShadows)=(true,.45f,1,true);
        }),
        ("Day", e =>
        {
            e.Clouds = false;
            (e.Sky, e.SkyTop, e.SkyHorizon, e.SkyGround, e.HorizonSharpness) = (SkyMode.Gradient, C(0.32f, 0.5f, 0.8f), C(0.74f, 0.81f, 0.9f), C(0.33f, 0.32f, 0.31f), 2.5f);
            (e.Ambient, e.AmbientIntensity, e.Fog) = (AmbientMode.Sky, 0.45f, FogMode.Off);
        }),
        ("Sunset", e =>
        {
            e.Clouds = false;
            (e.Sky, e.SkyTop, e.SkyHorizon, e.SkyGround, e.HorizonSharpness) = (SkyMode.Gradient, C(0.22f, 0.25f, 0.5f), C(0.98f, 0.6f, 0.38f), C(0.25f, 0.18f, 0.18f), 3f);
            (e.Ambient, e.AmbientIntensity, e.Fog, e.FogMatchesSky, e.FogDensity) = (AmbientMode.Sky, 0.4f, FogMode.Exponential, true, 0.015f);
        }),
        ("Physical Day", e =>
        {
            e.Clouds = false;
            (e.Sky, e.Exposure, e.Haze, e.SunFromTimeOfDay, e.TimeOfDay) = (SkyMode.Physical, 0, 1, true, 11);
            (e.Ambient, e.AmbientIntensity, e.Fog, e.AtmosphereFogScale) = (AmbientMode.Sky, 0.45f, FogMode.Atmosphere, 40);
        }),
        ("Golden Hour", e =>
        {
            e.Clouds = false;
            (e.Sky, e.Exposure, e.Haze, e.SunFromTimeOfDay, e.TimeOfDay) = (SkyMode.Physical, 0, 1.3f, true, 19.1f);
            (e.Ambient, e.AmbientIntensity, e.Fog, e.AtmosphereFogScale) = (AmbientMode.Sky, 0.5f, FogMode.Atmosphere, 60);
        }),
        ("Cloudy Day", e =>
        {
            (e.Sky, e.Exposure, e.Haze, e.SunFromTimeOfDay, e.TimeOfDay) = (SkyMode.Physical, 0, 1, true, 15);
            (e.Ambient, e.AmbientIntensity, e.Fog, e.AtmosphereFogScale) = (AmbientMode.Sky, 0.5f, FogMode.Atmosphere, 40);
            (e.Clouds, e.CloudCoverage, e.CloudDensity, e.CloudShadows) = (true, 0.5f, 1f, true);
        }),
        ("Night", e =>
        {
            e.Clouds = false;
            (e.Sky, e.SkyTop, e.SkyHorizon, e.SkyGround, e.HorizonSharpness) = (SkyMode.Gradient, C(0.02f, 0.03f, 0.08f), C(0.08f, 0.1f, 0.18f), C(0.03f, 0.03f, 0.04f), 2f);
            (e.Ambient, e.AmbientIntensity, e.Fog, e.FogMatchesSky, e.FogDensity) = (AmbientMode.Sky, 0.6f, FogMode.ExponentialSquared, true, 0.04f);
        }),
        ("Overcast", e =>
        {
            (e.Sky, e.SkyTop, e.SkyHorizon, e.SkyGround, e.HorizonSharpness) = (SkyMode.Gradient, C(0.55f, 0.58f, 0.62f), C(0.72f, 0.74f, 0.76f), C(0.35f, 0.35f, 0.35f), 1.5f);
            (e.Ambient, e.AmbientIntensity, e.Fog, e.FogMatchesSky, e.FogStart, e.FogEnd) = (AmbientMode.Sky, 0.7f, FogMode.Linear, true, 5f, 60f);
            (e.Clouds, e.CloudCoverage, e.CloudDensity) = (true, 0.85f, 1.5f);
        }),
    ];

    void ApplyPreset(EnvironmentSettings environment, string name, Action<EnvironmentSettings> apply)
    {
        var before = Snapshot(environment);
        // Keep the classic looks independent of which preset preceded them.
        environment.PhysicalSkyLight=false;
        environment.SunFromTimeOfDay=false;
        environment.FogHeight=0;
        apply(environment);
        var after = Snapshot(environment);
        Editor.Undo.Record(new UndoableAction($"{name} Environment", () => Restore(environment, after), () => Restore(environment, before)));
    }

    static readonly PropertyInfo[] Properties = [.. typeof(EnvironmentSettings).GetProperties().Where(p => p.CanRead && p.CanWrite)];

    static object?[] Snapshot(EnvironmentSettings e) => [.. Properties.Select(p => p.GetValue(e))];

    static void Restore(EnvironmentSettings e, object?[] values)
    {
        for (var i = 0; i < Properties.Length; i++) Properties[i].SetValue(e, values[i]);
    }
}
