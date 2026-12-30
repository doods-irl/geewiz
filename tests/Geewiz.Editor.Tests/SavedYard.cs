#nullable disable
using System;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>The Saved Games Demo: goes round the yard by itself, saves at the blue ring, makes a mess, and loads. WASD takes over; T goes back to the tour.</summary>
public class YardWalker : Script
{
    [Range(1, 8), Tooltip("Metres per second")] public float speed = 3.4f;

    // [Saved] is all a script field needs; no component, no tick.
    [Saved] public int coins;
    [Saved] public int next;

    bool _tour = true;
    float _rest = 1, _facing;
    int _crates;
    CharacterController _body;
    UIText _words, _count;

    void Start()
    {
        _body = Get<CharacterController>();
        _words = Find("Words").Get<UIText>();
        _count = Find("Count").Get<UIText>();
        Say("Everything here is ticked with Save This");
    }

    void OnSaving() => Say("Saved: his place, the coins, the gate and the crates");

    void OnLoaded()
    {
        Say("Loaded: everything is back as it was");
        _rest = 2.5f;
    }

    void Update()
    {
        var wish = new Vector2(Input.Horizontal, Input.Vertical);
        if (wish.LengthSquared() > 0.01f) _tour = false;
        if (Input.Pressed(Key.T)) (_tour, _rest) = (true, 0);
        if (Input.Pressed(Key.C)) DropCrate(Position + new Vector3(0, 2.5f, -1.2f));

        var move = new Vector3(wish.X, 0, -wish.Y);
        if (_tour) move = Tour();
        if (move.Length() > 1) move = Vector3.Normalize(move);
        _body.SimpleMove(move * speed);
        if (move.Length() > 0.1f)
        {
            _facing += Maths.DeltaAngle(_facing, MathF.Atan2(-move.X, -move.Z) * 180 / MathF.PI) * (1 - MathF.Exp(-10 * Time.Delta));
            Rotation = new Vector3(0, _facing, 0);
        }
        _count.Text = $"Coins {coins}    Crates {FindAllTagged("crate").Count}";
    }

    Vector3 Tour()
    {
        if ((_rest -= Time.Delta) > 0) return default;
        var way = Find("Tour").Children;
        if (next >= way.Count)
        {
            // The end: back to the save. Nothing to put back by hand.
            _rest = 5;
            if (!SavedGame.Load("Yard")) next = 0;
            return default;
        }
        var stop = way[next];
        var to = (stop.Transform.WorldPosition() - Position) with { Y = 0 };
        if (to.Length() > 0.15f) return to * 4;
        next++;
        if (stop.Name == "Crates")
        {
            if (_crates++ < 3) { next--; _rest = 0.45f; DropCrate(new Vector3(-1.2f, 1.2f + _crates * 0.9f, -4.2f)); Say("Crates made while playing are kept too"); }
            else (_crates, _rest) = (0, 1);
        }
        else if (stop.Name.StartsWith("Say ")) { Say(stop.Name[4..]); _rest = 0.6f; }
        return default;
    }

    void DropCrate(Vector3 at) => Spawn("Yard Crate", at).Tags.Add("crate");

    void Say(string text) => _words.Text = text;
}

/// <summary>A coin: taken by whoever has a YardWalker, and then gone, which its Save This remembers.</summary>
public class YardCoin : Script
{
    void Update() => Turn(0, 120 * Time.Delta, 0);

    void OnTriggerEnter(Entity other)
    {
        if (other.Get<YardWalker>() is not { } walker) return;
        walker.coins++;
        Destroy();
    }
}

/// <summary>A gate that slides open when the plate in front of it is stepped on. Only "open" is saved: the rest follows from it.</summary>
public class YardGate : Script
{
    [Saved] public bool open;
    public float height = 2.2f;

    float _shut;

    void Start() => _shut = Position.Y;

    // Coming back from a save, it is already where it belongs instead of sliding there.
    void OnLoaded() => Position = Position with { Y = open ? _shut - height : _shut };

    void Update() => Position = Position with { Y = Maths.MoveTowards(Position.Y, open ? _shut - height : _shut, 2.5f * Time.Delta) };
}

public class YardPlate : Script
{
    [Tooltip("What it opens")] public YardGate gate;

    void OnTriggerEnter(Entity other)
    {
        if (other.Get<YardWalker>() != null) gate.open = true;
    }
}
