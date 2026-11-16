// Card: routines in slots. Press 1, 2 or 3 to send the card to a spot, F to flip it over.
// A slot runs one routine at a time: press another number mid-move and the card simply heads
// for the new spot from wherever it is. Flipping has its own slot, so it happens while moving.

Routine move;      // where the card is going
Routine flip;      // turning over (runs alongside moving)

Vector3 left = new(-3, 0.05f, 0);
Vector3 middle = new(0, 0.05f, 0);
Vector3 right = new(3, 0.05f, 0);
float speed = 6;   // metres per second
float lift = 0.6f; // how high it arcs while moving
bool faceUp = true;

void Update()
{
    if (Input.Pressed(Key.Number1)) move.Run(MoveTo(left));
    if (Input.Pressed(Key.Number2)) move.Run(MoveTo(middle));
    if (Input.Pressed(Key.Number3)) move.Run(MoveTo(right));
    if (Input.Pressed(Key.F)) flip.Run(Flip());
}

async Routine MoveTo(Vector3 target)
{
    var start = Position;
    var duration = MathF.Max(0.15f, Vector3.Distance(start, target) / speed);
    try
    {
        for (float t = 0; t < 1; t += Time.Delta / duration)
        {
            var eased = Ease.InOutCubic(t);
            Position = Vector3.Lerp(start, target, eased) + Up * MathF.Sin(t * MathF.PI) * lift;
            await Wait.Frame();
        }
        Position = target;
        Log($"Card arrived at {target.X}");
    }
    finally
    {
        // Runs if another move replaces this one too. Nothing to undo here: the next move starts from where we are.
    }
}

async Routine Flip()
{
    faceUp = !faceUp;
    var from = Rotation.Z;
    var to = faceUp ? 0f : 180f;
    for (float t = 0; t < 1; t += Time.Delta * 3)
    {
        Rotation = new Vector3(Rotation.X, Rotation.Y, Maths.Lerp(from, to, Ease.InOutSine(t)));
        await Wait.Frame();
    }
    Rotation = new Vector3(Rotation.X, Rotation.Y, to);
}
