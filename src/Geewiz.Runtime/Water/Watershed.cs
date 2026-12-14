using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Fixed-rate runoff, soil storage and sediment transport on the Terrain on this entity.
/// Volumes are cubic metres, discharge is cubic metres per simulated second.</summary>
public sealed class Watershed : Component
{
    public bool UseWeather { get; set; } = true;
    public float RainMmPerHour { get; set; } = 60;
    public float TimeScale { get; set; } = 60;
    public float SoilCapacityMm { get; set; } = 25;
    public float InfiltrationMmPerHour { get; set; } = 12;
    public float DrainageHours { get; set; } = 6;
    public float Erodibility { get; set; } = 1;
    public float MaxBedChange { get; set; } = 0.25f;
    public float BakeSeconds { get; set; } = 16;
    public bool UpdateTerrain { get; set; }

    [JsonIgnore, Hide] public double RainVolume { get; private set; }
    [JsonIgnore, Hide] public double OutletVolume { get; private set; }
    [JsonIgnore, Hide] public double SoilVolume { get; private set; }
    [JsonIgnore, Hide] public double SurfaceVolume { get; private set; }
    [JsonIgnore, Hide] public double Eroded { get; private set; }
    [JsonIgnore, Hide] public double Deposited { get; private set; }
    [JsonIgnore, Hide] public double Suspended { get; private set; }
    [JsonIgnore, Hide] public double Exported { get; private set; }
    [JsonIgnore, Hide] public double OutletFlow { get; private set; }
    [JsonIgnore, Hide] public Texture? Map { get; private set; }
    [JsonIgnore, Hide] public int ConnectedRivers { get; private set; }

    const float Tick = 0.25f;
    // Size a catchment once. Moving the camera must never move water between cells.
    [JsonIgnore, Hide] public int Resolution => _grid?.N ?? 0;
    public float TargetCellSize { get; set; } = 16;
    float[] _spill = [];
    int[] _target = [];
    int _nextRow;
    float _cellSize;
    int _sweeps, _swapAfter;
    Task<Hydrology>? _reroute;
    bool _changed;
    float _pending, _sinceBed;
    Terrain? _land;
    Hydrology? _grid;
    float? _sea;
    int _version;
    Vector3 _size;
    double[] _surface = [], _soil = [], _load = [], _bed = [], _waterIn = [], _siltIn = [], _area = [];
    float[] _slope = [], _flow = [], _concentration = [];
    int[] _applied = [];
    Vector2[] _worldXZ = [];
    readonly Dictionary<River, (int Signature, int Index)> _gauges = new();
    readonly List<River> _stale = new();

