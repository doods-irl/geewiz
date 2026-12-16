using System.Numerics;
using JoltPhysicsSharp;

namespace Geewiz;

public sealed partial class PhysicsWorld
{
    /// <summary>One chunk of a terrain's ground as a Jolt heightfield body, and which edit of the ground it was made from.</summary>
    internal sealed class TerrainTile(Body body, Shape shape, int version, long used)
    {
        public readonly Body Body = body;
        public readonly Shape Shape = shape;
        public int Version = version;
        public long LastUsed = used;
    }

    // A terrain isn't one body: a heightfield exists only for the chunks something is near, so a 4 km map costs what the ground around the
    // action costs. Tiles are made as bodies or queries come near, rebuilt when the ground under them is edited, and let go of
    // after they've been unused for a couple of seconds.
    long _stream;

    /// <summary>Steps a tile may go unused before it is let go of (two seconds at 60 a second).</summary>
    const int TileIdleSteps = 120;

    /// <summary>The most tiles one query makes at once, so a ray across a huge map can't build the whole ground.</summary>
    const int MaxTilesPerQuery = 64;

    const float NoCollision = float.MaxValue;

    /// <summary>The tile count along one side of a Jolt heightfield block (33 samples is three blocks of 11).</summary>
    const uint TileBlockSize = 3;

    /// <summary>How many tiles exist (for tests and the profiler).</summary>
    public int TerrainTileCount => _items.Values.Where(i => i.Tiles is not null).Sum(i => i.Tiles!.Count);

    void StreamTerrain()
    {
        _stream++;
        List<Item>? terrains = null;
        foreach (var item in _items.Values)
            if (item.Tiles is not null) (terrains ??= []).Add(item);
        if (terrains is null) return;

        foreach (var item in terrains)
        {
            var terrain = item.Entity.Get<Terrain>()!;
            var world = item.Entity.Transform.WorldMatrix();
            if (!Matrix4x4.Invert(world, out var inverse)) continue;

            // Everything that moves keeps the ground under and around it.
            foreach (var other in _items.Values)
            {
                if (other.Body is not { } body || !other.Moves) continue;
                var reach = 6f + body.GetLinearVelocity().Length() * 0.3f;
                var bounds = body.WorldSpaceBounds;
                Want(item, terrain, inverse, bounds.Min - new Vector3(reach), bounds.Max + new Vector3(reach));
            }

            if (item.Entity.Layer != item.Layer)
            {
                item.Layer = item.Entity.Layer;
                foreach (var tile in item.Tiles!.Values) _bodies.SetObjectLayer(tile.Body.ID, new ObjectLayer(ObjectLayerOf(item.Layer, false)));
            }

            // Let go of tiles nothing has wanted for a while; rebuild any whose ground was edited.
            List<(int, int)>? gone = null;
            foreach (var (key, tile) in item.Tiles!)
                if (_stream - tile.LastUsed > TileIdleSteps) (gone ??= []).Add(key);
            if (gone is not null) foreach (var key in gone) DropTile(item, key);
        }
    }

    /// <summary>Makes sure the ground under a world-space box exists, for every terrain.</summary>
    void EnsureTerrainBox(Vector3 min, Vector3 max)
    {
        foreach (var item in _items.Values)
        {
            if (item.Tiles is null) continue;
            if (!Matrix4x4.Invert(item.Entity.Transform.WorldMatrix(), out var inverse)) continue;
            Want(item, item.Entity.Get<Terrain>()!, inverse, min, max, anyHeight: true);
        }
    }

    /// <summary>Makes sure the ground near a line from <paramref name="from"/> to <paramref name="to"/> (world space) exists.</summary>
    void EnsureTerrainAlong(Vector3 from, Vector3 to, float margin)
    {
        var any = false;
        foreach (var item in _items.Values) if (item.Tiles is not null) { any = true; break; }
        if (!any) return;

        var length = Vector3.Distance(from, to);
        var m = new Vector3(margin);
        if (length < 1e-3f) { EnsureTerrainBox(from - m, from + m); return; }
        // Step along it in chunk-sized pieces (a box around a long diagonal ray would ask for tiles it never crosses).
        var widest = 0f;
        foreach (var item in _items.Values)
            if (item.Tiles is not null && item.Entity.Get<Terrain>() is { } t) widest = MathF.Max(widest, Terrain.ChunkCells * MathF.Max(t.CellSize.X, t.CellSize.Y));
        var step = MathF.Max(widest * 0.5f, 1f);
        var count = Math.Min((int)MathF.Ceiling(length / step), MaxTilesPerQuery * 2);
        for (var i = 0; i <= count; i++)
        {
            var point = Vector3.Lerp(from, to, count == 0 ? 0 : (float)i / count);
            EnsureTerrainBox(point - m, point + m);
        }
    }

