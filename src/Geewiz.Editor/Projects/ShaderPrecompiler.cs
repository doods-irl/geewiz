using System.Numerics;
using System.Diagnostics;
using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Host;

/// <summary>
/// Build Game's last step: the compiled shaders a game needs, put in its Engine/Shaders folder, so a player's first run draws at once
/// instead of stopping for seconds while every shader is compiled on their machine. Two ways of finding them:
/// <list type="bullet">
/// <item>every shader the project can use (the built-ins and its own .shader and .shadergraph files), as a surface for objects:
/// whatever material a scene or a script gives an object, its code depends only on its shader;</item>
/// <item>each scene drawn once, offscreen, from its camera: what the engine itself compiles for it (sky, fog, post-processing,
/// outlines, particles...).</item>
/// </list>
/// Plus every compiled shader the editor itself has used this session (made before the build: its sky, its interface). Anything missed still works: the game compiles it when first needed, as before.
/// </summary>
public static class ShaderPrecompiler
{
    /// <summary>How big each scene is drawn (small: only which shaders it needs matters).</summary>
    const int Width = 480, Height = 270;

    public static void Run(IEditorContext editor, string projectRoot, string shippedFolder)
    {
        var clock = Stopwatch.StartNew();
        var background = VkSceneRenderer.CompileInBackground;
        VkSceneRenderer.CompileInBackground = false; // a scene drawn here must compile everything it uses, now
        var scenes = 0;
        try
        {
            CompileLibrary();
            scenes = DrawScenes(editor, projectRoot);
        }
        finally { VkSceneRenderer.CompileInBackground = background; }

        // Everything this editor has used (the library and the scenes just drawn, and what it made before: its sky, interface, shadows),
        // and what earlier sessions of this project used (playing it in the editor included).
        var files = Remember(projectRoot);
        Directory.CreateDirectory(shippedFolder);
        foreach (var file in files)
            File.Copy(file, Path.Combine(shippedFolder, Path.GetFileName(file)), overwrite: true);
        Log.Info($"Precompiled {files.Count} shaders for the game ({scenes} scenes drawn) in {clock.Elapsed.TotalSeconds:F1} s.");
    }

    /// <summary>Where a project keeps the names of the compiled shaders its sessions have used.</summary>
    static string UseList(string projectRoot) => Path.Combine(projectRoot, "Library", "ShaderUse.txt");

    /// <summary>
    /// Adds the shaders this session used to the project's list (Library/ShaderUse.txt), dropping names whose files are gone (the engine's
    /// shaders changed since), and returns the files on that list. Called when the editor quits and when it builds the game.
    /// </summary>
    public static List<string> Remember(string projectRoot)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = UseList(projectRoot);
        try
        {
            if (File.Exists(list))
                foreach (var name in File.ReadAllLines(list).Where(n => n.Length > 0))
                    if (VkShaderCompiler.Find(name) is { } path) known[name] = path;
        }
        catch (IOException) { }
        foreach (var path in VkShaderCompiler.Used)
            if (File.Exists(path)) known[Path.GetFileName(path)] = path;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(list)!);
            File.WriteAllLines(list, known.Keys.Order(StringComparer.Ordinal));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [.. known.Values];
    }

    /// <summary>Every shader the project can use, as an object's surface: compiled side by side.</summary>
    static void CompileLibrary()
    {
        var compiles = VkSceneRenderer.ShadersForMovement().Select(s => (Task)VkShaderCompiler.CompileAsync(s.Source, s.Stage)).ToList();
        foreach (var reference in Shaders.Available())
        {
            // (Screen effects aren't surfaces: the scenes that use them compile them when drawn.)
            if (Shaders.Find(reference) is not { Error: null, IsScreen: false } shader) continue;
            foreach (var (source, stage) in VkMaterial.StagesOf(shader))
                compiles.Add(VkShaderCompiler.CompileAsync(source, stage));
        }
        foreach (var compile in compiles)
        {
            try { compile.Wait(); }
            catch (AggregateException e) { Log.Warning($"A shader didn't compile, so the game will try again when it's used: {e.GetBaseException().Message}"); }
        }
    }

    /// <summary>Draws each scene of the game once from its camera. Returns how many were drawn.</summary>
    static int DrawScenes(IEditorContext editor, string projectRoot)
    {
        var assets = Path.Combine(projectRoot, "Assets");
        if (!Directory.Exists(assets)) return 0;
        var drawn = 0;
        using var target = editor.Graphics.CreateGameTexture();
        foreach (var file in Directory.EnumerateFiles(assets, "*" + SceneFile.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
            if (relative.StartsWith("Assets/Editor/", StringComparison.Ordinal) || Path.GetFileName(file).StartsWith("._", StringComparison.Ordinal)) continue;
            try
            {
                var scene = SceneFile.Load(file);
                if (Camera.MainIn(scene) is not { } camera) continue;
                // Particles only draw (and simulate on the card) while they play: start them, on this copy of the scene.
                foreach (var particles in scene.All().SelectMany(e => e.Components.OfType<ParticleSystem>()).Where(p => p.Enabled))
                {
                    particles.Play();
                    particles.Simulate(0.5f);
                }
                // Twice, the camera moved a little between: some effects only start on a scene's second frame, or when things move.
                for (var frame = 0; frame < 2; frame++)
                    target.Render(Width, Height, context =>
                    {
                        var (eyeView, eye) = camera.EyeView();
                        if (frame == 1) eyeView *= Matrix4x4.CreateTranslation(0.05f, 0, 0);
                        SceneRenderer.Render(context, scene, SceneView.From(eye, eyeView, camera.Projection((float)Width / Height), camera.Background,
                            sky: camera.Clear == CameraClear.Sky, antialiasing: camera.Antialiasing) with { CameraId = camera.Entity!.Id });
                    });
                drawn++;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
            {
                Log.Warning($"Precompiling shaders: {relative} couldn't be drawn ({e.Message}); the game compiles what it needs when it opens it.");
            }
        }
        return drawn;
    }
}
