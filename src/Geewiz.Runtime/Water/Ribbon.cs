using System.Numerics;

namespace Geewiz;

/// <summary>A long thin surface drawn in pieces (a river, a road): each piece has its own mesh and box, so the camera culls a long one piece by piece.</summary>
internal interface IRibbon
{
    /// <summary>How many pieces there are.</summary>
    int ChunkCount { get; }

    /// <summary>Each piece: its mesh and the box round it (in the mesh's own space, ripples and the like included).</summary>
    (Mesh Mesh, Vector3 Min, Vector3 Max)[] Pieces();

    /// <summary>Where the meshes' space is in the world.</summary>
    Matrix4x4 World { get; }
}

/// <summary>The pieces of a <see cref="IRibbon"/> that are in view, one copy of each, at the ribbon's place. Casts no shadows.</summary>
internal sealed class RibbonField(IRibbon owner) : InstanceField
{
    readonly List<InstanceDraw> _draws = [];

    public override int Count => owner.ChunkCount;
    public override bool IsEmpty => owner.ChunkCount == 0;

    public override ReadOnlySpan<InstanceDraw> Visible(in Frustum frustum, Vector3 camera, float drawDistance, Vector3 frustumOrigin = default)
    {
        _draws.Clear();
        TrianglesLast = 0;
        var world = owner.World;
        foreach (var (mesh, min, max) in owner.Pieces())
        {
            // The piece's box in the world, as the box round its eight corners.
            var (lo, hi) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            for (var i = 0; i < 8; i++)
            {
                var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), world);
                (lo, hi) = (Vector3.Min(lo, corner), Vector3.Max(hi, corner));
            }
            if (!frustum.Intersects(lo - frustumOrigin, hi - frustumOrigin)) continue;
            if (drawDistance > 0 && Vector3.Distance(camera, (lo + hi) / 2) - Vector3.Distance(lo, hi) / 2 > drawDistance) continue;
            _draws.Add(new InstanceDraw(mesh, [world], 1, 0));
            TrianglesLast += mesh.TriangleCount;
        }
        DrawnLast = _draws.Count;
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_draws);
    }

    public override ReadOnlySpan<InstanceDraw> Near(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null) => default;
    public override InstanceDraw[] NearCopy(Vector3 centre, float radius, Vector3 origin, Vector3? lodPoint = null) => [];
}
