#nullable disable
using System;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>The Card Run demo's map: what happens at the stops that aren't fights. (Fights go to their scene by themselves.)</summary>
public class RunRoad : Script
{
    public RunMap map;
    public Entity choice, says, health;
    public CardInfo[] gifts = Array.Empty<CardInfo>();
    const float Most = 60;

    void Start()
    {
        if (map.HasBegun && !map.IsAtTheEnd) Say(map.Been.Count == 0 ? "Choose where to start." : "Where next?");
        else if (map.IsAtTheEnd) Say("You reached the end of the road! Press New Run to go again.");
        else NewRun();
    }

    // The New Run button calls it.
    public void NewRun()
    {
        map.Begin();
        KeptDecks.Set("run", KeptDecks.Has("my deck") ? KeptDecks.Get("my deck") : choice.Get<UICardChoice>().StartsAs.Cards);
        CardBattle.KeepHealth("run", Most);
        Say("Choose where to start.");
    }

    // And My Deck this one.
    public void ShowDeck() => choice.Get<UICardChoice>().Open(CardChoiceFor.Look);

    void OnStopChosen(RunStop stop)
    {
        var cards = choice.Get<UICardChoice>();
        switch (stop.Kind.Title)
        {
            case "Rest":
                CardBattle.KeepHealth("run", MathF.Min(Most, Health + 18));
                Say("You rest, and feel better. Work on a card while the fire burns.");
                cards.Open(CardChoiceFor.Upgrade);
                break;
            case "Shop":
                Say("The trader will take a card off your hands.");
                cards.Open(CardChoiceFor.Remove);
                break;
            case "Chance":
                if (stop.Seed % 3 == 0)
                {
                    CardBattle.KeepHealth("run", Health - 6);
                    Say("The bridge gives way! You lose 6 health.");
                }
                else
                {
                    Say("Somebody left a pack by the road.");
                    cards.Open(CardChoiceFor.Reward);
                }
                break;
        }
    }

    float Health => CardBattle.KeptHealth("run") ?? Most;
    void Say(string text) => says.Get<UIText>().Text = text;
    void Update() => health.Get<UIText>().Text = $"<color=#ff7a70>{Health:0}</color> / {Most:0} health     {KeptDecks.Get("run").Sum(c => c.Count)} cards";
}

/// <summary>The Card Run demo's battle: the foes that belong to the stop, a card for winning, and back to the map.</summary>
public class RunBattle : Script
{
    public RunMap map;
    public Entity easy, hard, last, choice, says;
    float back = -1;

    void Start()
    {
        var kind = map.HasBegun && map.Here != null ? map.Here.Kind.Title : "Fight";
        easy.Active = kind == "Fight";
        hard.Active = kind == "Hard Fight";
        last.Active = kind == "Last Foe";
        // Which of the easy ones depends on the stop, so it is the same if the player comes back to it.
        if (!easy.Active || map.Here == null) return;
        var groups = easy.Children.ToArray();
        for (var i = 0; i < groups.Length; i++) groups[i].Active = i == map.Here.Seed % groups.Length;
    }

    void OnBattleWon()
    {
        if (map.IsAtTheEnd) { Say("The road is yours!"); back = 3; }
        else choice.Get<UICardChoice>().Open(CardChoiceFor.Reward);        // which goes back to the map by itself
    }

    void OnBattleLost()
    {
        Say("Beaten. Back to the start of the road…");
        map.End();
        back = 3;
    }

    void Say(string text) => says.Get<UIText>().Text = text;

    void Update()
    {
        if (back > 0 && (back -= Time.Delta) <= 0) Game.LoadScene("Card Run");
    }
}
