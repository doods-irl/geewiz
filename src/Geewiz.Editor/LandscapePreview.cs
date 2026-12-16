using System.Numerics;
using ImGuiNET;

namespace Geewiz.Editor.Host;

/// <summary>Opt-in controls for inspecting a landscape in the player. Only changes the play-mode scene.</summary>
internal sealed class LandscapePreview
{
    static readonly string[] Names = ["Hillside", "Clear", "Cloudy", "Overcast", "Mist", "Rain", "Storm"];
    Scene? _scene;
    bool _shown = true, _cycle;
    float _hour = 17.25f;
    int _preset;

    public void Draw(Scene scene)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F1, false)) _shown = !_shown;
        if (_scene != scene)
        {
            _scene = scene;
            _preset = 0;
            _hour = 17.25f;
        }
        if (_cycle) _hour = (_hour + ImGui.GetIO().DeltaTime * .25f) % 24;
        if (_shown)
        {
            ImGui.SetNextWindowPos(ImGui.GetMainViewport().WorkPos + new Vector2(18), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(.89f);
            if (ImGui.Begin("Landscape   |   F1 to hide", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoSavedSettings))
            {
                ImGui.SetNextItemWidth(230);
                int minutes = (int)(_hour * 60);
                if (ImGui.SliderFloat("Time", ref _hour, 0, 23.99f, $"{minutes/60:00}:{minutes%60:00}", ImGuiSliderFlags.AlwaysClamp)) _cycle = false;
                ImGui.Checkbox("Run clock", ref _cycle);
                ImGui.SameLine();
                if (ImGui.Button("Reset")) { _hour = 17.25f; _cycle = false; _preset = 0; ApplyWeather(scene); }
                ImGui.SetNextItemWidth(230);
                if (ImGui.Combo("Weather", ref _preset, Names, Names.Length)) ApplyWeather(scene);
            }
            ImGui.End();
        }
        var sky = scene.Environment;
        sky.SunFromTimeOfDay = true;
        sky.TimeOfDay = _hour;
        Atmosphere.ApplySun(scene);
    }

    void ApplyWeather(Scene scene) => ApplyWeather(scene, _preset);

    internal static void ApplyWeather(Scene scene, int preset)
    {
        var weather = Weather.Of(scene);
        if (weather == null)
        {
            var host = new Entity { Name = "Preview rain" };
            weather = new Weather { Procedural = false, Simulated = false };
            var drops = new ParticleSystem();
            drops.ApplyPreset(ParticlePreset.Rain);
            drops.Rate = 0;
            host.Add(weather);
            host.Add(drops);
            scene.Attach(host, null);
        }
        var e = scene.Environment;
        var kind = preset switch
        {
            1 => WeatherPreset.Clear, 2 => WeatherPreset.Cloudy, 5 => WeatherPreset.Rain,
            6 => WeatherPreset.Storm, _ => WeatherPreset.Overcast
        };
        weather.Override = preset == 0 ? new WeatherState(0,.19f,.36f,.48f,1) : WeatherState.Of(kind);
        // Hillside peaks reach into a low cloud deck. Put mist in the valley
        // volume and keep the rain deck above the crest.
        e.CloudBase = 2050;
        e.CloudThickness = preset switch { 6 => 5800, 5 => 2200, _ => 1100 };
        e.Haze = preset switch { 4 => 1.8f, 5 or 6 => 1.35f, _ => .48f };
        foreach (var volume in scene.Active<Volume>().Where(v => v.IsGlobal && v.VolumetricFog.Active))
        {
            var fog=volume.VolumetricFog;
            fog.Density = preset switch { 4 => .012f, 5 => .005f, 6 => .008f, _ => .0027f };
            fog.HeightFalloff = preset >= 4 ? .022f : .082f;
            fog.Distant = preset >= 4 ? .012f : .022f;
        }
    }
}
