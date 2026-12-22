using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>Draws terrains: chunk by chunk, each at a detail level for its distance, skipping the ones out of view.</summary>
public static class TerrainRenderer
{
    /// <summary>The terrains in a scene that are on.</summary>
    public static IEnumerable<(Entity Entity, Terrain Terrain)> In(Scene scene)
    {
        foreach (var entity in scene.All())
            if (entity.IsActiveInHierarchy() && entity.Get<Terrain>() is { Enabled: true } terrain) yield return (entity, terrain);
    }

    /// <summary>Draws every terrain with the Terrain shader: the nodes its quadtree picks for the camera, skipping the ones out of view.</summary>
    public static void Draw(IRenderContext context, Scene scene, RenderView view, IReadOnlyList<ReflectionProbe>? probes = null, bool skyCaptured = false)
    {
        var nodes = new List<Terrain.TerrainNode>();
        foreach (var (entity, terrain) in In(scene))
        {
            if (ShaderFor(terrain) is not { } shader) continue;
            var world = entity.Transform.WorldMatrix();
            if (terrain.Landscape != null) context.UseProbe(SceneRenderer.ProbeFor(probes,world.Translation,skyCaptured));
            var (values, textures) = Settings(shader, terrain);
            var camera = ToLocal(world, view.CameraPosition, out var scale);
            terrain.PrefetchAround(camera, PrefetchRadius(terrain));
            nodes.Clear();
            terrain.SelectNodes(camera, nodes, (min, max) => InView(min, max, world, view.ViewProjection), 0, DrawLimit(terrain, scale));
            var groundView = entity.Get<Watershed>() is { Enabled: true, Map: { } runoff } ? view with { RunoffMap = runoff } : view;
            terrain.BuildNodes(nodes);
            foreach (var node in nodes)
                context.DrawMesh(terrain.NodeMesh(node), world, shader, values, groundView.AtLevel(node.Level), receiveShadows: true, textures);
            if (terrain.ContinueBeyondEdges)
            {
                // The land carried on past the edges: the same shader and paint, in its own squares.
                var beyond = new List<TerrainBeyond.Node>();
                terrain.Beyond.Select(camera, beyond, (min, max) => InView(min, max, world, view.ViewProjection));
                var bands = new (Vector4[] Values, string?[] Textures)?[3];
                foreach (var node in beyond)
                {
                    var band = TerrainBeyond.BandOf(node);
                    var (own, maps) = bands[(int)band] ??= BeyondSettings(shader, terrain, values, textures, band);
                    // A deeper split makes a continuation node finer, whereas each ring triples its width.
                    var regionView = view;
                    if (DebugViews.Current == DebugView.GeometryLod)
                    {
                        float spacing = (terrain.Resolution - 1) * MathF.Pow(3, node.Ring) /
                            ((1 << node.Level) * TerrainBeyond.CellsIn(node));
                        regionView = view.AtLevel((int)MathF.Round(MathF.Log2(spacing)));
                    }
                    context.DrawMesh(terrain.Beyond.NodeMesh(node), world, shader, own, regionView, receiveShadows: true, maps);
                }
            }
            // The ground behind and beside the camera, built on a worker so that turning round doesn't build it all in one frame.
            terrain.PrepareAround(camera, 0, DrawLimit(terrain, scale));
            if (terrain.ContinueBeyondEdges) terrain.Beyond.PrepareAround(camera);
        }
    }

    /// <summary>A world position in a terrain's own space, and the terrain's world scale.</summary>
    static Vector3 ToLocal(Matrix4x4 world, Vector3 position, out float scale)
    {
        scale = MathF.Max(new Vector3(world.M11, world.M12, world.M13).Length(), 1e-4f);
        return Matrix4x4.Invert(world, out var inverse) ? Vector3.Transform(position, inverse) : position;
    }

    /// <summary>How far from the camera nodes may be, in the terrain's own metres (0: no limit).</summary>
    static float DrawLimit(Terrain terrain, float scale) => terrain.EffectiveDrawDistance > 0 ? terrain.EffectiveDrawDistance / scale : 0;

    /// <summary>How far around the camera tiles are loaded ahead: past the finest rings, and at least a few chunks.</summary>
    static float PrefetchRadius(Terrain terrain) => Terrain.ChunkCells * MathF.Max(terrain.CellSize.X, terrain.CellSize.Y) * MathF.Max(terrain.DetailDistance * 2, 4);

    /// <summary>The shader a terrain is drawn with: the four-layer Terrain shader, or TerrainLayers when it has more layers.</summary>
    public static Shader? ShaderFor(Terrain terrain) => Shaders.Find(terrain.RichGround ? "RichGround" : terrain.UsesLayerAtlas ? "TerrainLayers" : "Terrain");

