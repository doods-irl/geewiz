using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>What a laser draws where it lands (see <see cref="Light.DotShape"/>).</summary>
public enum LaserDot { Round, Ring, Cross, Crosshair, Line, Star, Grid, Picture }

/// <summary>One straight stretch of a laser's beam, in the world. <paramref name="Start"/> is how far the light has come before it (after a mirror: the stretches before).</summary>
public readonly record struct LaserSegment(Vector3 From, Vector3 To, float Start);

/// <summary>What a laser lands on: the object, the place, the way its surface faces (towards the laser), and how far the light has come.</summary>
/// <param name="Slack">How far the surface as drawn may be from <paramref name="Point"/>: ground and trees far away are drawn coarser than they are.</param>
public readonly record struct LaserHit(Entity? Entity, Vector3 Point, Vector3 Normal, float Distance, float Slack = 0.05f);

/// <summary>Where a laser's light goes: its straight stretches (more than one when mirrors turn it), and what it lands on (null: nothing within its range).</summary>
/// <param name="Right">The dot's own right and up where it lands, turned by the mirrors on the way.</param>
public sealed record LaserPath(LaserSegment[] Segments, LaserHit? Hit, Vector3 Right, Vector3 Up);

/// <summary>A stretch of beam as the renderer is given it.</summary>
public readonly record struct LaserBeamView(LaserSegment Segment, float Radius, float Spread, Vector3 Color, float ClearAir, float InFog, float Dust, bool First);

/// <summary>A dot as the renderer is given it: its half size, its axes, and its look.</summary>
public readonly record struct LaserDotView(LaserHit Hit, Vector3 Right, Vector3 Up, float Radius, Vector3 Color, LaserDot Shape, float Thickness, float Softness, float Glow, float Core, float Speckle, string? Picture);

/// <summary>The lasers one picture shows.</summary>
public sealed record LaserFrame(LaserBeamView[] Beams, LaserDotView[] Dots, float Time)
{
    public const int MaxBeams = 16, MaxDots = 8, MaxPictures = 4;
    public static readonly LaserFrame None = new([], [], 0);
    public bool IsEmpty => Beams.Length == 0 && Dots.Length == 0;
}

/// <summary>
/// Follows the light of lasers (<see cref="LightType.Laser"/>). In a script: <c>if (Laser.HitOf(light) is { } hit &amp;&amp; hit.Entity == door) Open();</c>.
/// <para>A laser stops at the first thing drawn in its way: a mesh, the ground, or (while the game runs) a solid collider with no mesh of its own, such as a painted tree or rock.
/// It passes through see-through materials, water, and the object it is on.</para>
/// </summary>
public static class Laser
{
    sealed class Kept { public LaserPath? Path; public long At; public Matrix4x4 World; }
    static readonly ConditionalWeakTable<ILightSource, Kept> Paths = [];

    /// <summary>What a laser lands on now, or null.</summary>
    public static LaserHit? HitOf(ILightSource light) => Follow(light)?.Hit;

    /// <summary>Where a laser's light goes, now.</summary>
    public static LaserPath? Follow(ILightSource light)
    {
        if (light.Entity is not { Scene: { } scene } entity) return null;
        var world = entity.Transform.WorldMatrix();
        var forward = entity.Transform.Forward();
        var up = Vector3.TransformNormal(Vector3.UnitY, world);
        if (!(forward.LengthSquared() > 0.5f)) return null;
        up = up.LengthSquared() > 1e-10f ? Vector3.Normalize(up) : Vector3.UnitY;
        var path = Trace(scene, entity, world.Translation, forward, up, MathF.Max(light.Range, 0.01f), Math.Clamp(light.MirrorBounces, 0, 8));
        var kept = Paths.GetOrCreateValue(light);
        (kept.Path, kept.At, kept.World) = (path, Stopwatch.GetTimestamp(), world);
        return path;
    }

    /// <summary>The path worked out for this picture already, if there is one: the lights are read several times for each picture.</summary>
    public static LaserPath? Latest(ILightSource light) =>
        light.Entity is { } entity && Paths.TryGetValue(light, out var kept) && Stopwatch.GetElapsedTime(kept.At).TotalMilliseconds < 50 && kept.World == entity.Transform.WorldMatrix()
            ? kept.Path : Follow(light);

    /// <summary>How brightly a laser shines at a time (seconds): 1, or 0 between the flashes of one that pulses.</summary>
    public static float Shining(ILightSource light, float time)
    {
        if (light.PulseRate <= 0) return 1;
        var phase = time * light.PulseRate;
        return phase - MathF.Floor(phase) < Math.Clamp(light.PulseOn, 0, 1) ? 1 : 0;
    }

