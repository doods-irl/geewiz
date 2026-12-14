using System.Numerics;

namespace Geewiz;

/// <summary>Where a point is under water: which <see cref="Surface"/>, the height of its surface right above the point (<see cref="Level"/>, waves included), how far below it the point is, and how the water looks from inside.</summary>
public readonly record struct UnderwaterState(IWaterSurface Surface, float Level, float Depth, WaterLook Look);

/// <summary>Asks whether a point (the camera, a diver, a swimming character) is under water.</summary>
public static class Underwater
{
    /// <summary>
    /// The water a point is under: the lake, ocean or river over it (the highest surface there) when the point is below the surface at that spot. Null when it is out of the water or
    /// no water is over it. A river and an ocean have no floor of their own: a point below the surface is under water whether or not the ground is just below it.
    /// </summary>
    public static UnderwaterState? At(Scene scene, Vector3 point)
    {
        if (WaterSurface.At(scene, point) is not { } surface) return null;
        var level = surface.HeightAt(point);
        return point.Y < level ? new UnderwaterState(surface, level, level - point.Y, surface.Look) : null;
    }

    /// <summary>Whether a point is under water.</summary>
    public static bool Is(Scene scene, Vector3 point) => At(scene, point) is not null;
}
