using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How much of a thing breaks at once.</summary>
public enum BreakStyle
{
    /// <summary>All of it: a vase, a crate.</summary>
    AllAtOnce,
    /// <summary>Only the pieces near the blow. What is left stands, and what nothing holds up any more comes down in one lump: a wall, a pillar, a window.</summary>
    WhereItIsHit,
}

/// <summary>What keeps the rest up when part of a thing has been knocked out.</summary>
public enum BreakSupport
{
    /// <summary>The floor, walls and frames it touches when the game starts. (Its foot, if it touches nothing.)</summary>
    WhatItTouches,
    /// <summary>Its lowest pieces never come loose by themselves.</summary>
    ItsFoot,
    /// <summary>Nothing: once broken, all of it comes down.</summary>
    Nothing,
}

/// <summary>Ready-made settings for <see cref="Breakable.Use"/>.</summary>
public enum BreakMaterial { Stone, Concrete, Brick, Wood, Glass, Pottery, Ice }

/// <summary>What happened to something breakable: sent to its scripts as <c>OnDamaged(BreakHit hit)</c> while it holds and <c>OnBroken(BreakHit hit)</c> when it breaks.</summary>
/// <param name="Entity">The object.</param>
/// <param name="Point">Where it was hit, in the world.</param>
/// <param name="Direction">Which way the blow was going (zero when it had no direction).</param>
/// <param name="Damage">How hard it was.</param>
/// <param name="Left">How much of its strength is left: 1 untouched, 0 broken.</param>
/// <param name="Pieces">The pieces that came loose.</param>
public sealed record BreakHit(Entity Entity, Vector3 Point, Vector3 Direction, float Damage, float Left, IReadOnlyList<Entity> Pieces);

/// <summary>
/// Something that breaks into real pieces when it is hit hard enough, shot or blown up, or when a script says so. Its picture (this object's and its children's) is cut into solid pieces
/// that fall, bounce and pile up. Where it breaks and how much of it is up to <see cref="Style"/>; the pieces' weight comes from the object's Rigidbody, or <see cref="Density"/> without one.
/// <code>Entity.Get&lt;Breakable&gt;().Break();   // or Breaking.Damage(entity, 25, point, direction), Breaking.Explode(point, 5, 100)</code>
/// </summary>
public sealed class Breakable : Component
{
    /// <summary>The shape of the pieces.</summary>
    public BreakPattern Pattern { get; set; } = BreakPattern.Chunks;

    /// <summary>About how many pieces it makes. For bricks, the most.</summary>
    [Range(2, 200)] public int Pieces { get; set; } = 24;

    /// <summary>Bricks: length, height and depth of one, in metres.</summary>
    public Vector3 BrickSize { get; set; } = new(0.44f, 0.2f, 0.22f);

    /// <summary>Another number, other cracks.</summary>
    public int Seed { get; set; } = 1;

    public BreakStyle Style { get; set; } = BreakStyle.AllAtOnce;

    /// <summary>Breaking where it is hit: how far from the blow pieces come loose, in metres. Harder blows reach further.</summary>
    [Min(0.01f)] public float HoleSize { get; set; } = 0.5f;

    public BreakSupport HeldBy { get; set; } = BreakSupport.WhatItTouches;

    /// <summary>The damage it takes. A <see cref="Bullet"/> does its Damage; scripts call <see cref="Breaking.Damage"/>.</summary>
    [Min(0.01f)] public float Strength { get; set; } = 40;

    /// <summary>Breaks when it runs into something, or something runs into it.</summary>
    public bool BreaksOnImpact { get; set; } = true;

    /// <summary>How hard that must be: kilograms times metres a second.</summary>
    [Min(0)] public float BreakingMomentum { get; set; } = 150;

    /// <summary>Without a Rigidbody of its own: how heavy a cubic metre of it is, in kilograms.</summary>
    [Min(1)] public float Density { get; set; } = 1500;

    /// <summary>How many times over its pieces can break into smaller ones.</summary>
    [Range(0, 2)] public int PiecesBreakAgain { get; set; }

    /// <summary>How fast the pieces fly apart when it breaks, in metres a second.</summary>
    [Min(0)] public float FlyApart { get; set; } = 0.8f;

    /// <summary>Seconds before loose pieces are cleared away (0: they stay).</summary>
    [Min(0)] public float PiecesStay { get; set; } = 20;

