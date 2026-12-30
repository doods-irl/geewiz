#nullable disable
using System.Numerics;
using System.Linq;
using Geewiz;

/// <summary>The 2D Demo's rules, on the hero: coins are picked up, springs throw it up, and falling in the water puts it back on the last firm ground.</summary>
public class CoinHunt : Script
{
    public UIText label;
    public int coins;
    int _all;
    Vector3 _safe;
    float _saved;

    void Start()
    {
        _safe = Transform.Position;
        _all = Entity.Scene.WithTag("Coin").Count();
        Say();
    }

    void Say() { if (label != null) label.Text = $"{coins} / {_all} coins   ·   A D run, Space jumps (twice), Shift dashes, S + Space drops down"; }

    void OnTriggerEnter(Entity other)
    {
        if (other.HasTag("Coin")) { coins++; Destroy(other); Say(); }
        else if (other.HasTag("Spring")) Entity.Get<PlatformerMovement>().Throw(new Vector2(Entity.Get<PlatformerMovement>().Velocity.X, 26));
        else if (other.HasTag("Water")) { Transform.Position = _safe; Entity.Get<PlatformerMovement>().Velocity = default; }
    }

    void Update()
    {
        var move = Entity.Get<PlatformerMovement>();
        _saved += Time.Delta;
        if (move.IsGrounded && move.Platform == null && _saved > .5f) { _safe = Transform.Position; _saved = 0; }
    }
}
