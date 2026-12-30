using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Builtins;

/// <summary>The Project panel's tile icons: a picture per kind of file.</summary>
public static class Icons
{
    static Vector4 Rgb(float r, float g, float b) => new(r, g, b, 1);

    public static readonly Icon Folder = new(IconShape.Folder, Rgb(0.91f, 0.71f, 0.32f));
    public static readonly Icon BuiltInFolder = new(IconShape.Folder, Rgb(0.35f, 0.72f, 0.78f));
    static readonly Vector4 BuiltInColor = Rgb(0.30f, 0.70f, 0.78f);

    /// <summary>By extension; game and editor scripts get different colours, shaders show their colour.</summary>
    public static Icon For(string relative)
    {
        var extension = Path.GetExtension(relative).ToLowerInvariant();
        return extension switch
        {
            ".cs" => new Icon(IconShape.Page, ProjectPanel.IsGameScript(relative) ? Rgb(0.30f, 0.55f, 0.95f) : Rgb(0.62f, 0.45f, 0.92f), "C#"),
            ".shader" => new Icon(IconShape.Sphere, ShaderColor(Shaders.Find(relative)) ?? Rgb(0.78f, 0.45f, 0.85f)),
            ".scene" => new Icon(IconShape.Cube, Rgb(0.38f, 0.76f, 0.47f)),
            ".prefab" => new Icon(IconShape.Cube, Rgb(0.35f, 0.6f, 1f)),
            ".fbx" or ".obj" or ".gltf" or ".glb" => new Icon(IconShape.Cube, Rgb(0.95f, 0.62f, 0.28f)),
            ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".gif" or ".psd" => new Icon(IconShape.Page, Rgb(0.35f, 0.78f, 0.6f), "IMG"),
            ".wav" or ".ogg" or ".mp3" => new Icon(IconShape.Page, Rgb(0.86f, 0.42f, 0.62f), "SND"),
            ".ttf" or ".otf" or ".ttc" => new Icon(IconShape.Page, Rgb(0.55f, 0.6f, 0.9f), "Aa"),
            ".animator" => new Icon(IconShape.Page, Rgb(0.95f, 0.55f, 0.4f), "ANI"),
            ".asset" => new Icon(IconShape.Page, Rgb(0.92f, 0.78f, 0.35f), "DAT"),
            ".anim" => new Icon(IconShape.Page, Rgb(0.95f, 0.65f, 0.35f), "MOV"),
            ".graph" => new Icon(IconShape.Page, Rgb(0.55f, 0.85f, 0.5f), "VIS"),
            ".htn" => new Icon(IconShape.Page, Rgb(0.4f, 0.72f, 0.92f), "AI"),
            ".dialogue" => new Icon(IconShape.Page, Rgb(0.95f, 0.72f, 0.3f), "TALK"),
            ".universe" => new Icon(IconShape.Page, Rgb(0.6f, 0.5f, 0.95f), "Space"),
            ".preset" => new Icon(IconShape.Page, Rgb(0.78f, 0.62f, 0.3f), "PRE"),
            ".terrainstyle" => new Icon(IconShape.Page, Rgb(0.5f, 0.72f, 0.4f), "LAND"),
            ".layout" => new Icon(IconShape.Page, Rgb(0.25f, 0.65f, 0.6f), "UI"),
            ".json" => new Icon(IconShape.Page, Rgb(0.9f, 0.6f, 0.25f), "JSON"),
            ".geewiz" or ".gwpkg" => new Icon(IconShape.Page, Rgb(0.85f, 0.45f, 0.35f), "PKG"),
            "" => new Icon(IconShape.Page, Rgb(0.5f, 0.53f, 0.6f)),
            _ => new Icon(IconShape.Page, Rgb(0.5f, 0.53f, 0.6f), extension.TrimStart('.').ToUpperInvariant() is var e && e.Length > 4 ? e[..4] : e),
        };
    }

    public static Icon ForScene(SceneKind kind) => new(IconShape.Cube, ScenePresentation.Color(kind), ScenePresentation.Label(kind));

    public static Icon For(BuiltInItem item) => item.Kind switch
    {
        BuiltInKind.Component => new Icon(IconShape.Cube, BuiltInColor),
        BuiltInKind.Script => new Icon(IconShape.Page, BuiltInColor, "C#"),
        BuiltInKind.Preset => new Icon(IconShape.Page, BuiltInColor, "PRE"),
        BuiltInKind.TerrainStyle => new Icon(IconShape.Page, BuiltInColor, "LAND"),
        _ => new Icon(IconShape.Sphere, ShaderColor(Shaders.Find(item.Name)) ?? BuiltInColor),
    };

    /// <summary>A shader's default Color, so its icon looks like it (opaque, so it shows on the tile).</summary>
    static Vector4? ShaderColor(Shader? shader) => shader?.Find("Color")?.Default is { } c ? c with { W = 1 } : null;
}

/// <summary>Keeps references working when the Project panel moves files.</summary>
public static class ProjectMoves
{
    /// <summary>
    /// After <paramref name="from"/> moved to <paramref name="to"/> (project-relative, with /): shader paths in
    /// the open scene and in every scene, prefab and data asset file under Assets/ follow (and loaded data assets move with their files), and so does the open scene's own path.
    /// </summary>
    public static void UpdateReferences(IEditorContext editor, string root, string from, string to)
    {
        static string? Moved(string reference, string from, string to) =>
            reference == from ? to : reference.StartsWith(from + "/", StringComparison.Ordinal) ? to + reference[from.Length..] : null;

        foreach (var renderer in editor.Scenes.Active.All().SelectMany(e => e.Components.OfType<MeshRenderer>()))
        {
            if (Moved(renderer.Shader, from, to) is { } shader) renderer.Shader = shader;
            foreach (var layer in renderer.Layers)
                if (Moved(layer.Shader, from, to) is { } layerShader) layer.Shader = layerShader;
        }
        editor.Scenes.FileMoved(from, to);
        DataAssets.Moved(from, to);
        ProjectColours.Moved(root, from, to);

        var assets = Path.Combine(root, "Assets");
        if (!Directory.Exists(assets)) return;
        // Scenes, prefabs and data assets can all point at files by path.
        foreach (var file in new[] { SceneFile.Extension, Prefabs.Extension, DataAssets.Extension }.SelectMany(e => Directory.EnumerateFiles(assets, "*" + e, SearchOption.AllDirectories)))
        {
            try
            {
                var text = File.ReadAllText(file);
                var updated = text.Replace($"\"{from}\"", $"\"{to}\"", StringComparison.Ordinal).Replace($"\"{from}/", $"\"{to}/", StringComparison.Ordinal);
                if (updated != text) File.WriteAllText(file, updated);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Couldn't update references in {Path.GetRelativePath(root, file)}: {e.Message}");
            }
        }
    }
}
