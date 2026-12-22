using System.Numerics;

namespace Geewiz;

/// <summary>
/// A tree seen from far away as a few flat cards: the grown tree drawn on the CPU (its bark and its leaf cards, cut out by the same pictures) from three sides into one
/// picture, and three crossed quads that show it. Nothing is rendered on the GPU, so it works wherever the tree can be grown, and a billboard shows the tree's own
/// leaves and branches rather than a blob. Past <see cref="TreeDefinition.BillboardDistance"/> a tree is drawn like this instead of as meshes.
/// </summary>
public sealed class TreeBillboard
{
    /// <summary>How many sides it is drawn from (cards 60 degrees apart), and the pixels of each side's picture.</summary>
    public const int Views = 3, Size = 256;

    public required Mesh Mesh { get; init; }

    /// <summary>The picture's key in <see cref="Textures"/> (the three sides, side by side).</summary>
    public required string TextureKey { get; init; }

    /// <summary>The Billboard shader with this picture and the tree's height.</summary>
    public required ShaderLayer Material { get; init; }

    /// <summary>The tree's half width and height, in metres (what the cards span).</summary>
    public Vector2 Extent { get; init; }

    /// <summary>The picture again, kept so that it can be put back if the texture cache was cleared.</summary>
    public required Texture Picture { get; init; }

    /// <summary>The impostor's pictures and their keys, if it is one.</summary>
    (string Key, Texture Picture)[] _more = [];

    /// <summary>Makes sure the picture can be found (it is not, after the textures were cleared).</summary>
    public void Ensure()
    {
        if (Textures.Load(TextureKey) is null) Textures.AddEmbedded(TextureKey, Picture);
        foreach (var (key, picture) in _more) if (Textures.Load(key) is null) Textures.AddEmbedded(key, picture);
    }

