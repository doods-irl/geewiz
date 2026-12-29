using System;
using System.Numerics;
using Geewiz;

/// <summary>Carries the object round a circle, dipping as it goes.</summary>
public class MarksOrbit : Script
{
    public Vector3 centre;
    public float radius = 1, turnsASecond = 0.5f, dip = 0.4f, startAt;

    void Update()
    {
        var angle = (Time.Elapsed * turnsASecond + startAt) * MathF.Tau;
        Position = centre + new Vector3(MathF.Cos(angle) * radius, MathF.Sin(angle * 2) * dip, MathF.Sin(angle) * radius);
    }
}
