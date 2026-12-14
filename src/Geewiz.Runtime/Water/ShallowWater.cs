using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// Water that flows over the ground: a patch round this object where depth and momentum are simulated while the game runs, so it floods, drains, sloshes and settles on
/// the terrain under it (or, with no terrain, on flat ground at the object's height). Buoyant things float on it and are carried by it. It is a grid on the CPU, for pools,
/// floods, dam breaks and fords; the sea is still <see cref="Water"/>'s.
/// </summary>
public sealed partial class ShallowWater : Component, IInstanceLayers, IWaterSurface
{
    const float Gravity = 9.81f, Dry = 0.001f;
    const int MaxCells = 192, MaxSubsteps = 24;

    /// <summary>The patch's width and depth, in metres, centred on the object (it is not turned or scaled by it).</summary>
    public Vector2 Size { get; set; } = new(48, 48);

    /// <summary>Metres a cell. Smaller shows finer flow and costs much more: halving it is eight times the work.</summary>
    public float CellSize { get; set; } = 0.5f;

    /// <summary>The ground below this height (metres above the object) starts full of water.</summary>
    public float FillLevel { get; set; }

    /// <summary>Water welling up in the middle, in cubic metres a second (negative drains).</summary>
    public float Spring { get; set; }

    /// <summary>Water runs off the edges of the patch (otherwise they are walls).</summary>
    public bool OpenEdges { get; set; }

    /// <summary>How rough the bed is (Manning's n): 0.01 smooth stone, 0.03 earth, 0.1 thick brush.</summary>
    public float Roughness { get; set; } = 0.03f;

    /// <summary>Where the patch reaches into a <see cref="Water"/> (the sea, a lake), its edges are held at that water's level, so it floods and drains with it.</summary>
    public bool JoinSea { get; set; } = true;

    /// <summary>The speed, in metres a second, from which the flow churns up foam.</summary>
    public float FoamFrom { get; set; } = 1.5f;

    /// <summary>About how long foam lasts as it drifts, in seconds.</summary>
    public float FoamSeconds { get; set; } = 4;

    public Vector4 ShallowColor { get; set; } = new(0.30f, 0.62f, 0.60f, 1);
    public Vector4 DeepColor { get; set; } = new(0.03f, 0.18f, 0.22f, 1);

    int _nx, _nz;
    float _dx;
    Vector3 _corner;
    float[] _bed = [], _h = [], _hu = [], _hv = [], _dh = [], _du = [], _dv = [];
    int _signature;
    Mesh? _mesh;
    Vector2[] _uvs = [];
    readonly InstanceField _field = new();
    bool _meshStale;
    float[] _foam = [], _drifted = [];
    float _sea = float.NaN; // the joined water's level, from the object; NaN: none
    Water? _joined;
    readonly Dictionary<Buoyant, Vector3> _last = [];

    /// <summary>The water in the patch, in cubic metres.</summary>
    [JsonIgnore, Hide]
    public float Volume
    {
        get
        {
            Prepare();
            var sum = 0.0;
            foreach (var h in _h) sum += h;
            return (float)(sum * _dx * _dx);
        }
    }

    /// <summary>The fastest the water moves anywhere, in metres a second.</summary>
    [JsonIgnore, Hide]
    public float FastestFlow
    {
        get
        {
            Prepare();
            var most = 0f;
            for (var c = 0; c < _h.Length; c++)
                if (_h[c] > Dry * 10) most = MathF.Max(most, new Vector2(_hu[c], _hv[c]).Length() / _h[c]);
            return most;
        }
    }

    /// <summary>Fills the patch again from <see cref="FillLevel"/>, still.</summary>
    public void Restart()
    {
        _signature = 0;
        Prepare();
    }