    static LaserPath Trace(Scene scene, Entity own, Vector3 from, Vector3 direction, Vector3 up, float range, int bounces)
    {
        var segments = new List<LaserSegment>();
        var right = Vector3.Normalize(Vector3.Cross(direction, up));
        var gone = 0f;
        for (var i = 0; ; i++)
        {
            var hit = First(scene, i == 0 ? own : null, from, direction, range - gone, out var mirror);
            var length = hit?.Distance ?? range - gone;
            segments.Add(new LaserSegment(from, from + direction * length, gone));
            gone += length;
            if (hit is not { } at) return new LaserPath([.. segments], null, right, up);
            if (!mirror || i >= bounces || range - gone < 0.01f) return new LaserPath([.. segments], at with { Distance = gone }, right, up);
            (direction, right, up) = (Vector3.Normalize(Vector3.Reflect(direction, at.Normal)), Vector3.Reflect(right, at.Normal), Vector3.Reflect(up, at.Normal));
            from = at.Point + at.Normal * 0.002f;
        }
    }

    static LaserHit? First(Scene scene, Entity? own, Vector3 from, Vector3 direction, float range, out bool mirror)
    {
        LaserHit? best = null;
        mirror = false;
        var nearest = range;
        foreach (var renderer in scene.Active<MeshRenderer>())
        {
            if (!renderer.Enabled || renderer.Entity is not { } entity || IsOwn(own, entity)) continue;
            if (entity.Get<MeshInstances>() is { Enabled: true }) continue;
            var mesh = renderer.Mesh();
            var world = renderer.DrawMatrix();
            // Its ball first: most things in a scene are nowhere near the beam.
            var bounds = mesh.Bounds;
            var middle = Vector3.Transform(bounds.Center, world) - from;
            var scale = MathF.Sqrt(MathF.Max(RowSquared(world.M11, world.M12, world.M13), MathF.Max(RowSquared(world.M21, world.M22, world.M23), RowSquared(world.M31, world.M32, world.M33))));
            var ball = bounds.Size.Length() * 0.5f * scale;
            var along = Vector3.Dot(middle, direction);
            if (along < -ball || along - ball > nearest || middle.LengthSquared() - along * along > ball * ball) continue;
            if (Shaders.Find(renderer.Shader) is { Blend: not ShaderBlend.Opaque }) continue;
            if (!Matrix4x4.Invert(world, out var inverse)) continue;
            // The direction is not made a unit again, so distances stay in metres of the world.
            var start = Vector3.Transform(from, inverse);
            var way = Vector3.TransformNormal(direction, inverse);
            if (!bounds.Intersects(new Ray(start, way), out _)) continue;
            if (!Front(mesh, start, way, world.GetDeterminant() < 0, ref nearest, out var face)) continue;
            // A surface's normal turns by the inverse transpose of what turns its points.
            var normal = Vector3.Normalize(Vector3.TransformNormal(face, Matrix4x4.Transpose(inverse with { M41 = 0, M42 = 0, M43 = 0 })));
            if (Vector3.Dot(normal, direction) > 0) normal = -normal;
            best = new LaserHit(entity, from + direction * nearest, normal, nearest);
            mirror = renderer.Get("Metallic") is { X: >= 0.9f } && renderer.Get("Smoothness") is { X: >= 0.9f };
        }
        foreach (var terrain in scene.Active<Terrain>())
        {
            if (!terrain.Enabled || terrain.Entity is not { } ground || !terrain.Raycast(from, direction, nearest, out var point, out var distance) || distance >= nearest) continue;
            nearest = distance;
            const float step = 0.5f;
            var normal = Vector3.Normalize(new Vector3(terrain.HeightAt(point - Vector3.UnitX * step) - terrain.HeightAt(point + Vector3.UnitX * step), 2 * step,
                terrain.HeightAt(point - Vector3.UnitZ * step) - terrain.HeightAt(point + Vector3.UnitZ * step)));
            (best, mirror) = (new LaserHit(ground, point, normal, distance, 0.4f), false);
        }
        // In the running game, what has a collider and no mesh of its own (painted trees and rocks).
        if (ScriptRunner.ActiveScene == scene && Physics.Raycast(from, direction, out var solid, nearest) && solid.Distance < nearest && !IsOwn(own, solid.Entity) && !HasMesh(solid.Entity))
            (best, mirror) = (new LaserHit(solid.Entity, solid.Point, solid.Normal, solid.Distance, 0.4f), false);
        return best;
    }

    static float RowSquared(float x, float y, float z) => x * x + y * y + z * z;

    /// <summary>The laser's own object, what is under it, and what carries it: a pointer in a hand does not shine on itself.</summary>
    static bool IsOwn(Entity? own, Entity entity)
    {
        if (own is null) return false;
        for (var e = entity; e is not null; e = e.Parent) if (e == own) return true;
        for (var e = own.Parent; e is not null; e = e.Parent) if (e == entity) return true;
        return false;
    }

