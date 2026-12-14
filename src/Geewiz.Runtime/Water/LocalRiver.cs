using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public sealed partial class River
{
    ShallowWater? _local;
    internal ShallowWater? Patch => _local is { Enabled: true, JoinRiver: true, Entity: { } e } &&
        e.Scene == Entity?.Scene && e.IsActiveInHierarchy() && e.Get<ShallowWater>() == _local ? _local : null;

    internal void Release(ShallowWater patch)
    {
        if (_local == patch) _local = null;
    }

    internal bool Link(ShallowWater patch, Vector3 at, out int row)
    {
        row = 0;
        if (Patch != null && Patch != patch) return false;
        if (!Locate(at, out row, out _, out float lateral, out float half) || lateral > half) return false;
        _local = patch;
        return true;
    }

    internal int ChannelRevision { get { Prepare(); return _signature; } }

    internal readonly record struct SectionSample(float Level, float Depth, Vector2 Direction, float Side, float Distance, bool Solid);

    // Only search the reach near the patch. Never feed local velocities back
    // into their own upstream boundary conditions.
    internal SectionSample Profile(Vector3 world, int row, int span)
    {
        if (!LocatePrepared(world, out int i, out float t, out float lateral, out float half,
            Math.Max(0, row-span), row+span) || half < .001f) return default;
        var matrix = Entity!.Transform.WorldMatrix();
        var centre = Vector3.Transform(Vector3.Lerp(_rows[i].Centre, _rows[i+1].Centre, t), matrix);
        var axis = Vector3.TransformNormal(Vector3.Lerp(_rows[i].Flow, _rows[i+1].Flow, t), matrix);
        var direction = Vector2.Normalize(new Vector2(axis.X, axis.Z));
        float side = Vector2.Dot(new(world.X-centre.X, world.Z-centre.Z), new(-direction.Y, direction.X));
        float ratio = Math.Min(1, lateral / half);
        float depth = lateral < half ? WettedDepth * (1 - ratio * ratio) : 0;
        bool solid = false;
        foreach (var rock in _stones)
        {
            var delta = world - Vector3.Transform(rock.Centre, matrix);
            if (delta.X*delta.X + delta.Z*delta.Z <= rock.Radius * rock.Radius)
            {
                solid = true;
                break;
            }
        }
        return new(centre.Y, depth, direction * (1 - .6f * ratio * ratio), side,
            float.Lerp(_rows[i].Distance, _rows[i+1].Distance, t), solid);
    }
}

public sealed partial class ShallowWater
{
    /// <summary>Replace a local part of the river with a finite-volume simulation in Play.</summary>
    public bool JoinRiver { get; set; }
    public float SettlingSpeed { get; set; } = .025f;
    public float BackgroundSilt { get; set; }
    [JsonIgnore, Hide] public bool RiverConnected => _river != null && _river.Patch == this;
    [JsonIgnore, Hide] public double SedimentIn { get; private set; }
    [JsonIgnore, Hide] public double SedimentOut { get; private set; }
    [JsonIgnore, Hide] public double DepositedVolume => _deposit.Sum(d => (double)d) * _dx * _dx;
    [JsonIgnore, Hide] public double SuspendedVolume => _silt.Sum(d => (double)d) * _dx * _dx;
    [JsonIgnore, Hide] public double BoundaryVolume { get; private set; }
    public float DepositAt(Vector3 p) => Cell(p, out int c) && _deposit.Length > 0 ? _deposit[c] : 0;
    public float DepthAt(Vector3 p) => Cell(p, out int c) ? _h[c] : 0;

    River? _river;
    int _channelRevision, _landRevision;
    River.SectionSample[] _channel = [];
    Vector4[] _localData = [];
    float[] _silt = [], _sedimentFlux = [], _deposit = [], _curl = [];
    float _speed, _concentration;
    double _waterRate, _inRate, _outRate;
    internal float[] Rect => [_corner.X + _dx*.5f, _corner.Z + _dx*.5f, (_nx-1)*_dx, (_nz-1)*_dx];
    internal bool Interior(Vector3 p) => p.X > _corner.X + 1.5f*_dx && p.Z > _corner.Z + 1.5f*_dx &&
        p.X < _corner.X + (_nx-1.5f)*_dx && p.Z < _corner.Z + (_nz-1.5f)*_dx;