    /// <summary>The broken faces look different from the outside.</summary>
    public bool OwnInside { get; set; }
    public Vector4 InsideColor { get; set; } = new(0.55f, 0.52f, 0.48f, 1);
    /// <summary>A picture for the broken faces, one metre across.</summary>
    public string InsideTexture { get; set; } = "";

    /// <summary>A puff of dust where it breaks.</summary>
    public bool Dust { get; set; } = true;
    public Vector4 DustColor { get; set; } = new(0.62f, 0.59f, 0.55f, 0.5f);

    /// <summary>Played where it breaks, a little higher or lower each time.</summary>
    public string Sound { get; set; } = "";

    /// <summary>It has broken, or part of it has.</summary>
    [JsonIgnore, Hide] public bool IsBroken { get; private set; }

    /// <summary>How much of its strength is left: 1 untouched, 0 broken.</summary>
    [JsonIgnore, Hide] public float Left => IsBroken ? 0 : MathF.Max(1 - _worn, 0);

    float _worn;

    /// <summary>Whether something under it held it up when it was first looked at; null: not looked at yet. What floated from the start never falls for want of support.</summary>
    internal bool? WasHeld;

    /// <summary>Breaks it now (all of it, or the part near <paramref name="at"/> when it breaks where it is hit).</summary>
    public bool Break(Vector3? at = null, Vector3 push = default)
    {
        if (Entity is not { } entity) return false;
        return Hurt(new Blow { Point = at ?? Middle(entity), Way = push, Amount = MathF.Max(Strength, 0.01f) * 2 });
    }

    Vector3 Middle(Entity entity)
    {
        var shape = Shape();
        var (turn, place) = Frame(entity);
        return shape is null ? place : place + Vector3.Transform((shape.Min + shape.Max) / 2, turn);
    }

    /// <summary>Every setting for a kind of stuff. How it breaks and is held follows too, so a window stays in its frame and a pot does not.</summary>
    public void Use(BreakMaterial material)
    {
        void Set(BreakPattern pattern, int pieces, BreakStyle style, float hole, float strength, float momentum, float density, int again, float apart, Vector4 inside, Vector4? dust)
        {
            (Pattern, Pieces, Style, HoleSize, Strength, BreakingMomentum, Density, PiecesBreakAgain, FlyApart) = (pattern, pieces, style, hole, strength, momentum, density, again, apart);
            (OwnInside, InsideColor, Dust, DustColor) = (true, inside, dust is not null, dust ?? DustColor);
        }
        switch (material)
        {
            case BreakMaterial.Stone: Set(BreakPattern.Chunks, 30, BreakStyle.WhereItIsHit, 0.5f, 100, 400, 2400, 1, 0.5f, new(0.5f, 0.48f, 0.45f, 1), new(0.6f, 0.58f, 0.54f, 0.45f)); break;
            case BreakMaterial.Concrete: Set(BreakPattern.Chunks, 50, BreakStyle.WhereItIsHit, 0.6f, 150, 600, 2300, 1, 0.5f, new(0.58f, 0.57f, 0.55f, 1), new(0.7f, 0.69f, 0.67f, 0.5f)); break;
            case BreakMaterial.Brick: Set(BreakPattern.Bricks, 160, BreakStyle.WhereItIsHit, 0.45f, 60, 250, 1900, 0, 0.4f, new(0.55f, 0.28f, 0.2f, 1), new(0.66f, 0.5f, 0.43f, 0.45f)); break;
            case BreakMaterial.Wood: Set(BreakPattern.Splinters, 26, BreakStyle.AllAtOnce, 0.4f, 30, 60, 550, 0, 1.4f, new(0.78f, 0.6f, 0.38f, 1), new(0.7f, 0.6f, 0.48f, 0.25f)); break;
            case BreakMaterial.Glass:
                Set(BreakPattern.Shards, 60, BreakStyle.WhereItIsHit, 0.5f, 5, 6, 2500, 0, 0.6f, InsideColor, null);
                OwnInside = false;
                break;
            case BreakMaterial.Pottery: Set(BreakPattern.Chunks, 18, BreakStyle.AllAtOnce, 0.3f, 5, 5, 1800, 1, 1f, new(0.72f, 0.45f, 0.32f, 1), new(0.7f, 0.55f, 0.45f, 0.25f)); break;
            case BreakMaterial.Ice: Set(BreakPattern.Shards, 45, BreakStyle.WhereItIsHit, 0.7f, 25, 80, 920, 1, 0.5f, new(0.8f, 0.92f, 1, 1), new(0.9f, 0.96f, 1, 0.3f)); break;
        }
    }

