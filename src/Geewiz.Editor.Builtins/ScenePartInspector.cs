using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for a <see cref="ScenePart"/>: which scene, when, and how big it is (its box also shows in the Scene view while it is selected).</summary>
public static class ScenePartInspector
{
    static readonly string[] WhenNames = ["From the start", "When the camera is near", "When a script asks"];
    static readonly Dictionary<string, (DateTime Written, BoundingBox Box, int Objects)?> Sizes = new(StringComparer.Ordinal);

    [ComponentInspector(typeof(ScenePart))]
    public static void Draw(Gui gui, IEditorContext editor, ScenePart part, MemberEditor members)
    {
        void Field(string name) => members.Draw(gui, editor, part, ReflectionInspector.Members(typeof(ScenePart)).First(m => m.Name == name));
        var scene = (string?)part.Scene;
        if (ProjectScenes.Picker(gui, editor, "Scene", ref scene, "(choose a scene)"))
        {
            var (before, after) = (part.Scene, scene ?? "");
            editor.Undo.Execute("Change Scene Part", () => { part.Scene = after; editor.Scenes.MarkDirty(); }, () => { part.Scene = before; editor.Scenes.MarkDirty(); });
        }
        var when = (int)part.When;
        if (gui.Dropdown("Load", ref when, WhenNames))
        {
            var before = part.When;
            editor.Undo.Execute("Change When It Loads", () => { part.When = (ScenePartTrigger)when; editor.Scenes.MarkDirty(); }, () => { part.When = before; editor.Scenes.MarkDirty(); });
        }
        if (part.When == ScenePartTrigger.WhenNear) { Field(nameof(ScenePart.Distance)); Field(nameof(ScenePart.StayLoaded)); }
        Field(nameof(ScenePart.KeepCamerasAndSun));
        if (part.When == ScenePartTrigger.Manual) gui.Text("From a script: Get<ScenePart>().Load() and Unload().", TextTone.Muted);

        if (editor.PlayMode.IsPlaying) gui.Text(part.IsLoaded ? $"Loaded: {part.Objects.Count} objects at its top" : part.IsLoading ? "Loading..." : "Not loaded", part.IsLoaded ? TextTone.Accent : TextTone.Muted);
        else if (FileOf(editor.Project.Root, part.Scene) is { } file && SizeOf(file) is { } size)
        {
            gui.Text($"{size.Objects} objects, {size.Box.Size.X:0.#} × {size.Box.Size.Z:0.#} m", TextTone.Muted);
            if (gui.Button("Open Scene")) editor.Scenes.Open(Path.GetRelativePath(editor.Project.Root!, file).Replace('\\', '/'));
            gui.Tooltip("Edit it by itself. It isn't shown in this scene until you press Play: the box says where it will be");
        }
    }

    static string? FileOf(string? root, string scene)
    {
        if (root is null || string.IsNullOrWhiteSpace(scene)) return null;
        var direct = Path.Combine(root, scene);
        if (File.Exists(direct)) return direct;
        // By name, as the game finds it; looked for again only when it wasn't there or has gone.
        if (Found.TryGetValue((root, scene), out var file) && File.Exists(file)) return file;
        var assets = Path.Combine(root, "Assets");
        if (Environment.TickCount64 - _lookedAt < 1000 || !Directory.Exists(assets)) return null;
        _lookedAt = Environment.TickCount64;
        file = Directory.EnumerateFiles(assets, "*" + SceneFile.Extension, SearchOption.AllDirectories).FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), scene, StringComparison.OrdinalIgnoreCase));
        if (file is not null) Found[(root, scene)] = file;
        return file;
    }

    static readonly Dictionary<(string Root, string Scene), string> Found = [];
    static long _lookedAt = long.MinValue / 2;

    /// <summary>How big a scene file is, read once for each time it is written.</summary>
    static (BoundingBox Box, int Objects)? SizeOf(string file)
    {
        var written = File.GetLastWriteTimeUtc(file);
        if (Sizes.TryGetValue(file, out var known) && known is { } k && k.Written == written) return (k.Box, k.Objects);
        try
        {
            var scene = SceneFile.Deserialize(File.ReadAllText(file));
            var drawn = scene.All().Where(e => e.IsActiveInHierarchy() && (e.Get<MeshRenderer>() is not null || e.Get<Terrain>() is not null)).ToList();
            var box = drawn.Count == 0 ? new BoundingBox(-Vector3.One, Vector3.One) : BoundingBox.FromPoints(drawn.SelectMany(e => SceneRenderer.WorldBounds(e).Corners()));
            Sizes[file] = (written, box, scene.All().Count());
            return (box, Sizes[file]!.Value.Objects);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The box its objects will fill, and how near the camera has to come.</summary>
    internal static void AddLines(Entity entity, Action<Vector3, Vector3, Vector4> line)
    {
        if (entity.Get<ScenePart>() is not { } part) return;
        var world = entity.Transform.WorldMatrix();
        var color = new Vector4(.75f, .6f, 1f, 1);
        if (!part.IsLoaded && FileOf(DataAssets.ProjectRoot, part.Scene) is { } file && SizeOf(file) is { } size)
        {
            var (min, max) = (size.Box.Min, size.Box.Max);
            var corners = Enumerable.Range(0, 8).Select(i => Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), world)).ToArray();
            for (var i = 0; i < 8; i++)
                for (var bit = 1; bit < 8; bit <<= 1)
                    if ((i & bit) == 0) line(corners[i], corners[i | bit], color);
        }
        if (part.When != ScenePartTrigger.WhenNear) return;
        var at = entity.Transform.WorldPosition();
        Vector3 Point(int i) { var (sin, cos) = MathF.SinCos(i * MathF.Tau / 64); return at + new Vector3(cos, 0, sin) * part.Distance; }
        for (var i = 0; i < 64; i++) line(Point(i), Point(i + 1), color with { W = .5f });
    }
}
