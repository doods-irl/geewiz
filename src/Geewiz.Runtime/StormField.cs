using System.Numerics;

namespace Geewiz;

/// <summary>What the sky holds over one point: how much of it is cloud, how tall that cloud has grown (0 flat, 1 a thunderhead) and how hard it rains.</summary>
public readonly record struct LocalSky(float Cover, float Tower, float Rain);

/// <summary>
/// Weather that happens somewhere: storm cells that are born, grow tall, rain and die away as the wind carries them, over a square of sky that repeats. The clouds, their
/// shadows and the rain are all read from here, so a dark tower on the horizon is the same thing as the rain that arrives a few minutes later. The same seed and the same
/// steps give the same weather.
/// </summary>
public sealed class StormField
{
    /// <summary>The side of the square of sky that repeats, in metres, and the points a side of its picture.</summary>
    public const float Tile = 16000;
    public const int Size = 128;
    const int Most = 32;

    sealed class Cell
    {
        public Vector2 At;
        public float Radius, Age, Life, Strength, Lump;

        /// <summary>Grows for the first 30% of its life, holds, and fades over the last 35%.</summary>
        public float Grown => Maths.SmoothStep(0, 0.3f, Age / Life) * (1 - Maths.SmoothStep(0.65f, 1, Age / Life));
    }

    readonly List<Cell> _cells = [];
    readonly Random _random;
    readonly float[] _pixels = new float[Size * Size * 4];
    float _background = 0.15f, _sinceBirth, _sinceDrawn;
    bool _dirty = true;
    bool _started;

    public StormField(int seed) => _random = new Random(seed);

    /// <summary>The picture the shaders read: red cover, green tower, blue rain, alpha accumulated ground wetness.</summary>
    public Texture Texture => _texture ??= Texture.OfFloats("storm map", Size, Size, _pixels);
    Texture? _texture;

    /// <summary>The cloud between the cells, 0 to 1, when something knows it better than the climate's cover does.</summary>
    public float? Overcast { get; set; }

    /// <summary>Rain falling everywhere, cells or no cells (an observed drizzle), 0 to 1.</summary>
    public float SteadyRain { get; set; }

    public float WettingRate { get; set; } = 0.1f;
    public float DryingRate { get; set; } = 0.01f;
    public float InitialWetness { get; set; }
    public bool HasWetGround { get; private set; }
    bool _groundStarted;
    public int SkyVersion { get; private set; }
    int _skySignature;

    /// <summary>How many cells are alive.</summary>
    public int Cells => _cells.Count;

    float Range(float a, float b) => a + (b - a) * (float)_random.NextDouble();

    /// <summary>Starts a cell at a place (world x, z): a strength of 1 is a thunderhead, under about a half it never rains. <paramref name="age"/> is how far through its life it already is, 0 to 1.</summary>
    public void Add(Vector2 at, float radius, float strength, float life, float age = 0)
    {
        if (_cells.Count >= Most) _cells.RemoveAt(0);
        _cells.Add(new Cell { At = Wrap(at), Radius = MathF.Max(radius, 100), Strength = Math.Clamp(strength, 0, 1), Life = MathF.Max(life, 1), Age = Math.Clamp(age, 0, 1) * MathF.Max(life, 1), Lump = Range(0, 100) });
        _dirty = true;
    }

    /// <summary>
    /// Moves time on. The <paramref name="climate"/> says what the air is like: its cloud cover how many cells there are, its rain how violent they may grow. <paramref name="wind"/>
    /// (metres a second) carries them; <paramref name="pace"/> hurries their lives along without hurrying the wind.
    /// </summary>
    public void Step(float dt, in WeatherState climate, Vector2 wind, float pace = 1)
    {
        var humidity = Math.Clamp(climate.CloudCover, 0, 1);
        var unstable = Math.Clamp(MathF.Max(climate.Rain, humidity * 0.25f), 0, 1);
        var wanted = (int)MathF.Round(humidity * humidity * 22);
        _background = Overcast ?? humidity * 0.6f;

        if (!_started)
        {
            _started = true;
            while (_cells.Count < wanted) Birth(unstable, Range(0, 0.9f));
        }

        var lived = dt * MathF.Max(pace, 0);
        for (var i = _cells.Count - 1; i >= 0; i--)
        {
            var cell = _cells[i];
            cell.Age += lived;
            cell.At = Wrap(cell.At + wind * dt);
            if (cell.Age >= cell.Life) _cells.RemoveAt(i);
        }

        // New ones one at a time, so they don't all grow and die together.
        _sinceBirth += lived;
        if (_cells.Count < wanted && _sinceBirth > 600f / MathF.Max(wanted, 1)) { Birth(unstable, 0); _sinceBirth = 0; }

        _sinceDrawn += Math.Max(dt, 0);
        if (_dirty || _sinceDrawn >= 0.2f) Draw();
    }