    // ---------------------------------------------------------------- its shape, and the cuts through it

    /// <summary>What it is drawn with, as triangles in metres round the object's own place and turn (its size worked in), and what each is drawn like.</summary>
    internal sealed record Whole(CutTriangle[] Triangles, MeshRenderer[] Skins, int Inside, Vector3 Min, Vector3 Max, string Key, Mesh[] Meshes);

    internal static (Quaternion Turn, Vector3 Place) Frame(Entity entity)
    {
        var world = entity.Transform.WorldMatrix();
        return Matrix4x4.Decompose(world, out _, out var turn, out var place) ? (Quaternion.Normalize(turn), place) : (entity.Transform.WorldRotation(), world.Translation);
    }

    /// <summary>What is under this object but not part of it: things that break or move by themselves.</summary>
    internal static bool IsOwnThing(Entity child) => child.Get<Breakable>() is { Enabled: true } || child.Get<Rigidbody>() is { Enabled: true };

    static IEnumerable<MeshRenderer> Drawn(Entity entity)
    {
        if (!entity.Active) yield break;
        if (entity.Get<MeshRenderer>() is { Enabled: true } renderer && entity.Get<Cloth>() is not { Enabled: true } && entity.Get<Rope>() is not { Enabled: true } && entity.Get<Animator>() is not { Enabled: true }) yield return renderer;
        foreach (var child in entity.Children)
            if (!IsOwnThing(child))
                foreach (var under in Drawn(child)) yield return under;
    }

    Whole? _whole;

    internal Whole? Shape()
    {
        if (Entity is not { } entity) return null;
        var (turn, place) = Frame(entity);
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(place), out var home);
        var parts = Drawn(entity).Select(r => (Renderer: r, Mesh: r.Mesh(), Local: r.Entity!.Transform.WorldMatrix() * home)).ToArray();
        if (parts.Length == 0) return null;
        static string Round(Matrix4x4 m) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{m.M11:0.###},{m.M12:0.###},{m.M13:0.###},{m.M21:0.###},{m.M22:0.###},{m.M23:0.###},{m.M31:0.###},{m.M32:0.###},{m.M33:0.###},{m.M41:0.###},{m.M42:0.###},{m.M43:0.###}");
        var key = $"{OwnInside}|" + string.Join("|", parts.Select(p => $"{RuntimeHelpers.GetHashCode(p.Mesh)}v{p.Mesh.Version}:{Round(p.Local)}"));
        if (_whole?.Key == key && _whole.Skins.SequenceEqual(parts.Select(p => p.Renderer))) return _whole;

        var triangles = new List<CutTriangle>();
        var area = new float[parts.Length];
        for (var skin = 0; skin < parts.Length; skin++)
        {
            var (_, mesh, local) = parts[skin];
            var (positions, normals, indices, uvs) = (mesh.Positions, mesh.Normals, mesh.Indices, mesh.UVs);
            var flip = local.GetDeterminant() < 0;
            var forNormals = Matrix4x4.Invert(local, out var inverse) ? Matrix4x4.Transpose(inverse) : local;
            var corners = new CutVertex[positions.Count];
            for (var i = 0; i < corners.Length; i++)
            {
                var normal = Vector3.TransformNormal(normals[i], forNormals);
                corners[i] = new(Vector3.Transform(positions[i], local), normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY, uvs?[i] ?? default);
            }
            for (var i = 0; i + 2 < indices.Count; i += 3)
            {
                var (a, b, c) = (corners[indices[i]], corners[indices[i + 1]], corners[indices[i + 2]]);
                var triangle = flip ? new CutTriangle(a, c, b, skin) : new CutTriangle(a, b, c, skin);
                var size = triangle.Cross.Length();
                if (!(size > 1e-10f)) continue;
                area[skin] += size;
                triangles.Add(triangle);
            }
        }
        if (triangles.Count == 0) return null;
        var (min, max) = Fracture.Box(triangles);
        var inside = OwnInside ? parts.Length : Array.IndexOf(area, area.Max());
        return _whole = new([.. triangles], [.. parts.Select(p => p.Renderer)], inside, min, max, key, [.. parts.Select(p => p.Mesh)]);
    }

