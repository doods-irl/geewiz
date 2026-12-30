using System;
using System.Numerics;
using Geewiz;

/// <summary>Walks the object round a circle, facing where it goes, stopping for a moment now and then so what swings can settle.</summary>
public class CirclePath : Script
{
    public Vector3 centre;
    public float radius = 2, speed = 1.4f, startAt;
    [Tooltip("Seconds between stops (0: never stops)")] public float walkFor = 0;
    public float stopFor = 1.5f;
    float angle;

    void Start() => angle = startAt * MathF.Tau;

    void Update()
    {
        var going = walkFor <= 0 || Time.Elapsed % (walkFor + stopFor) < walkFor;
        if (going) angle += speed / radius * Time.Delta;
        Position = centre + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * radius;
        var ahead = new Vector3(-MathF.Sin(angle), 0, MathF.Cos(angle));
        Transform.SetWorldRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-ahead.X, -ahead.Z)));
        if (Get<Animator>() is { } animator) animator.Speed = going ? 1 : 0;
    }
}
