using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspectors of cards, piles, hands and card players, and the menu items that make them.</summary>
public static class CardInspectors
{
    static void Members<T>(Gui gui, IEditorContext editor, T component, MemberEditor members) where T : Component
    {
        foreach (var member in ReflectionInspector.Members(typeof(T))) members.Draw(gui, editor, component, member);
    }

    /// <summary>Cards are drawn by a Mesh Renderer with the Card shader: says what's missing, with a button that puts it right.</summary>
    static void Drawn(Gui gui, IEditorContext editor, Entity entity)
    {
        var renderer = entity.Get<MeshRenderer>();
        if (renderer is null)
        {
            gui.Callout("Nothing draws it: it needs a Mesh Renderer beside it with the Card shader.", TextTone.Warning);
            if (gui.Button("Add Mesh Renderer##cards")) editor.Scenes.AddComponent(entity, new MeshRenderer { Shader = "Card" });
        }
        else if (renderer.Shader != "Card")
            gui.Callout($"The Mesh Renderer uses the {renderer.Shader} shader. Choose Card there to see the card's two sides.", TextTone.Warning);
    }

    [ComponentInspector(typeof(PlayingCard))]
    public static void Draw(Gui gui, IEditorContext editor, PlayingCard card, MemberEditor members)
    {
        Drawn(gui, editor, card.Entity!);
        if (card.Info is null) gui.Callout(CardLibrary.All.Count == 0 ? "The project has no cards yet: Project panel > New Data Asset > Card Info." : "Choose what is written on it in Info.", TextTone.Muted);
        if (editor.PlayMode.State != PlayState.Editing)
        {
            if (gui.Button("Flip##card")) card.Flip();
            gui.SameLine();
            if (gui.Button("Burn##card")) card.Burn();
        }
        Members(gui, editor, card, members);
        gui.Paragraph("From a script: Flip(), Show(faceUp), ChangeTo(info), GoTo(place, turn), Burn(). Scripts on it hear OnFlipped().", TextTone.Muted);
    }

    [ComponentInspector(typeof(CardPile))]
    public static void Draw(Gui gui, IEditorContext editor, CardPile pile, MemberEditor members)
    {
        Drawn(gui, editor, pile.Entity!);
        if (editor.PlayMode.State != PlayState.Editing) gui.Text($"{pile.Count} cards · top: {pile.Top?.Info.Title ?? "none"}", TextTone.Muted);
        else gui.Text($"Starts with {pile.List.Sum(c => c.Count)} cards", TextTone.Muted);
        foreach (var problem in pile.Deck?.Problems() ?? []) gui.Callout(problem, TextTone.Warning);
        Members(gui, editor, pile, members);
        gui.Paragraph("From a script: Draw(), Put(card), Shuffle(), Peek(3), Gain(info), Lose(info). Scripts on it hear OnPileChanged().", TextTone.Muted);
    }

    [ComponentInspector(typeof(CardHand))]
    public static void Draw(Gui gui, IEditorContext editor, CardHand hand, MemberEditor members)
    {
        var playing = editor.PlayMode.State != PlayState.Editing;
        if (playing) gui.Text($"{hand.Count} cards{(hand.Hovered?.Info is { } over ? $" · pointing at {over.Title}" : "")}", TextTone.Muted);
        else gui.Text("Cards put under this object show the fan as you change it.", TextTone.Muted);
        Members(gui, editor, hand, members);
        if (!playing) hand.ArrangeNow();
        gui.Paragraph("From a script: Take(card), Release(card), Sort(…). Scripts on it hear OnCardPlayed(CardPlay), OnCardHovered(PlayingCard) and OnHandChanged().", TextTone.Muted);
    }