    /// <summary>The terrain shader's values and textures for a terrain's layers and paint.</summary>
    public static (Vector4[] Values, string?[] Textures) Settings(Shader shader, Terrain terrain)
    {
        var values = new Vector4[shader.Properties.Count];
        var textures = new string?[shader.Properties.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var p = shader.Properties[i];
            values[i] = p.Kind == ShaderPropertyKind.Texture ? new Vector4(1, 1, 0, 0) : p.Default;
            if (terrain.RichGround && terrain.RichSetting(p.Name, ref values[i], ref textures[i])) continue;
            switch (p.Name)
            {
                case "CanopyMap" when terrain.Landscape is { CanopyWidth: >0, CanopyMap: { Length: >0 } map } land:
                    textures[i]=map;
                    values[i]=new(1/land.CanopyWidth,1/land.CanopyWidth,.5f,.5f);
                    break;
                case "RangeRock" when terrain.Landscape != null:
                    textures[i] = terrain.Layers.FirstOrDefault(l => l.IsRock && !string.IsNullOrWhiteSpace(l.Texture))?.Texture;
                    break;
                case "Grain" when terrain.Landscape != null: textures[i] = TerrainGrain.Key; break;
                case "Relief1" or "Relief2" or "Relief3" or "Relief4":
                    textures[i] = LayerAt(terrain,p.Name[6]-'1')?.NormalMap;
                    break;
                case "HasRelief": values[i] = new(terrain.Layers.Take(4).Any(l=>!string.IsNullOrEmpty(l.NormalMap)) ? 1 : 0); break;
                case "Splat": textures[i] = terrain.PaintTexture; break;
                case "Paint1": textures[i] = terrain.PaintTextureFor(0); break;
                case "Paint2" or "Paint3" or "Paint4":
                    if (p.Name[5] - '1' is var group && group * 4 < terrain.Data.LayerCount) textures[i] = terrain.PaintTextureFor(group);
                    break;
                case "Atlas": textures[i] = terrain.LayerAtlasTexture; break;
                case "Tiles1" or "Tiles2" or "Tiles3" or "Tiles4": values[i] = terrain.LayerTilings()[p.Name[5] - '1']; break;
                case "MeadowLayers" when terrain.Landscape != null:
                    int meadow = 0;
                    for (int layerIndex=0; layerIndex<Math.Min(16,terrain.Layers.Count); layerIndex++)
                    {
                        if (terrain.Layers[layerIndex].IsMeadow) meadow |= 1 << layerIndex;
                    }
                    values[i] = new(meadow);
                    break;
                case "CliffLayers" when terrain.Landscape != null:
                    int mask = 0;
                    for (int layerIndex=0; layerIndex<Math.Min(16,terrain.Layers.Count); layerIndex++)
                        if (terrain.Layers[layerIndex].IsRock) mask |= 1 << layerIndex;
                    values[i] = new(mask);
                    break;
                case "Bedding" when terrain.Landscape?.Province is { } beds:
                    values[i] = beds.Bedding;
                    break;
                case "RegionOffset" when terrain.Landscape?.Province is { } province:
                    values[i] = new(province.East, province.North, province.Treeline, 0);
                    break;
                case "SizeX": values[i] = new Vector4(terrain.Size.X); break;
                case "SizeZ": values[i] = new Vector4(terrain.Size.Z); break;
                default:
                    if (p.Name.Length == 6 && p.Name.StartsWith("Layer") && p.Name[5] is >= '1' and <= '4' && LayerAt(terrain, p.Name[5] - '1') is { } layer) textures[i] = layer.Texture;
                    else if (p.Name.Length == 6 && p.Name.StartsWith("Color") && p.Name[5] is >= '1' and <= '4' && LayerAt(terrain, p.Name[5] - '1') is { } colored) values[i] = colored.Color;
                    else if (p.Name.Length == 5 && p.Name.StartsWith("Tile") && p.Name[4] is >= '1' and <= '4' && LayerAt(terrain, p.Name[4] - '1') is { } tiled) values[i] = new Vector4(MathF.Max(tiled.Tiling, 0.05f));
                    break;
            }
        }
        return (values, textures);
    }