    void Prepare()
    {
        var at = Entity?.Transform.WorldPosition() ?? Vector3.Zero;
        var signature = HashCode.Combine(at, Size, CellSize, FillLevel, JoinSea, JoinRiver) | 1;
        if (signature == _signature) return;
        Disconnect();
        _signature = signature;
        _dx = Math.Clamp(CellSize, 0.1f, 20);
        _dx = MathF.Max(_dx, MathF.Max(Size.X, Size.Y) / MaxCells);
        _nx = Math.Max((int)MathF.Round(Size.X / _dx), 4);
        _nz = Math.Max((int)MathF.Round(Size.Y / _dx), 4);
        _corner = at - new Vector3(_nx * _dx, 0, _nz * _dx) / 2;
        var count = _nx * _nz;
        (_foam, _drifted) = (new float[count], new float[count]);
        _last.Clear();
        _joined = JoinSea && !JoinRiver ? Entity?.Scene?.Active<Water>().FirstOrDefault(w => w.Enabled && w.Contains(at)) : null;
        _sea = _joined is null ? float.NaN : _joined.Level - at.Y;
        (_bed, _h, _hu, _hv, _dh, _du, _dv) = (new float[count], new float[count], new float[count], new float[count], new float[count], new float[count], new float[count]);
        // Baked cells provide their own elevations and momentum.
        if (JoinRiver)
        {
            _mesh = null;
            _meshStale = true;
            return;
        }
        var terrains = Entity?.Scene?.Active<Terrain>().Where(t => t.Enabled).ToList() ?? [];
        for (var j = 0; j < _nz; j++)
            for (var i = 0; i < _nx; i++)
            {
                var p = _corner + new Vector3((i + 0.5f) * _dx, 0, (j + 0.5f) * _dx);
                var ground = terrains.FirstOrDefault(t => t.Contains(p)) is { } terrain ? terrain.HeightAt(p) - at.Y : 0;
                _bed[j * _nx + i] = ground;
                _h[j * _nx + i] = MathF.Max(MathF.Max(FillLevel, float.IsNaN(_sea) ? float.MinValue : _sea) - ground, 0);
            }
        _mesh = null;
        _meshStale = true;
    }

    /// <summary>The bed under a world point, as a height in the world (for building walls and dams from a script, see <see cref="SetBed"/>).</summary>
    public float BedAt(Vector3 world) => Cell(world, out var c) ? _bed[c] + _corner.Y : _corner.Y;

    /// <summary>Raises or lowers the bed over a rectangle of the world to a height: a wall to hold water back, or the same wall taken away.</summary>
    public void SetBed(Vector3 from, Vector3 to, float height)
    {
        Prepare();
        foreach (var c in Over(Vector3.Min(from, to), Vector3.Max(from, to))) _bed[c] = height - _corner.Y;
        _meshStale = true;
    }

    /// <summary>Pours water (cubic metres; negative takes it) over a circle.</summary>
    public void AddWater(Vector3 world, float radius, float volume)
    {
        Prepare();
        var cells = Round(world, radius);
        if (_river != null) cells.RemoveAll(c => _channel[c].Solid);
        if (cells.Count == 0) return;
        var each = volume / (cells.Count * _dx * _dx);
        foreach (var c in cells)
        {
            var before = _h[c];
            _h[c] = MathF.Max(before + each, 0);
            if (_h[c] < before && before > 0) (_hu[c], _hv[c]) = (_hu[c] * _h[c] / before, _hv[c] * _h[c] / before);
        }
        _meshStale = true;
    }

    /// <summary>Drags the water in a circle towards a velocity, by a share of the difference (0 to 1): what a hull or a wading leg does to it.</summary>
    public void Push(Vector3 world, float radius, Vector3 velocity, float share)
    {
        Prepare();
        share = Math.Clamp(share, 0, 1);
        foreach (var c in Round(world, radius))
        {
            if (_h[c] <= Dry) continue;
            _hu[c] += (velocity.X * _h[c] - _hu[c]) * share;
            _hv[c] += (velocity.Z * _h[c] - _hv[c]) * share;
        }
        _meshStale = true;
    }

    /// <summary>How much foam there is on the water at a point, 0 to 1.</summary>
    public float FoamAt(Vector3 world) => Cell(world, out var c) ? _foam[c] : 0;

    // Moves water from one circle to another, keeping the total: no more is taken than is there, and it is only put where there is water already.
    void Shift(Vector3 from, Vector3 to, float radius, float volume)
    {
        var source = Round(from, radius);
        var target = Round(to, radius).Where(c => _h[c] > Dry).ToList();
        if (source.Count == 0 || target.Count == 0) return;
        var each = volume / (source.Count * _dx * _dx);
        var taken = 0f;
        foreach (var c in source)
        {
            var before = _h[c];
            var out_ = MathF.Min(each, before * 0.25f);
            if (out_ <= 0) continue;
            _h[c] = before - out_;
            (_hu[c], _hv[c]) = (_hu[c] * _h[c] / before, _hv[c] * _h[c] / before);
            taken += out_;
        }
        foreach (var c in target) _h[c] += taken / target.Count;
    }

