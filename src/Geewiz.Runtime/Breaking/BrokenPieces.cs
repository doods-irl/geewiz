using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>A blow to something breakable.</summary>
internal readonly record struct Blow
{
    /// <summary>Where, in the world.</summary>
    public Vector3 Point { get; init; }
    /// <summary>How fast and which way what is hit gets shoved, in metres a second.</summary>
    public Vector3 Way { get; init; }
    public float Amount { get; init; }
    /// <summary>How far round the point it reaches (0: the nearest piece), fading outwards.</summary>
    public float Radius { get; init; }
    /// <summary>An explosion: everything is shoved away from the point at up to this speed.</summary>
    public float Burst { get; init; }
    /// <summary>How the thing hit was moving before it was (physics has already stopped it).</summary>
    public Vector3? Before { get; init; }
    /// <summary>Ran into something solid: its pieces spill sideways, off this surface.</summary>
    public Vector3? Off { get; init; }
    /// <summary>What ran into it. It goes on through: for a moment it doesn't touch the pieces it knocked out.</summary>
    public Entity? By { get; init; }
    /// <summary>At least one piece comes loose.</summary>
    public bool Sure { get; init; }

    public Vector3 Direction => Way.LengthSquared() > 1e-8f ? Vector3.Normalize(Way) : Vector3.Zero;

    /// <summary>What it does to the speed of a piece of so many kilograms.</summary>
    public Vector3 Shove(Vector3 at, float kilograms, float reach)
    {
        var out_ = at - Point;
        var distance = out_.Length();
        var away = distance > 1e-4f ? out_ / distance : Vector3.UnitY;
        if (Burst > 0) return Vector3.Normalize(away + Vector3.UnitY * 0.25f) * Breaking.PushAt(Burst, distance, Radius, kilograms);
        return Way * MathF.Exp(-distance * distance / MathF.Max(reach * reach, 1e-4f));
    }
}

/// <summary>How a piece is drawn: like the renderer it came off, or like the inside.</summary>
internal sealed record PieceLook(string Shader, Dictionary<string, float[]> Properties, Dictionary<string, string> Textures, List<ShaderLayer> Layers, bool CastShadows, bool ReceiveShadows)
{
    public static PieceLook Of(MeshRenderer r) => new(r.Shader, new(r.Properties), new(r.Textures), [.. r.Layers], r.CastShadows, r.ReceiveShadows);

    public static PieceLook Inside(Vector4 color, string texture) => new(Shaders.Default, new() { ["Color"] = [color.X, color.Y, color.Z, color.W], ["Smoothness"] = [0.08f] },
        string.IsNullOrWhiteSpace(texture) ? [] : new() { ["Texture"] = texture }, [], true, true);

    /// <summary>(All of a thing's pieces share these settings: they never differ.)</summary>
    public MeshRenderer Renderer() => new() { Shader = Shader, Properties = Properties, Textures = Textures, Layers = Layers, CastShadows = CastShadows, ReceiveShadows = ReceiveShadows };
}

/// <summary>What the pieces of a broken thing keep of its settings.</summary>
internal sealed record BreakKind
{
    public required string Name { get; init; }
    public int Layer { get; init; }
    public float Strength { get; init; }
    public bool OnImpact { get; init; }
    public float Momentum { get; init; }
    public float Density { get; init; }
    public BreakPattern Pattern { get; init; }
    public int Again { get; init; }
    public float FlyApart { get; init; }
    public float Stay { get; init; }
    public float HoleSize { get; init; }
    public BreakSupport HeldBy { get; init; }
    public int Inside { get; init; }
    public required PieceLook[] Looks { get; init; }
    public Vector4? Dust { get; init; }
    public string Sound { get; init; } = "";
    public float Friction { get; init; }
    public float Bounciness { get; init; }
    public int Seed { get; init; }

    /// <summary>Puts pictures on an object: on itself when there is one, on children when there are more.</summary>
    public void Dress(Entity entity, BrokenPiece own, IReadOnlyList<(int Skin, Mesh Mesh)> skins)
    {
        for (var i = 0; i < skins.Count; i++)
        {
            var renderer = Looks[Math.Clamp(skins[i].Skin, 0, Looks.Length - 1)].Renderer();
            if (i == 0) { own.Drawn = skins[i].Mesh; entity.Add(renderer); continue; }
            var child = new Entity { Name = "Inside", Layer = Layer };
            child.Add(new BrokenPiece { Drawn = skins[i].Mesh });
            child.Add(renderer);
            entity.Children.Add(child);
            child.Parent = entity;
        }
    }
}

