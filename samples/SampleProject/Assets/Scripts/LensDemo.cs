// The Lens And Colour demo: one shot for each thing a camera's lens and a colour volume do to the picture.
// Left and Right change the shot, Space cycles through them on its own. Each shot sets the camera up from scratch, so the Inspector shows its settings.

int shot = 0;
bool cycle = false;
float secondsEach = 6;

float waited;
float shotTime;
[Hide] int shown = -1;

// Where each shot stands and looks (position, then pitch and turn in degrees).
(string Name, string About, Vector3 At, Vector2 Look)[] Shots => new[]
{
    ("Exposure: sunny 16", "f/16, 1/100 s, ISO 100 set by hand: EV 15, right for a sunlit scene", new Vector3(-3, 1.6f, -20), new Vector2(-2, 180)),
    ("Exposure: metered", "Auto exposure looking into the low sun: the meter holds the scene, the sky goes bright", new Vector3(-3, 1.6f, 4), new Vector2(2, 8)),
    ("Depth of field: 85 mm f/1.4, 6 blades", "Focused on the ball at 3 m: the lights behind spread into hexagons", new Vector3(-0.3f, 1.4f, -22), new Vector2(0, 0)),
    ("Depth of field: round aperture", "The same shot with a round aperture: the highlights blur into discs", new Vector3(-0.3f, 1.4f, -22), new Vector2(0, 0)),
    ("Motion blur: 1/30 s while turning", "A slow shutter smears the picture as the camera turns", new Vector3(-3, 1.6f, -8), new Vector2(0, 0)),
    ("Motion blur: 1/1000 s while turning", "A fast shutter freezes the same turn", new Vector3(-3, 1.6f, -8), new Vector2(0, 0)),
    ("Vignetting and colour fringes: 14 mm f/1.4", "A wide lens wide open darkens its corners; red and blue split towards the edges", new Vector3(-3, 1.2f, -12), new Vector2(4, 25)),
    ("Lens flare: low sun", "Ghosts on the line through the middle, a halo, the starburst and veiling glare", new Vector3(-3, 1.6f, 4), new Vector2(3, 14)),
    ("Lens flare: sun behind the obelisk", "The same sun hidden: no flare", new Vector3(0, 1.6f, 4), new Vector2(3, 14)),
    ("Lens dirt", "Smudges and dust light up with the sun shining into the lens", new Vector3(-3, 1.6f, 4), new Vector2(3, 10)),
    ("Rain on the lens", "Drops bend the picture behind them, run down and catch the light", new Vector3(-3, 1.6f, 4), new Vector2(3, 10)),
    ("Frost on the lens", "Frost creeps in from the edges and glows where the sun falls on it", new Vector3(-3, 1.6f, 4), new Vector2(3, 10)),
    ("Night: street lamps", "Each lamp makes its own flare; the meter opens up for the night", new Vector3(-1.5f, 1.6f, 4), new Vector2(2, 6)),
    ("Colour: warm volume", "Inside the Warm Film volume: its lookup table and warm white balance", new Vector3(28, 1.6f, 14), new Vector2(0, 0)),
    ("Colour: halfway", "Between the two volumes: their blend distances overlap, so each counts half", new Vector3(40, 1.6f, 14), new Vector2(0, 0)),
    ("Colour: cold volume", "Inside the Cold Night volume: cool lift, gamma and gain and its table", new Vector3(52, 1.6f, 14), new Vector2(0, 0)),
    ("Colour: walking between", "The camera walks from one volume to the other and back: the grade fades as it goes", new Vector3(28, 1.6f, 14), new Vector2(0, 0)),
};

void Update()
{
    if (Input.Pressed(Key.Right)) { shot++; waited = 0; }
    if (Input.Pressed(Key.Left)) { shot--; waited = 0; }
    if (Input.Pressed(Key.Space)) cycle = !cycle;
    if (cycle && (waited += Time.Delta) >= secondsEach) { shot++; waited = 0; }
    shot = (shot % Shots.Length + Shots.Length) % Shots.Length;
    if (shot != shown) Show();

    shotTime += Time.Delta;
    var name = Shots[shot].Name;
    if (name.StartsWith("Motion blur"))
        Rotation = new Vector3(0, MathF.Sin(shotTime * 1.3f) * 40, 0);                // turning fast, back and forth
    if (name == "Colour: walking between")
        Position = new Vector3(40 - MathF.Cos(shotTime * 0.4f) * 12, 1.6f, 14);      // 28 to 52 and back
}

