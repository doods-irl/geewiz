#nullable disable
using System;
using System.Linq;
using System.Numerics;
using Geewiz;

/// <summary>A card for the Card Demo: it hits, guards, or deals more cards. {Damage} in its text is the number below.</summary>
public class FightCard : CardInfo
{
    [Min(0)] public int Damage;
    [Min(0)] public int Guard;
    [Min(0)] public int Draws;

    /// <summary>It hits everyone.</summary>
    public bool All;

    public override void Played(CardPlay play)
    {
        var fight = play.Player.Entity.Get<CardFight>();
        if (fight is null) return;
        foreach (var foe in fight.Foes.Where(f => All || f.Entity == play.Target).ToList()) if (Damage > 0) foe.Hurt(Damage);
        fight.guard += Guard;
        play.Player.Draw(Draws);
    }
}

/// <summary>A stand-in enemy for the Card Demo.</summary>
public class CardFoe : Script
{
    public int health = 24;
    public int strength = 6;
    public Entity label;
    float shake, start;

    void Start() => start = Transform.Position.X;

    public void Hurt(int by)
    {
        health = Math.Max(0, health - by);
        shake = .4f;
        if (health == 0) Destroy(Entity);
    }

    void Update()
    {
        shake = MathF.Max(0, shake - Time.Delta);
        Transform.Position = Transform.Position with { X = start + MathF.Sin(shake * 60) * shake * .3f };
        var aimed = Get<CardTarget>().AimedBy != null;
        Get<MeshRenderer>().Color = aimed ? new(1, .45f, .3f, 1) : new(.42f, .36f, .5f, 1);
        if (label?.Get<UIText>() is { } text) text.Text = $"{health}  <color=#ff8a70>hits for {strength}</color>";
    }

    void OnDestroy() { if (label?.Get<UIText>() is { } text) text.Text = "beaten"; }
}

/// <summary>Runs the Card Demo's fight: the foes hit when the turn ends, and a win offers three cards to add to the deck.</summary>
public class CardFight : Script
{
    public Entity energy, status, endTurn, drawCount, discardCount;
    public Entity rewards;
    public int health = 40;
    public int guard;
    float wait;
    bool won;

    public CardFoe[] Foes => Entity.Scene.All().Where(e => e.IsActiveInHierarchy()).Select(e => e.Get<CardFoe>()).Where(f => f != null && f.health > 0).ToArray();

    CardPlayer player;

    void Start() => player = Get<CardPlayer>();

    void Update()
    {
        energy.Get<UIText>().Text = $"{player.Energy}/{player.EnergyEachTurn}";
        drawCount.Get<UIText>().Text = player.Draws.Count.ToString();
        discardCount.Get<UIText>().Text = player.Discards.Count.ToString();
        status.Get<UIText>().Text = health <= 0 ? "Beaten. Stop and play to try again." : won ? "You won! Click a card to add it to the deck." : $"Health {health}" + (guard > 0 ? $"   Guard {guard}" : "");
        var button = endTurn.Get<UIButton>();
        button.Interactable = player.IsTurn && !player.IsDealing;
        if (!won && Foes.Length == 0) Win();
        if (won) { Reward(); return; }
        if (button.Clicked || button.Interactable && Input.Pressed(Key.E)) { player.EndTurn(); wait = .9f; }
        if (player.Turn == 0 || player.IsTurn || health <= 0 || (wait -= Time.Delta) > 0) return;
        var hit = Foes.Sum(f => f.strength);
        health = Math.Max(0, health - Math.Max(0, hit - guard));
        guard = 0;
        if (health > 0) player.StartTurn();
    }

    void Win()
    {
        won = true;
        player.EndTurn();
        rewards.Active = true;
        var offers = CardLibrary.Offer(3, CardLibrary.All.OfType<FightCard>());
        var cards = rewards.Children.Select(c => c.Get<PlayingCard>()).ToArray();
        for (var i = 0; i < cards.Length; i++) if (i < offers.Count) cards[i].Info = offers[i];
        rewards.Get<CardFlip>().Go();                       // dealt face down, then turned over one after another
    }

    void Reward()
    {
        if (!Input.MousePressed(0)) return;
        var ray = Camera.Main.ScreenPointToRay(Input.MousePosition);
        foreach (var card in rewards.Children.Select(c => c.Get<PlayingCard>()).ToArray())
        {
            var to = Vector3.Normalize(card.Entity.Transform.WorldPosition() - ray.Origin);
            if (!card.FaceUp || card.IsFlipping || Vector3.Dot(to, ray.Direction) < .992f) continue;
            player.Draws.Gain(card.Info, now: true);
            foreach (var other in rewards.Children.Select(c => c.Get<PlayingCard>()).ToArray()) if (other != card) other.Burn();
            player.Draws.Put(card);
            return;
        }
    }
}