    void Disconnect()
    {
        _river?.Release(this);
        _river = null;
        _silt = _sedimentFlux = _deposit = _curl = [];
        _channel = [];
        _localData = [];
        BoundaryVolume = SedimentIn = SedimentOut = 0;
    }

    bool Connect()
    {
        if (Entity?.Scene is not { } scene) return false;
        var at = Entity.Transform.WorldPosition();
        if (_river != null && (!_river.Enabled || _river.Entity?.Scene != scene ||
            !_river.Entity.IsActiveInHierarchy() || _river.Entity.Get<River>() != _river || _river.Patch != this))
            Disconnect();
        int row = 0;
        var terrain = scene.Active<Terrain>().FirstOrDefault(t => t.Enabled && t.Contains(at));
        if (_river == null)
        {
            foreach (var candidate in scene.Active<River>())
                if (candidate.Enabled && candidate.Link(this, at, out row)) { _river = candidate; break; }
            if (_river == null) return false;
        }
        _speed = _river.CurrentSpeed;
        _concentration = Math.Clamp(_river.SedimentFraction + BackgroundSilt, 0, .05f);
        int revision = _river.ChannelRevision;
        bool initial = _channel.Length == 0;
        bool resample = initial || _channelRevision != revision;
        if (!resample && _landRevision == (terrain?.HeightVersion ?? 0)) return true;
        if (resample && !_river.Link(this, at, out row)) { Disconnect(); return false; }
        _channelRevision = revision;
        _landRevision = terrain?.HeightVersion ?? 0;
        if (initial)
        {
            int count = _h.Length;
            _channel = new River.SectionSample[count];
            _silt = new float[count]; _sedimentFlux = new float[count]; _deposit = new float[count];
            _localData = new Vector4[count]; _curl = new float[count];
            _mesh = null;
        }
        int span = Math.Max(8, (int)Math.Ceiling(_dx * (_nx+_nz) / Math.Max(.05f, _river.Detail)));
        for (int c = 0; c < _h.Length; c++)
        {
            var p = _corner + new Vector3((c%_nx + .5f)*_dx, 0, (c/_nx + .5f)*_dx);
            if (resample) _channel[c] = _river.Profile(p, row, span);
            var sample = _channel[c];
            float ground = terrain != null && terrain.Contains(p) ? terrain.HeightAt(p) : at.Y;
            // Keep a fixed thalweg when the river rises. Beyond the channel
            // the actual terrain controls wetting, overtopping and drawdown.
            if (sample.Depth > 0)
            {
                float floor = sample.Level - sample.Depth;
                ground = Math.Clamp(ground, floor - .18f, floor);
            }
            _bed[c] = sample.Solid ? 10000 : ground - at.Y + _deposit[c];
            if (initial || sample.Solid)
            {
                float h = sample.Depth > 0 && !sample.Solid ? Math.Max(0, sample.Level - at.Y - _bed[c]) : 0;
                _h[c] = h;
                _hu[c] = h * sample.Direction.X * _speed;
                _hv[c] = h * sample.Direction.Y * _speed;
            }
        }
        _meshStale = true;
        return true;
    }

    // Stage and velocity are prescribed on incoming channel faces. Outflow
    // keeps its momentum. Floodplain edges allow drainage without refilling.
    void Boundary(int c, bool x, bool low, ref float h, ref float u, ref float v)
    {
        var s = _channel[c];
        if (s.Solid || s.Depth <= 0)
        {
            if ((low ? u : -u) > 0) u = 0;
            return;
        }
        float normal = x ? s.Direction.X : s.Direction.Y;
        h = Math.Max(0, s.Level - _corner.Y - _bed[c]);
        if ((low ? normal : -normal) > 0)
        {
            h += _pulse;
            u = normal * _speed;
            v = (x ? s.Direction.Y : s.Direction.X) * _speed;
        }
    }

