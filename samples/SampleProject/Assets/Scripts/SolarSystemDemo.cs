// A readable, compressed view of the engine's real-scale SolarSystem catalogue.
// The astronomical data remains in kilometres; only this demonstration's display is compressed.

[Hide] UniverseModel solar = null!;
[Hide] Dictionary<CelestialBody, Entity> visuals = [];
[Hide] double julianDate;

float daysPerSecond = 12;
bool animate = true;

void Start()
{
    solar = SolarSystem.Create();
    julianDate = Entity!.Scene!.Universe.JulianDate;

    foreach (var body in solar.Bodies)
    {
        var visual = Spawn(body.Name);
        var mesh = visual.Add<MeshRenderer>();
        mesh.Shape = body.Kind == CelestialKind.Rings ? PrimitiveShape.Cylinder : PrimitiveShape.Sphere;
        mesh.CastShadows = false;
        mesh.ReceiveShadows = body.Kind != CelestialKind.Star;
        mesh.Set("Color", Colour(body));

        if (body.Kind == CelestialKind.Star)
        {
            mesh.Shader = "Unlit";
            var light = visual.Add<Light>();
            light.Kind = LightType.Point;
            light.Range = 80;
            light.Intensity = 4;
            light.Radius = 2;
            light.Shadows = ShadowMode.Soft;
        }

        visuals[body] = visual;
    }

    PlaceBodies();
    Log($"Solar System demo: {visuals.Count} catalogue bodies at {Astro.ToDateTime(julianDate):u}.");
}

void Update()
{
    if (Input.Pressed(Key.Space)) animate = !animate;
    if (!animate) return;
    julianDate += Time.Delta * daysPerSecond;
    PlaceBodies();
}

void PlaceBodies()
{
    foreach (var body in solar.Bodies)
    {
        var visual = visuals[body];
        visual.Transform.Position = DisplayPosition(body);
        visual.Transform.Scale = DisplayScale(body);
        visual.Transform.Rotation = new(0, (float)(Astro.Days(julianDate) * 4 % 360), 0);
    }
}

Vector3 DisplayPosition(CelestialBody body)
{
    if (body.Parent is null) return Vector3.Zero;

    var actualOffset = body.Position(julianDate) - body.Parent.Position(julianDate);
    var direction = actualOffset.Length > 0 ? actualOffset.Normalized : new Vector3d(1, 0, 0);
    double distance;
    if (body.Parent.Kind == CelestialKind.Star)
    {
        var au = actualOffset.Length / Astro.AstronomicalUnit;
        distance = 5 + Math.Log10(1 + au) * 18;
    }
    else
    {
        var parentRadius = Math.Max(1, body.Parent.RadiusKm);
        distance = DisplayRadius(body.Parent) + .6 + Math.Log10(1 + actualOffset.Length / parentRadius) * .8;
    }

    var parent = DisplayPosition(body.Parent);
    return parent + new Vector3((float)(direction.X * distance), (float)(direction.Z * distance * .18), (float)(direction.Y * distance));
}

Vector3 DisplayScale(CelestialBody body)
{
    var radius = (float)DisplayRadius(body);
    if (body.Kind == CelestialKind.Rings) return new(radius, .04f, radius);
    return new(radius);
}

double DisplayRadius(CelestialBody body) => body.Kind switch
{
    CelestialKind.Star => 2.5,
    CelestialKind.Rings => 2.25,
    CelestialKind.Moon => Math.Clamp(.18 + Math.Log10(Math.Max(2, body.RadiusKm)) * .13, .28, .65),
    CelestialKind.DwarfPlanet => .42,
    _ => Math.Clamp(.35 + Math.Log10(Math.Max(2, body.RadiusKm)) * .23, .75, 1.55)
};

Vector4 Colour(CelestialBody body) => body.Id switch
{
    "sun" => new(1f, .58f, .12f, 1),
    "mercury" => new(.48f, .45f, .42f, 1),
    "venus" => new(.91f, .67f, .32f, 1),
    "earth" => new(.12f, .38f, .92f, 1),
    "mars" => new(.78f, .24f, .11f, 1),
    "jupiter" => new(.75f, .55f, .38f, 1),
    "saturn" => new(.85f, .72f, .46f, 1),
    "saturn-rings" => new(.72f, .64f, .48f, 1),
    "uranus" => new(.35f, .82f, .88f, 1),
    "neptune" => new(.12f, .27f, .88f, 1),
    "pluto" => new(.62f, .52f, .44f, 1),
    _ => new(.58f, .61f, .66f, 1)
};
