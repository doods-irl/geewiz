using System.Numerics;

namespace Geewiz;

/// <summary>
/// A light that is not a <see cref="Light"/> component: one of many that a component makes from its own data (the lamps of a <see cref="RoadProps"/>), so there can be hundreds of them. Only the few
/// nearest the camera are used each frame (a shader sees at most eight point and spot lights at once).
/// </summary>
/// <param name="Color">Colour × intensity, as a light component's.</param>
/// <param name="Direction">A spot light's way, a unit vector (zero for a point light).</param>
/// <param name="NightOnly">Only gives light when the scene is dark (its sun is low or off and its ambient light dim): it fades in at dusk and out at dawn.</param>
/// <param name="FadeDistance">From this far from the camera it fades out (and is gone at the distance).</param>
public readonly record struct VirtualLight(Vector3 Position, Vector3 Color, float Range, Vector3 Direction, float CosOuter, float CosInner, bool NightOnly, float FadeDistance);

/// <summary>A component that gives lights without being a <see cref="Light"/> (see <see cref="VirtualLight"/>).</summary>
public interface IVirtualLights
{
    bool Enabled { get; }

    /// <summary>Adds the lights within <paramref name="maxDistance"/> of the camera, each with its distance from it.</summary>
    void Collect(Vector3 camera, float maxDistance, List<(VirtualLight Light, float Distance)> into);
}