/// <summary>A piece of something that has broken: made by <see cref="Breakable"/> while the game runs.</summary>
public sealed class BrokenPiece : Component
{
    /// <summary>What its object's renderer draws.</summary>
    internal Mesh? Drawn;
    internal BreakKind? Kind;
    CutPiece? _cut;
    int _again;
    float _age, _worn;
    Entity? _by;

    /// <summary>Seconds until it is cleared away (0: it stays).</summary>
    [JsonIgnore, Hide] public float Remaining { get; internal set; }

    /// <summary>The name of the object it is a piece of.</summary>
    [JsonIgnore, Hide] public string Of => Kind?.Name ?? "";

    internal static Entity Make(BreakState state, BreakKind kind, CutPiece cut, Quaternion turn, Vector3 place, in Blow blow, Vector3 motion, Vector3 spin, int again)
    {
        var offset = Vector3.Transform(cut.Centre, turn);
        var at = place + offset;
        var kilograms = MathF.Max(cut.Volume * kind.Density, 0.01f);
        var entity = new Entity { Name = $"{kind.Name} Piece", Layer = kind.Layer };
        entity.Transform.Position = at;
        entity.Transform.SetWorldRotation(turn);
        var piece = new BrokenPiece { Kind = kind, _cut = cut, _again = again };
        if (kind.Stay > 0) piece.Remaining = kind.Stay * state.Random.Range(0.75f, 1.25f);
        entity.Add(piece);
        var collider = new Collider { Shape = ColliderShape.ConvexHull, CustomMesh = cut.Loose.Mesh, HullVertexLimit = CutPiece.HullPoints, Friction = kind.Friction, Bounciness = kind.Bounciness };
        collider.Ready(cut.Loose.Hull);
        entity.Add(collider);

        if (blow.Off is { } surface)
        {
            // It landed: down into the floor becomes out over it.
            var into = Vector3.Dot(motion, surface);
            if (into < 0) motion -= surface * into * 0.9f;
            var side = at - blow.Point;
            side -= surface * Vector3.Dot(side, surface);
            if (side.LengthSquared() > 1e-6f) motion += Vector3.Normalize(side) * MathF.Abs(into) * 0.22f;
        }
        var body = new Rigidbody
        {
            Mass = kilograms, Drag = 0.02f, AngularDrag = 0.15f,
            Velocity = motion + Vector3.Cross(spin, offset) + blow.Shove(at, kilograms, MathF.Max(blow.Radius, kind.HoleSize)) + state.Random.InsideSphere() * kind.FlyApart,
            AngularVelocity = spin + state.Random.InsideSphere() * (kind.FlyApart * 3),
        };
        entity.Add(body);
        kind.Dress(entity, piece, cut.Skins);
        state.Add(entity, kind);
        if (blow.By is { } by) { piece._by = by; Physics.IgnoreCollision(entity, by); }
        return entity;
    }

    /// <summary>A loose piece takes a blow: it can break into smaller ones, if it is big enough to and may.</summary>
    internal bool Hurt(in Blow blow)
    {
        if (Kind is not { } kind || _cut is not { } cut || _again <= 0 || _age < 0.2f || cut.Volume * kind.Density < 0.4f || Entity is not { Scene: { } scene } entity || ScriptRunner.IsGoing(entity)) return false;
        _worn += blow.Amount / (kind.Strength * 0.6f);
        if (_worn < 1) return false;
        var pattern = kind.Pattern is BreakPattern.Splinters ? BreakPattern.Splinters : BreakPattern.Chunks;
        var smaller = Fracture.Cut(cut.Triangles, new CutSettings(pattern, 5, HashCode.Combine(kind.Seed, (int)(cut.Centre.X * 1000), (int)(cut.Centre.Y * 1000), (int)(cut.Centre.Z * 1000)), Vector3.One), kind.Inside);
        if (smaller.Length < 2) return false;
        var (turn, place) = Breakable.Frame(entity);
        var body = entity.Get<Rigidbody>();
        var state = BreakState.Of(scene);
        var (motion, spin) = (blow.Before ?? body?.Velocity ?? Vector3.Zero, body?.AngularVelocity ?? Vector3.Zero);
        foreach (var part in smaller) Make(state, kind, part, turn, place, blow, motion, spin, _again - 1);
        BreakState.Puff(kind, blow.Point, (cut.Max - cut.Min) * 0.5f, place, 0.4f);
        entity.Active = false;
        ScriptRunner.QueueDestroy(entity);
        return true;
    }

    internal float Threshold => Kind is { OnImpact: true } kind && _again > 0 ? kind.Momentum * 0.6f : float.MaxValue;

    const float Going = 0.5f;

