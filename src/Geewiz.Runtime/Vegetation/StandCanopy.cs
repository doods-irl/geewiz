using System.Numerics;

namespace Geewiz;

public enum CrownForm : byte { Default, Open, Edge, Interior }

/// <summary>Local sky obstruction is solved at authoring time. Runtime consumers share the saved crown footprints.</summary>
public static class StandCanopy
{
    const float Limit = 12;
    const float Lean = .22f;

    public static ScatterData Bake(ScatterData source, IReadOnlyList<ScatterBrush> palette)
    {
        var definitions = palette.Select(b => string.IsNullOrEmpty(b.Tree) ? null : Trees.Find(b.Tree)).ToArray();
        var trees = source.Items;
        var radius = new float[trees.Count];
        var height = new float[trees.Count];
        float largest = 0;
        // Evaluate every tree against the same unmodified stand, including neighbours across grid boundaries.
        for (int i = 0; i < trees.Count; i++)
        {
            var t = trees[i];
            if ((uint)t.Brush >= definitions.Length || definitions[t.Brush] is not { Height: >= 3 } d || t.Scale <= 0) continue;
            height[i] = d.Height * t.Scale;
            radius[i] = Radius(d, palette[t.Brush], t.Scale);
            largest = Math.Max(largest, radius[i]);
        }

        var result = new ScatterData();
        Span<float> sectors = stackalloc float[8];
        for (int i = 0; i < trees.Count; i++)
        {
            var t = trees[i] with { Form = CrownForm.Default, CrownRadius = 0 };
            if (radius[i] == 0) { result.Add(t); continue; }
            var p = t.Position;
            sectors.Clear();
            foreach (var j in source.Near(p, (radius[i] + largest) * 1.55f))
            {
                if (i == j || radius[j] == 0) continue;
                var delta = trees[j].Position - p;
                var distance = new Vector2(delta.X, delta.Z).Length() / (radius[i] + radius[j]);
                if (distance >= 1.55f) continue;
                float mask = (1 - Maths.SmoothStep(.42f, 1.55f, distance))
                    * Maths.SmoothStep(.38f, 1.05f, (delta.Y + height[j]) / height[i]);
                int bin = (int)MathF.Round(MathF.Atan2(delta.Z, delta.X) * (4 / MathF.PI)) & 7;
                for (int k = -1; k <= 1; k++)
                {
                    int s = (bin + k) & 7;
                    sectors[s] = Math.Max(sectors[s], k == 0 ? mask : .55f * mask);
                }
            }
            float shade = 0;
            Vector2 opening = default;
            for (int s = 0; s < 8; s++)
            {
                shade += sectors[s] / 8;
                var (sin, cos) = MathF.SinCos(s * MathF.PI / 4);
                opening -= sectors[s] * new Vector2(cos, sin);
            }
            int count = palette[t.Brush].TreeVariants;
            var form = count < 2 ? CrownForm.Default :
                shade >= .50f ? CrownForm.Interior :
                count >= 3 && shade > .12f && opening.LengthSquared() > .36f &&
                definitions[t.Brush]!.Method == TreeMethod.Growth ? CrownForm.Edge :
                shade >= .31f ? CrownForm.Interior : CrownForm.Open;
            if (form == CrownForm.Edge)
            {
                var axis = Vector3.Transform(Vector3.UnitX, t.Rotation);
                var yaw = MathF.Atan2(axis.Z, axis.X) - MathF.Atan2(opening.Y, opening.X);
                t = t with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) * t.Rotation };
            }
            result.Add(t with { Form = form, CrownRadius = Math.Min(Limit, radius[i] * Width(form)) });
        }
        return result;
    }

    /// <summary>How far the crown of a tree of this kind and size reaches from its trunk, standing on its own.</summary>
    internal static float Radius(TreeDefinition d, ScatterBrush brush, float scale)
    {
        var spread = d.Method == TreeMethod.Growth ? d.Reach : d.BranchLength;
        float shape = d.Crown switch { TreeCrown.Conical => .55f, TreeCrown.Columnar => .45f, _ => .86f };
        float mature = brush.Ecology?.MatureRadius ?? 0;
        return Math.Clamp(mature > 0 ? mature * scale : d.Height * scale * Math.Clamp(spread * shape, .13f, .55f), .4f, Limit);
    }

    static float Width(CrownForm form) => form switch { CrownForm.Interior => .80f, CrownForm.Open => 1.10f, _ => 1 };

    public static Vector3 Centre(ScatterInstance t) => t.Form == CrownForm.Edge
        ? t.Position + Vector3.Transform(Vector3.UnitX, t.Rotation) * (Lean * t.CrownRadius) : t.Position;

    // Spread each form across its share of the existing seed slots.
    internal static int Slot(CrownForm form, int random, int count)
    {
        if (count == 1 || form == CrownForm.Default) return random;
        int stride = Math.Min(3, count);
        int first = form == CrownForm.Interior ? 1 : form == CrownForm.Edge && stride == 3 ? 2 : 0;
        return first + stride * (random % (1 + (count - first - 1) / stride));
    }

    internal static TreeDefinition Shape(TreeDefinition original, int slot)
    {
        var d = original.Clone();
        var form = (slot % 3) switch { 0 => CrownForm.Open, 1 => CrownForm.Interior, _ => CrownForm.Edge };
        d.Reach *= Width(form);
        d.BranchLength *= Width(form);
        float shelter = form == CrownForm.Interior ? 1 : form == CrownForm.Open ? -.45f : 0;
        d.BranchStart = Math.Clamp(d.BranchStart + shelter * .12f, 0, .85f);
        d.Shedding = Math.Clamp(d.Shedding + shelter * .16f, 0, 1);
        if (form == CrownForm.Edge) d.CrownLean = Lean;
        return d;
    }

    // One metre lattice with a shared border. Overlapping crowns multiply transmitted light.
    internal sealed class Field(int x0, int z0)
    {
        const int Size = (int)Grass.ChunkSize;
        const int Pitch = Size + 1;
        readonly float[] _shade = new float[Pitch * Pitch];

        internal void Stamp(ScatterInstance tree)
        {
            var p = Centre(tree);
            float x = p.X - x0, z = p.Z - z0, r = tree.CrownRadius;
            for (int j = Math.Max(0, (int)MathF.Ceiling(z - r)); j <= Math.Min(Size, z + r); j++)
                for (int i = Math.Max(0, (int)MathF.Ceiling(x - r)); i <= Math.Min(Size, x + r); i++)
                {
                    float t = ((i-x)*(i-x) + (j-z)*(j-z)) / (r*r);
                    if (t >= 1) continue;
                    ref float shade = ref _shade[j * Pitch + i];
                    shade += (1 - shade) * .86f * (1 - Maths.SmoothStep(.08f, 1, t));
                }
        }

        internal float At(float x, float z)
        {
            x = Math.Clamp(x - x0, 0, Size);
            z = Math.Clamp(z - z0, 0, Size);
            int i = Math.Min((int)x, Size - 1), j = Math.Min((int)z, Size - 1);
            int k = j * Pitch + i;
            return float.Lerp(float.Lerp(_shade[k], _shade[k+1], x-i),
                float.Lerp(_shade[k+Pitch], _shade[k+Pitch+1], x-i), z-j);
        }
    }

    internal static Field? ForChunk(Scene? scene, int cx, int cz)
    {
        if (scene == null) return null;
        const int size = (int)Grass.ChunkSize;
        Vector3 centre = new((cx+.5f)*size, 0, (cz+.5f)*size);
        Field? field = null;
        foreach (var layer in scene.Active<PaintedInstances>())
        {
            if (!layer.Enabled || !layer.Items.HasCanopy) continue;
            var data = layer.Items;
            foreach (int i in data.Near(centre, size/2 + Limit*(1+Lean)))
            {
                var t = data.Items[i];
                if (t.CrownRadius <= 0 || (uint)t.Brush >= layer.Palette.Count || string.IsNullOrEmpty(layer.Palette[t.Brush].Tree)) continue;
                (field ??= new Field(cx*size, cz*size)).Stamp(t);
            }
        }
        return field;
    }
}