    // What floats and moves in the water drags it along, heaps it up ahead and hollows it behind, and leaves foam. Something still, or put somewhere else, does nothing.
    internal void Stir(Buoyant floater, float dt)
    {
        if (floater.Entity is not { } entity || floater.Submerged <= 0) return;
        var at = entity.Transform.WorldPosition();
        var known = _last.TryGetValue(floater, out var from);
        _last[floater] = at;
        if (!known || !Cell(at, out var middle) || _h[middle] <= Dry || Vector3.Distance(from, at) > 3) return;
        var velocity = (at - from) / dt;
        velocity.Y = 0;
        var speed = velocity.Length();
        if (speed < 0.2f) return;
        var radius = MathF.Max(floater.WorldPoints().Select(p => Vector2.Distance(new(p.X, p.Z), new(at.X, at.Z))).DefaultIfEmpty(0.5f).Max(), _dx);
        var ahead = velocity / speed * radius;
        var wet = floater.Submerged;
        Push(at, radius, velocity, MathF.Min(dt * 3 * wet, 1));
        Shift(at - ahead, at + ahead, radius * 0.7f, MathF.Min(speed, 8) * radius * _h[middle] * 0.5f * wet * dt);
        var churn = Math.Clamp((speed - 0.5f) / 2, 0, 1) * wet;
        foreach (var c in Round(at - ahead, radius * 0.8f))
            if (_h[c] > Dry) _foam[c] = MathF.Max(_foam[c], churn);
    }

    // Foam rides the flow (each cell takes what was upstream of it), fades, and is made where the water runs fast.
    void Drift(float dt)
    {
        var keep = MathF.Exp(-dt / MathF.Max(FoamSeconds, 0.1f));
        var from = MathF.Max(FoamFrom, 0.05f);
        for (var j = 0; j < _nz; j++)
            for (var i = 0; i < _nx; i++)
            {
                var c = j * _nx + i;
                if (_h[c] <= 0.01f) { _drifted[c] = 0; continue; }
                float u = _hu[c] / _h[c], v = _hv[c] / _h[c];
                var x = Math.Clamp(i - u * dt / _dx, 0, _nx - 1.001f);
                var z = Math.Clamp(j - v * dt / _dx, 0, _nz - 1.001f);
                int x0 = (int)x, z0 = (int)z, a = z0 * _nx + x0;
                var was = float.Lerp(float.Lerp(_foam[a], _foam[a + 1], x - x0), float.Lerp(_foam[a + _nx], _foam[a + _nx + 1], x - x0), z - z0);
                var made = Math.Clamp((MathF.Sqrt(u * u + v * v) - from) / from, 0, 1);
                if (_river != null)
                {
                    float froude = (u*u+v*v) / (Gravity * _h[c]);
                    made = Math.Clamp(Math.Abs(_curl[c]) * .22f + Math.Max(0, froude-1) * .1f, 0, 1);
                }
                _drifted[c] = Math.Clamp(was * keep + made * dt * 1.5f, 0, 1);
            }
        (_foam, _drifted) = (_drifted, _foam);
    }

    IEnumerable<int> Over(Vector3 min, Vector3 max)
    {
        int x0 = Math.Max((int)MathF.Floor((min.X - _corner.X) / _dx), 0), x1 = Math.Min((int)MathF.Floor((max.X - _corner.X) / _dx), _nx - 1);
        int z0 = Math.Max((int)MathF.Floor((min.Z - _corner.Z) / _dx), 0), z1 = Math.Min((int)MathF.Floor((max.Z - _corner.Z) / _dx), _nz - 1);
        for (var j = z0; j <= z1; j++)
            for (var i = x0; i <= x1; i++)
                yield return j * _nx + i;
    }

    List<int> Round(Vector3 world, float radius)
    {
        var reach = new Vector3(radius, 0, radius);
        var cells = Over(world - reach, world + reach)
            .Where(c => Vector2.Distance(new Vector2(_corner.X + (c % _nx + 0.5f) * _dx, _corner.Z + (c / _nx + 0.5f) * _dx), new Vector2(world.X, world.Z)) <= radius)
            .ToList();
        if (cells.Count == 0 && Cell(world, out var middle)) cells.Add(middle);
        return cells;
    }

    bool Cell(Vector3 world, out int cell)
    {
        Prepare();
        var i = (int)MathF.Floor((world.X - _corner.X) / _dx);
        var j = (int)MathF.Floor((world.Z - _corner.Z) / _dx);
        cell = j * _nx + i;
        return i >= 0 && j >= 0 && i < _nx && j < _nz;
    }