    /// <summary>Returns false when it is gone.</summary>
    internal bool Step(float dt)
    {
        _age += dt;
        if (_by is { } by && _age > 0.25f) { _by = null; if (Entity is { } self) Physics.IgnoreCollision(self, by, false); }
        if (Remaining == 0 || Entity is not { } entity) return true;
        Remaining -= dt;
        if (Remaining > 0) return true;
        // Shrinks away in its last half second, no longer in anyone's way.
        if (entity.Get<Rigidbody>() is { } body)
        {
            entity.Remove(body);
            foreach (var collider in entity.Components.OfType<Collider>().ToList()) entity.Remove(collider);
        }
        entity.Transform.Scale = new Vector3(MathF.Max(1 + Remaining / Going, 0.01f));
        if (Remaining > -Going) return true;
        ScriptRunner.QueueDestroy(entity);
        return false;
    }
}

/// <summary>A piece that has not come loose.</summary>
internal sealed class HeldPiece(CutPiece cut)
{
    public readonly CutPiece Cut = cut;
    public readonly List<HeldPiece> Links = [];
    /// <summary>Never falls for want of support.</summary>
    public bool Fixed;
    /// <summary>The solid things outside it touches.</summary>
    public List<Entity> Touches = [];
    /// <summary>One of those holds it.</summary>
    public bool Anchored;
    public float Worn;
    public BrokenRemains? In;
}

/// <summary>What is left of something part broken: the pieces that still hold together, standing where they stood or falling as one. Made by <see cref="Breakable"/> while the game runs.</summary>
public sealed class BrokenRemains : Component
{
    internal BreakKind Kind = null!;
    internal List<HeldPiece> Pieces = [];
    /// <summary>Counts up when pieces go, so that physics makes its shape again.</summary>
    internal int Revision;
    internal float Age;

    /// <summary>How many pieces still hold together.</summary>
    [JsonIgnore, Hide] public int PiecesLeft => Pieces.Count;
    /// <summary>The name of the object it is left of.</summary>
    [JsonIgnore, Hide] public string Of => Kind?.Name ?? "";
    [JsonIgnore, Hide] public bool IsFalling => Entity?.Get<Rigidbody>() is not null;

    internal static BrokenRemains Make(Scene scene, BreakKind kind, List<HeldPiece> pieces, Quaternion turn, Vector3 place, Vector3 motion, Vector3 spin, bool moving, bool draw = true)
    {
        var entity = new Entity { Name = $"{kind.Name} (broken)", Layer = kind.Layer };
        entity.Transform.Position = place;
        entity.Transform.SetWorldRotation(turn);
        var remains = new BrokenRemains { Kind = kind, Pieces = pieces };
        foreach (var piece in pieces) piece.In = remains;
        entity.Add(remains);
        if (moving) entity.Add(new Rigidbody { Mass = remains.Weigh(), Velocity = motion, AngularVelocity = spin, AngularDrag = 0.1f });
        scene.Attach(entity, null);
        if (draw) remains.Redraw();
        return remains;
    }

    float Weigh() => MathF.Max(Pieces.Sum(p => p.Cut.Volume) * Kind.Density, 0.05f);

    /// <summary>One picture for each skin of all the pieces together.</summary>
    void Redraw()
    {
        Revision++;
        if (Entity is not { } entity) return;
        foreach (var child in entity.Children.ToList()) { if (entity.Scene is { } scene) scene.Detach(child); }
        if (Pieces.Count == 0) return;
        // (Faces between two pieces that both still hold can't be seen: only those a piece has gone from are drawn.)
        var bySkin = new SortedDictionary<int, List<CutTriangle>>();
        foreach (var piece in Pieces)
        {
            var whole = piece.Links.Count == piece.Cut.Links.Length;
            foreach (var t in piece.Cut.Triangles)
            {
                if (whole && t.Across >= 0) continue;
                if (!bySkin.TryGetValue(t.Skin, out var list)) bySkin[t.Skin] = list = [];
                CutVertex Move(in CutVertex v) => v with { Position = v.Position + piece.Cut.Centre };
                list.Add(t with { A = Move(t.A), B = Move(t.B), C = Move(t.C), Across = -1 });
            }
        }
        foreach (var (skin, triangles) in bySkin)
        {
            var child = new Entity { Name = "Picture", Layer = Kind.Layer };
            child.Add(new BrokenPiece { Drawn = Fracture.Build(triangles, "Remains") });
            child.Add(Kind.Looks[Math.Clamp(skin, 0, Kind.Looks.Length - 1)].Renderer());
            entity.Scene?.Attach(child, entity);
        }
    }