void Show()
{
    shown = shot;
    shotTime = 0;
    var (name, about, at, look) = Shots[shot];
    Position = at;
    Rotation = new Vector3(look.X, look.Y, 0);

    var camera = Entity.Get<Camera>();
    // The everyday lens all shots start from.
    camera.PhysicalLens = true;
    (camera.FocalLength, camera.SensorHeight, camera.Aperture, camera.Shutter, camera.Iso) = (35, 24, 8, 250, 100);
    (camera.AutoExposure, camera.MinEv, camera.MaxEv, camera.ExposureCompensation) = (true, 1, 17, 0);
    (camera.DepthOfField, camera.FocusDistance, camera.ApertureBlades, camera.BladeRotation) = (false, 10, 6, 0);
    (camera.MotionBlur, camera.Vignetting, camera.ChromaticAberration) = (false, 0.25f, 0);
    (camera.LensDirt, camera.LensRain, camera.LensFrost, camera.OverlayGlow) = (0, 0, 0, 1);

    var night = name.StartsWith("Night");
    var dusk = name.StartsWith("Depth of field");          // the sun just down: the lights behind the subject stand out
    if (Find("Sun") is { } sun)
    {
        sun.Transform.Rotation = new Vector3(night ? 12 : dusk ? 3 : -7, 180, 0);   // low in front, or below the horizon
        if (sun.Get<Light>() is { } light) light.Intensity = night || dusk ? 0 : 3;
    }
    if (Find("Lamps") is { } lamps) lamps.Active = night;

    switch (name)
    {
        case "Exposure: sunny 16":
            (camera.AutoExposure, camera.Aperture, camera.Shutter, camera.Iso) = (false, 16, 100, 100);
            break;
        case "Depth of field: 85 mm f/1.4, 6 blades":
        case "Depth of field: round aperture":
            (camera.FocalLength, camera.Aperture, camera.DepthOfField, camera.FocusDistance) = (85, 1.4f, true, 3);
            (camera.AutoExposure, camera.Shutter, camera.Iso) = (false, 1000, 100);   // EV 11, set by hand: a meter would brighten for the dark ball
            camera.ApertureBlades = name.Contains("round") ? 0 : 6;
            break;
        case "Motion blur: 1/30 s while turning":
            (camera.MotionBlur, camera.Shutter) = (true, 30);
            break;
        case "Motion blur: 1/1000 s while turning":
            (camera.MotionBlur, camera.Shutter) = (true, 1000);
            break;
        case "Vignetting and colour fringes: 14 mm f/1.4":
            (camera.FocalLength, camera.Aperture, camera.Vignetting, camera.ChromaticAberration) = (14, 1.4f, 1, 1);
            break;
        case "Lens dirt": camera.LensDirt = 1; break;
        case "Rain on the lens": camera.LensRain = 0.8f; break;
        case "Frost on the lens": camera.LensFrost = 0.8f; break;
        case "Night: street lamps": (camera.Aperture, camera.ApertureBlades, camera.ExposureCompensation) = (5.6f, 8, -1); break;
    }

    var ev = PhysicalCamera.Ev100(camera.Aperture, 1 / camera.Shutter, camera.Iso);
    if (Find("Label")?.Get<UIText>() is { } label)
        label.Text = $"{shot + 1}/{Shots.Length}  {name}\n{about}\n{camera.FocalLength:0} mm  f/{camera.Aperture:0.#}  1/{camera.Shutter:0} s  ISO {camera.Iso:0}"
            + (camera.AutoExposure ? "  (metered)" : $"  EV {ev:0.0}") + $"\nLeft/Right shot   Space {(cycle ? "stop" : "cycle")}";
}
