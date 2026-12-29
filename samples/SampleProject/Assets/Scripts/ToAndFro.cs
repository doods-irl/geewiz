using System;
using System.Numerics;
using Geewiz;

/// <summary>Carries the object to and fro, through a curtain say.</summary>
public class ToAndFro : Script
{
    public Vector3 by = new Vector3(0, 0, 1.5f);
    public float seconds = 4;
    Vector3 home;

    void Start() => home = Position;
    void Update() => Position = home + by * MathF.Sin(Time.Elapsed / seconds * MathF.Tau);
}