    /// <summary>Knocks out the pieces a blow is too much for. Returns what came loose.</summary>
    internal List<Entity> Hurt(in Blow blow)
    {
        var loose = new List<Entity>();
        if (Pieces.Count == 0 || Entity is not { Scene: { } scene } entity) return loose;
        var (turn, place) = Breakable.Frame(entity);
        var at = Vector3.Transform(blow.Point - place, Quaternion.Inverse(turn));
        static float Away(Vector3 p, CutPiece c) => Vector3.Distance(p, Vector3.Clamp(p, c.Min, c.Max));
        var nearest = Pieces.MinBy(p => (Away(at, p.Cut), Vector3.DistanceSquared(at, p.Cut.Centre)))!;
        foreach (var piece in Pieces)
        {
            // Measured to a piece's middle too, so that a big blow to a corner doesn't take every long piece that starts there.
            var distance = (Away(at, piece.Cut) + Vector3.Distance(at, piece.Cut.Centre)) / 2;
            var share = blow.Radius > 0 ? 1 - distance / blow.Radius : 0;
            if (piece == nearest) share = MathF.Max(share, blow.Sure ? 1 : blow.Radius > 0 && Away(at, piece.Cut) > blow.Radius ? 0 : 0.8f);
            if (share > 0) piece.Worn += blow.Amount * share / Kind.Strength;
        }
        var gone = Pieces.Where(p => p.Worn >= 0.9999f).ToList();
        if (gone.Count == 0) return loose;
        var state = BreakState.Of(scene);
        var body = entity.Get<Rigidbody>();
        var (motion, spin) = (blow.Before ?? body?.Velocity ?? Vector3.Zero, body?.AngularVelocity ?? Vector3.Zero);
        foreach (var piece in gone)
        {
            Let(piece);
            loose.Add(BrokenPiece.Make(state, Kind, piece.Cut, turn, place, blow, motion, spin, Kind.Again));
        }
        BreakState.Puff(Kind, blow.Point, new Vector3(Kind.HoleSize), blow.Point, 0.7f);
        Settle(motion, spin);
        var (min, max) = (gone.Aggregate(new Vector3(float.MaxValue), (m, p) => Vector3.Min(m, p.Cut.Min)), gone.Aggregate(new Vector3(float.MinValue), (m, p) => Vector3.Max(m, p.Cut.Max)));
        state.Changed(min, max, turn, place);
        return loose;
    }

    void Let(HeldPiece piece)
    {
        Pieces.Remove(piece);
        piece.In = null;
        foreach (var other in piece.Links) other.Links.Remove(piece);
        piece.Links.Clear();
    }

    /// <summary>Looks at what still hangs together: lumps nothing holds come away. A falling one that has come apart goes on as several.</summary>
    internal void Settle(Vector3 motion, Vector3 spin)
    {
        if (Entity is not { Scene: { } scene } entity) return;
        var (turn, place) = Breakable.Frame(entity);
        var state = BreakState.Of(scene);
        var body = entity.Get<Rigidbody>();
        var groups = Groups();
        var stays = body is null ? groups.Where(g => g.Any(p => p.Fixed || p.Anchored)).ToHashSet() : [.. groups.OrderByDescending(g => g.Sum(p => p.Cut.Volume)).Take(1)];
        foreach (var group in groups.Where(g => !stays.Contains(g)))
        {
            Pieces.RemoveAll(group.Contains);
            foreach (var piece in group) { piece.In = null; piece.Anchored = piece.Fixed = false; }
            if (group.Count == 1) BrokenPiece.Make(state, Kind with { FlyApart = Kind.FlyApart * 0.3f }, group[0].Cut, turn, place, default, motion, spin, Kind.Again);
            else Make(scene, Kind with { HeldBy = BreakSupport.Nothing }, group, turn, place, motion, spin, true);
        }
        if (Pieces.Count == 0 || body is not null && Pieces.Count == 1)
        {
            if (Pieces.Count == 1) BrokenPiece.Make(state, Kind, Pieces[0].Cut, turn, place, default, motion, spin, Kind.Again);
            Pieces.Clear();
            entity.Active = false;
            ScriptRunner.QueueDestroy(entity);
            return;
        }
        if (body is not null) { body.Mass = Weigh(); (body.Velocity, body.AngularVelocity) = (motion, spin); }
        Redraw();
    }

    internal List<List<HeldPiece>> Groups()
    {
        var groups = new List<List<HeldPiece>>();
        var seen = new HashSet<HeldPiece>();
        foreach (var first in Pieces)
        {
            if (!seen.Add(first)) continue;
            var group = new List<HeldPiece> { first };
            for (var i = 0; i < group.Count; i++) foreach (var next in group[i].Links) if (seen.Add(next)) group.Add(next);
            groups.Add(group);
        }
        return groups;
    }
}
