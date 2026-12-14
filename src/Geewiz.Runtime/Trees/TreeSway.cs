using System.Numerics;

namespace Geewiz;

/// <summary>
/// What a grown tree's vertex carries so the Bark and Leaves shaders can sway the tree as one structure: the trunk bends about its foot, each branch turns about the
/// point where it leaves the trunk (carried there by the trunk's bend), each twig about the point where it leaves its branch (carried by both), and leaves ride on
/// the twig they grow from. Branches past the second generation are carried rigidly by their twig.
/// <para>
/// <see cref="Data"/> (the mesh's <c>Dynamics</c>): x the tier (1 trunk, 2 a branch or what it carries, 3 a twig or what it carries; 0: not a tree), y the branch's
/// own phase, z the twig's, w unused. <see cref="Anchor1"/>: where the branch joins the trunk (in the tree's own space) and, in w, how far along the branch, as a share
/// of its length, the vertex sits; for a twig and what it carries, how far along the branch the twig leaves it. <see cref="Anchor2"/>: the same for the twig.
/// </para>
/// </summary>
public readonly record struct TreeSwayData(Vector4 Data, Vector4 Anchor1, Vector4 Anchor2)
{
    /// <summary>The tier in <see cref="Data"/>: 1 trunk, 2 branch, 3 twig.</summary>
    public int Tier => (int)MathF.Round(Data.X);

    public static TreeSwayData Lerp(TreeSwayData a, TreeSwayData b, float t) =>
        new(Vector4.Lerp(a.Data, b.Data, t), Vector4.Lerp(a.Anchor1, b.Anchor1, t), Vector4.Lerp(a.Anchor2, b.Anchor2, t));

    /// <summary>Puts this on every vertex the builder adds from now on.</summary>
    public void Apply(MeshBuilder builder)
    {
        builder.VertexData = Data;
        builder.VertexAnchors = (Anchor1, Anchor2);
    }
}

/// <summary>
/// One branch's place in the sway hierarchy: its generation, and the pivots and phases of the branch and twig that carry it. <see cref="At"/> gives the data for a
/// point a share of the way along it; <see cref="Child"/> the place of a branch that leaves it.
/// </summary>
public readonly record struct TreeSwayFrame(int Level, Vector3 Pivot1, float Share1, float Phase1, Vector3 Pivot2, float Share2, float Phase2)
{
    public static TreeSwayFrame Trunk => new(0, default, 0, 0, default, 0, 0);

    /// <summary>The data for a point <paramref name="t"/> of the way along this branch (0 where it leaves its parent, 1 its tip).</summary>
    public TreeSwayData At(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return Level switch
        {
            <= 0 => new(new Vector4(1, 0, 0, 0), default, default),
            1 => new(new Vector4(2, Phase1, 0, 0), new Vector4(Pivot1, t), default),
            2 => new(new Vector4(3, Phase1, Phase2, 0), new Vector4(Pivot1, Share1), new Vector4(Pivot2, t)),
            _ => new(new Vector4(3, Phase1, Phase2, 0), new Vector4(Pivot1, Share1), new Vector4(Pivot2, Share2)),
        };
    }

    /// <summary>The place of a branch leaving this one at <paramref name="origin"/>, <paramref name="t"/> of the way along it, with its own <paramref name="phase"/> (0 to 1).</summary>
    public TreeSwayFrame Child(Vector3 origin, float t, float phase)
    {
        t = Math.Clamp(t, 0, 1);
        return Level switch
        {
            <= 0 => new(1, origin, 0, phase, default, 0, 0),
            1 => new(2, Pivot1, t, Phase1, origin, 0, phase),
            2 => new(3, Pivot1, Share1, Phase1, Pivot2, t, Phase2),
            _ => this with { Level = Level + 1 },
        };
    }

    /// <summary>A phase from 0 to 1 for a branch's number (the same number always gives the same phase).</summary>
    public static float PhaseOf(int id)
    {
        var h = (uint)id * 2654435761u;
        h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
        return (h & 0xFFFFFF) / (float)0x1000000;
    }
}