    // Relax the outer cells towards the far-field solution. Track every
    // exchange, including material carried by returning water.
    void RelaxEdge(int c, float dt)
    {
        int x = c % _nx, z = c / _nx;
        int edge = Math.Min(Math.Min(x, _nx-1-x), Math.Min(z, _nz-1-z));
        if (edge >= 5 || _channel[c].Solid) return;
        var s = _channel[c];
        if (s.Depth <= 0) return;
        float weight = Math.Min(1, dt*15) * (1 - Maths.SmoothStep(0, 5, edge));
        float h = Math.Max(0, s.Level - _corner.Y - _bed[c]);
        if ((x < 5 && s.Direction.X > 0) || (x >= _nx-5 && s.Direction.X < 0) ||
            (z < 5 && s.Direction.Y > 0) || (z >= _nz-5 && s.Direction.Y < 0)) h += _pulse;
        float old = _h[c];
        float next = float.Lerp(old, h, weight);
        float change = next - old;
        float carried = change * (change > 0 ? _concentration : _silt[c]/Math.Max(old, Dry));
        _silt[c] += carried;
        _h[c] = next;
        _hu[c] = float.Lerp(_hu[c], next * _speed * s.Direction.X, weight);
        _hv[c] = float.Lerp(_hv[c], next * _speed * s.Direction.Y, weight);
        BoundaryVolume += change * _dx * _dx;
        if (carried > 0) SedimentIn += carried * _dx * _dx;
        else SedimentOut -= carried * _dx * _dx;
    }

    void Transport(int left, int right, float mass)
    {
        int donor = mass > 0 ? left : right;
        float flux = mass * (donor < 0 ? _concentration : _silt[donor] / Math.Max(Dry, _h[donor]));
        // Turbulent mixing feeds sediment into recirculating wakes even
        // across faces with almost no net mass transfer.
        if (left >= 0 && right >= 0 && _h[left] > Dry && _h[right] > Dry)
        {
            float mix = .12f * Math.Min(_h[left], _h[right]) * Math.Min(2, _speed);
            flux += mix * (_silt[left]/_h[left] - _silt[right]/_h[right]);
        }
        if (left >= 0) _sedimentFlux[left] -= flux;
        if (right >= 0) _sedimentFlux[right] += flux;
        if (left >= 0 && right >= 0) return;
        _waterRate += left < 0 ? mass : -mass;
        if (donor < 0) _inRate += Math.Abs(flux);
        else _outRate += Math.Abs(flux);
    }

    void Settle(int c, float dt, float k)
    {
        float load = Math.Max(0, _silt[c] + _sedimentFlux[c]*k);
        float h = _h[c];
        float speed2 = (_hu[c]*_hu[c] + _hv[c]*_hv[c]) / Math.Max(.0001f, h*h);
        // In the lee, grains fall out of suspension. Faster currents pick
        // up only material previously deposited by this local simulation.
        float fall = h <= Dry ? load : load * Math.Clamp(dt * SettlingSpeed / (h * (1 + 3*speed2)), 0, 1);
        float lift = Math.Min(_deposit[c], dt * .00002f * Math.Max(0, speed2 - 1.8f));
        float change = Math.Min(.25f - _deposit[c], fall) - lift;
        _silt[c] = load - change;
        _deposit[c] += change;
        _bed[c] += change;
    }

    // Confinement returns some rotational motion dissipated by the upwind
    // flux. The acceleration is bounded and never changes a cell's volume.
    void Eddies(float dt)
    {
        float U(int i) => _h[i] > .03f ? _hu[i]/_h[i] : 0;
        float V(int i) => _h[i] > .03f ? _hv[i]/_h[i] : 0;
        for (int j = 1; j < _nz-1; j++)
        for (int i = j*_nx+1; i < (j+1)*_nx-1; i++)
            _curl[i] = (V(i+1)-V(i-1)-U(i+_nx)+U(i-_nx)) / (2*_dx);
        for (int j = 1; j < _nz-1; j++)
        for (int i = j*_nx+1; i < (j+1)*_nx-1; i++)
        {
            if (_h[i] < .03f) continue;
            float x = Math.Abs(_curl[i+1])-Math.Abs(_curl[i-1]);
            float z = Math.Abs(_curl[i+_nx])-Math.Abs(_curl[i-_nx]);
            float a = dt * _h[i] * Math.Clamp(.65f*_dx*_curl[i], -2, 2) / MathF.Sqrt(.01f+x*x+z*z);
            _hu[i] += z*a;
            _hv[i] -= x*a;
        }
    }
}
