using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>The Game Feel Demo: plays each thing's Feedback in turn. Click one to play it yourself, and press F to see the same without any feel.</summary>
public class FeelShow : Script
{
    [Range(0.3f, 5), Tooltip("Seconds between one and the next")] public float every = 1.3f;
    [Tooltip("Seconds without a click before it goes on by itself")] public float restAfterClick = 5;

    List<Feedback> _all = new();
    bool _feel = true;
    float _next = 0.6f;
    int _turn;

    void Start()
    {
        _all = Find("Things").Children.Select(e => e.Get<Feedback>()).Where(f => f != null).ToList();
        Say("Click anything");
    }

    void Update()
    {
        if (Input.Pressed(Key.F))
        {
            _feel = !_feel;
            foreach (var feedback in _all) { feedback.Stop(); feedback.Enabled = _feel; }
            Say(_feel ? "Feel on" : "Feel off");
        }
        if (Input.MousePressed(0) && !Input.PointerOverUI && Physics.Raycast(Camera.Main.ScreenPointToRay(Input.MousePosition), out var hit) && hit.Entity.Get<Feedback>() is { } clicked)
        {
            Hit(clicked, hit.Point);
            _next = restAfterClick;
        }
        // Real time, so the slow motion doesn't hold up the next one.
        if ((_next -= Time.UnscaledDelta) > 0) return;
        _next = every;
        var thing = _all[_turn++ % _all.Count];
        Hit(thing, thing.Entity.Transform.Position + new Vector3(0, 0.3f, 0.6f));
    }

    // One call does all of it: how strong, where, and what the number says.
    void Hit(Feedback feedback, Vector3 where)
    {
        var name = feedback.Entity.Name;
        Say(name);
        if (name == "Hit") feedback.Play(at: where, text: Random.Shared.Next(8, 20).ToString());
        else if (name == "Heavy Hit") feedback.Play(at: where, text: Random.Shared.Next(80, 200) + "!");
        else feedback.Play();
    }

    void Say(string what) => Find("Now").Get<UIText>().Text = what;
}
