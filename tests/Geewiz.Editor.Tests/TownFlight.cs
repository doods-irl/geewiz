#nullable disable
using System.Numerics;
using Geewiz;

/// <summary>Flies the camera round the town of the Open World Demo, and says how much of the town is in the game. Hold Shift to go faster.</summary>
public class TownFlight : Script
{
    public float speed = 28, radius = 190, height = 26;
    public StreamedWorld world;
    public UIText label;
    float _way;

    void Update()
    {
        _way += (Input.Down(Key.Shift) ? 3 : 1) * speed * Time.Delta / radius;
        Vector3 At(float a) => new(MathF.Sin(a) * radius, height + MathF.Sin(a * 3) * 9, MathF.Sin(a * 2) * radius * .7f);
        var (here, ahead) = (At(_way), At(_way + .12f));
        Transform.Position = here;
        var way = ahead - here;
        Transform.Rotation = new(-14, MathF.Atan2(-way.X, -way.Z) * 180 / MathF.PI, 0);
        if (label != null && world != null) label.Text = $"{world.CellsLoaded} of {world.Cells} cells are in the game";
    }
}