    /// <summary>The terrain's settings with its paint swapped for the carried-on land's own paint maps.</summary>
    static (Vector4[] Values, string?[] Textures) BeyondSettings(Shader shader, Terrain terrain, Vector4[] values, string?[] textures, TerrainBeyond.PaintBand band)
    {
        var (own, maps) = ((Vector4[])values.Clone(), (string?[])textures.Clone());
        for (var i = 0; i < own.Length; i++)
        {
            var name = shader.Properties[i].Name;
            var group = name == "Splat" ? 0 : name.Length == 6 && name.StartsWith("Paint") ? name[5] - '1' : -1;
            if (group < 0 || maps[i] is null) continue;
            maps[i] = terrain.Beyond.PaintTexture(group, band);
            own[i] = terrain.Beyond.PaintTiling(band);
        }
        return (own, maps);
    }

    static TerrainLayer? LayerAt(Terrain terrain, int index) => index < terrain.Layers.Count ? terrain.Layers[index] : null;

    /// <summary>False when a box (in the terrain's space) is wholly outside one side of the view.</summary>
    static bool InView(Vector3 min, Vector3 max, Matrix4x4 world, Matrix4x4 viewProjection)
    {
        Span<int> outside = stackalloc int[4];
        var behind = 0;
        for (var i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), world);
            var clip = Vector4.Transform(new Vector4(corner, 1), viewProjection);
            if (clip.W <= 0) { behind++; continue; }
            if (clip.X < -clip.W) outside[0]++;
            if (clip.X > clip.W) outside[1]++;
            if (clip.Y < -clip.W) outside[2]++;
            if (clip.Y > clip.W) outside[3]++;
        }
        if (behind == 8) return false;
        if (behind > 0) return true; // straddling the camera: draw it
        return outside[0] < 8 && outside[1] < 8 && outside[2] < 8 && outside[3] < 8;
    }

    /// <summary>Terrain pieces that block light (at a middling detail level). With a light position and range, only those it can reach.</summary>
    public static void AddCasters(List<ShadowCaster> casters, Scene scene, Vector3 cameraPosition, Vector3? light = null, float range = 0)
    {
        var nodes = new List<Terrain.TerrainNode>();
        foreach (var (entity, terrain) in In(scene))
        {
            if (!terrain.CastShadows) continue;
            var world = entity.Transform.WorldMatrix();
            var camera = ToLocal(world, cameraPosition, out var scale);
            Func<Vector3, Vector3, bool>? reaches = null;
            if (light is { } at)
            {
                var lamp = ToLocal(world, at, out _);
                var reach = range / scale;
                reaches = (min, max) => (Vector3.Clamp(lamp, min, max) - lamp).Length() <= reach;
            }
            nodes.Clear();
            // The sun's shadows come from the ground as it is drawn: a coarser copy stands proud of it here and there, and shades open slopes in patches. (A lamp's few metres can take the coarser one.)
            terrain.SelectNodes(camera, nodes, reaches, light is null ? 0 : 1, DrawLimit(terrain, scale));
            terrain.BuildNodes(nodes);
            foreach (var node in nodes) casters.Add(new ShadowCaster(terrain.NodeMesh(node), world));
        }
    }

    /// <summary>Terrain pieces as solid (un-inked) objects, for what needs every surface's depth: ambient occlusion and volumetric fog.</summary>
    public static void AddSolids(List<OutlineObject> objects, Scene scene, Vector3 cameraPosition, ref int nextId, Matrix4x4? viewProjection = null)
    {
        var nodes = new List<Terrain.TerrainNode>();
        foreach (var (entity, terrain) in In(scene))
        {
            var world = entity.Transform.WorldMatrix();
            var id = (nextId++ - 1) % 255 + 1;
            var camera = ToLocal(world, cameraPosition, out var scale);
            nodes.Clear();
            terrain.SelectNodes(camera, nodes, null, 0, DrawLimit(terrain, scale));
            terrain.BuildNodes(nodes);
            foreach (var node in nodes) objects.Add(new OutlineObject(terrain.NodeMesh(node), world, default, 0, 0, 180, 0, false, false, id));
            if (!terrain.ContinueBeyondEdges) continue;
            var beyond = new List<TerrainBeyond.Node>();
            terrain.Beyond.Select(camera, beyond, viewProjection is { } seen ? (min, max) => InView(min, max, world, seen) : null);   // far and many: only those in view
            foreach (var node in beyond) objects.Add(new OutlineObject(terrain.Beyond.NodeMesh(node), world, default, 0, 0, 180, 0, false, false, id));
        }
    }

    /// <summary>The nearest terrain a ray hits: the object, and how far.</summary>
    public static (Entity Entity, float Distance)? Pick(Scene scene, Ray ray)
    {
        (Entity, float)? nearest = null;
        foreach (var (entity, terrain) in In(scene))
            if (terrain.Raycast(ray.Origin, ray.Direction, 60000, out _, out var distance) && (nearest is null || distance < nearest.Value.Item2))
                nearest = (entity, distance);
        return nearest;
    }
}