    [ComponentInspector(typeof(CardPlayer))]
    public static void Draw(Gui gui, IEditorContext editor, CardPlayer player, MemberEditor members)
    {
        if (player.Hand is null) gui.Callout("Choose the Hand its cards go in.", TextTone.Warning);
        if (player.DrawPile is null) gui.Callout("Choose the Draw Pile its cards come from.", TextTone.Warning);
        if (editor.PlayMode.State != PlayState.Editing)
        {
            gui.Text($"Turn {player.Turn} · {player.Energy} energy · {(player.IsTurn ? "playing" : "waiting")}", TextTone.Muted);
            if (gui.Button("Start Turn##cards")) player.StartTurn();
            gui.SameLine();
            if (gui.Button("End Turn##cards")) player.EndTurn();
            gui.SameLine();
            if (gui.Button("Draw##cards")) player.Draw();
        }
        Members(gui, editor, player, members);
        gui.Paragraph("What a card does goes in a class of its own: public class Attack : CardInfo { public int Damage = 6; public override void Played(CardPlay play) { … } }", TextTone.Muted);
    }

    // ---------------------------------------------------------------- making them

    static MeshRenderer Look() => new() { Shader = "Card" };
    static readonly Vector3 Lying = new(-90, 0, 0);

    [MenuItem("GameObject/Cards/Card", Order = 140)] static void CardItem(IEditorContext editor) => CreateCard(editor);
    [MenuItem("GameObject/Cards/Card Pile", Order = 141)] static void PileItem(IEditorContext editor) => CreatePile(editor);
    [MenuItem("GameObject/Cards/Card Hand", Order = 142)] static void HandItem(IEditorContext editor) => CreateHand(editor);
    [MenuItem("GameObject/Cards/Card Table", Order = 143)] static void TableItem(IEditorContext editor) => CreateTable(editor);

    static CardInfo? Some(int i) => CardLibrary.All is { Count: > 0 } all ? all[i % all.Count] : null;

    /// <summary>A card that turns over when it's clicked.</summary>
    public static Entity CreateCard(IEditorContext editor) =>
        SceneCommands.Create(editor, "Card", e => { e.Add(Look()); e.Add(new PlayingCard { Info = Some(0) }); e.Add(new CardFlip()); });

    /// <summary>A pile lying down, with two of every card in the project.</summary>
    public static Entity CreatePile(IEditorContext editor) =>
        SceneCommands.Create(editor, "Card Pile", e => { e.Transform.Rotation = Lying; e.Add(Look()); e.Add(new CardPile { StartsWith = Few() }); });

    static List<CardCount> Few() => [.. CardLibrary.All.Take(20).Select(c => new CardCount { Card = c, Count = 2 })];

    /// <summary>A hand in front of the scene's camera, with five cards in it to show the fan.</summary>
    public static Entity CreateHand(IEditorContext editor, bool cards = true)
    {
        var eyes = Camera.MainIn(editor.Scenes.Active)?.Entity;
        var hand = editor.Scenes.CreateEntity("Card Hand", eyes, e =>
        {
            e.Transform.Position = eyes is null ? new(0, 1, 0) : new(0, -1.25f, -3.2f);
            e.Add(new CardHand());
        });
        for (var i = 0; cards && i < 5; i++)
        {
            var n = i;
            editor.Scenes.CreateEntity($"Card {i + 1}", hand, e => { e.Add(Look()); e.Add(new PlayingCard { Info = Some(n) }); });
        }
        hand.Get<CardHand>()!.ArrangeNow();
        editor.Selection.Select(hand);
        return hand;
    }

    /// <summary>Everything a player needs: a draw pile, a discard pile, a hand, and the Card Player that ties them together.</summary>
    public static Entity CreateTable(IEditorContext editor)
    {
        var hand = CreateHand(editor, cards: false);
        var table = SceneCommands.Create(editor, "Card Table", _ => { });
        Entity Pile(string name, float x, Action<CardPile> set) => editor.Scenes.CreateEntity(name, table, e =>
        {
            (e.Transform.Position, e.Transform.Rotation) = (new(x, 0, 0), Lying);
            e.Add(Look());
            var pile = new CardPile();
            set(pile);
            e.Add(pile);
        });
        var draw = Pile("Draw Pile", -1.8f, p => p.StartsWith = Few());
        var discard = Pile("Discard Pile", 1.8f, p => (p.FaceUp, p.Mess, p.Shuffled) = (true, 5, false));
        editor.Scenes.AddComponent(table, new CardPlayer { DrawPile = draw, DiscardPile = discard, Hand = hand });
        editor.Selection.Select(table);
        return table;
    }
}
