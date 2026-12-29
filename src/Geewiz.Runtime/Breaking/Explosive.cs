using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>What sets an <see cref="Explosive"/> off.</summary>
public enum ExplodeWhen
{
    /// <summary>The <see cref="Breakable"/> on the same object breaks: a barrel.</summary>
    Broken,
    /// <summary>It touches something, or something touches it: a rocket, a mine.</summary>
    Touched,
    /// <summary>By itself, when its fuse has burnt down: a grenade.</summary>
    AfterItsFuse,
    /// <summary>A script or a graph calls <see cref="Explosive.Explode"/>.</summary>
    Told,
}

/// <summary>Something that blows up: it breaks what is breakable round it, throws bodies about and can set off others like it. For an explosion with no object, call <see cref="Breaking.Explode"/>.</summary>
public sealed class Explosive : Component
{
    public ExplodeWhen When { get; set; } = ExplodeWhen.Broken;

    /// <summary>Seconds from being set off to the bang. A little makes a row of barrels go off one after another.</summary>
    [Min(0)] public float Fuse { get; set; } = 0.12f;

    /// <summary>How far it reaches, in metres.</summary>
    [Min(0.1f)] public float Radius { get; set; } = 4;

    /// <summary>What it does to things right beside it, fading to nothing at the edge.</summary>
    [Min(0)] public float Damage { get; set; } = 150;

    /// <summary>The speed it gives ten kilograms right beside it, in metres a second. Heavier things move less.</summary>
    [Min(0)] public float Push { get; set; } = 12;

    /// <summary>A burst of fire.</summary>
    public bool ShowFire { get; set; } = true;

    public string Sound { get; set; } = "";

    bool _lit, _gone;

    /// <summary>It has been set off.</summary>
    [JsonIgnore, Hide] public bool IsLit => _lit;

    /// <summary>Sets it off (after its fuse).</summary>
    public void Explode()
    {
        if (Entity?.Scene is { } scene) Light(BreakState.Of(scene));
    }

    internal void Light(BreakState state)
    {
        if (_lit || Entity is not { } entity) return;
        _lit = true;
        state.Light(this, entity.Transform.WorldPosition(), Fuse);
    }

    internal void Step(BreakState state) { if (When == ExplodeWhen.AfterItsFuse) Light(state); }

    internal void GoOff(Vector3 at)
    {
        if (_gone) return;
        _gone = true;
        if (Sound.Length > 0) Audio.PlayOneShot(Sound, at);
        var entity = Entity;
        if (entity?.Scene is not null && entity.IsActiveInHierarchy())
        {
            // It goes with the bang: in pieces, if it comes in pieces.
            if (entity.Get<Breakable>() is { Enabled: true, IsBroken: false } whole)
                whole.Hurt(new Blow { Point = at, Amount = whole.Strength * 10, Radius = Radius, Burst = Push });
            else { entity.Active = false; ScriptRunner.QueueDestroy(entity); }
        }
        Breaking.Explode(at, Radius, Damage, Push, ShowFire, entity);
    }
}