    void Birth(float unstable, float age)
    {
        var strength = Range(0.2f, 0.4f + 0.6f * unstable);
        Add(new Vector2(Range(0, Tile), Range(0, Tile)), Range(500, 900) + 1300 * strength, strength, Range(600, 1200), age);
    }

    static Vector2 Wrap(Vector2 at) => new(at.X - MathF.Floor(at.X / Tile) * Tile, at.Y - MathF.Floor(at.Y / Tile) * Tile);

    static float Near(float d) => d - MathF.Round(d / Tile) * Tile;

    /// <summary>The sky over a point of the world (x, z).</summary>
    public LocalSky Sample(Vector2 at)
    {
        float cover = _background, tower = 0, rain = SteadyRain;
        foreach (var cell in _cells) Mix(cell, Near(at.X - cell.At.X), Near(at.Y - cell.At.Y), ref cover, ref tower, ref rain);
        return new LocalSky(cover, tower, rain);
    }

    void Mix(Cell cell, float x, float z, ref float cover, ref float tower, ref float rain)
    {
        var reach = cell.Radius * 1.5f;
        if (MathF.Abs(x) > reach || MathF.Abs(z) > reach) return;
        // Ragged, not round: the outline is pushed in and out by noise that travels with the cell.
        var d = MathF.Sqrt(x * x + z * z) / cell.Radius + 0.45f * Noise.Perlin(x / cell.Radius * 2.2f + cell.Lump, z / cell.Radius * 2.2f, cell.Lump);
        if (d >= 1.15f) return;
        var body = 1 - Maths.SmoothStep(0.25f, 1.15f, d);
        var grown = cell.Grown;
        cover = MathF.Max(cover, _background + (0.78f - _background) * body * MathF.Min(grown * 1.5f, 1));
        tower = MathF.Max(tower, body * grown * cell.Strength);
        var heavy = Math.Clamp((cell.Strength * grown - 0.4f) * 2.2f, 0, 1);
        rain = MathF.Max(rain, heavy * (1 - Maths.SmoothStep(0.2f, 0.85f, d)));
    }

    void Draw()
    {
        // Ground-only changes must not discard the renderer's converged sky.
        var signature = new HashCode();
        signature.Add(_background);
        signature.Add(SteadyRain);
        foreach (var c in _cells)
        {
            signature.Add(c.At);
            signature.Add(c.Grown);
            signature.Add(c.Radius);
            signature.Add(c.Strength);
            signature.Add(c.Lump);
        }
        int sky = signature.ToHashCode();
        if (!_groundStarted || sky != _skySignature) SkyVersion++;
        _skySignature = sky;
        _dirty = false;
        var elapsed = _sinceDrawn;
        _sinceDrawn = 0;
        for (var p = 0; p < _pixels.Length; p += 4) (_pixels[p], _pixels[p + 1], _pixels[p + 2]) = (_background, 0, SteadyRain);
        const float Texel = Tile / Size;
        foreach (var cell in _cells)
        {
            var reach = cell.Radius * 1.5f;
            int x0 = (int)MathF.Floor((cell.At.X - reach) / Texel), x1 = (int)MathF.Ceiling((cell.At.X + reach) / Texel);
            int z0 = (int)MathF.Floor((cell.At.Y - reach) / Texel), z1 = (int)MathF.Ceiling((cell.At.Y + reach) / Texel);
            for (var j = z0; j <= z1; j++)
                for (var i = x0; i <= x1; i++)
                {
                    var p = ((j % Size + Size) % Size * Size + (i % Size + Size) % Size) * 4;
                    Mix(cell, (i + 0.5f) * Texel - cell.At.X, (j + 0.5f) * Texel - cell.At.Y, ref _pixels[p], ref _pixels[p + 1], ref _pixels[p + 2]);
                }
        }
        // Ground moisture stays in place while the storm moves. Integrate the same
        // wetting and drying rates as Weather analytically at the map refresh rate.
        HasWetGround = false;
        for (int p = 3; p < _pixels.Length; p += 4)
        {
            float wet = _groundStarted ? _pixels[p] : Math.Clamp(InitialWetness, 0, 1);
            float rain = Math.Max(0, WettingRate) * Math.Clamp(_pixels[p - 1], 0, 1);
            float rate = rain + Math.Max(0, DryingRate);
            if (rate > 0 && (rain > 0 || wet > 0))
                wet = float.Lerp(wet, rain / rate, 1 - MathF.Exp(-rate * elapsed));
            _pixels[p] = wet;
            HasWetGround |= wet > 0.001f;
        }
        _groundStarted = true;
        _texture?.Touch();
    }
}
