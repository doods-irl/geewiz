namespace Geewiz.Editor.Builtins;

/// <summary>
/// Makes ready, off the main thread, what a scene would otherwise make while its first picture is drawn: its models and pictures read, its trees grown and pictured, its forests sorted.
/// Everything lands in the caches drawing looks in, so nothing has to be handed over, and what is missed is simply made then.
/// </summary>
public static class ScenePreparation
{
    /// <summary>Works through it all, saying after each piece how much is done (0 to 1) and what comes next.</summary>
    public static void Run(Scene scene, Action<float, string> report, CancellationToken cancel = default)
    {
        const float ModelsTo = .15f, PicturesTo = .3f, TreesTo = .9f;
        void Each<T>(IReadOnlyList<T> all, float from, float to, string what, Action<T> make, bool together)
        {
            var done = 0;
            if (all.Count > 0) report(from, what);
            void One(T piece)
            {
                cancel.ThrowIfCancellationRequested();
                make(piece);
                report(from + (to - from) * Interlocked.Increment(ref done) / all.Count, what);
            }
            // (some cores are left for the window, which goes on being drawn)
            if (together) Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2), CancellationToken = cancel }, One);
            else foreach (var piece in all) One(piece);
        }

        // (the clouds' noise, a second's work the first time a sky has any; alongside, as it is one long piece)
        var clouds = scene.Environment.Clouds ? Task.Run(() => _ = CloudNoise.Texture, cancel) : Task.CompletedTask;

        var painted = scene.Active<PaintedInstances>().Where(p => p.Enabled).ToList();
        Each(scene.Active<MeshRenderer>().Select(r => r.Model).OfType<string>().Where(m => m.Length > 0).Distinct().ToList(), 0, ModelsTo, "Reading models", m => _ = Models.Load(m), false);

        var pictures = new HashSet<string>();
        void Picture(string? path) { if (!string.IsNullOrWhiteSpace(path)) pictures.Add(path); }
        foreach (var terrain in scene.Active<Terrain>())
        {
            foreach (var layer in terrain.Layers) { Picture(layer.Texture); Picture(layer.NormalMap); Picture(layer.SurfaceMap); Picture(layer.HeightMap); }
            Picture(terrain.Landscape?.CanopyMap);
        }
        foreach (var renderer in scene.Active<MeshRenderer>()) foreach (var path in renderer.Textures.Values) Picture(path);
        // (the leaves of each kind of grass and ground cover, which would otherwise be read as the first of that kind comes into view)
        foreach (var plants in scene.Active<IInstanceLayers>().Where(p => p is Grass { Enabled: true } or GroundCover { Enabled: true }))
            foreach (var layer in plants.InstanceLayers())
                foreach (var path in layer.Settings.Textures.Values) Picture(path);
        Each(pictures.ToList(), ModelsTo, PicturesTo, "Reading textures", p => _ = Textures.Load(p), false);

        Each(painted.SelectMany(p => p.Growing()).Concat(scene.Active<Tree>().Select(t => (Action)(() => _ = Trees.Grow(t.Definition, t.Seed).Billboard))).ToList(),
            PicturesTo, TreesTo, "Growing trees", grow => grow(), true);

        Each(painted, TreesTo, 1, "Placing the vegetation", p => _ = p.InstanceLayers(), false);
        cancel.ThrowIfCancellationRequested();
        SceneRenderer.PrepareShade(scene);
        clouds.Wait(cancel);
        report(1, "Drawing it");
    }
}
