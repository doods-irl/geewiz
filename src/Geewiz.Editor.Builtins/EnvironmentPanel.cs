using System.Numerics;
using System.Reflection;

namespace Geewiz.Editor.Builtins;

/// <summary>The open scene's sky, ambient light and fog (saved with the scene). Only the settings that apply are shown.</summary>
[Panel("Environment", Id = "geewiz.environment", Zone = DockZone.Floating, Menu = "Window/Environment", MenuOrder = 16, Width = 440, Height = 560)]
public sealed class EnvironmentPanel : EditorPanel
{
    readonly MemberEditor _members = new();
    EnvironmentSettings? _inspected;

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

        DrawSetup(gui,Editor);
        gui.Heading("Sky presets");
        int columns=gui.AvailableWidth>=420 ? 4 : gui.AvailableWidth>=310 ? 3 : gui.AvailableWidth>=220 ? 2 : 1;
        for (var i = 0; i < Presets.Length; i++)
        {
            if (i%columns!=0) gui.SameLine();
            var (name, apply) = Presets[i];
            if (gui.Button(name)) ApplyPreset(environment, name, apply);
        }

        using var labels = gui.LabelsOnLeft(0.42f);
        if (gui.Section("Sky"))
        {
            using var indent = gui.Indent();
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

        if (gui.Section("Clouds"))
        {
            using var indent = gui.Indent();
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

        if (gui.Section("Wind"))
        {
            using var indent = gui.Indent();
            Field(nameof(EnvironmentSettings.WindDirection), -180, 180);
            Field(nameof(EnvironmentSettings.WindSpeed), 0, 100);
            Field(nameof(EnvironmentSettings.WindStrength), 0, 3);
            Field(nameof(EnvironmentSettings.WindGustiness), 0, 1);
            gui.Paragraph("One wind moves the clouds and sways foliage: shaders with a vertex block (the built-in Foliage) read its strength and gusts; Direction and Speed also drift the clouds.", TextTone.Muted);
        }

        if (gui.Section("Sun Position"))
        {
            using var indent = gui.Indent();
            Field(nameof(EnvironmentSettings.SunFromTimeOfDay));
            if (environment.SunFromTimeOfDay)
            {
                Field(nameof(EnvironmentSettings.TimeOfDay), 0, 24);
                Field(nameof(EnvironmentSettings.Latitude), -90, 90);
                Field(nameof(EnvironmentSettings.DayOfYear), 1, 365);
                Field(nameof(EnvironmentSettings.NorthHeading), -180, 180);
                var sun = Atmosphere.SunDirection(environment.TimeOfDay, environment.Latitude, environment.DayOfYear, environment.NorthHeading);
                var elevation = float.RadiansToDegrees(MathF.Asin(Math.Clamp(sun.Y, -1, 1)));
                gui.Text($"Sun {elevation:0.#}° above the horizon{(elevation is > -1 and < 10 ? "  ·  golden hour" : elevation < -1 ? "  ·  night" : "")}.",
                    elevation is > -1 and < 10 ? TextTone.Warning : TextTone.Muted);
                gui.Paragraph("The main directional light turns to match; scripts can animate Scene.Environment.TimeOfDay.", TextTone.Muted);
            }
            else gui.Paragraph("The sun is wherever the main directional light points from. Turn this on to set it by time of day instead.", TextTone.Muted);
        }

        if (gui.Section("Ambient Light"))
        {
            using var indent = gui.Indent();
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

        if (gui.Section("Fog"))
        {
            using var indent = gui.Indent();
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

    internal static void DrawSetup(Gui gui,IEditorContext editor)
    {
        var scene=editor.Scenes.Active;
        var camera=Camera.MainIn(scene);
        var sun=scene.Active<ILightSource>().FirstOrDefault(l=>l.Enabled && l.Kind==LightType.Directional);
        var weather=Weather.Of(scene);
        var director=EnvironmentDirector.Of(scene);
        var volume=scene.Active<Volume>().Where(v=>v.Enabled && v.IsGlobal).MaxBy(v=>v.Priority);

        gui.Heading(scene.Name);
        if (camera==null) gui.Paragraph("No active camera. Add one to see this scene in Game view.",TextTone.Warning);
        else if (camera.Clear!=CameraClear.Sky)
            gui.Paragraph("The main camera clears to colour. Set Clear to Sky to see the sky and clouds.",TextTone.Warning);
        if (sun==null) gui.Paragraph("Add a directional light for sunlight and time of day.",TextTone.Warning);
        if (director!=null || weather!=null)
        {
            var drivers=new List<string>();
            if (director!=null) drivers.Add($"Director ({director.Preset})");
            if (weather!=null) drivers.Add($"Weather ({weather.Preset})");
            gui.Paragraph("At Play, "+string.Join(" and ",drivers)+" can override these settings.",TextTone.Warning);
        }
        if (!gui.Section("Scene rendering")) return;
        using var indent=gui.Indent();
        void Row(string title,Entity? target,string status,Func<Entity>? create=null)
        {
            if (target==null && (create==null || editor.PlayMode.State!=PlayState.Editing)) return;
            if (gui.Button(target==null ? "Add "+title : title))
            {
                var item=target ?? create!();
                editor.Selection.Select(item);
                editor.Panels.Open("geewiz.inspector");
            }
            if (gui.AvailableWidth>280) gui.SameLine();
            gui.Text(status,TextTone.Muted);
        }
        Row("Camera",camera?.Entity,camera==null ? "Game view" : $"{camera.Entity?.Name} · {camera.Antialiasing}",
            ()=>editor.Scenes.CreateEntity("Main Camera",setup:e=>{ e.Transform.Position=new(0,2,6); e.Add(new Camera()); }));
        Row("Sun",sun?.Entity,scene.Environment.SunFromTimeOfDay ? $"Time of day · {scene.Environment.TimeOfDay:0.00} h" : "Directional light",
            ()=>editor.Scenes.CreateEntity("Sun",setup:e=>{ e.Transform.Rotation=new(-40,30,0); e.Add(new Light()); }));
        Row("Global Volume",volume?.Entity,volume==null ? "Post-processing" : $"{volume.Entity?.Name} · {volume.Weight:P0}",
            ()=>SceneCommands.CreateVolume(editor,true));
        Row("Weather",weather?.Entity,weather==null ? "Wind, rain and wetness" : WeatherInspector.ModeName(weather),
            ()=>editor.Scenes.CreateEntity("Weather",setup:e=>e.Add(new Weather())));
        Row("Director",director?.Entity,director?.Preset ?? "Blend environment presets",
            ()=>editor.Scenes.CreateEntity("Environment Director",setup:e=>e.Add(new EnvironmentDirector())));
    }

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