    byte[]? _runoffMap;
    [Hide, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? BakedRunoff
    {
        get => _runoffMap;
        set
        {
            _runoffMap = value;
            int n = (int)Math.Sqrt((value?.Length ?? 0) / 4);
            Map = n > 0 && value!.Length == n*n*4 ? new Texture("Baked runoff", n, n, value.ToArray()) : null;
        }
    }

    /// <summary>Offline only. Advance a separate scene during authoring.</summary>
    public void Advance(float seconds)
    {
        if (!Enabled || !float.IsFinite(TimeScale) || !float.IsFinite(seconds) || seconds <= 0 || TimeScale <= 0 ||
            Entity?.Get<Terrain>() is not { Enabled: true } land || Entity.Scene is not { } scene) return;
        _pending += seconds;
        if (_pending + 1e-6f < Tick) return;
        var sea = scene.Active<Water>().FirstOrDefault(w => w.Enabled && w.Infinite)?.Level;
        if (_grid == null || _cellSize != TargetCellSize || _land != land || _version != land.HeightVersion || _size != land.Size ||
            _sea != sea || _grid.World != Entity.Transform.WorldMatrix())
            Initialise(land, sea);
        var weather = UseWeather ? Weather.Of(scene) : null;
        var storms = UseWeather ? scene.Environment.Storms : null;
        float rain = UseWeather ? weather?.Now.Rain ?? 0 : 1;
        while (_pending + 1e-6f >= Tick)
        {
            _pending = Math.Max(0, _pending - Tick);
            // Swap after one simulated game second regardless of frame rate.
            // An offline fast-forward waits here if it overtakes the worker.
            if (_reroute != null && --_swapAfter == 0)
            {
                var ready = _reroute.GetAwaiter().GetResult();
                _reroute = null;
                ready.RefreshSpill(_spill);
                SetDrainage(ready);
            }
            Route(_grid!, Tick * Math.Clamp(TimeScale, 0, 240), storms, rain);
            _sinceBed += Tick;
            if (UpdateTerrain && _sinceBed >= 2)
            {
                _sinceBed = 0;
                ApplyBed(land, _grid!);
            }
        }
        Publish(scene, _grid!);
    }

    internal void FinishBake()
    {
        if (_grid == null || _land == null || !UpdateTerrain) return;
        // Finish a partial strip sweep, then capture the final displacement
        // across the entire height field before tracing the output channels.
        while (_nextRow != 0) ApplyBed(_land, _grid);
        do ApplyBed(_land, _grid); while (_nextRow != 0);
        _reroute = null;
        SetDrainage(new Hydrology(_land, _sea, _grid.N, _spill));
        Publish(Entity!.Scene!, _grid);
    }

    void Initialise(Terrain land, float? sea)
    {
        _land = land;
        _size = land.Size;
        _sea = sea;
        _version = land.HeightVersion;
        _sinceBed = 0;
        RainVolume = OutletVolume = SoilVolume = SurfaceVolume = Eroded = Deposited = Suspended = Exported = OutletFlow = 0;
        _cellSize = TargetCellSize;
        int side = 65;
        float extent = Math.Max(_size.X, _size.Z);
        if (extent > 64 * Math.Max(1, TargetCellSize)) side = 129;
        side = Math.Min(land.Resolution, side);
        _spill = new float[side * side];
        _target = new int[side * side];
        _nextRow = _sweeps = 0;
        _reroute = null;
        _changed = false;
        var grid = new Hydrology(land, sea, side, _spill);
        int n = grid.N, count = n * n;
        _surface = new double[count]; _soil = new double[count]; _load = new double[count];
        _waterIn = new double[count]; _siltIn = new double[count]; _bed = new double[count];
        _area = new double[count]; _flow = new float[count]; _concentration = new float[count];
        _applied = new int[count]; _slope = new float[count]; _worldXZ = new Vector2[count];
        if (Map?.Width != n) Map = new Texture("Runoff and sediment", n, n, new byte[count * 4]);
        double area = grid.CellArea * Vector3.Cross(Vector3.TransformNormal(Vector3.UnitX, grid.World),
            Vector3.TransformNormal(Vector3.UnitZ, grid.World)).Length();
        for (int i = 0; i < count; i++)
        {
            Vector2 p = grid.At(i);
            var world = Vector3.Transform(new Vector3(p.X, grid.Ground[i], p.Y), grid.World);
            _worldXZ[i] = new(world.X, world.Z);
            // Boundary control volumes cover half a cell on each exposed side.
            _area[i] = Math.Max(1e-9, area * (i % n == 0 || i % n == n - 1 ? 0.5 : 1)
                * (i < n || i >= count - n ? 0.5 : 1));
        }
        SetDrainage(grid);
    }

    void SetDrainage(Hydrology grid)
    {
        _grid = grid;
        _gauges.Clear();
        RefreshSlopes(grid);
    }

    void RefreshSlopes(Hydrology grid)
    {
        for (int i = 0; i < grid.Receiver.Length; ++i)
        {
            int to = grid.Receiver[i];
            _slope[i] = to < 0 ? 0 : Math.Clamp((_spill[i] - _spill[to]) /
                Math.Max(0.001f, Vector2.Distance(_worldXZ[i], _worldXZ[to])), 0, 1);
        }
    }

    void Route(Hydrology grid, double dt, StormField? storms, float uniformRain)
    {
        // Each transfer is credited next tick. A parcel cannot cross the whole map in one frame.
        double rainDepth = Math.Clamp(RainMmPerHour, 0, 1000) * dt / 3600000;
        double infiltration = Math.Max(0, InfiltrationMmPerHour) * dt / 3600000;
        double capacity = Math.Max(0, SoilCapacityMm) * 0.001;
        double drain = 1 - Math.Exp(-dt / (3600 * Math.Max(0.01f, DrainageHours)));
        double outlet = 0;
        for (int i = 0; i < _surface.Length; ++i)
        {
            double area = _area[i];
            double rain = grid.Ground[i] <= grid.SeaLocal ? 0 :
                rainDepth * area * Math.Clamp(storms?.Sample(_worldXZ[i]).Rain ?? uniformRain, 0, 1);
            RainVolume += rain;
            double water = _surface[i] + rain;
            double soak = Math.Min(water, Math.Min(infiltration * area, Math.Max(0, capacity * area - _soil[i])));
            double seep = _soil[i] * drain;
            _soil[i] += soak - seep;
            water += seep - soak;

            int to = grid.Receiver[i];
            double retained = Math.Max(0, _spill[i] - grid.Ground[i]) * area;
            double mobile = Math.Max(0, water - retained);
            double speed = Math.Clamp(12 * Math.Pow(mobile / area, 0.45) * Math.Sqrt(_slope[i]), 0.025, 5);
            double fraction = to < 0 ? 1 : 1 - Math.Exp(-speed * dt / Math.Max(0.001, Vector2.Distance(_worldXZ[i], _worldXZ[to])));
            double sent = mobile * fraction;
            _flow[i] = (float)(sent / dt);

            // Transport capacity is a volume fraction. Pick up material on steep,
            // energetic slopes and settle the excess as the current slows.
            double load = _load[i];
            if (to >= 0)
            {
                double target = mobile * Math.Min(0.035, speed * _slope[i] * 0.08);
                double limit = Math.Max(0, MaxBedChange);
                double baseHeight = grid.Ground[i] - _applied[i] * (_size.Y / 65535.0);
                if (load < target)
                {
                    double available = Math.Max(0, Math.Min(limit, baseHeight) + _bed[i]) * area;
                    double pickup = Math.Min(available, (target - load) * (1 - Math.Exp(-Math.Max(0, Erodibility) * dt / 80)));
                    load += pickup;
                    _bed[i] -= pickup / area;
                    Eroded += pickup;
                }
                else
                {
                    double room = Math.Max(0, Math.Min(limit, _size.Y - baseHeight) - _bed[i]) * area;
                    double settled = Math.Min(room, (load - target) * (1 - Math.Exp(-dt / 30)));
                    load -= settled;
                    _bed[i] += settled / area;
                    Deposited += settled;
                }
            }
            double carried = water > 0 ? load * (sent / water) : 0;
            _concentration[i] = water > 0 ? (float)(load / water) : 0;
            _surface[i] = water - sent;
            _load[i] = load - carried;
            if (to < 0) { outlet += sent; Exported += carried; }
            else { _waterIn[to] += sent; _siltIn[to] += carried; }
        }

        SoilVolume = SurfaceVolume = Suspended = 0;
        for (int i = 0; i < _surface.Length; i++)
        {
            _surface[i] += _waterIn[i];
            _load[i] += _siltIn[i];
            _waterIn[i] = _siltIn[i] = 0;
            SoilVolume += _soil[i];
            SurfaceVolume += _surface[i];
            Suspended += _load[i];
        }
        OutletVolume += outlet;
        OutletFlow = outlet / dt;
    }

    void Publish(Scene scene, Hydrology grid)
    {
        var pixels = Map!.Pixels;
        for (int i = 0; i < _surface.Length; i++)
        {
            pixels[i * 4] = (byte)(255 * Math.Clamp(_surface[i] / _area[i] * 120 + _flow[i] * 0.3, 0, 1));
            pixels[i * 4 + 1] = (byte)(255 * Math.Clamp(_bed[i] * 12, 0, 1));
            pixels[i * 4 + 2] = (byte)(255 * Math.Clamp(-_bed[i] * 12, 0, 1));
            pixels[i * 4 + 3] = 255;
        }
        Map.Touch();
        foreach (var river in _gauges.Keys)
            if (river.Entity?.Scene != scene || river.Entity.Get<River>() != river)
                _stale.Add(river);
        foreach (var river in _stale)
        {
            river.ClearRunoff(this);
            _gauges.Remove(river);
        }
        _stale.Clear();
        ConnectedRivers = 0;
        foreach (var river in scene.Active<River>())
        {
            if (!river.Enabled || river.Entity == null) continue;
            var path = river.Entity.Get<Spline>();
            if (!river.TraceFromSpring && path is not { Enabled: true, Points.Count: >= 2 })
            {
                river.ClearRunoff(this);
                _gauges.Remove(river);
                continue;
            }
            int signature = HashCode.Combine(river.TraceFromSpring, river.TraceFromSpring ? river.Depth.GetHashCode() : path!.Signature(),
                river.Entity.Transform.WorldMatrix());
            if (!_gauges.TryGetValue(river, out var gauge) || gauge.Signature != signature)
            {
                int index = river.TraceFromSpring ? river.TraceOutlet(grid, _spill, _land!) : FindGauge(grid, path!);
                _gauges[river] = gauge = (signature, index);
            }
            // A river reads its spring outlet or the largest catchment along its guide. This is a
            // gauge of existing discharge, never a second withdrawal from the grid.
            if (gauge.Index < 0) { river.ClearRunoff(this); continue; }
            ConnectedRivers++;
            river.SetRunoff(this, _flow[gauge.Index], _concentration[gauge.Index]);
        }
    }

    int FindGauge(Hydrology grid, Spline path)
    {
        int best = -1;
        int count = Math.Clamp((int)(path.Length() / Math.Max(0.1f, grid.Cell.Length()) * 3), 8, 1024);
        for (int i = 0; i <= count; ++i)
        {
            var local = Vector3.Transform(path.Evaluate((float)i / count), grid.Inverse);
            if (Math.Abs(local.X) > grid.Half.X || Math.Abs(local.Z) > grid.Half.Y) continue;
            int at = grid.Nearest(local.X, local.Z);
            for (int z = Math.Max(0, at / grid.N - 1); z <= Math.Min(grid.N - 1, at / grid.N + 1); z++)
            for (int x = Math.Max(0, at % grid.N - 1); x <= Math.Min(grid.N - 1, at % grid.N + 1); x++)
            {
                int c = z * grid.N + x;
                if (best < 0 || grid.Gathered[c] > grid.Gathered[best]) best = c;
            }
        }
        return best;
    }

    void ApplyBed(Terrain land, Hydrology grid)
    {
        int n = grid.N, last = land.Resolution - 1;
        var data = land.Data;
        int Start(int k) => (k * last + n - 2) / (n - 1);
        float scale = (n - 1f) / last;
        float units = 65535 / Math.Max(0.001f, land.Size.Y);
        int x0 = land.Resolution, z0 = x0, x1 = -1, z1 = -1;
        // Interpolate cumulative displacements, then subtract the last applied
        // surface. Small loads survive quantisation and existing fine detail stays.
        // Freeze the target for a sweep. Rain and erosion keep accumulating
        // independently, so neighbouring strips always agree at their seam.
        if (_nextRow == 0)
            for (int i = 0; i < _bed.Length; i++) _target[i] = (int)Math.Round(_bed[i] * units);
        int rows = Math.Max(1, 49152 / land.Resolution * (n - 1) / last);
        int end = Math.Min(n - 1, _nextRow + rows);
        for (int j = _nextRow; j < end; j++)
        for (int i = 0; i < n - 1; i++)
        {
            int a = j * n + i;
            int Delta(int k) => _target[k] - _applied[k];
            int d00 = Delta(a), d10 = Delta(a + 1), d01 = Delta(a + n), d11 = Delta(a + n + 1);
            if ((d00 | d10 | d01 | d11) == 0) continue;
            int xEnd = i == n - 2 ? last + 1 : Start(i + 1);
            int zEnd = j == n - 2 ? last + 1 : Start(j + 1);
            int h00 = _applied[a], h10 = _applied[a+1], h01 = _applied[a+n], h11 = _applied[a+n+1];
            for (int z = Start(j); z < zEnd; z++)
            {
                float v = z * scale - j;
                float left = float.Lerp(h00, h01, v), right = float.Lerp(h10, h11, v);
                float nextLeft = float.Lerp(h00 + d00, h01 + d01, v), nextRight = float.Lerp(h10 + d10, h11 + d11, v);
                for (int x = Start(i); x < xEnd; x++)
                {
                    float u = x * scale - i;
                    int change = (int)MathF.Round(float.Lerp(nextLeft, nextRight, u)) - (int)MathF.Round(float.Lerp(left, right, u));
                    if (change == 0) continue;
                    int old = data.GetHeight(x, z);
                    int value = Math.Clamp(old + change, 0, ushort.MaxValue);
                    if (value == old) continue;
                    data.SetHeight(x, z, (ushort)value);
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                    z0 = Math.Min(z0, z); z1 = Math.Max(z1, z);
                }
            }
        }
        if (x1 >= 0)
        {
            land.RegionEdited(x0, z0, x1, z1);
            _version = land.HeightVersion;
            _changed = true;
        }
        _nextRow = end == n - 1 ? 0 : end;
        if (_nextRow != 0 || !_changed) return;
        _changed = false;
        // The routing graph sees a coherent surface, never a half-written strip.
        // Re-flood periodically or after a significant shift in the bed.
        float peak = 0;
        for (int k = 0; k < _bed.Length; k++)
        {
            float delta = (_target[k] - _applied[k]) / units;
            peak = Math.Max(peak, Math.Abs(delta));
            grid.Ground[k] += delta;
        }
        (_target, _applied) = (_applied, _target);
        grid.RefreshSpill(_spill);
        RefreshSlopes(grid);
        if (++_sweeps >= 8 || peak >= 0.05f)
        {
            _sweeps = 0;
            _reroute = grid.RebuildAsync(_sea);
            _swapAfter = 4;
        }
    }
}
