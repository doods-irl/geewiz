using System.Numerics;

namespace Geewiz;

/// <summary>Authoring coordinates in metres. The window can move without reseeding the mountain belts.</summary>
public sealed record TerrainProvince
{
    public int ScatterSeed { get; init; } = 77;
    public int Seed { get; init; } = 314;
    public float East { get; init; }
    public float North { get; init; }
    public float Span { get; init; } = 32000;
    public float Relief { get; init; } = 1750;
    /// <summary>Strength of tributary valleys incised in the continental ranges. Zero preserves existing height fields.</summary>
    public float RidgeIncision { get; init; }
    public float Strike { get; init; } = 22;
    public float Dip { get; init; } = 12;
    public float BedThickness { get; init; } = 28;
    public float FaultThrow { get; init; } = 42;
    public bool SolidOutcrops { get; init; } = true;
    public float LedgeScale { get; init; } = 1;
    public float BlockDensity { get; init; } = .55f;
    public float Treeline { get; init; } = 2150;
    public float Vegetation { get; init; } = 1;
    public float IslandRadius { get; init; } = 1050;
    public bool Island { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public Vector4 Bedding
    {
        get
        {
            var (sin,cos) = MathF.SinCos(float.DegreesToRadians(Strike));
            var gradient = MathF.Tan(float.DegreesToRadians(Dip));
            return new(-sin*gradient,cos*gradient,BedThickness,FaultThrow);
        }
    }

    internal float IslandExtent => 2.5f * IslandRadius;

    internal TerrainProvince Checked() => this with
    {
        Span = Math.Clamp(Span, 12000, 80000), Relief = Math.Clamp(Relief, 100, 5000),
        BedThickness = Math.Clamp(BedThickness, 2, 300), Dip = Math.Clamp(Dip, -70, 70),
        IslandRadius = Math.Clamp(IslandRadius, 60, 6000), BlockDensity = Math.Clamp(BlockDensity, 0, 1),
        RidgeIncision = Math.Clamp(RidgeIncision,0,1),
        LedgeScale = Math.Clamp(LedgeScale,.5f,2),
        Vegetation = Math.Clamp(Vegetation, 0, 2)
    };
}

/// <summary>Immutable sampler shared by the authoring job, horizon rings and terrain shadows.</summary>
public sealed class TerrainGeology
{
    readonly NoiseSource _noise;
    readonly TerrainProvince _p;
    readonly Vector2 _dip;
    readonly float _gradient;
    public TerrainGeology(TerrainProvince settings)
    {
        _p = settings.Checked();
        _noise = new NoiseSource(_p.Seed);
        var (s, c) = MathF.SinCos(float.DegreesToRadians(_p.Strike));
        _dip = new(-s, c);
        _gradient = MathF.Tan(float.DegreesToRadians(_p.Dip));
    }

    public float Offset(float x, float z) => (x * _dip.X + z * _dip.Y) * _gradient
        + _p.FaultThrow * (Maths.SmoothStep(-38, 38, x + z * .24f - 580) - .5f);

    public float Phase(float x, float y, float z)
    {
        var phase = (y + Offset(x,z)) / _p.BedThickness;
        return phase - MathF.Floor(phase);
    }

