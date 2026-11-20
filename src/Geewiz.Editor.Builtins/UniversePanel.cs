namespace Geewiz.Editor.Builtins;

/// <summary>The astronomical layer above Environment: where this scene is in the Solar System and when.</summary>
[Panel("Universe", Id = "geewiz.universe", Zone = DockZone.Floating, Menu = "Window/Universe", MenuOrder = 15, Width = 440, Height = 560)]
public sealed class UniversePanel : EditorPanel
{
    static readonly UniverseModel Solar = SolarSystem.Create();
    static readonly global::Geewiz.CelestialBody[] Bodies = Walk(Solar.Roots).Where(b => b.Kind != CelestialKind.Rings).ToArray();
    static readonly string[] BodyNames = Bodies.Select(b => b.Name).ToArray();
    static readonly string[] Modes = ["On a body", "In space"];

    protected override void OnGui(Gui gui)
    {
        var settings = Editor.Scenes.Active.Universe;
        gui.Text($"Above Environment · {Editor.Scenes.Active.Name}", TextTone.Muted);
        var enabled = settings.UseUniverse;
        if (gui.Toggle("Use Universe", ref enabled)) Set("Toggle Universe", () => settings.UseUniverse, v => settings.UseUniverse = v, enabled);
        if (!settings.UseUniverse)
        {
            gui.Callout("Off: this scene keeps its existing Environment sun and sky. Turn it on to anchor the scene in the real-scale Solar System.", TextTone.Muted);
            return;
        }

        var selected = Math.Max(0, Array.FindIndex(Bodies, b => b.Id.Equals(settings.Body, StringComparison.OrdinalIgnoreCase)));
        if (gui.Dropdown("Body", ref selected, BodyNames)) Set("Change Universe Body", () => settings.Body, v => settings.Body = v, Bodies[selected].Id);
        var mode = (int)settings.Mode;
        if (gui.Dropdown("Place", ref mode, Modes)) Set("Change Universe Place", () => settings.Mode, v => settings.Mode = v, (UniverseAnchorMode)mode);

        if (settings.Mode == UniverseAnchorMode.Surface)
        {
            Float(gui, "Latitude", () => settings.Latitude, v => settings.Latitude = Math.Clamp(v, -90, 90));
            Float(gui, "Longitude", () => settings.Longitude, v => settings.Longitude = Wrap(v, -180, 180));
            Float(gui, "Altitude (km)", () => settings.AltitudeKm, v => settings.AltitudeKm = Math.Max(-100, v));
        }
        else
        {
            gui.Paragraph("The space-position vector is stored in double precision. A visual system navigator will edit it in the next renderer slice.", TextTone.Muted);
        }

        gui.Separator();
        gui.Heading("Time");
        gui.Text(Astro.ToDateTime(settings.JulianDate).ToString("yyyy-MM-dd HH:mm 'UTC'"));
        if (gui.Button("− Day")) Day(settings, -1);
        gui.SameLine(); if (gui.Button("Now")) Date(settings, Astro.JulianDate(DateTime.UtcNow));
        gui.SameLine(); if (gui.Button("+ Day")) Day(settings, 1);
        Float(gui, "Time scale", () => settings.TimeScale, v => settings.TimeScale = v);

        gui.Separator();
        var body = Solar.Find(settings.Body) ?? Solar["earth"];
        gui.Heading(body.Name);
        gui.Text($"{body.Kind} · radius {body.RadiusKm:N0} km");
        gui.Text($"Gravity {body.SurfaceGravity:N2} m/s² · escape {body.EscapeVelocityKmPerSecond:N2} km/s");
        if (body.RotationHours != 0) gui.Text($"Day {Math.Abs(body.RotationHours):N2} h{(body.RotationHours < 0 ? " · retrograde" : "")}");
        if (body.Orbit is { } orbit && double.IsFinite(orbit.PeriodDays)) gui.Text($"Orbit {orbit.PeriodDays:N2} days");
        if (body.Children.Count > 0) gui.Text($"Children: {string.Join(", ", body.Children.Select(c => c.Name))}", TextTone.Muted);
    }

    void Float(Gui gui, string label, Func<float> get, Action<float> set)
    {
        var value = get();
        if (gui.FloatField(label, ref value)) Set("Change " + label, get, set, value);
    }

    void Day(UniverseAnchorSettings settings, int days) => Date(settings, settings.JulianDate + days);
    void Date(UniverseAnchorSettings settings, double value)
    {
        var before = settings.JulianDate;
        Editor.Undo.Execute("Change Universe Date", () => { settings.JulianDate = value; Editor.Scenes.MarkDirty(); }, () => { settings.JulianDate = before; Editor.Scenes.MarkDirty(); });
    }

    void Set<T>(string name, Func<T> get, Action<T> set, T value)
    {
        var before = get();
        Editor.Undo.Execute(name, () => { set(value); Editor.Scenes.MarkDirty(); }, () => { set(before); Editor.Scenes.MarkDirty(); });
    }

    static float Wrap(float value, float min, float max) { var width = max - min; return value - MathF.Floor((value - min) / width) * width; }
    static IEnumerable<global::Geewiz.CelestialBody> Walk(IEnumerable<global::Geewiz.CelestialBody> roots)
    {
        foreach (var body in roots) { yield return body; foreach (var child in Walk(body.Children)) yield return child; }
    }
}