    // ---------------------------------------------------------------- the simulation

    internal static void StepAll(Scene scene, float dt)
    {
        List<Buoyant>? floaters = null;
        foreach (var water in scene.Active<ShallowWater>())
        {
            if (!water.Enabled) continue;
            if (water.JoinRiver)
            {
                water.Playback(dt);
                continue;
            }
            foreach (var floater in floaters ??= scene.Active<Buoyant>().Where(b => b.Enabled).ToList()) water.Stir(floater, dt);
            water.Step(dt);
        }
    }

    /// <summary>One step of time, split as finely as the fastest wave needs. A patch too fine to keep up runs slow rather than blowing up.</summary>
    internal void Step(float dt)
    {
        Prepare();
        if (JoinRiver && !Connect()) return;
        if (_joined is not null) _sea = _joined.Level - _corner.Y;
        var whole = dt;
        if (Spring != 0) AddWater(_corner + new Vector3(_nx * _dx / 2, 0, _nz * _dx / 2), MathF.Max(_dx * 2, 1), Spring * dt);
        for (var n = 0; n < MaxSubsteps && dt > 1e-6f; n++)
        {
            var fastest = _river == null ? 0f : _speed + MathF.Sqrt(Gravity * _river.WettedDepth);
            for (var c = 0; c < _h.Length; c++)
            {
                if (_h[c] <= Dry) continue;
                var speed = MathF.Max(MathF.Abs(_hu[c]), MathF.Abs(_hv[c])) / _h[c];
                fastest = MathF.Max(fastest, speed + MathF.Sqrt(Gravity * _h[c]));
            }
            if (fastest <= 0) break;
            var step = MathF.Min(dt, 0.2f * _dx / fastest);
            Substep(step);
            dt -= step;
        }
        Drift(whole - MathF.Max(dt, 0));
        _meshStale = true;
    }

    void Substep(float dt)
    {
        if (_river != null)
        {
            Array.Clear(_sedimentFlux);
            _waterRate = _inRate = _outRate = 0;
        }
        Array.Clear(_dh);
        Array.Clear(_du);
        Array.Clear(_dv);
        // Across every face between two cells, and across the edges of the patch.
        for (var j = 0; j < _nz; j++)
            for (var i = 0; i <= _nx; i++)
                Face(i > 0 ? j * _nx + i - 1 : -1, i < _nx ? j * _nx + i : -1, _hu, _hv, _du, _dv);
        for (var i = 0; i < _nx; i++)
            for (var j = 0; j <= _nz; j++)
                Face(j > 0 ? (j - 1) * _nx + i : -1, j < _nz ? j * _nx + i : -1, _hv, _hu, _dv, _du);

        var k = dt / _dx;
        var n2 = Gravity * Roughness * Roughness;
        for (var c = 0; c < _h.Length; c++)
        {
            var h = MathF.Max(_h[c] + k * _dh[c], 0);
            _h[c] = h;
            if (_river != null) Settle(c, dt, k);
            if (h <= Dry)
            {
                (_hu[c], _hv[c]) = (0, 0);
                continue;
            }
            var hu = _hu[c] + k * _du[c];
            var hv = _hv[c] + k * _dv[c];
            // Friction, taken implicitly so that thin water cannot be thrown backwards by it.
            var slow = 1 + dt * n2 * MathF.Sqrt(hu * hu + hv * hv) / (h * MathF.Pow(h, 4f / 3));
            (_hu[c], _hv[c]) = (hu / slow, hv / slow);
        }
        if (_river != null)
        {
            BoundaryVolume += _waterRate * dt * _dx;
            SedimentIn += _inRate * dt * _dx;
            SedimentOut += _outRate * dt * _dx;
            for (int c = 0; c < _h.Length; c++) RelaxEdge(c, dt);
            Eddies(dt);
        }
    }

