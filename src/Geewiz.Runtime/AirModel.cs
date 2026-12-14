namespace Geewiz;

/// <summary>The state of the air over a place at one moment, and the sky that follows from it.</summary>
/// <param name="Temperature">Degrees Celsius near the ground, with <paramref name="DewPoint"/>.</param>
/// <param name="CloudBase">Metres: where rising air starts to condense.</param>
/// <param name="CloudTop">Metres: where a rising parcel stops being warmer than the air round it; the base when nothing rises.</param>
/// <param name="Energy">Convective available potential energy, J/kg: under 100 nothing much, over 1000 thunder.</param>
/// <param name="Low">Cloud near the ground, 0 to 1 of the sky; <paramref name="Middle"/> and <paramref name="High"/> are the layers above.</param>
/// <param name="LayerRain">Steady rain from a front's broad lifting, 0 to 1. Showers come from <paramref name="Energy"/> instead.</param>
/// <param name="WindSpeed">Metres a second.</param>
/// <param name="WindFrom">Degrees clockwise from north.</param>
public readonly record struct AirState(float Temperature, float DewPoint, float CloudBase, float CloudTop, float Energy, float Low, float Middle, float High,
    float LayerRain, float WindSpeed, float WindFrom)
{
    /// <summary>Whether warm air is rising far enough above its condensing height to heap up cloud.</summary>
    public bool Convective => CloudTop > CloudBase + 100;
}

/// <summary>
/// A small model of the air of the temperate latitudes, from which the weather follows rather than being chosen. A train of weather systems passes (high pressure, a warm front,
/// the warm air behind it, a cold front, showers), each bringing its own temperature, moisture and how fast the air cools with height; the sun warms the ground through the day;
/// and the clouds come from lifting a parcel of that ground air until it condenses and then stops rising (parcel theory), with the layer clouds from how near saturation each
/// height is (Sundqvist's relation, as forecasting models use). So fair-weather cumulus appears late in the morning and flattens at dusk, high cloud runs ahead of rain, and
/// thunder needs warm, damp ground under cool air, without any of it being scripted. The same seed gives the same weather.
/// </summary>
public sealed class AirModel
{
    /// <summary>The air at one point in the passage of a weather system.</summary>
    /// <param name="Hours">How long since the point before.</param>
    /// <param name="Anomaly">Degrees warmer than usual.</param>
    /// <param name="Spread">Degrees the dew point is below the day's mean temperature: small is damp.</param>
    /// <param name="Lapse">Degrees the surrounding air cools each kilometre up: large is unstable.</param>
    /// <param name="Cap">Height of an inversion (sinking air under high pressure) that rising air cannot pass, in metres; 0 for none.</param>
    readonly record struct Stage(float Hours, float Anomaly, float Spread, float Lapse, float Cap, float DampLow, float DampMiddle, float DampHigh, float Lifting, float Wind, float From);

    // The Norwegian model of a passing depression, as observers see it from below. Each line is where the air has got to after so many hours.
    static readonly Stage[] Passage =
    [
        new(20, 1, 5, 6.0f, 2300, 0.62f, 0.35f, 0.40f, 0, 4, 300),     // high pressure: dry, sinking, capped
        new(14, 1, 5.5f, 6.0f, 2400, 0.66f, 0.45f, 0.78f, 0, 5, 200),     // ahead of a warm front: cirrus first
        new(6, 1, 4, 5.5f, 0, 0.78f, 0.95f, 0.94f, 0, 8, 170),         // then a thickening veil
        new(5, 2, 2, 5.2f, 0, 0.96f, 0.98f, 0.95f, 1, 10, 180),        // the front: grey sheet and steady rain
        new(6, 4, 3, 6.0f, 0, 0.82f, 0.50f, 0.40f, 0, 8, 230),         // the warm, damp air behind it
        new(5, 4, 3, 6.4f, 0, 0.80f, 0.60f, 0.55f, 0.1f, 9, 230),      // building ahead of the cold front
        new(2, 0, 3, 6.8f, 0, 0.90f, 0.85f, 0.80f, 0.7f, 14, 270),     // the cold front
        new(8, -3, 6, 7.4f, 0, 0.66f, 0.25f, 0.15f, 0, 11, 310),       // clean cold air above warm ground: showers
        new(12, -1, 6, 6.4f, 2100, 0.60f, 0.25f, 0.20f, 0, 6, 320),    // settling again
    ];

    readonly float[] _length = new float[Passage.Length];
    readonly Random _random;
    int _stage;
    float _into;

    public AirModel(int seed, int stage = 0)
    {
        _random = new Random(seed);
        // No two systems keep the same timetable.
        for (var i = 0; i < _length.Length; i++) _length[i] = Passage[i].Hours * (0.7f + 0.6f * (float)_random.NextDouble());
        _stage = ((stage % Passage.Length) + Passage.Length) % Passage.Length;
    }

    /// <summary>The stages of a passing system, to start a scene in one: 0 high pressure, 3 a warm front's rain, 5 the humid air before a cold front, 7 showers.</summary>
    public static int Stages => Passage.Length;

    /// <summary>Moves the weather systems on by some hours.</summary>
    public void Advance(float hours)
    {
        _into += MathF.Max(hours, 0);
        while (_into >= _length[Next])
        {
            _into -= _length[Next];
            _length[Next] = Passage[Next].Hours * (0.7f + 0.6f * (float)_random.NextDouble());
            _stage = Next;
        }
    }

