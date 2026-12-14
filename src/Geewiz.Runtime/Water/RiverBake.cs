using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Offline scene bake. Build on a copy, then swap completed results with a single undo action.</summary>
public sealed class RiverBake
{
    readonly List<Action<bool>> _changes = [];
    readonly List<Action<bool>> _terrain = [];
    public bool HasTerrainChanges => _terrain.Count != 0;
    public void ApplyErosion(bool useBake = true)
    {
        foreach (var change in _terrain) change(useBake);
    }
    public void Apply(bool useBake = true)
    {
        foreach (var change in _changes) change(useBake);
    }

    public static RiverBake Build(Scene scene, bool clear = false)
    {
        var result = new RiverBake();
        var copy = SceneFile.Copy(scene);
        foreach (var r in copy.Active<River>()) r.BakedChannel = null;
        foreach (var w in copy.Active<ShallowWater>()) w.BakedFlow = null;
        foreach (var basin in copy.Active<Watershed>()) basin.BakedRunoff = null;
        var basins = copy.Active<Watershed>().Where(b => b.Enabled).ToArray();
        if (!clear)
        {
            // Prepare the regional hydrograph before recording local waves.
            int ticks = basins.Select(b => Math.Clamp((int)Math.Round(b.BakeSeconds * 4), 1, 2400)).DefaultIfEmpty(0).Max();
            for (int i = 0; i < ticks; i++)
            {
                Weather.StepAll(copy, .25f);
                foreach (var b in basins)
                    if (i < Math.Max(1, Math.Round(b.BakeSeconds * 4))) b.Advance(.25f);
            }
        }
        foreach (var b in basins)
        {
            if (!clear) b.FinishBake();
            var target = scene.Find(b.Entity!.Id)!.Get<Watershed>()!;
            var before = target.BakedRunoff;
            var after = b.Map?.Pixels.ToArray();
            result._changes.Add(on => target.BakedRunoff = on ? after : before);
            if (!clear && b.UpdateTerrain && b.Entity.Get<Terrain>() is { Enabled: true } land)
            {
                var original = target.Entity!.Get<Terrain>()!;
                var oldLand = original.Capture();
                var newLand = land.Capture();
                result._terrain.Add(on => original.Restore(on ? newLand : oldLand));
            }
        }
        foreach (var r in copy.Active<River>().Where(r => r.Enabled))
        {
            var target = scene.Find(r.Entity!.Id)!.Get<River>()!;
            var before = target.BakedChannel;
            var after = clear ? null : r.CaptureChannel();
            result._changes.Add(on => target.BakedChannel = on ? after : before);
        }
        foreach (var w in copy.Active<ShallowWater>().Where(w => w.Enabled && w.JoinRiver))
        {
            var target = scene.Find(w.Entity!.Id)!.Get<ShallowWater>()!;
            var before = target.BakedFlow;
            var after = clear ? null : w.Record();
            result._changes.Add(on => target.BakedFlow = on ? after : before);
        }
        return result;
    }
}

public sealed partial class River
{
    byte[]? _baked;
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? BakedChannel
    {
        get => _baked;
        set
        {
            _baked = value;
            _signature = 0;
            _basin = null;
            _stage = _runoff = _silt = _phaseOffset = 0;
            _receiver = null;
            _local = null;
            if (value == null) return;
            using var input = new BinaryReader(new MemoryStream(value));
            _runoff = input.ReadSingle();
            _silt = input.ReadSingle();
            _stage = input.ReadSingle();
        }
    }

    internal byte[]? CaptureChannel()
    {
        Prepare();
        if (_rows.Length == 0) return null;
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        void Point(Vector3 v) { writer.Write(v.X); writer.Write(v.Y); writer.Write(v.Z); }
        writer.Write(RunoffDischarge); writer.Write(SedimentFraction); writer.Write(Rise);
        writer.Write(_receiver?.Entity?.Id.ToByteArray() ?? Guid.Empty.ToByteArray());
        writer.Write(_joinRow);
        writer.Write(_rows.Length);
        for (int i = 0; i < _rows.Length; i++)
        {
            var r = _rows[i];
            Point(r.Centre); Point(r.Flow); writer.Write(r.HalfWidth); writer.Write(r.Distance);
            writer.Write(_left[i]); writer.Write(_right[i]);
        }
        writer.Write(_stones.Count);
        foreach (var s in _stones) { Point(s.Centre); writer.Write(s.Radius); }
        return data.ToArray();
    }

