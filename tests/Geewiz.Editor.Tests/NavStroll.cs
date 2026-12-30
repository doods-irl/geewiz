#nullable disable
using System;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>The Navigation Demo: walks from one place under "Places" to another, picked at random, with a rest at each.</summary>
public class NavStroll : Script
{
    [Tooltip("Seconds it stays at each place")] public float rest = 1.2f;
    [Tooltip("Picks the same places every time")] public int seed;
    public int visits;

    NavAgent _agent;
    Entity[] _places;
    Random _random;
    float _wait;

    void Start()
    {
        _agent = Get<NavAgent>();
        _places = Find("Places").Children.ToArray();
        _random = new Random(seed);
    }

    void Update()
    {
        if (_agent.State == NavAgentState.Moving) return;
        if (_agent.State == NavAgentState.Arrived && _wait <= 0) { visits++; _wait = rest * (.5f + _random.NextSingle()); }
        if ((_wait -= Time.Delta) > 0) return;
        _wait = 0;
        // Somewhere it can get to: a locked door shuts some out.
        for (var tries = 0; tries < 6; tries++)
        {
            var place = _places[_random.Next(_places.Length)].Transform.WorldPosition();
            if (Vector3.Distance(place, Position) > 4 && _agent.SetDestination(place) && _agent.PathStatus == NavPathStatus.Complete) return;
        }
        _agent.Stop();
        _wait = .5f;
    }
}