    static readonly Dictionary<string, (Task<CutPiece[]> Cut, Mesh[] Keep)> Known = [];

    /// <summary>
    /// The pieces it would break into, worked out in the background: finished before anything hits it, as a rule. Things that are alike share them. Shards wait for the blow, since they
    /// start from it; without one this is as if it were hit in the middle.
    /// </summary>
    internal Task<CutPiece[]>? Cuts(Vector3? hit = null)
    {
        if (Shape() is not { } shape) return null;
        var settings = new CutSettings(Pattern, Pieces, Seed, BrickSize, Pattern == BreakPattern.Shards ? hit : null);
        if (settings.Hit is not null) return Task.FromResult(Fracture.Cut(shape.Triangles, settings, shape.Inside));
        var key = $"{settings}{shape.Key}";
        lock (Known)
        {
            if (Known.TryGetValue(key, out var known)) return known.Cut;
            if (Known.Count > 200) Known.Clear();
            var task = Task.Run(() => Fracture.Cut(shape.Triangles, settings, shape.Inside));
            Known[key] = (task, shape.Meshes);
            return task;
        }
    }

    /// <summary>
    /// The edges of its pieces for the Scene view, in the world, each piece moved <paramref name="apart"/> times its distance from the middle outwards. Empty while they are being worked out.
    /// </summary>
    public IReadOnlyList<(Vector3 A, Vector3 B)> CrackLines(float apart = 0)
    {
        if (Entity is not { } entity || Cuts() is not { IsCompletedSuccessfully: true } cuts || _whole is not { } shape) return [];
        var (turn, place) = Frame(entity);
        var middle = (shape.Min + shape.Max) / 2;
        var lines = new List<(Vector3, Vector3)>();
        foreach (var piece in cuts.Result)
        {
            var at = place + Vector3.Transform(piece.Centre + (piece.Centre - middle) * apart, turn);
            foreach (var (a, b) in piece.Edges) lines.Add((at + Vector3.Transform(a, turn), at + Vector3.Transform(b, turn)));
        }
        return lines;
    }

    /// <summary>How many triangles there are to cut (0: it draws nothing that can be broken).</summary>
    [JsonIgnore, Hide] public int TriangleCount => Shape()?.Triangles.Length ?? 0;

    /// <summary>How many pieces it makes and what they weigh together, or null while that is being worked out.</summary>
    public (int Count, float Kilograms)? Outcome()
    {
        if (Cuts() is not { IsCompletedSuccessfully: true } cuts) return null;
        return (cuts.Result.Length, Entity?.Get<Rigidbody>() is { Enabled: true } body ? body.Mass : cuts.Result.Sum(p => p.Volume) * Density);
    }

    // ---------------------------------------------------------------- breaking