    void LoadChannel(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes));
        reader.BaseStream.Position = 12;
        Vector3 Point() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var id = new Guid(reader.ReadBytes(16));
        _joinRow = reader.ReadInt32();
        int n = reader.ReadInt32();
        if (n < 2 || n > MaxRows) throw new InvalidDataException("Invalid baked river length.");
        _rows = new Row[n]; _left = new float[n]; _right = new float[n];
        for (int i = 0; i < n; i++)
        {
            _rows[i] = new Row(Point(), Point(), reader.ReadSingle(), reader.ReadSingle());
            _left[i] = reader.ReadSingle(); _right[i] = reader.ReadSingle();
        }
        _length = _rows[^1].Distance;
        _drop = _rows[0].Centre.Y - _rows[^1].Centre.Y;
        _stones.Clear();
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++) _stones.Add(new Stone(Point(), reader.ReadSingle()));
        _signature = 1;
        _ground = Entity?.Scene?.Active<Terrain>().FirstOrDefault(t => t.Enabled && t.Contains(Vector3.Transform(_rows[0].Centre, Entity!.Transform.WorldMatrix())));
        _receiver = id == Guid.Empty ? null : Entity?.Scene?.Find(id)?.Get<River>();
        _receiver?.Prepare();
        BuildChunks();
    }

    internal bool BindPlayback(ShallowWater patch)
    {
        if (Patch != null && Patch != patch) return false;
        _local = patch;
        return true;
    }
}

public sealed record RiverFrames(Guid RiverId, Vector3 Centre, Vector2 Size, float Cell, int Count,
    byte[] Layout, byte[] Frames, double Input, double Output, double Suspended, double Deposited);

public sealed partial class ShallowWater
{
    RiverFrames? _frames;
    int _shown = -1;
    float _elapsed;
    const int Rate = 12;
    [JsonIgnore, Hide] public bool ShowDeposits { get; set; }
    public float FloodRise { get; set; }
    float _pulse;
    public bool LoopPlayback { get; set; }

    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RiverFrames? BakedFlow
    {
        get => _frames;
        set { Disconnect(); _frames = value; _signature = 0; _elapsed = 0; _shown = -1; }
    }

    public void Preview(float seconds)
    {
        _elapsed = Math.Max(0, seconds);
        Playback(0);
    }

    /// <summary>Transfer the final local deposit thickness onto existing terrain vertices.</summary>
    public bool StampDeposits(Terrain terrain, float scale)
    {
        if (_frames == null || terrain.Entity == null || !JoinRiver) return false;
        float saved = _elapsed;
        Preview((_frames.Count - .5f)/Rate);
        if (!RiverConnected) return false;
        var world = terrain.Entity.Transform.WorldMatrix();
        int last = terrain.Resolution-1;
        if (!Matrix4x4.Invert(world, out var inv)) return false;
        int x0 = last, z0 = last, x1 = 0, z1 = 0;
        for (int i = 0; i < 4; i++)
        {
            var corner = Vector3.Transform(_corner + new Vector3((i%2)*_nx*_dx, 0, (i/2)*_nz*_dx), inv);
            int x = (int)((corner.X/terrain.Size.X + .5f)*last);
            int z = (int)((corner.Z/terrain.Size.Z + .5f)*last);
            x0 = Math.Min(x0,x); z0 = Math.Min(z0,z); x1 = Math.Max(x1,x+1); z1 = Math.Max(z1,z+1);
        }
        bool changed = false;
        for (int z = Math.Max(0,z0); z <= Math.Min(z1,last); z++)
        for (int x = Math.Max(0,x0); x <= Math.Min(x1,last); x++)
        {
            var p = Vector3.Transform(new Vector3((x/(float)last-.5f)*terrain.Size.X, 0, (z/(float)last-.5f)*terrain.Size.Z), world);
            float gx = (p.X-_corner.X)/_dx-.5f, gz = (p.Z-_corner.Z)/_dx-.5f;
            if (gx < 0 || gz < 0 || gx >= _nx-1 || gz >= _nz-1) continue;
            int k = (int)gz*_nx+(int)gx;
            float u = gx-(int)gx, v = gz-(int)gz;
            float thickness = float.Lerp(float.Lerp(_deposit[k],_deposit[k+1],u),
                float.Lerp(_deposit[k+_nx],_deposit[k+_nx+1],u),v);
            int old = terrain.Data.GetHeight(x,z);
            int next = Math.Min(65535, old + (int)Math.Round(thickness*Math.Clamp(scale,0,1000)*65535/terrain.Size.Y));
            if (next == old) continue;
            terrain.Data.SetHeight(x,z,(ushort)next);
            changed = true;
        }
        if (changed) terrain.RegionEdited(Math.Max(0,x0),Math.Max(0,z0),Math.Min(last,x1),Math.Min(last,z1));
        Preview(saved);
        return changed;
    }

