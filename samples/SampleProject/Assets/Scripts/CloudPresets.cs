// The Cloud Presets demo: kinds of cloud under kinds of light, to compare them.
// Left and Right change the cloud, Up and Down the time of day, A and D turn the view, Space cycles through the clouds on its own.

int cloud = 1;
int light = 0;
bool cycle = false;
float secondsEach = 8;

float waited;
[Hide] int shownCloud = -1;
[Hide] int shownLight = -1;

//                                 name              cover  density  base  depth  detail  middle  high
(string, float, float, float, float, float, float, float)[] Clouds => new[]
{
    ("Clear",                      0.00f, 1.0f, 1200f,  900f, 0.5f, 0.00f, 0.00f),
    ("Fair-weather cumulus",       0.55f, 1.0f, 1200f,  900f, 0.6f, 0.00f, 0.15f),
    ("Stratocumulus",              0.72f, 1.1f,  900f,  600f, 0.5f, 0.00f, 0.10f),
    ("Overcast stratus",           0.98f, 1.2f,  500f,  400f, 0.2f, 0.00f, 0.00f),
    ("Thunderstorm",               0.47f, 1.3f,  800f, 6500f, 0.6f, 0.25f, 0.12f),
    ("Rain (nimbostratus)",        1.00f, 1.6f,  500f, 1800f, 0.3f, 0.80f, 0.50f),
    ("Altocumulus",                0.05f, 1.0f, 1200f,  800f, 0.5f, 0.80f, 0.20f),
    ("Cirrus",                     0.05f, 1.0f, 1200f,  800f, 0.5f, 0.00f, 0.85f),
};

// Midsummer at 50 degrees north: the sun rises near 4 and sets near 20.
(string, float)[] Lights => new[]
{
    ("Noon", 12f), ("Afternoon", 16.5f), ("Golden hour", 19f), ("Sunset", 19.9f), ("Early morning", 6f),
};

void Update()
{
    if (Input.Pressed(Key.Right)) { cloud++; waited = 0; }
    if (Input.Pressed(Key.Left)) { cloud--; waited = 0; }
    if (Input.Pressed(Key.Up)) light++;
    if (Input.Pressed(Key.Down)) light--;
    if (Input.Pressed(Key.Space)) cycle = !cycle;
    if (cycle && (waited += Time.Delta) >= secondsEach) { cloud++; waited = 0; }

    var turn = (Input.Down(Key.A) ? 1 : 0) - (Input.Down(Key.D) ? 1 : 0);
    if (turn != 0) Rotation = new Vector3(Rotation.X, Rotation.Y + turn * 45 * Time.Delta, 0);

    cloud = (cloud % Clouds.Length + Clouds.Length) % Clouds.Length;
    light = (light % Lights.Length + Lights.Length) % Lights.Length;
    if (cloud != shownCloud || light != shownLight) Show();
    // Keep the comparison cells in place while the ground gets wet.
    if (Entity.Scene.Environment.Storms is { } field)
        field.Step(Time.Delta, new WeatherState(0, 0, 0, 0, 1), Vector2.Zero, pace: 0);
}

void Show()
{
    (shownCloud, shownLight) = (cloud, light);
    var (name, cover, density, cloudBase, depth, detail, middle, high) = Clouds[cloud];
    var (when, hour) = Lights[light];

    var sky = Entity.Scene.Environment;
    sky.Clouds = true;
    sky.CloudSize = name == "Thunderstorm" ? 4100f : 9000f;
    sky.CloudShadowStrength = name == "Thunderstorm" ? 0.78f : 0.35f;
    (sky.CloudCoverage, sky.CloudDensity, sky.CloudBase, sky.CloudThickness, sky.CloudDetail) = (cover, density, cloudBase, depth, detail);
    (sky.CloudMiddle, sky.CloudHigh) = (middle, high);
    sky.TimeOfDay = hour;
    sky.CloudLayering = name switch { "Stratocumulus" => 0.5f, "Overcast stratus" => 1, "Rain (nimbostratus)" => 1, _ => 0 };
    sky.Storms = null;
    sky.CloudFair = null;

    // Thunder and steady rain need the storm map: towers in one, rain everywhere in the other.
    if (name == "Thunderstorm")
    {
        var storms = new StormField(5) { Overcast = cover };
        storms.Step(0.1f, new WeatherState(0, 0, 0, 0, 1), Vector2.Zero);
        // An offshore rain shaft and the weaker leading edge of the front over the beach.
        storms.Add(new Vector2(-2400, -830), radius: 880, strength: 1, life: 1000, age: 0.5f);
        storms.Add(new Vector2(-450, -350), radius: 1100, strength: 0.58f, life: 1000, age: 0.5f);
        storms.Add(new Vector2(-3200, -2600), radius: 2400, strength: 1, life: 1000, age: 0.5f);
        storms.Add(new Vector2(-1000, -6000), radius: 2600, strength: 0.9f, life: 1000, age: 0.45f);
        storms.Add(new Vector2(-6500, -800), radius: 1900, strength: 0.8f, life: 1000, age: 0.4f);
        storms.Step(1, new WeatherState(0, 0, 0, 0, 1), Vector2.Zero);
        (sky.Storms, sky.CloudFair) = (storms, 0.24f);
    }
    else if (name.StartsWith("Rain"))
    {
        var storms = new StormField(5) { Overcast = cover, SteadyRain = 0.6f };
        storms.Step(1, new WeatherState(0, 0, 0, 0, 1), Vector2.Zero);
        (sky.Storms, sky.CloudFair) = (storms, 1);
    }

    if (Find("Label")?.Get<UIText>() is { } label)
        label.Text = $"{name}  |  {when}\nLeft/Right cloud   Up/Down time   A/D turn   Space {(cycle ? "stop" : "cycle")}";
}