    /// <summary>A mesh that draws nothing: one triangle with no area. It is the "level" of a tree's bark and leaves that is used where a billboard takes over.</summary>
    public static Mesh Nothing { get; } = new("nothing", [Vector3.Zero, Vector3.Zero, Vector3.Zero], [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [0, 1, 2]);

    static readonly Queue<string> Recent = new();
    static int _counter;

    static Vector3 Colour(ShaderLayer material, Vector3 fallback) =>
        material.Properties.TryGetValue("Color", out var c) && c.Length >= 3 ? new Vector3(c[0], c[1], c[2]) : fallback;

    /// <summary>Draws a grown tree from three sides and makes the cards.</summary>
    public static TreeBillboard Bake(GeneratedTree tree)
    {
        var lod = tree.Lods[0];
        // How far the tree reaches from its trunk and how high it is.
        float reach = 0.5f, top = 0.5f;
        foreach (var mesh in new[] { lod.Bark, lod.Leaves })
            if (mesh is not null)
                foreach (var p in mesh.Positions) { reach = MathF.Max(reach, MathF.Max(MathF.Abs(p.X), MathF.Abs(p.Z))); top = MathF.Max(top, p.Y); }
        reach *= 1.03f;
        top *= 1.02f;

        var width = Size * Views;
        var pixels = new byte[width * Size * 4];
        var depth = new float[width * Size];
        Array.Fill(depth, float.MinValue);

        var barkColour = Colour(tree.BarkMaterial, new Vector3(0.4f, 0.3f, 0.22f));
        var leafColour = Colour(tree.LeafMaterial, new Vector3(0.3f, 0.5f, 0.2f));
        var cutout = tree.LeafMaterial.Textures.TryGetValue("Cutout", out var key) ? Textures.Load(key) : null;
        var box = lod.Leaves?.Bounds ?? lod.Bark.Bounds;
        var (centre, half) = (box.Center, Vector3.Max(box.Size * 0.5f, new Vector3(0.1f)));

        for (var view = 0; view < Views; view++)
        {
            var angle = view * MathF.PI / Views;
            var right = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            var toward = new Vector3(-MathF.Sin(angle), 0, MathF.Cos(angle));
            void Draw(Mesh mesh, bool leaf)
            {
                var (positions, indices, uvs) = (mesh.Positions, mesh.Indices, mesh.UVs);
                for (var t = 0; t + 2 < indices.Count; t += 3)
                {
                    int a = (int)indices[t], b = (int)indices[t + 1], c = (int)indices[t + 2];
                    Vector3 pa = positions[a], pb = positions[b], pc = positions[c];
                    Vector2 Project(Vector3 p) => new(view * Size + (Vector3.Dot(p, right) + reach) / (2 * reach) * Size, (1 - p.Y / top) * Size);
                    Vector2 sa = Project(pa), sb = Project(pb), sc = Project(pc);
                    var area = (sb.X - sa.X) * (sc.Y - sa.Y) - (sb.Y - sa.Y) * (sc.X - sa.X);
                    if (MathF.Abs(area) < 1e-6f) continue;
                    var (x0, x1) = ((int)MathF.Max(MathF.Floor(MathF.Min(sa.X, MathF.Min(sb.X, sc.X))), view * Size), (int)MathF.Min(MathF.Ceiling(MathF.Max(sa.X, MathF.Max(sb.X, sc.X))), (view + 1) * Size - 1));
                    var (y0, y1) = ((int)MathF.Max(MathF.Floor(MathF.Min(sa.Y, MathF.Min(sb.Y, sc.Y))), 0), (int)MathF.Min(MathF.Ceiling(MathF.Max(sa.Y, MathF.Max(sb.Y, sc.Y))), Size - 1));
                    for (var y = y0; y <= y1; y++)
                        for (var x = x0; x <= x1; x++)
                        {
                            Vector2 p = new(x + 0.5f, y + 0.5f);
                            var w0 = ((sb.X - p.X) * (sc.Y - p.Y) - (sb.Y - p.Y) * (sc.X - p.X)) / area;
                            var w1 = ((sc.X - p.X) * (sa.Y - p.Y) - (sc.Y - p.Y) * (sa.X - p.X)) / area;
                            var w2 = 1 - w0 - w1;
                            if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                            var world = pa * w0 + pb * w1 + pc * w2;
                            var z = Vector3.Dot(world, toward);
                            var at = y * width + x;
                            if (z <= depth[at]) continue;
                            Vector3 rgb;
                            if (leaf)
                            {
                                var pictured = Vector3.One;
                                if (cutout is not null && uvs is not null)
                                {
                                    var uv = uvs[a] * w0 + uvs[b] * w1 + uvs[c] * w2;
                                    var tx = Math.Clamp((int)(uv.X * cutout.Width), 0, cutout.Width - 1);
                                    var ty = Math.Clamp((int)(GrassMesh.Along(uv.Y) * cutout.Height), 0, cutout.Height - 1);
                                    var i = (ty * cutout.Width + tx) * 4;
                                    if (cutout.Pixels[i + 3] < 128) continue;
                                    pictured = new Vector3(cutout.Pixels[i], cutout.Pixels[i + 1], cutout.Pixels[i + 2]) / 255f;
                                }
                                // Darker inside the crown, lighter outside and on top, as the Leaves shader does.
                                var fromMiddle = (world - centre) / half;
                                var outer = MathF.Min(fromMiddle.Length(), 1);
                                var s = Math.Clamp((outer - 0.2f) / 0.75f, 0, 1);
                                var shade = (0.45f + 0.55f * s * s * (3 - 2 * s)) * (0.92f + 0.08f * Math.Clamp(fromMiddle.Y, -1, 1));
                                rgb = leafColour * pictured * shade;
                            }
                            else rgb = barkColour * (0.55f + 0.3f * Math.Clamp(world.Y / top, 0, 1));
                            depth[at] = z;
                            var o = at * 4;
                            (pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]) = (Byte(rgb.X), Byte(rgb.Y), Byte(rgb.Z), 255);
                        }
                }
            }
            Draw(lod.Bark, false);
            if (lod.Leaves is { } leaves) Draw(leaves, true);
        }
        Dilate(pixels, width, Size);

        var texture = new Texture("tree billboard", width, Size, pixels);
        var textureKey = $"generated:billboard-{Interlocked.Increment(ref _counter)}";
        lock (Recent)
        {
            Textures.AddEmbedded(textureKey, texture);
            Recent.Enqueue(textureKey);
            while (Recent.Count > 400) Textures.RemoveEmbedded(Recent.Dequeue());   // the oldest pictures go (a billboard still in use puts its own back: see Ensure)
        }

        var builder = new MeshBuilder();
        for (var view = 0; view < Views; view++)
        {
            var angle = view * MathF.PI / Views;
            var right = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            var normal = new Vector3(-MathF.Sin(angle), 0, MathF.Cos(angle));
            Vector3 soft = Vector3.Normalize(Vector3.UnitY * 0.7f + normal * 0.3f);
            int Corner(float side, float height, float u, float v) => builder.AddVertex(right * (side * reach) + Vector3.UnitY * (height * top), soft, new Vector2((view + u) / Views, v));
            var (bl, br, tr, tl) = (Corner(-1, 0, 0, 1), Corner(1, 0, 1, 1), Corner(1, 1, 1, 0), Corner(-1, 1, 0, 0));
            builder.AddTriangle(bl, br, tr);
            builder.AddTriangle(bl, tr, tl);
        }
        if (tree.BillboardViews >= 2)
        {
            var n = Math.Clamp(tree.BillboardViews, 2, 16);
            var drawn = TreeImpostor.Get(tree, n, tree.BillboardPixels);
            TreeImpostor.AddCard(builder, drawn.Outline);
            var number = Interlocked.Increment(ref _counter);
            (string Key, Texture Picture)[] more = [($"generated:impostor-{number}", drawn.Colour), ($"generated:impostor-shape-{number}", drawn.Shape)];
            lock (Recent)
                foreach (var (name, picture) in more) { Textures.AddEmbedded(name, picture); Recent.Enqueue(name); }
            var leaf = tree.LeafMaterial.Properties;
            var material = new ShaderLayer
            {
                Shader = "Impostor",
                Properties = new()
                {
                    ["Grid"] = [n], ["Pixels"] = [drawn.Colour.Width / n], ["Middle"] = [drawn.Centre.X, drawn.Centre.Y, drawn.Centre.Z, drawn.Radius],
                    ["Height"] = [top], ["FadeFrom"] = [tree.BillboardFrom], ["FadeTo"] = [tree.BillboardTo],
                },
                Textures = new() { ["Cutout"] = textureKey, ["Views"] = more[0].Key, ["Shape"] = more[1].Key },
            };
            foreach (var name in new[] { "Crown", "CrownSize", "Variation", "CanopyShade", "Softness", "Translucency" })
                if (leaf.TryGetValue(name, out var value)) material.Properties[name] = value;
            return new TreeBillboard { Mesh = builder.ToMesh("Tree impostor"), TextureKey = textureKey, Picture = texture, Extent = new Vector2(reach, top), Material = material, _more = more };
        }
        return new TreeBillboard
        {
            Mesh = builder.ToMesh("Tree billboard"), TextureKey = textureKey, Picture = texture, Extent = new Vector2(reach, top),
            Material = new ShaderLayer
            {
                Shader = "Billboard", Properties = new() { ["Height"] = [top], ["Brightness"] = tree.LeafMaterial.Properties.GetValueOrDefault("BillboardBrightness") ?? [1.15f], ["FadeFrom"] = [tree.BillboardFrom], ["FadeTo"] = [tree.BillboardTo] },
                Textures = new() { ["Cutout"] = textureKey },
            },
        };
    }

    static byte Byte(float v) => (byte)Math.Clamp((int)(v * 255 + 0.5f), 0, 255);

    /// <summary>Spreads the colour of the edge pixels two pixels into the see-through background (alpha stays 0), so the picture's smoothing at an edge doesn't blend in black.</summary>
    static void Dilate(byte[] pixels, int width, int height)
    {
        for (var round = 0; round < 2; round++)
        {
            var copy = (byte[])pixels.Clone();
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var i = (y * width + x) * 4;
                    if (copy[i + 3] != 0 || (pixels[i] | pixels[i + 1] | pixels[i + 2]) != 0) continue;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) continue;
                            var j = (ny * width + nx) * 4;
                            if (copy[j + 3] == 0 && (copy[j] | copy[j + 1] | copy[j + 2]) == 0) continue;
                            (pixels[i], pixels[i + 1], pixels[i + 2]) = (copy[j], copy[j + 1], copy[j + 2]);
                            dx = 2; dy = 2;
                        }
                }
        }
    }
}
