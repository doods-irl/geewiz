// Zone: a trigger that turns green while something is inside it.

Color empty = Color.Hex("#e8503d60");
Color occupied = Color.Hex("#4fd16b60");
int inside;

void Start() => Get<MeshRenderer>().Color = empty;

void OnTriggerEnter(Entity other)
{
    inside++;
    Get<MeshRenderer>().Color = occupied;
    Log($"{other.Name} entered {Name}");
}

void OnTriggerExit(Entity other)
{
    inside--;
    if (inside == 0) Get<MeshRenderer>().Color = empty;
    Log($"{other.Name} left {Name}");
}