    // The flux through one face (HLL), with the bed's step taken out of both depths first (Audusse's reconstruction), so that still water over uneven ground stays still
    // and no cell gives more than it has. Normal and across are the momentum along and across the face's direction.
    void Face(int left, int right, float[] normal, float[] across, float[] intoNormal, float[] intoAcross)
    {
        var l = left >= 0 ? left : right;
        var r = right >= 0 ? right : left;
        float hl = _h[l], hr = _h[r];
        if (hl <= Dry && hr <= Dry && !((left < 0 || right < 0) && (_river != null || _bed[l] < _sea))) return;
        float ul = hl > Dry ? normal[l] / hl : 0, ur = hr > Dry ? normal[r] / hr : 0;
        float vl = hl > Dry ? across[l] / hl : 0, vr = hr > Dry ? across[r] / hr : 0;
        // Past an edge: the sea where the ground there is under it; otherwise a wall throws it back and an open edge is a drop onto nothing.
        var sea = (left < 0 || right < 0) && _bed[l] < _sea; // (never, when there is no sea: NaN compares false)
        if (_river != null && left < 0) Boundary(l, normal == _hu, true, ref hl, ref ul, ref vl);
        else if (_river != null && right < 0) Boundary(r, normal == _hu, false, ref hr, ref ur, ref vr);
        else if (sea)
        {
            if (left < 0) (hl, ul, vl) = (_sea - _bed[l], ur, vr);
            else (hr, ur, vr) = (_sea - _bed[r], ul, vl);
        }
        else if (left < 0) (hl, ul, vl) = OpenEdges ? (0, 0, vr) : (hl, -ur, vl);
        else if (right < 0) (hr, ur, vr) = OpenEdges ? (0, 0, vl) : (hr, -ul, vr);

        var step = MathF.Max(_bed[l], _bed[r]);
        var dl = MathF.Max(hl + _bed[l] - step, 0);
        var dr = MathF.Max(hr + _bed[r] - step, 0);
        float mass = 0, momentum = 0, carried = 0;
        if (dl > 0 || dr > 0)
        {
            float cl = MathF.Sqrt(Gravity * dl), cr = MathF.Sqrt(Gravity * dr);
            var slowest = dl > 0 ? MathF.Min(ul - cl, dr > 0 ? ur - cr : ul - cl) : ur - 2 * cr;
            var fastest = dr > 0 ? MathF.Max(ur + cr, dl > 0 ? ul + cl : ur + cr) : ul + 2 * cl;
            float fl = dl * ul, fr = dr * ur;
            float pl = fl * ul + 0.5f * Gravity * dl * dl, pr = fr * ur + 0.5f * Gravity * dr * dr;
            if (slowest >= 0) (mass, momentum) = (fl, pl);
            else if (fastest <= 0) (mass, momentum) = (fr, pr);
            else
            {
                var span = fastest - slowest;
                mass = (fastest * fl - slowest * fr + slowest * fastest * (dr - dl)) / span;
                momentum = (fastest * pl - slowest * pr + slowest * fastest * (fr - fl)) / span;
            }
            carried = mass * (mass > 0 ? vl : vr);
        }

        if (_river != null && mass != 0) Transport(left, right, mass);

        // Each side also feels the part of its own depth that the step held back.
        if (left >= 0)
        {
            _dh[left] -= mass;
            intoNormal[left] -= momentum + 0.5f * Gravity * (hl * hl - dl * dl);
            intoAcross[left] -= carried;
        }
        if (right >= 0)
        {
            _dh[right] += mass;
            intoNormal[right] += momentum + 0.5f * Gravity * (hr * hr - dr * dr);
            intoAcross[right] += carried;
        }
    }

    // ---------------------------------------------------------------- as a water surface

    /// <inheritdoc/>
    public bool Contains(Vector3 world) => (!JoinRiver || RiverConnected) && Cell(world, out var c) && _h[c] > 0.02f;

    /// <inheritdoc/>
    public float HeightAt(Vector3 world) => Cell(world, out var c) ? _corner.Y + _bed[c] + _h[c] : float.NegativeInfinity;

    /// <inheritdoc/>
    public Vector3 FlowAt(Vector3 world) => Cell(world, out var c) && _h[c] > 0.02f ? new Vector3(_hu[c], 0, _hv[c]) / _h[c] : Vector3.Zero;

    [JsonIgnore, Hide] public WaterLook Look => _river?.Look ?? WaterLook.From(ShallowColor, DeepColor, 2, 0.5f);

    // ---------------------------------------------------------------- drawing

