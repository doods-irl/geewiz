using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor;

/// <summary>Four area-weighted regions of a model, packed as offset/area and normal/coherence pairs.
/// A flat region has one clear direction. A closed region has cancelling normals.</summary>
internal static class MeshEmitter
{
    sealed class Entry
    {
        internal Mesh? Mesh;
        internal int Version;
        internal Vector3 Scale;
        internal Vector4[]? Samples;
    }

    static readonly ConditionalWeakTable<MeshRenderer, Entry> Cache = new();

    // Samples stay in the oriented box's frame. Camera moves, translation and rotation
    // don't require another traversal of the triangles. Animated meshes use the box.
    internal static Vector4[]? Samples(MeshRenderer renderer, Mesh mesh, Vector3 scale)
    {
        if (renderer.Entity?.Get<Animator>() is { Enabled: true }) return null;
        var entry = Cache.GetValue(renderer, static _ => new Entry());
        lock (entry)
        {
            if (entry.Mesh == mesh && entry.Version == mesh.Version && entry.Scale == scale) return entry.Samples;
            entry.Samples = Build(mesh, scale);
            (entry.Mesh, entry.Version, entry.Scale) = (mesh, mesh.Version, scale);
            return entry.Samples;
        }
    }

    internal static Vector4[]? Build(Mesh mesh, Vector3 scale)
    {
        var size = mesh.Bounds.Size * Vector3.Abs(scale);
        int major = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        int minor = (major + 1) % 3, other = (major + 2) % 3;
        if (size[minor] < size[other]) minor = other;
        if (size[major] < 1e-6f) return null;
        bool strip = size[major] > 2 * size[minor];
        var centre = mesh.Bounds.Center;
        var samples = new Vector4[2 * Shaders.MeshLightRegions];
        Vector3 Vertex(int index) => (mesh.Positions[(int)mesh.Indices[index]] - centre) * scale;
        for (int i = 0; i < mesh.TriangleCount * 3; i += 3)
        {
            var a = Vertex(i);
            var b = Vertex(i + 1);
            var c = Vertex(i + 2);
            var face = Vector3.Cross(b - a, c - a) * .5f;
            float area = face.Length();
            if (!(area > 1e-12f) || !float.IsFinite(area)) continue;
            var p = (a + b + c) / 3;
            int region = strip
                ? Math.Clamp((int)((p[major] / size[major] + .5f) * 4), 0, 3)
                : (p[major] >= 0 ? 2 : 0) + (p[minor] >= 0 ? 1 : 0);
            samples[region * 2] += new Vector4(p * area, area);
            samples[region * 2 + 1] += new Vector4(face, 0);
        }
        bool any = false;
        for (int j = 0; j < samples.Length; j += 2)
        {
            float area = samples[j].W;
            if (area == 0) continue;
            any = true;
            samples[j] /= area;
            samples[j].W = area;
            var n = samples[j + 1] / area;
            float coherence = n.Length();
            samples[j + 1] = n / MathF.Max(coherence, 1e-6f);
            samples[j + 1].W = Math.Clamp(coherence, 0, 1);
        }
        return any ? samples : null;
    }
}
