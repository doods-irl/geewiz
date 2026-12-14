using System.Text.Json;

namespace Geewiz;

/// <summary>
/// A terrain style as a file, <c>.terrainstyle</c>: how the land is simulated (the erosion settings) and how it is painted (the layers and the rules that
/// choose them). The editor ships four (Hills, Mountains, Canyon desert, Islands); a style file in a project with the same name replaces the editor's, and others
/// are added to the list, so any style can be changed or made new by editing a file. The seed and the size the simulation is run at are not part of a style.
/// </summary>
public sealed record TerrainStyleFile(string Name, TerrainSimulationSettings Settings, TerrainMaterialSet Materials)
{
    public const string Extension = ".terrainstyle";

    /// <summary>The editor's own styles: the four starting shapes with the erosion and paint that suit them.</summary>
    public static IReadOnlyList<TerrainStyleFile> BuiltIn { get; } =
    [
        Of("Hills", TerrainStyle.Hills), Of("Mountains", TerrainStyle.Mountains), Of("Canyon desert", TerrainStyle.CanyonDesert), Of("Islands", TerrainStyle.Islands),
    ];

    static TerrainStyleFile Of(string name, TerrainStyle style) => new(name, TerrainSimulationSettings.For(style), TerrainPresets.Materials(style));

    /// <summary>A copy of the settings and materials that can be edited without changing this style.</summary>
    public TerrainStyleFile Copy() => this with { Settings = Settings.Clone(), Materials = Materials.Clone() };

    /// <summary>The file's text.</summary>
    public string ToText() => JsonSerializer.Serialize(new Document(Settings, Materials), SceneFile.Options) + "\n";

    /// <summary>Reads a style file; null with a reason when it isn't one.</summary>
    public static TerrainStyleFile? Parse(string text, string name, out string? problem)
    {
        problem = null;
        try
        {
            var document = JsonSerializer.Deserialize<Document>(text, SceneFile.Options);
            if (document?.Settings is null || document.Materials is null)
            {
                problem = "A terrain style needs \"settings\" and \"materials\".";
                return null;
            }
            if (document.Materials.Layers.Count is 0 or > Terrain.MaxLayers) { problem = $"A style has 1 to {Terrain.MaxLayers} layers."; return null; }
            if (document.Materials.Rules.Any(r => r.Layer < 0 || r.Layer >= document.Materials.Layers.Count))
            {
                problem = "A rule names a layer the style doesn't have.";
                return null;
            }
            return new TerrainStyleFile(name, document.Settings, document.Materials);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            problem = e.Message;
            return null;
        }
    }

    sealed record Document(TerrainSimulationSettings? Settings, TerrainMaterialSet? Materials);
}