    internal RiverFrames Record()
    {
        Restart();
        Step(0);
        if (_river == null) throw new InvalidOperationException($"Centre {Entity!.Name} on a river. Use only one patch per river.");
        if (_nx * _nz > 96 * 96) throw new InvalidOperationException("Increase Cell Size to keep the baked patch under 9,216 cells.");
        const int count = 6 * Rate;
        using var layout = new MemoryStream();
        using var map = new BinaryWriter(layout);
        foreach (var s in _channel)
        {
            map.Write(s.Level); map.Write(s.Depth); map.Write(s.Side); map.Write(s.Distance); map.Write(s.Solid);
        }
        using var frames = new MemoryStream();
        using var writer = new BinaryWriter(frames);
        // Two seconds of warm-up. Each sample carries depth, momentum,
        // local bed elevation, foam and accumulated sediment thickness.
        for (int frame = -2*Rate; frame < count; frame++)
        {
            float t = Math.Clamp(frame / (3f * Rate), 0, 1);
            _pulse = Math.Clamp(FloodRise, 0, 3) * MathF.Pow(MathF.Sin(MathF.PI * t), 2);
            for (int i = 0; i < 5; i++) Step(1f/60);
            if (frame < 0) continue;
            for (int c = 0; c < _h.Length; c++)
            {
                writer.Write((Half)_h[c]); writer.Write((Half)_hu[c]); writer.Write((Half)_hv[c]);
                writer.Write((Half)_bed[c]); writer.Write((byte)(255*_foam[c])); writer.Write((Half)_deposit[c]);
            }
        }
        return new(_river.Entity!.Id, Entity!.Transform.WorldPosition(), Size, CellSize, count,
            layout.ToArray(), frames.ToArray(), SedimentIn, SedimentOut, SuspendedVolume, DepositedVolume);
    }

    // Playback only reads stored values. There is no fallback solver in Play.
    internal void Playback(float seconds)
    {
        if (_frames is not { } f || Entity?.Scene is not { } scene || f.Centre != Entity.Transform.WorldPosition()
            || f.Size != Size || f.Cell != CellSize)
        {
            if (_river != null) Disconnect();
            return;
        }
        Prepare();
        if (_river == null)
        {
            var river = scene.Find(f.RiverId)?.Get<River>();
            int n = _h.Length;
            if (river is not { Enabled: true } || f.Count < 1 || f.Layout.Length != n*17 ||
                f.Frames.Length != (long)n*11*f.Count || !river.BindPlayback(this)) return;
            _river = river;
            _shown = -1;
            _channel = new River.SectionSample[n];
            _localData = new Vector4[n];
            _deposit = new float[n];
            using var reader = new BinaryReader(new MemoryStream(f.Layout));
            for (int i = 0; i < n; i++)
                _channel[i] = new(reader.ReadSingle(), reader.ReadSingle(), default, reader.ReadSingle(), reader.ReadSingle(), reader.ReadBoolean());
            _mesh = null;
        }
        if (!_river.Enabled || _river.Entity?.Scene != scene || !_river.Entity.IsActiveInHierarchy() ||
            _river.Entity.Get<River>() != _river || !_river.BindPlayback(this))
        {
            Disconnect();
            return;
        }
        _elapsed += seconds;
        int index = (int)(_elapsed * Rate);
        index = LoopPlayback ? index % f.Count : Math.Min(f.Count-1, index);
        if (_shown == index) return;
        _shown = index;
        using var input = new BinaryReader(new MemoryStream(f.Frames));
        input.BaseStream.Position = index * _h.Length * 11;
        for (int c = 0; c < _h.Length; c++)
        {
            _h[c] = (float)input.ReadHalf(); _hu[c] = (float)input.ReadHalf(); _hv[c] = (float)input.ReadHalf();
            _bed[c] = (float)input.ReadHalf(); _foam[c] = input.ReadByte()/255f; _deposit[c] = (float)input.ReadHalf();
        }
        _meshStale = true;
    }
}
