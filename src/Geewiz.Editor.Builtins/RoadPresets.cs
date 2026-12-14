namespace Geewiz.Editor.Builtins;

/// <summary>Shared by the terrain drawing tools and the component inspector.
/// Presets change only the cross-section and finish, never the path or terrain.</summary>
internal sealed record RoadPresets(string Name, RoadSurface Surface, float Width, float Shoulder,
    int Lanes, CentreLine Centre, bool Markings, float Wear, float Smoothness)
{
    static readonly RoadPresets[] Choices =
    [
        new("Two-lane asphalt", RoadSurface.Asphalt, 7, 1, 2, CentreLine.Dashed, true, .35f, .2f),
        new("Four-lane arterial", RoadSurface.Asphalt, 14, 1.5f, 4, CentreLine.Double, true, .18f, .28f),
        new("Dirt track", RoadSurface.Dirt, 4, .6f, 1, CentreLine.None, false, .65f, .06f),
        new("Cobbled lane", RoadSurface.Cobble, 5, .35f, 1, CentreLine.None, false, .45f, .24f),
        new("Concrete road", RoadSurface.Concrete, 7, .8f, 2, CentreLine.Solid, true, .22f, .19f),
    ];
    internal static readonly string[] Names = Choices.Select(c => c.Name).ToArray();
    internal static readonly string[] Actions = ["Choose a preset…", .. Names];

    internal static Road Create(int choice, float width)
    {
        var road = new Road();
        Choices[choice].Apply(road);
        road.Width = width;
        return road;
    }

    internal static float DefaultWidth(int choice) => Choices[choice].Width;

    void Apply(Road road)
    {
        (road.Surface, road.Width, road.Shoulder, road.Lanes, road.CentreLine, road.Markings, road.Wear, road.Smoothness) =
            (Surface, Width, Shoulder, Lanes, Centre, Markings, Wear, Smoothness);
    }

    internal static void Change(IEditorContext editor, Road road, int index)
    {
        var before = new RoadPresets("Previous", road.Surface, road.Width, road.Shoulder, road.Lanes, road.CentreLine, road.Markings, road.Wear, road.Smoothness);
        void Set(RoadPresets preset)
        {
            preset.Apply(road);
            road.Rebuild();
            if (road.Entity?.Scene is { } scene)
                foreach (var junction in scene.Active<RoadJunction>()) junction.Rebuild();
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute("Apply Road Preset", () => Set(Choices[index]), () => Set(before));
    }
}