    /// <summary>Takes a blow, and breaks if that is the end of its strength.</summary>
    internal bool Hurt(in Blow blow)
    {
        if (IsBroken || !Enabled || Entity is not { Scene: { } scene } entity || !entity.IsActiveInHierarchy()) return false;
        _worn += MathF.Max(blow.Amount, 0) / MathF.Max(Strength, 0.01f);
        if (_worn < 0.9999f)
        {
            if (blow.Amount > 0) ScriptRunner.Send(entity, "OnDamaged", new BreakHit(entity, blow.Point, blow.Direction, blow.Amount, Left, []));
            return false;
        }

        var (turn, place) = Frame(entity);
        var back = Quaternion.Inverse(turn);
        if (Shape() is not { } shape || Cuts(Vector3.Transform(blow.Point - place, back)) is not { } cutting) return false;
        CutPiece[] cuts;
        using (Profiler.Scope("Cutting pieces")) cuts = cutting.GetAwaiter().GetResult();
        if (cuts.Length == 0) return false;
        IsBroken = true;

        var body = entity.Get<Rigidbody>() is { Enabled: true } own ? own : null;
        var moving = body is { IsKinematic: false };
        var total = MathF.Max(cuts.Sum(c => c.Volume), 1e-9f);
        var kind = new BreakKind
        {
            Name = entity.Name, Layer = entity.Layer, Strength = MathF.Max(Strength, 0.01f), OnImpact = BreaksOnImpact, Momentum = BreakingMomentum,
            Density = body is null ? MathF.Max(Density, 1) : MathF.Max(body.Mass, 0.001f) / total,
            Pattern = Pattern, Again = PiecesBreakAgain, FlyApart = FlyApart, Stay = PiecesStay, HoleSize = MathF.Max(HoleSize, 0.01f), HeldBy = moving ? BreakSupport.Nothing : HeldBy, Inside = shape.Inside,
            Looks = [.. shape.Skins.Select(PieceLook.Of), .. OwnInside ? [PieceLook.Inside(InsideColor, InsideTexture)] : Array.Empty<PieceLook>()],
            Dust = Dust ? DustColor : null, Sound = Sound,
            Friction = entity.Get<Collider>()?.Friction ?? 0.6f, Bounciness = entity.Get<Collider>()?.Bounciness ?? 0,
            Seed = Seed,
        };
        var state = BreakState.Of(scene);
        var motion = moving ? blow.Before ?? body!.Velocity : Vector3.Zero;
        var spin = moving ? body!.AngularVelocity : Vector3.Zero;

        // What is on it but not of it carries on by itself.
        foreach (var child in entity.SelfAndDescendants().Skip(1).Where(IsOwnThing).ToList())
        {
            var under = child.Parent;
            while (under is not null && under != entity && !IsOwnThing(under)) under = under.Parent;
            if (under != entity) continue;     // it goes with the one it is on
            var (childTurn, at) = Frame(child);
            var scale = child.Transform.Scale;
            for (var up = child.Parent; up != entity.Parent && up is not null; up = up.Parent) scale *= up.Transform.Scale;
            scene.Detach(child);
            scene.Attach(child, entity.Parent);
            child.Transform.Scale = scale;
            child.Transform.SetWorldPosition(at);
            child.Transform.SetWorldRotation(childTurn);
        }

        List<Entity> loose;
        if (Style == BreakStyle.WhereItIsHit)
        {
            var held = cuts.Select(c => new HeldPiece(c)).ToArray();
            for (var i = 0; i < held.Length; i++) held[i].Links.AddRange(cuts[i].Links.Select(l => held[l]));
            if (kind.HeldBy != BreakSupport.Nothing) BreakState.FindSupport(held, kind.HeldBy, turn, place, entity);
            var remains = BrokenRemains.Make(scene, kind, [.. held], turn, place, motion, spin, moving, draw: false);     // (drawn once the first pieces are out of it)
            loose = remains.Hurt(blow with { Amount = MathF.Max(blow.Amount, kind.Strength * 1.5f), Radius = MathF.Max(blow.Radius, HoleSize), Sure = true });
        }
        else
        {
            loose = [];
            foreach (var cut in cuts) loose.Add(BrokenPiece.Make(state, kind, cut, turn, place, blow, motion, spin, kind.Again));
        }
        BreakState.Puff(kind, blow.Point, Style == BreakStyle.AllAtOnce ? shape.Max - shape.Min : new Vector3(kind.HoleSize), Style == BreakStyle.AllAtOnce ? place + Vector3.Transform((shape.Min + shape.Max) / 2, turn) : blow.Point);

        ScriptRunner.Send(entity, "OnBroken", new BreakHit(entity, blow.Point, blow.Direction, blow.Amount, 0, loose));
        if (entity.Get<Explosive>() is { Enabled: true, When: ExplodeWhen.Broken } charge) charge.Light(state);
        entity.Active = false;
        // One that is part standing is kept, off, so that scripts holding on to it still can.
        if (Style == BreakStyle.AllAtOnce) ScriptRunner.QueueDestroy(entity);
        state.Changed(shape.Min, shape.Max, turn, place);
        return true;
    }

    /// <summary>Nothing holds it up any more: it falls, whole.</summary>
    internal void Fall()
    {
        if (Entity is not { } entity || Cuts() is not { } cuts) return;
        if (entity.Get<Rigidbody>() is { } body) { (body.Enabled, body.IsKinematic) = (true, false); return; }
        entity.Add(new Rigidbody { Mass = MathF.Max(cuts.GetAwaiter().GetResult().Sum(c => c.Volume) * Density, 0.05f) });
    }
}
