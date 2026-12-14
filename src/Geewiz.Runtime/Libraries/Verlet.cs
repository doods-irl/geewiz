using System.Numerics;

namespace Geewiz;

/// <summary>
/// A chain of points joined by fixed-length links, moved by Verlet integration: ropes, chains, hair, tails, tentacles, bridges, cables, banners. Stable at any frame rate, and
/// anything can be pinned (to a hand, a hook, a moving platform). Collision is by callback: give it a function that pushes a point out of whatever it is inside.
/// </summary>
public sealed class VerletChain
{
    readonly Vector3[] _previous;
    readonly bool[] _pinned;

    public Vector3[] Points { get; }
    public float LinkLength { get; }

    /// <param name="start">The first point.</param>
    /// <param name="end">Where the last point starts: the chain is laid out straight between them.</param>
    public VerletChain(Vector3 start, Vector3 end, int links, float? linkLength = null)
    {
        links = Math.Max(1, links);
        Points = new Vector3[links + 1];
        _previous = new Vector3[links + 1];
        _pinned = new bool[links + 1];
        for (var i = 0; i <= links; i++) Points[i] = _previous[i] = Vector3.Lerp(start, end, (float)i / links);
        LinkLength = linkLength ?? Vector3.Distance(start, end) / links;
    }

    public void Pin(int index, Vector3 position)
    {
        _pinned[index] = true;
        Points[index] = _previous[index] = position;
    }

    public void Unpin(int index) => _pinned[index] = false;

    /// <summary>Moves a pinned point (a rope's hand end following the character).</summary>
    public void MovePin(int index, Vector3 position) => Points[index] = position;

    /// <param name="damping">Share of velocity kept each step (0.99 is airy, 0.9 is heavy).</param>
    /// <param name="iterations">How hard the links are held to their length (more is stiffer).</param>
    /// <param name="collide">Optionally pushes a point out of whatever it is inside and returns the corrected position.</param>
    public void Step(float deltaTime, Vector3 gravity, float damping = .99f, int iterations = 8, Func<Vector3, Vector3>? collide = null)
    {
        for (var i = 0; i < Points.Length; i++)
        {
            if (_pinned[i]) continue;
            var velocity = (Points[i] - _previous[i]) * damping;
            _previous[i] = Points[i];
            Points[i] += velocity + gravity * (deltaTime * deltaTime);
        }
        for (var pass = 0; pass < iterations; pass++)
        {
            for (var i = 0; i < Points.Length - 1; i++)
            {
                var delta = Points[i + 1] - Points[i];
                var length = delta.Length();
                if (length < 1e-8f) continue;
                var correction = delta * ((length - LinkLength) / length);
                if (_pinned[i] && _pinned[i + 1]) continue;
                if (_pinned[i]) Points[i + 1] -= correction;
                else if (_pinned[i + 1]) Points[i] += correction;
                else { Points[i] += correction * .5f; Points[i + 1] -= correction * .5f; }
            }
            if (collide is null) continue;
            for (var i = 0; i < Points.Length; i++) if (!_pinned[i]) Points[i] = collide(Points[i]);
        }
    }
}