    /// <summary>Makes (or refreshes) every tile of a terrain whose chunk a world-space box could touch.</summary>
    void Want(Item item, Terrain terrain, Matrix4x4 inverse, Vector3 worldMin, Vector3 worldMax, bool anyHeight = false)
    {
        // The box's corners in the terrain's own space, boxed again.
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? worldMin.X : worldMax.X, (i & 2) == 0 ? worldMin.Y : worldMax.Y, (i & 4) == 0 ? worldMin.Z : worldMax.Z), inverse);
            min = Vector3.Min(min, corner);
            max = Vector3.Max(max, corner);
        }
        // Above or below the ground's whole height range: nothing there to touch (queries along a ray ask for the footprint at any height, because their steps can jump the range).
        float reach = terrain.RockReach();
        if (!anyHeight && (max.Y < -1-reach || min.Y > terrain.Size.Y + 1+reach)) return;
        int made = 0;
        void Request(Vector3 low, Vector3 high, bool rocksOnly)
        {
            if (!terrain.ChunksTouching(low, high, out var cx0, out var cz0, out var cx1, out var cz1)) return;
            for (var cz = cz0; cz <= cz1; cz++)
                for (var cx = cx0; cx <= cx1; cx++)
                {
                    if (rocksOnly && !terrain.OwnsRocks(cx,cz)) continue;
                    var tiles = item.Tiles!;
                    if (tiles.TryGetValue((cx, cz), out var tile))
                    {
                        tile.LastUsed = _stream;
                        if (tile.Version != terrain.ChunkVersion(cx, cz)) { DropTile(item, (cx, cz)); MakeTile(item, terrain, cx, cz); }
                    }
                    else if (made++ < MaxTilesPerQuery) MakeTile(item, terrain, cx, cz);
                }
        }
        Request(min,max,false);
        if (reach > 0) Request(min-new Vector3(reach),max+new Vector3(reach),true);
    }

    void MakeTile(Item item, Terrain terrain, int cx, int cz)
    {
        var scale = item.Signature!.Scale;
        var cell = terrain.CellSize;
        var count = Terrain.TileSamples;
        var samples = new float[count * count];
        terrain.TileHeights(cx, cz, samples, NoCollision);

        var origin = terrain.TileOrigin(cx, cz);
        var offset = new Vector3(origin.X * scale.X, 0, origin.Y * scale.Z);
        var spacing = new Vector3(cell.X * scale.X, scale.Y, cell.Y * scale.Z);
        using var settings = new HeightFieldShapeSettings(samples, offset, spacing, (uint)count) { BlockSize = TileBlockSize, ActiveEdgeCosThresholdAngle = 0.996f };
        settings.DetermineMinAndMaxSample(out _, out _, out _);
        settings.BitsPerSample = Math.Min(8u, settings.CalculateBitsPerSampleForError(0.02f));
        Shape shape = settings.Create();
        if (terrain.OwnsRocks(cx,cz))
        {
            var vertices = new List<Vector3>();
            var triangles = new List<IndexedTriangle>();
            foreach (var (mesh, local) in terrain.RocksIn(cx,cz))
            {
                uint first = (uint)vertices.Count;
                foreach (var point in mesh.Positions) vertices.Add(Vector3.Transform(point,local)*scale);
                var indices = mesh.Indices;
                for (int i=0; i<indices.Count; i+=3)
                    triangles.Add(new(first+indices[i],first+indices[i+1],first+indices[i+2]));
            }
            using var cliffSettings = new MeshShapeSettings(vertices.ToArray(),triangles.ToArray());
            using var cliff = cliffSettings.Create();
            using var ground = shape;
            using var combined = new StaticCompoundShapeSettings();
            combined.AddShape(Vector3.Zero,Quaternion.Identity,ground,0);
            combined.AddShape(Vector3.Zero,Quaternion.Identity,cliff,0);
            shape = combined.Create();
        }

        var entity = item.Entity;
        using var creation = new BodyCreationSettings(shape, entity.Transform.WorldPosition(), entity.Transform.WorldRotation(), MotionType.Static, new ObjectLayer(ObjectLayerOf(entity.Layer, false)))
        {
            Friction = item.Friction,
            Restitution = item.Bounciness,
            AllowSleeping = true,
        };
        var body = _bodies.CreateBody(creation);
        _bodies.AddBody(body.ID, Activation.DontActivate);
        _byBody[body.ID.ID] = item;
        item.Tiles![(cx, cz)] = new TerrainTile(body, shape, terrain.ChunkVersion(cx, cz), _stream);
    }

    void DropTile(Item item, (int X, int Z) key)
    {
        if (!item.Tiles!.Remove(key, out var tile)) return;
        _byBody.Remove(tile.Body.ID.ID);
        _bodies.RemoveBody(tile.Body.ID);
        _bodies.DestroyBody(tile.Body.ID);
        tile.Shape.Dispose();
    }

    void ClearTiles(Item item)
    {
        if (item.Tiles is null) return;
        foreach (var key in item.Tiles.Keys.ToList()) DropTile(item, key);
        item.Tiles = null;
    }

    /// <summary>Which tile of a terrain a body belongs to.</summary>
    static (int X, int Z) TileOf(Item item, BodyID id)
    {
        foreach (var (key, tile) in item.Tiles!)
            if (tile.Body.ID.ID == id.ID) return key;
        throw new KeyNotFoundException("That body isn't one of the terrain's tiles.");
    }
}
