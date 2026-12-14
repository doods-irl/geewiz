using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>
/// What everything standing on the land (painted trees and rocks, single trees, grass, ground cover) asks about it: the terrains of a scene, a number that changes when any of their
/// shapes (or paint) does, and the ground under a point. The answer is kept for half a second or until a terrain is edited, so a thousand trees don't each walk the scene.
/// </summary>
internal static class GroundFollow
{
    internal sealed record State(Terrain[] Terrains, int Shape, int Look, int Edits, long At);

    static readonly ConditionalWeakTable<Scene, State> Cache = new();

    public static State Of(Scene scene)
    {
        var now = Environment.TickCount64;
        if (Cache.TryGetValue(scene, out var known) && known.Edits == Terrain.Edits && now - known.At < 500) return known;
        var terrains = scene.Active<Terrain>().Where(t => t.Enabled).ToArray();
        var shape = new HashCode();
        var look = new HashCode();
        foreach (var terrain in terrains)
        {
            shape.Add(terrain.HeightVersion);
            shape.Add(terrain.Size);
            shape.Add(terrain.Entity!.Id);
            shape.Add(terrain.Entity.Transform.WorldMatrix());
            look.Add(terrain.Version);
        }
        var state = new State(terrains, shape.ToHashCode() | 1, HashCode.Combine(shape.ToHashCode(), look.ToHashCode()) | 1, Terrain.Edits, now);
        Cache.AddOrUpdate(scene, state);
        return state;
    }

    /// <summary>The highest ground under a point, and which way it faces. Null where there is no terrain.</summary>
    public static (float Height, Vector3 Normal)? Under(Terrain[] terrains, float x, float z)
    {
        (float Height, Vector3 Normal)? best = null;
        var probe = new Vector3(x, 0, z);
        foreach (var terrain in terrains)
        {
            if (!terrain.Contains(probe)) continue;
            var height = terrain.HeightAt(probe);
            if (best is null || height > best.Value.Height) best = (height, terrain.NormalAt(probe));
        }
        return best;
    }
}