    // Region coordinates, independent of the playable rectangle and its local noise seed.
    public float Height(float x, float z)
    {
        float F(float scale, int channel) => _noise.Fbm(x / scale, z / scale, channel, 4);
        if (_p.Island && (Math.Abs(x)>_p.IslandExtent || Math.Abs(z)>_p.IslandExtent)) return 0;
        float fine = F(510, 5), broad = F(2300, 1);
        if (_p.Island)
        {
            float r = _p.IslandRadius;
            float Lobe(float dx, float dz) => new Vector2(x / r - dx, z / r - dz).Length();
            // A drowned saddle joins two headlands. Cut a bay on the lee side and leave offshore stacks.
            var distance = MathF.Min(Lobe(-.28f,.16f), Lobe(.33f,-.17f) * 1.23f);
            distance = MathF.Max(distance, 1.27f - Lobe(-.24f,-.84f)*1.13f);
            distance = MathF.Min(distance, .36f + MathF.Min(Lobe(-.85f,-.57f)*3.3f,Lobe(1.05f,.26f)*4.6f));
            float spurs = 1 - Math.Abs(F(290,11));
            distance += .16f * F(175,15);
            var land = 1 - Maths.SmoothStep(.06f, 1.05f, distance + fine * .32f);
            return MathF.Max(0, land * _p.Relief * (.53f + .44f * broad + .32f * fine + .49f * spurs) - OffsetFault(x,z) * land);
        }
        // A tilted basin draining south. A pair of broken ranges rises beyond the valley shoulders.
        float centre = 310 * MathF.Sin(z * .00094f + _p.Seed % 17) + broad * 400;
        float side = MathF.Abs(x - centre);
        float shelf = Maths.SmoothStep(240, 1550, side + fine * 260);
        float tilt = Math.Clamp(.5f + z / _p.Span, 0, 1);
        float belt = MathF.Abs(z - 6400 + x * .28f + broad * 2600);
        float flank = MathF.Abs(x + 4900 + z * .32f + broad * 1750);
        float range = MathF.Max(1 - Maths.SmoothStep(0, 3400, belt), .72f * (1 - Maths.SmoothStep(0, 2500, flank)));
        float ridge = 1 - MathF.Abs(F(1250, 7));
        float floor = 18 + tilt * 140 + MathF.Min(side, 430) * .095f;
        float shoulder = shelf * (245 + 245 * broad + 156 * fine + 80 * ridge);
        float cut=0;
        if (_p.RidgeIncision>0 && shelf+range>0)
        {
            // Drain toward the basin. Fingers run across the shoulders and down the
            // range front, bending around spurs. World coordinates survive window moves.
            float Channels(float along,float down)
            {
                along+=fine*165;
                float channel=Math.Abs(_noise.Fbm(along/305,down/990,23,3));
                float spur=Math.Abs(_noise.Fbm((along+down*.28f)/148,down/480,24,2));
                return .72f*(1-Maths.SmoothStep(.01f,.4f,channel))
                    +.28f*(1-Maths.SmoothStep(.02f,.31f,spur));
            }
            // Blend depths rather than axes so coordinates cannot fold at a divide.
            float valley=shelf>0 ? 65*shelf*Channels(z,x) : 0;
            float mountains=range>0 ? range*Math.Min(208,_p.Relief*.16f)*Channels(x+.28f*z,z) : 0;
            cut=_p.RidgeIncision*(valley+mountains);
        }
        return MathF.Max(0, floor + shoulder + range * _p.Relief * MathF.Max(.12f, .22f + .55f * ridge + .44f * broad + .25f * fine)
            - shelf * OffsetFault(x,z) - cut);
    }

    float OffsetFault(float x, float z) => _p.FaultThrow * (Maths.SmoothStep(-38,38,x + z * .24f - 580) - .5f);
}

/// <summary>External area in square metres, stored separately from the normalised flow display.</summary>
public sealed class TerrainBoundary(int n)
{
    public bool[] Outlet { get; } = new bool[n*n];
    public float[] InletArea { get; } = new float[n*n];
    internal void Feed(float[] weights, Vector3 size, float rain)
    {
        float factor = rain * (n-1) * (n-1) / MathF.Max(1, size.X * size.Z);
        for (int i = 0; i < weights.Length; ++i) weights[i] += InletArea[i] * factor;
    }
}

public static partial class TerrainSimulator
{
    // Route a coarse region first. Cut the graph at the footprint so runoff generated inside
    // cannot be counted a second time when an external reach crosses back into the window.
    static TerrainBoundary Catchment(TerrainProvince p, TerrainGeology geology, Vector3 size, int n, float sea, CancellationToken cancel)
    {
        const int m = 257;
        var result = new TerrainBoundary(n);
        float step = p.Span / (m - 1);
        var h = new float[m*m];
        var inside = new bool[h.Length];
        var area = new float[h.Length];
        Vector2 Local(int i) => new((i % m - m/2) * step - p.East, (i / m - m/2) * step - p.North);
        for (int i = 0; i < h.Length; ++i)
        {
            if (i % m == 0) cancel.ThrowIfCancellationRequested();
            var q = Local(i);
            h[i] = geology.Height(q.X + p.East, q.Y + p.North);
            inside[i] = MathF.Abs(q.X) <= size.X/2 && MathF.Abs(q.Y) <= size.Z/2;
            if (!inside[i] && h[i] > sea) area[i] = step * step;
        }
        int Crossing(int inner, int outer)
        {
            var a = Local(inner);
            var d = Local(outer) - a;
            float t = 1;
            if (d.X != 0) t = Math.Min(t, (MathF.CopySign(size.X/2,d.X) - a.X) / d.X);
            if (d.Y != 0) t = Math.Min(t, (MathF.CopySign(size.Z/2,d.Y) - a.Y) / d.Y);
            var q = a + d * t;
            int Cell(float v, float width) => Math.Clamp((int)MathF.Round((v / width + .5f) * (n-1)),0,n-1);
            return Cell(q.X,size.X) + n * Cell(q.Y,size.Z);
        }
        var receiver = new int[h.Length];
        var order = new int[h.Length];
        Route(h,m,receiver,order,new float[h.Length]);
        for (int k = order.Length-1; k >= 0; --k)
        {
            int i = order[k], j = receiver[i];
            if (j < 0 || h[i] <= sea) continue;
            if (inside[i] && !inside[j]) result.Outlet[Crossing(i,j)] = true;
            else if (!inside[i] && inside[j]) result.InletArea[Crossing(j,i)] += area[i];
            else if (!inside[i]) area[j] += area[i];
        }
        return result;
    }
}
