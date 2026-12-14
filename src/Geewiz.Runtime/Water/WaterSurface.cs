using System.Numerics;

namespace Geewiz;

/// <summary>A surface of water that floating things can ask about: <see cref="Water"/> (lakes and oceans) and <see cref="River"/>.</summary>
public interface IWaterSurface
{
    /// <summary>Whether a point of the world is over this water (the height does not matter).</summary>
    bool Contains(Vector3 world);

    /// <summary>The height of the surface (world Y) over a point's x and z, waves and ripples included.</summary>
    float HeightAt(Vector3 world);

    /// <summary>How fast, and which way, the water moves at a point, in metres a second (zero for still water).</summary>
    Vector3 FlowAt(Vector3 world);

    /// <summary>How the water looks from inside: what it absorbs, its colours and how strong the caustics are.</summary>
    WaterLook Look { get; }
}

/// <summary>
/// What being under water looks like: <see cref="Absorption"/> is how much of each colour of light the water takes away per metre (red goes first, so deep water is blue-green and
/// dark), <see cref="DeepColor"/> and <see cref="ShallowColor"/> are the colours of the water seen from inside (display colours), and <see cref="Caustics"/> how strongly the sun's focused
/// lines show on what lies under the surface (0 none).
/// </summary>
public readonly record struct WaterLook(Vector3 Absorption, Vector3 DeepColor, Vector3 ShallowColor, float Caustics)
{
    /// <summary>The look from a water's colours: <paramref name="clarity"/> is how many metres you can see, and the bluer and greener the shallow colour, the more red is absorbed.</summary>
    public static WaterLook From(Vector4 shallow, Vector4 deep, float clarity, float caustics)
    {
        var k = 1.5f / MathF.Max(clarity, 0.05f);
        var tint = new Vector3(shallow.X, shallow.Y, shallow.Z);
        var absorption = Vector3.Max((Vector3.One - tint * 0.8f) * k, new Vector3(0.02f / MathF.Max(clarity, 0.05f)));
        return new WaterLook(absorption, new Vector3(deep.X, deep.Y, deep.Z), tint, MathF.Max(caustics, 0));
    }
}

/// <summary>Finds the water over a point, whatever kind it is.</summary>
public static class WaterSurface
{
    /// <summary>The enabled lakes, oceans and rivers of a scene that are active in it: ask <see cref="At(IReadOnlyList{IWaterSurface}, Vector3)"/> about many points with one list, instead of searching the scene for each.</summary>
    public static IWaterSurface[] Collect(Scene scene) =>
        [.. scene.Active<IWaterSurface>().Where(s => s is not Component { Enabled: false })];

    /// <summary>The water over a point: of all the enabled lakes, oceans and rivers whose area is over it, the one with the highest surface there. Null when there is none.</summary>
    public static IWaterSurface? At(Scene scene, Vector3 world)
    {
        IWaterSurface? best = null;
        var bestHeight = float.NegativeInfinity;
        foreach (var surface in scene.Active<IWaterSurface>())
        {
            if (surface is Component { Enabled: false } || !surface.Contains(world)) continue;
            var height = surface.HeightAt(world);
            if (height > bestHeight) (best, bestHeight) = (surface, height);
        }
        return best;
    }

    /// <summary>The same, from a list made once with <see cref="Collect"/> (the fast way to ask about many points: a physics step's floating bodies).</summary>
    public static IWaterSurface? At(IReadOnlyList<IWaterSurface> surfaces, Vector3 world)
    {
        IWaterSurface? best = null;
        var bestHeight = float.NegativeInfinity;
        for (var i = 0; i < surfaces.Count; i++)
        {
            var surface = surfaces[i];
            if (!surface.Contains(world)) continue;
            var height = surface.HeightAt(world);
            if (height > bestHeight) (best, bestHeight) = (surface, height);
        }
        return best;
    }
}
