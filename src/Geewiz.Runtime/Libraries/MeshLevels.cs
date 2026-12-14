using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>
/// Simplified copies of meshes, made once each and kept as long as the mesh is: the first time a level is asked for it is made in the background (the caller draws the full
/// mesh meanwhile), so a scene of detailed models doesn't stall while they are simplified.
/// </summary>
public static class MeshLevels
{
    static readonly ConditionalWeakTable<Mesh, Dictionary<float, Task<Mesh>>> Made = new();

    /// <summary>The mesh at <paramref name="detail"/> of its triangles, if it is ready (null: it is being made).</summary>
    public static Mesh? Get(Mesh mesh, float detail)
    {
        var task = Start(mesh, detail);
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    /// <summary>The level, when it is ready.</summary>
    public static Task<Mesh> Start(Mesh mesh, float detail)
    {
        detail = MathF.Round(Math.Clamp(detail, 0.001f, 1f), 3);
        var levels = Made.GetValue(mesh, static _ => []);
        lock (levels)
        {
            if (!levels.TryGetValue(detail, out var task))
                levels[detail] = task = detail >= 1 ? Task.FromResult(mesh) : Task.Run(() => MeshSimplifier.Reduce(mesh, detail));
            return task;
        }
    }
}
