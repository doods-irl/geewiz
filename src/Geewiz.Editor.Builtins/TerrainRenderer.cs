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

    /// <summary>Draws every terrain with the Terrain shader.</summary>
    public static void Draw(IRenderContext context, Scene scene, RenderView view)
    {
        var shader = Shaders.Find("Terrain");
        if (shader is null) return;
        foreach (var (entity, terrain) in In(scene))
        {
            var world = entity.Transform.WorldMatrix();
            var (values, textures) = Settings(shader, terrain);
            for (var cz = 0; cz < terrain.ChunksAcross; cz++)
                for (var cx = 0; cx < terrain.ChunksAcross; cx++)
                {
                    var centre = Vector3.Transform(terrain.ChunkCenter(cx, cz), world);
                    if (!Visible(terrain, world, cx, cz, view.ViewProjection)) continue;
                    var lod = terrain.LodFor(Vector3.Distance(centre, view.CameraPosition));
                    context.DrawMesh(terrain.ChunkMesh(cx, cz, lod), world, shader, values, view, receiveShadows: true, textures);
                }
        }
    }

    /// <summary>The terrain shader's values and textures for a terrain's layers and paint.</summary>
    public static (Vector4[] Values, string?[] Textures) Settings(Shader shader, Terrain terrain)
    {
        var values = new Vector4[shader.Properties.Count];
        var textures = new string?[shader.Properties.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var p = shader.Properties[i];
            values[i] = p.Kind == ShaderPropertyKind.Texture ? new Vector4(1, 1, 0, 0) : p.Default;
            switch (p.Name)
            {
                case "Splat": textures[i] = terrain.PaintTexture; break;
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

    static TerrainLayer? LayerAt(Terrain terrain, int index) => index < terrain.Layers.Count ? terrain.Layers[index] : null;

    /// <summary>False when the chunk's box is wholly outside one side of the view.</summary>
    static bool Visible(Terrain terrain, Matrix4x4 world, int cx, int cz, Matrix4x4 viewProjection)
    {
        var cell = terrain.CellSize;
        float x0 = (cx * Terrain.ChunkCells - (terrain.Resolution - 1) / 2f) * cell.X, x1 = x0 + Terrain.ChunkCells * cell.X;
        float z0 = (cz * Terrain.ChunkCells - (terrain.Resolution - 1) / 2f) * cell.Y, z1 = z0 + Terrain.ChunkCells * cell.Y;
        Span<int> outside = stackalloc int[4];
        var behind = 0;
        for (var i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? x0 : x1, (i & 2) == 0 ? 0 : terrain.Size.Y, (i & 4) == 0 ? z0 : z1), world);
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
        foreach (var (entity, terrain) in In(scene))
        {
            if (!terrain.CastShadows) continue;
            var world = entity.Transform.WorldMatrix();
            var reach = Terrain.ChunkCells * MathF.Max(terrain.CellSize.X, terrain.CellSize.Y);
            for (var cz = 0; cz < terrain.ChunksAcross; cz++)
                for (var cx = 0; cx < terrain.ChunksAcross; cx++)
                {
                    var centre = Vector3.Transform(terrain.ChunkCenter(cx, cz), world);
                    if (light is { } at && Vector3.Distance(centre, at) > range + reach) continue;
                    var lod = Math.Max(1, terrain.LodFor(Vector3.Distance(centre, cameraPosition)));
                    casters.Add(new ShadowCaster(terrain.ChunkMesh(cx, cz, lod), world));
                }
        }
    }

    /// <summary>Terrain pieces as solid (un-inked) objects, for what needs every surface's depth: ambient occlusion and volumetric fog.</summary>
    public static void AddSolids(List<OutlineObject> objects, Scene scene, Vector3 cameraPosition, ref int nextId)
    {
        foreach (var (entity, terrain) in In(scene))
        {
            var world = entity.Transform.WorldMatrix();
            var id = (nextId++ - 1) % 255 + 1;
            for (var cz = 0; cz < terrain.ChunksAcross; cz++)
                for (var cx = 0; cx < terrain.ChunksAcross; cx++)
                {
                    var lod = terrain.LodFor(Vector3.Distance(Vector3.Transform(terrain.ChunkCenter(cx, cz), world), cameraPosition));
                    objects.Add(new OutlineObject(terrain.ChunkMesh(cx, cz, lod), world, default, 0, 0, 180, 0, false, false, id));
                }
        }
    }

    /// <summary>The nearest terrain a ray hits: the object, and how far.</summary>
    public static (Entity Entity, float Distance)? Pick(Scene scene, Ray ray)
    {
        (Entity, float)? nearest = null;
        foreach (var (entity, terrain) in In(scene))
            if (terrain.Raycast(ray.Origin, ray.Direction, 5000, out _, out var distance) && (nearest is null || distance < nearest.Value.Item2))
                nearest = (entity, distance);
        return nearest;
    }
}