    int Next => (_stage + 1) % Passage.Length;

    /// <summary>
    /// The air now, at an hour of the day (0 to 24) of a day of the year at a latitude. <paramref name="cloudiness"/> is how much cloud there has been overhead: it holds the day's
    /// warming down.
    /// </summary>
    public AirState At(float hour, float dayOfYear = 172, float latitude = 50, float cloudiness = 0)
    {
        var (a, b) = (Passage[_stage], Passage[Next]);
        var t = Maths.SmoothStep(0, 1, _into / _length[Next]);
        float Mix(float x, float y) => float.Lerp(x, y, t);

        // The usual temperature for the season and latitude; the warmest day comes about a month after the longest.
        var season = MathF.Cos((dayOfYear - 202) / 365 * MathF.Tau) * MathF.Sign(latitude + 1e-3f);
        var usual = 26 - 0.33f * MathF.Abs(latitude) + season * 0.18f * MathF.Abs(latitude);
        var mean = usual + Mix(a.Anomaly, b.Anomaly);
        // Warmest about three in the afternoon. Cloud keeps the day cooler and the night milder.
        var swing = (3.5f + 3 * MathF.Max(season, 0)) * (1 - 0.7f * Math.Clamp(cloudiness, 0, 1));
        var temperature = mean + swing * MathF.Cos((hour - 15) / 24 * MathF.Tau);
        var dew = MathF.Min(mean - Mix(a.Spread, b.Spread), temperature - 0.5f);

        var cap = a.Cap > 0 || b.Cap > 0 ? Mix(a.Cap > 0 ? a.Cap : 6000, b.Cap > 0 ? b.Cap : 6000) : 0;
        var (cloudBase, top, energy) = Lift(temperature, dew, mean - 0.5f, Mix(a.Lapse, b.Lapse), cap);

        var low = Cover(Mix(a.DampLow, b.DampLow), 0.55f);
        // Heaps of cumulus leave gaps between them where the air sinks again: they never close over on their own.
        if (top > cloudBase + 100) low = MathF.Max(low, 0.18f + 0.25f * Cover(Mix(a.DampLow, b.DampLow), 0.45f));
        var middle = Cover(Mix(a.DampMiddle, b.DampMiddle), 0.55f);
        var high = Cover(Mix(a.DampHigh, b.DampHigh), 0.5f);
        var lifting = Mix(a.Lifting, b.Lifting);
        var turn = ((b.From - a.From) % 360 + 540) % 360 - 180;
        return new AirState(temperature, dew, cloudBase, top, energy, low, middle, high, Maths.SmoothStep(0.25f, 1, lifting), Mix(a.Wind, b.Wind), (a.From + turn * t + 360) % 360);
    }

    /// <summary>Sundqvist's cloud fraction: none below a critical relative humidity, closing over as the air nears saturation.</summary>
    static float Cover(float humidity, float critical) => 1 - MathF.Sqrt(Math.Clamp((1 - humidity) / (1 - critical), 0, 1));

    /// <summary>Saturation vapour pressure in hPa (Bolton's formula).</summary>
    static float Saturation(float celsius) => 6.112f * MathF.Exp(17.67f * celsius / (celsius + 243.5f));

    /// <summary>How fast saturated rising air cools, in degrees a metre: less than dry air, as condensing water gives its heat back.</summary>
    internal static float MoistLapse(float celsius, float pressure)
    {
        const float G = 9.81f, Latent = 2.501e6f, Gas = 287.05f, Heat = 1004, Ratio = 0.622f;
        var kelvin = celsius + 273.15f;
        var vapour = MathF.Min(Saturation(celsius), pressure * 0.5f);
        var mixing = Ratio * vapour / (pressure - vapour);
        return G * (1 + Latent * mixing / (Gas * kelvin)) / (Heat + Latent * Latent * mixing * Ratio / (Gas * kelvin * kelvin));
    }

    /// <summary>
    /// Lifts a parcel of the ground's air through the surrounding air: dry until it condenses (about 125 m for each degree of spread), then moist, for as long as it stays warmer
    /// than what is round it. Returns the condensing height, the height it reaches and the energy it had to spare on the way.
    /// </summary>
    internal static (float Base, float Top, float Energy) Lift(float temperature, float dew, float airAtGround, float lapse, float cap)
    {
        const float Step = 100, Tropopause = 11000;
        var cloudBase = Math.Clamp(125 * (temperature - dew), 100, 3500);
        var parcel = temperature;
        float energy = 0, top = cloudBase;
        for (var z = Step; z <= 15000; z += Step)
        {
            var pressure = 1013 * MathF.Exp(-z / 8000);
            parcel -= Step * (z <= cloudBase ? 0.0098f : MoistLapse(parcel, pressure));
            var around = airAtGround - lapse * MathF.Min(z, Tropopause) / 1000;
            if (cap > 0 && z > cap) around += 5;
            // Entrainment: the drier air it drags in cools a rising cloud, so it does not get all of the theoretical lift.
            var excess = parcel - around - (z > cloudBase ? 0.8f * MathF.Min((z - cloudBase) / 1000, 2) : 0);
            if (excess <= 0) break; // a thermal that stalls below the condensing height makes no cloud
            if (z <= cloudBase) continue;
            energy += 9.81f * excess / (around + 273.15f) * Step;
            top = z;
        }
        return (cloudBase, top, energy);
    }
}
