// The Environment Presets demo: the coast under each of the Environment Director's looks.
// Left and Right go to the previous or next look (it blends over a few seconds); Space cycles through them on its own; A and D turn the view.

int look = 0;
float blendSeconds = 6;
bool cycle = false;
float secondsEach = 15;

float waited;
[Hide] int shown = -1;

void Update()
{
    var director = Find("Director")?.Get<EnvironmentDirector>();
    if (director == null) return;
    var looks = EnvironmentPreset.BuiltIn;
    if (Input.Pressed(Key.Right)) { look++; waited = 0; }
    if (Input.Pressed(Key.Left)) { look--; waited = 0; }
    if (Input.Pressed(Key.Space)) cycle = !cycle;
    if (cycle && (waited += Time.Delta) >= secondsEach) { look++; waited = 0; }
    var turn = (Input.Down(Key.A) ? 1 : 0) - (Input.Down(Key.D) ? 1 : 0);
    if (turn != 0) Rotation = new Vector3(Rotation.X, Rotation.Y + turn * 45 * Time.Delta, 0);

    look = (look % looks.Length + looks.Length) % looks.Length;
    if (look != shown)
    {
        director.Play(looks[look].Name, shown < 0 ? 0 : blendSeconds);   // the first one at once
        shown = look;
    }
    if (Find("Label")?.Get<UIText>() is { } label)
        label.Text = $"{looks[look].Name}{(director.Progress < 1 ? "  (blending)" : "")}\n{looks[look].Description}\nLeft/Right look   A/D turn   Space {(cycle ? "stop" : "cycle")}";
}
