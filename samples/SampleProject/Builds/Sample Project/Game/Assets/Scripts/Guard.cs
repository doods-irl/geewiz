// Guard: the actions for Assets/AI/Guard.htn. The Planner on this object decides which runs when (and plans again when the situation changes);
// each action runs the method of the same name here. A method that returns a Routine can take several frames, one that returns
// PlanStatus is called every frame until it says Success or Failed, and one that returns nothing is done at once.

Color calm = Color.Hex("#4c8bf5");
Color alarmed = Color.Hex("#e8505b");
Color reloading = Color.Hex("#f2c14e");
float walkSpeed = 3;
float sightRange = 9;

Entity? Intruder => Find("Intruder");

// Senses: the domain's "sense" lines read these into facts every frame.
bool CanSeeIntruder()
{
    if (Intruder is not { } who) return false;
    var eye = WorldPosition + Up * 0.5f;
    var toward = who.Transform.WorldPosition() - eye;
    // It has to be close enough, and nothing (the wall) in between.
    return toward.Length() < sightRange && Physics.Raycast(eye, toward, out var hit, sightRange + 1, ignore: Entity) && ReferenceEquals(hit.Entity, who);
}
float DistanceToIntruder() => Intruder is { } who ? Vector3.Distance(WorldPosition, who.Transform.WorldPosition()) : 99;

void Start() => Paint(calm);

// Debug drawing shows what the guard is thinking (in the Scene and Game views while playing; the Debug switch turns it on and off).
void Update()
{
    var feet = WorldPosition - Up;
    Debug.DrawCircle(feet + Up * 0.02f, sightRange, Color.Blue.WithAlpha(0.5f));                     // how far it can see
    var agent = Get<NavAgent>()!;
    if (agent.HasPath) Debug.DrawPath(agent.Path.Skip(agent.PathIndex).Prepend(feet), Color.Orange); // the way it is walking
    if (Intruder is { } who) Debug.DrawLine(WorldPosition, who.Transform.WorldPosition(), CanSeeIntruder() ? Color.Green : Color.Red, depthTest: false);
    Debug.DrawText(WorldPosition + Up * 1.4f, Get<Planner>()!.Status);                              // what the planner is doing
}

void Paint(Color colour)
{
    if (Get<MeshRenderer>() is { } look) look.Color = colour;
}

void FaceTowards(Vector3 point)
{
    var flat = new Vector3(point.X - WorldPosition.X, 0, point.Z - WorldPosition.Z);
    if (flat.LengthSquared() > 0.0001f) Rotation = new Vector3(0, MathF.Atan2(-flat.X, -flat.Z) * 180 / MathF.PI, 0);
}

// Walks to an object, round the wall, and stops the given distance short of it. The NavAgent does the walking (it finds the way over the
// navigation mesh); this says Running until it gets there, and Success when it has.
PlanStatus MoveTo(string target, float stopAt)
{
    if (Find(target) is not { } place) return PlanStatus.Failed;
    Paint(target == "Intruder" ? alarmed : calm);
    return Get<NavAgent>()!.MoveTo(place.Transform.WorldPosition(), stopAt);
}

async Routine Aim()
{
    Paint(alarmed);
    for (var t = 0f; t < 0.3f; t += Time.Delta)
    {
        if (Intruder is { } who) FaceTowards(who.Transform.WorldPosition());
        await Wait.Frame();
    }
}

async Routine Fire()
{
    if (Intruder is not { } who) return;
    var from = WorldPosition + Up * 1;
    var shot = Spawn("Bullet", from);
    shot.Transform.Scale = new Vector3(0.2f, 0.2f, 0.2f);
    shot.Add(new MeshRenderer { Shape = PrimitiveShape.Sphere, Color = Color.Hex("#ffd166") });
    var aim = Vector3.Normalize(who.Transform.WorldPosition() + Up * 0.5f - from);
    for (var t = 0f; t < 0.35f; t += Time.Delta)
    {
        shot.Transform.Position += aim * 20 * Time.Delta;
        await Wait.Frame();
    }
    Destroy(shot);
}

async Routine Reload()
{
    Paint(reloading);
    Log($"{Name} reloads");
    await Wait.Seconds(1.2f);
    Paint(calm);
}
