using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A <see cref="Decal"/>'s built-in picture, for when it has no image of its own.</summary>
public enum DecalPicture
{
    /// <summary>A plain square.</summary>
    Square,
    /// <summary>A disc with a soft edge.</summary>
    Round,
    /// <summary>A small crater with a dark middle and chipped rim (with its own bumps).</summary>
    BulletHole,
    /// <summary>Soot, black in the middle and streaked outwards.</summary>
    Scorch,
    /// <summary>A splash with drops around it, in the decal's colour: paint, blood, mud.</summary>
    Splat,
    /// <summary>Cracks running out from the middle (with their own bumps).</summary>
    Cracks,
    /// <summary>A patch with a wandering edge, to use with Smoothness: puddles, oil, damp.</summary>
    Puddle,
    /// <summary>A ring, for markers and targets.</summary>
    Ring,
}

/// <summary>
/// A picture projected onto whatever is in its box, following every bump: bullet holes, blood, posters, road markings, puddles, dirt. It is lit, shadowed and fogged as part of the surface.
/// It points down its own Y: drop one on the ground and it lies there, the top of the picture towards the object's forward; turn it to put it on a wall. Surfaces that light themselves with
/// <c>Lit</c> or <c>PBR</c> show it (all the usual ones, terrain included); water, see-through things and grass don't, nor does a Mesh Renderer with Receive Decals off.
/// <code>
/// if (Physics.Raycast(gun, aim, out var hit)) Decal.Spawn(hit, DecalPicture.BulletHole, size: 0.15f, lifetime: 30);
/// </code>
/// </summary>
public sealed class Decal : Component
{
    /// <summary>The image, with transparency where the surface should show. Empty: the built-in <see cref="Picture"/>.</summary>
    public string? Texture { get; set; }

    /// <summary>The built-in picture used when there is no <see cref="Texture"/>.</summary>
    public DecalPicture Picture { get; set; } = DecalPicture.Square;

    /// <summary>A normal map in the same places as the image, to give it bumps.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NormalMap { get; set; }

    /// <summary>How deep the bumps look (the built-in bullet hole and cracks have some too).</summary>
    public float NormalStrength { get; set; } = 1;

    /// <summary>Multiplies the image.</summary>
    public Vector4 Color { get; set; } = Vector4.One;

    /// <summary>The box it projects through: how wide (X) and long (Z) the picture is, and how deep it reaches (Y), in metres.</summary>
    public Vector3 Size { get; set; } = Vector3.One;

    public float Opacity { get; set; } = 1;

    /// <summary>How squarely a surface must face it to show it: 0 any that isn't turned away, near 1 only what faces it straight on.</summary>
    public float AngleFade { get; set; } = 0.2f;

    /// <summary>Where decals overlap, the higher one is on top (of the same order, the later in the scene).</summary>
    public int Order { get; set; }

    /// <summary>How much of the surface's own colour it covers. 0 leaves the colour and changes only bumps, shine and glow.</summary>
    public float ColorAmount { get; set; } = 1;

    /// <summary>How much of the surface's shine it replaces with <see cref="Smoothness"/> and <see cref="Metallic"/> (0: it takes the surface's).</summary>
    public float ShineAmount { get; set; }

    /// <summary>0 rough to 1 mirror: a puddle is about 0.95.</summary>
    public float Smoothness { get; set; } = 0.5f;
    public float Metallic { get; set; }

    /// <summary>Its own light, in its colours (above 1 glows with Bloom): neon signs, runes, screens.</summary>
    public float Glow { get; set; }

    /// <summary>A sheet of pictures: how many across and down, and which one this shows (counted along the rows from 0).</summary>
    public int Columns { get; set; } = 1;
    public int Rows { get; set; } = 1;
    public int Frame { get; set; }

    /// <summary>Not drawn beyond this many metres; it fades over the last fifth (0: always drawn).</summary>
    public float DrawDistance { get; set; } = 100;

    /// <summary>Removes the object after this many seconds of play (0: it stays).</summary>
    public float Lifetime { get; set; }

    /// <summary>How long it takes to fade away at the end of its <see cref="Lifetime"/>, in seconds.</summary>
    public float FadeOut { get; set; } = 1;

    /// <summary>Seconds of its <see cref="Lifetime"/> gone.</summary>
    [JsonIgnore, Hide] public float Age { get; set; }

    /// <summary>Its opacity now, as its life runs out.</summary>
    [JsonIgnore, Hide]
    public float Fade => Lifetime <= 0 ? 1 : Math.Clamp((Lifetime - Age) / MathF.Max(FadeOut, 1e-3f), 0, 1);

