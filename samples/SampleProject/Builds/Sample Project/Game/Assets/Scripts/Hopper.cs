// Hopper: click it to hop. A tween sequence squashes, jumps, lands and wobbles; hold H to make it hop
// on its own. Needs a collider for clicks (OnMouseClick).

float height = 1.5f;
Color flash = Color.Hex("#ffd166");

Vector3 home;
Vector3 size;
Animation? hop;

void Start()
{
    home = Position;
    size = Scale;
}

void OnMouseClick() => Hop();

void Update()
{
    if (Input.Down(Key.H) && hop is not { IsDone: false }) Hop();
}

void Hop()
{
    if (hop is { IsDone: false }) return; // already in the air
    var renderer = Get<MeshRenderer>()!;
    var colour = renderer.Color;
    hop = Tween.Sequence()
        .Then(Transform.ScaleTo(size * new Vector3(1.3f, 0.7f, 1.3f), 0.1f).Ease(Ease.OutQuad))       // crouch
        .Then(Transform.MoveTo(home + Vector3.UnitY * height, 0.35f).Ease(Ease.OutCubic))           // up...
        .With(Transform.ScaleTo(size * new Vector3(0.8f, 1.25f, 0.8f), 0.2f))                     // ...stretching
        .With(renderer.ColorTo(flash, 0.2f))
        .Then(Transform.MoveTo(home, 0.3f).Ease(Ease.InQuad))                                   // down
        .With(Transform.ScaleTo(size, 0.3f))
        .With(renderer.ColorTo(colour, 0.3f))
        .Then(Transform.PunchScale(new Vector3(0.25f, -0.2f, 0.25f), 0.35f))                    // wobble on landing
        .Call(() => Log("Landed"));
}