    static bool HasMesh(Entity entity) => entity.Get<MeshRenderer>() is { Enabled: true } || entity.Children.Any(HasMesh);

    /// <summary>The nearest triangle that faces the ray, nearer than <paramref name="nearest"/> (backs are not drawn, so a beam starting inside a barrel leaves it).</summary>
    static bool Front(Mesh mesh, Vector3 from, Vector3 way, bool flipped, ref float nearest, out Vector3 normal)
    {
        normal = default;
        var (points, indices, found) = (mesh.Positions, mesh.Indices, false);
        for (var i = 0; i + 2 < indices.Count; i += 3)
        {
            var a = points[(int)indices[i]];
            var ab = points[(int)indices[i + 1]] - a;
            var ac = points[(int)indices[i + 2]] - a;
            var p = Vector3.Cross(way, ac);
            var det = Vector3.Dot(ab, p);
            if (flipped ? det > -1e-12f : det < 1e-12f) continue;
            var inverse = 1 / det;
            var s = from - a;
            var u = Vector3.Dot(s, p) * inverse;
            if (u is < 0 or > 1) continue;
            var q = Vector3.Cross(s, ab);
            var v = Vector3.Dot(way, q) * inverse;
            if (v < 0 || u + v > 1) continue;
            var t = Vector3.Dot(ac, q) * inverse;
            if (t < 0 || t >= nearest) continue;
            (nearest, normal, found) = (t, Vector3.Cross(ab, ac), true);
        }
        return found;
    }

    /// <summary>The lasers a camera is given: those nearest it, when there are more than can be drawn.</summary>
    public static LaserFrame Frame(Scene scene, Vector3 camera, float time)
    {
        List<(float Distance, ILightSource Light, LaserPath Path)>? found = null;
        foreach (var light in scene.Active<ILightSource>())
        {
            if (!light.Enabled || light.Kind != LightType.Laser || light.Intensity <= 0 || Shining(light, time) <= 0 || Follow(light) is not { } path) continue;
            (found ??= []).Add((path.Segments.Min(s => DistanceTo(s, camera)), light, path));
        }
        if (found is null) return LaserFrame.None;
        var (beams, dots) = (new List<LaserBeamView>(), new List<LaserDotView>());
        foreach (var (_, light, path) in found.OrderBy(f => f.Distance))
        {
            var color = new Vector3(light.Color.X, light.Color.Y, light.Color.Z) * light.Intensity;
            var spread = MathF.Max(light.Divergence, 0) * 0.0005f;      // milliradians across to metres of radius for each metre
            var width = MathF.Max(light.BeamWidth, 0.0001f) * 0.5f;
            if (light.BeamInFog > 0 || light.BeamInClearAir > 0)
                foreach (var segment in path.Segments)
                    if (beams.Count < LaserFrame.MaxBeams)
                        beams.Add(new LaserBeamView(segment, width, spread, color, MathF.Max(light.BeamInClearAir, 0), MathF.Max(light.BeamInFog, 0), Math.Clamp(light.BeamDust, 0, 1), segment.Start == 0));
            if (path.Hit is not { } hit || light.DotBrightness <= 0 || light.DotSize <= 0 || dots.Count >= LaserFrame.MaxDots || Vector3.Dot(camera - hit.Point, hit.Normal) <= -hit.Slack) continue;
            var turn = float.DegreesToRadians(light.DotAngle + light.DotSpin * time % 360);
            var (sin, cos) = MathF.SinCos(turn);
            dots.Add(new LaserDotView(hit, path.Right * cos + path.Up * sin, path.Up * cos - path.Right * sin, light.DotSize * 0.5f + spread * hit.Distance, color * light.DotBrightness, light.DotShape,
                Math.Clamp(light.DotThickness, 0.01f, 1), Math.Clamp(light.DotSoftness, 0, 1), MathF.Max(light.DotGlow, 0), Math.Clamp(light.DotCore, 0, 1), Math.Clamp(light.DotSpeckle, 0, 1),
                light.DotShape == LaserDot.Picture && !string.IsNullOrEmpty(light.DotPicture) ? light.DotPicture : null));
        }
        return new LaserFrame([.. beams], [.. dots], time);
    }

    static float DistanceTo(in LaserSegment segment, Vector3 point)
    {
        var way = segment.To - segment.From;
        var t = Math.Clamp(Vector3.Dot(point - segment.From, way) / MathF.Max(way.LengthSquared(), 1e-9f), 0, 1);
        return Vector3.Distance(point, segment.From + way * t);
    }
}