    /// <inheritdoc/>
    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        Prepare();
        if (JoinRiver && _frames != null) Playback(0);
        if (JoinRiver && !RiverConnected) return [];
        if (_meshStale || _mesh is null) Remesh();
        if (_river != null)
            return [new InstanceLayer(new ShaderLayer { Shader = "River", Properties = _river.Material(true) }, false, true, _field, 0)];
        var p = new Dictionary<string, float[]>
        {
            ["ShallowColor"] = [ShallowColor.X, ShallowColor.Y, ShallowColor.Z, ShallowColor.W],
            ["DeepColor"] = [DeepColor.X, DeepColor.Y, DeepColor.Z, DeepColor.W],
        };
        return [new InstanceLayer(new ShaderLayer { Shader = "Flood", Properties = p }, false, true, _field, 0)];
    }

    // A vertex at each cell's middle. Its texture coordinate carries the depth and the foam.
    void Remesh()
    {
        _meshStale = false;
        if (_mesh is null)
        {
            var indices = new uint[(_nx - 1) * (_nz - 1) * 6];
            var at = 0;
            for (var j = 0; j < _nz - 1; j++)
                for (var i = 0; i < _nx - 1; i++)
                {
                    var a = (uint)(j * _nx + i);
                    uint b = a + 1, c = a + (uint)_nx, d = c + 1;
                    (indices[at], indices[at + 1], indices[at + 2], indices[at + 3], indices[at + 4], indices[at + 5]) = (a, c, b, b, c, d);
                    at += 6;
                }
            _uvs = new Vector2[_nx * _nz];
            _mesh = new Mesh("Shallow water", new Vector3[_nx * _nz], new Vector3[_nx * _nz], indices, _uvs, dynamics: _river == null ? null : _localData);
        }
        var (positions, normals) = _mesh.Buffers;
        for (var j = 0; j < _nz; j++)
            for (var i = 0; i < _nx; i++)
            {
                var c = j * _nx + i;
                var wet = _h[c] > Dry;
                // Where it lies level with the sea it joins, the sea itself is what is seen.
                var hidden = _bed[c] < _sea && MathF.Abs(_bed[c] + _h[c] - _sea) < 0.08f;
                var y = _bed[c] + _h[c];
                if (!wet)
                {
                    // A dry corner of a wet triangle carries the water's level on into the bank, which hides it; otherwise it lies just under the ground.
                    float sum = 0;
                    var n = 0;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int x = i + dx, z = j + dz;
                            if (x < 0 || z < 0 || x >= _nx || z >= _nz || _h[z * _nx + x] <= Dry) continue;
                            sum += _bed[z * _nx + x] + _h[z * _nx + x];
                            n++;
                        }
                    y = n > 0 ? MathF.Min(sum / n, _bed[c]) : _river != null && _channel[c].Solid ? 0 : _bed[c] - 0.1f;
                }
                positions[c] = new Vector3((i + 0.5f - _nx / 2f) * _dx, y, (j + 0.5f - _nz / 2f) * _dx);
                if (_river == null) _uvs[c] = new Vector2(hidden ? 0 : _h[c], _foam[c]);
                else
                {
                    var sample = _channel[c];
                    float edge = Math.Min(Math.Min(i, _nx-1-i), Math.Min(j, _nz-1-j)) * _dx;
                    float blend = Maths.SmoothStep(.5f, 4, edge);
                    if (sample.Depth > 0 && wet)
                        positions[c].Y = float.Lerp(sample.Level - _corner.Y, y, blend);
                    _uvs[c] = new(.5f, sample.Distance);
                    float depth = sample.Depth > 0 ? float.Lerp(sample.Depth, _h[c], blend) : _h[c];
                    _localData[c] = new(sample.Side, _foam[c]*blend, depth, Math.Min(1, _deposit[c]*50));
                }
            }
        for (var j = 0; j < _nz; j++)
            for (var i = 0; i < _nx; i++)
            {
                var slopeX = positions[j * _nx + Math.Min(i + 1, _nx - 1)].Y - positions[j * _nx + Math.Max(i - 1, 0)].Y;
                var slopeZ = positions[Math.Min(j + 1, _nz - 1) * _nx + i].Y - positions[Math.Max(j - 1, 0) * _nx + i].Y;
                if (_river != null)
                {
                    float edge = Math.Min(Math.Min(i, _nx-1-i), Math.Min(j, _nz-1-j)) * _dx;
                    float fade = Maths.SmoothStep(1, 4, edge);
                    slopeX *= fade;
                    slopeZ *= fade;
                }
                normals[j * _nx + i] = _h[j * _nx + i] > Dry ? Vector3.Normalize(new Vector3(-slopeX, 2 * _dx, -slopeZ)) : Vector3.UnitY;
            }
        _mesh.VerticesChanged();
        _field.SetMeshes([(_mesh, 0)]);
        _field.Build([Matrix4x4.CreateTranslation(Entity?.Transform.WorldPosition() ?? Vector3.Zero)], _mesh);
    }
}
