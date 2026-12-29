using System.Numerics;
using Geewiz;

/// <summary>The Marks and Trails Demo's gun: click to shoot. The shot leaves a hole in what it hits, and a tracer to it.</summary>
public class MarksShooter : Script
{
    public DecalPicture picture = DecalPicture.BulletHole;
    [Range(0.05f, 2)] public float size = 0.22f;
    [Tooltip("Seconds each mark stays (0: until there are 200)")] public float lifetime = 30;

    void Update()
    {
        if (!Input.MousePressed(0) || Camera.Main is not { } camera) return;
        var ray = camera.ScreenPointToRay(Input.MousePosition);
        if (!Physics.Raycast(ray, out var hit)) return;
        Decal.Spawn(hit, picture, size, lifetime);

        // The tracer: an object of its own, which removes itself when its trail has gone.
        var tracer = Spawn("Tracer", ray.Origin + new Vector3(0.3f, -0.3f, 0));
        tracer.Add(new MarksTracer { target = hit.Point });
    }

    static Entity Spawn(string name, Vector3 at)
    {
        var entity = Camera.Main.Entity.Scene.Create(name);
        entity.Transform.Position = at;
        entity.Add(new TrailRenderer { Width = 0.05f, Time = 0.12f, Color = new Vector4(1, 0.75f, 0.35f, 1), Intensity = 8, Blend = ParticleBlend.Additive, Softness = 1, DestroyWhenFinished = true });
        return entity;
    }
}

/// <summary>Flies to where the shot landed, then lets its trail run out.</summary>
public class MarksTracer : Script
{
    public Vector3 target;
    public float speed = 90;

    void Update()
    {
        var left = target - Position;
        var step = speed * Time.Delta;
        if (left.Length() > step) { Position += Vector3.Normalize(left) * step; return; }
        Position = target;
        Get<TrailRenderer>().Emitting = false;
    }
}