    /// <summary>Its box in the world: a unit cube (-0.5 to 0.5), sized by <see cref="Size"/> and placed by the object.</summary>
    public Matrix4x4 Box()
    {
        var size = Vector3.Max(Vector3.Abs(Size), new Vector3(1e-3f));
        return Matrix4x4.CreateScale(size) * (Entity?.Transform.WorldMatrix() ?? Matrix4x4.Identity);
    }

    // ---------------------------------------------------------------- from scripts

    /// <summary>The most marks <see cref="Spawn(RayHit, DecalPicture, float, float, Vector4?)"/> keeps: past that, each new one removes the oldest.</summary>
    public static int MostSpawned { get; set; } = 200;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, Queue<Entity>> SpawnedIn = new();
    static uint _turn;

    /// <summary>
    /// Leaves a mark where a ray hit, turned a random way about the surface and moving with the thing it hit. <paramref name="lifetime"/> 0 keeps it (until there are more than
    /// <see cref="MostSpawned"/>).
    /// </summary>
    public static Decal? Spawn(RayHit hit, DecalPicture picture, float size = 0.2f, float lifetime = 0, Vector4? color = null) =>
        Spawn(hit.Point, hit.Normal, new Decal { Picture = picture, Size = new(size, MathF.Max(size, 0.1f), size), Lifetime = lifetime, Color = color ?? Vector4.One }, hit.Entity);

    /// <summary>The same with an image from the project.</summary>
    public static Decal? Spawn(RayHit hit, string texture, float size = 0.2f, float lifetime = 0, Vector4? color = null) =>
        Spawn(hit.Point, hit.Normal, new Decal { Texture = texture, Size = new(size, MathF.Max(size, 0.1f), size), Lifetime = lifetime, Color = color ?? Vector4.One }, hit.Entity);

    /// <summary>Puts <paramref name="decal"/> on a surface at <paramref name="point"/> facing <paramref name="normal"/>, as a new object under <paramref name="on"/> (null: on its own).</summary>
    public static Decal? Spawn(Vector3 point, Vector3 normal, Decal decal, Entity? on = null, bool randomTurn = true)
    {
        if (ScriptRunner.ActiveScene is not { } scene) return null;
        if (normal.LengthSquared() < 1e-8f) normal = Vector3.UnitY;
        var entity = new Entity { Name = "Decal" };
        entity.Add(decal);
        var up = Vector3.Normalize(normal);
        // Upright on a wall: the picture's top is towards the sky. On a floor, towards the world's forward.
        var forward = MathF.Abs(up.Y) > 0.99f ? -Vector3.UnitZ : Vector3.Normalize(Vector3.UnitY - up * up.Y);
        if (randomTurn) forward = Vector3.Transform(forward, Quaternion.CreateFromAxisAngle(up, (_turn = unchecked(_turn * 1664525u + 1013904223u)) / (float)uint.MaxValue * MathF.Tau));
        // Something stretched unevenly would skew what is under it: a mark there stands on its own instead.
        if (on is not null)
        {
            Matrix4x4.Decompose(on.Transform.WorldMatrix(), out var scale, out _, out _);
            if (!(MathF.Max(MathF.Abs(scale.X - scale.Y), MathF.Abs(scale.Y - scale.Z)) < MathF.Abs(scale.X) * 0.01f) || scale.X <= 0) on = null;
            else decal.Size /= scale.X;
        }
        scene.Attach(entity, on);
        entity.Transform.SetWorldPosition(point);
        entity.Transform.SetWorldRotation(Facing(up, forward));

        var spawned = SpawnedIn.GetValue(scene, _ => new());
        spawned.Enqueue(entity);
        while (spawned.Count > Math.Max(MostSpawned, 1)) if (spawned.Dequeue() is { Scene: not null } oldest) ScriptRunner.QueueDestroy(oldest);
        return decal;
    }

    /// <summary>The turn that points an object's up along <paramref name="up"/> and its forward (-Z) along <paramref name="forward"/>.</summary>
    public static Quaternion Facing(Vector3 up, Vector3 forward)
    {
        var y = Vector3.Normalize(up);
        var x = Vector3.Cross(forward, y);
        x = x.LengthSquared() > 1e-8f ? Vector3.Normalize(x) : Vector3.Normalize(Vector3.Cross(MathF.Abs(y.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ, y));
        var z = Vector3.Cross(x, y);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
    }

    internal static void UpdateAll(Scene scene, float seconds)
    {
        foreach (var decal in scene.Active<Decal>().Where(d => d.Enabled && d.Lifetime > 0).ToList())
        {
            decal.Age += seconds;
            if (decal.Age >= decal.Lifetime && decal.Entity is { } entity) ScriptRunner.QueueDestroy(entity);
        }
    }
}
