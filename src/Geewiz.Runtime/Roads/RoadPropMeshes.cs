using System.Numerics;

namespace Geewiz;

/// <summary>
/// The meshes of the built-in road props, made in code. Each stands on y = 0 with the road's direction along its local -Z (the way a car faces) and its right along +X: things that reach
/// towards the road reach along -X (so they are right for a prop on the road's right), and a sign's face looks along +Z (towards oncoming traffic).
/// </summary>
public static class RoadPropMeshes
{
    static readonly Dictionary<string, Mesh> Cache = [];

    static Mesh Cached(string key, Func<Mesh> make)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(key, out var mesh)) Cache[key] = mesh = make();
            return mesh;
        }
    }

    static string Key(string name, params float[] values) => name + ":" + string.Join(",", values.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>A street lamp: a pole, an arm that reaches <paramref name="arm"/> metres towards the road, and a lamp head hanging from its end.</summary>
    public static Mesh LampPost(float height = 7, float arm = 2.2f)
    {
        height = MathF.Max(height, 1);
        arm = MathF.Max(arm, 0.3f);
        return Cached(Key("lamp", height, arm), () =>
        {
            var b = new MeshBuilder();
            b.AddCylinder(0.16f, 0.5f, 10);                                                          // a base
            b.AddCylinder(0.075f, height, 10, caps: true);                                           // the pole
            b.AddBox(new Vector3(-arm / 2, height - 0.08f, 0), new Vector3(arm + 0.1f, 0.1f, 0.1f)); // the arm
            b.AddBox(new Vector3(-arm, height - 0.2f, 0), new Vector3(0.85f, 0.14f, 0.32f));         // the head
            b.AddBox(new Vector3(-arm, height - 0.3f, 0), new Vector3(0.7f, 0.04f, 0.26f));          // its glass
            return b.ToMesh("Lamp post");
        });
    }

    /// <summary>A length of guard rail <paramref name="length"/> metres along the road: a corrugated-looking beam on two posts, on the road's side of them.</summary>
    public static Mesh GuardRail(float length = 4)
    {
        length = MathF.Max(length, 0.5f);
        return Cached(Key("rail", length), () =>
        {
            var b = new MeshBuilder();
            foreach (var z in new[] { -length / 4, length / 4 })
                b.AddCylinder(0.055f, 0.95f, 8, caps: true, offset: new Vector3(0, 0, z));            // the posts
            b.AddBox(new Vector3(-0.1f, 0.68f, 0), new Vector3(0.05f, 0.32f, length));               // the beam
            b.AddBox(new Vector3(-0.1f, 0.78f, 0), new Vector3(0.09f, 0.05f, length));               // its ridges
            b.AddBox(new Vector3(-0.1f, 0.58f, 0), new Vector3(0.09f, 0.05f, length));
            return b.ToMesh("Guard rail");
        });
    }

    /// <summary>A road sign on a pole: a square or round plate facing along +Z (towards the traffic of the lane next to it).</summary>
    public static Mesh Sign(float height = 2.4f, bool round = false)
    {
        height = MathF.Max(height, 0.8f);
        return Cached(Key("sign", height, round ? 1 : 0), () =>
        {
            var b = new MeshBuilder();
            b.AddCylinder(0.04f, height, 8, caps: true);
            var size = MathF.Min(0.8f, height * 0.4f);
            var centre = height - size * 0.6f;
            if (round)
            {
                var plate = new MeshBuilder();
                plate.AddCylinder(size / 2, 0.04f, 20, caps: true);
                b.Append(plate.ToMesh(), Matrix4x4.CreateRotationX(MathF.PI / 2) * Matrix4x4.CreateTranslation(0, centre, 0.05f));
            }
            else b.AddBox(new Vector3(0, centre, 0.05f), new Vector3(size, size, 0.04f));
            return b.ToMesh(round ? "Round sign" : "Sign");
        });
    }

    /// <summary>A short post at the edge of the road (a bollard or a marker post), with a cap.</summary>
    public static Mesh Bollard(float height = 0.9f)
    {
        height = MathF.Max(height, 0.2f);
        return Cached(Key("bollard", height), () =>
        {
            var b = new MeshBuilder();
            b.AddCylinder(0.09f, height, 10, caps: true);
            b.AddCylinder(0.115f, 0.08f, 10, caps: true, offset: new Vector3(0, height - 0.06f, 0));
            return b.ToMesh("Bollard");
        });
    }
}
