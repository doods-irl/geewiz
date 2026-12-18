#nullable disable
#pragma warning disable CS0649 // fields set by the Inspector and scene files
using System.ComponentModel;

namespace Geewiz;

/// <summary>
/// Plays a <c>.dialogue</c> file through UI: each line typed out in a Text (with the speaker's name in another, or in bold before the line), the choices on
/// buttons under a Layout Group, and the Jump action (or a click) to move on, finishing the typing first if it's still going. Commands in the dialogue call
/// [DialogueCommand] methods on the scene's scripts. Scripts can start it (<see cref="Begin"/>), listen to its <see cref="Conversation"/>, or check
/// <see cref="IsTalking"/>.
/// </summary>
[Description("Plays a .dialogue file with UI: lines typed out in a Text, the speaker's name, choices as buttons. Jump (or a click) moves on.")]
public sealed class DialogueBox : Script
{
    [Tooltip("The dialogue file, e.g. Assets/Dialogue/Intro.dialogue")]
    [Required("Which .dialogue file to play.")]
    string file = "";

    [Tooltip("The node to start at (empty: Start, or the file's first node)")]
    string startNode = "Start";

    bool startOnPlay = true;

    [Header("UI")]
    [Required("A UI Text to show the lines in.")]
    [Tooltip("A UI Text for the lines")]
    Entity lineText;

    [Tooltip("A UI Text for who's speaking. Without one, the name is shown in bold before the line.")]
    Entity speakerText;

    [Tooltip("A Layout Group with a UI Button for each choice there can be at once (extra buttons are hidden)")]
    Entity choices;

    [Tooltip("Shown while a conversation runs and hidden when it ends (the box's background, say)")]
    Entity panel;

    [Header("Feel")]
    [Range(0, 120), Tooltip("Letters a second (0: whole lines at once)")]
    float lettersPerSecond = 40;

    [Tooltip("The input action that moves on")]
    string continueAction = "Jump";

    [Tooltip("A click (the Fire action) also moves on")]
    bool clickToContinue = true;

    [Tooltip("Choices whose <<if>> fails are shown greyed out, rather than not at all")]
    bool showUnavailableChoices;

    [NonSerialized] Conversation conversation;
    [NonSerialized] bool justChose;

    /// <summary>The conversation running (or last run), to read or listen to.</summary>
    public Conversation Conversation => conversation;

    public bool IsTalking => conversation is { IsDone: false };

    void Start()
    {
        Show(false);
        if (startOnPlay) Begin();
    }

    /// <summary>Starts the file again at <paramref name="node"/> (or the box's start node).</summary>
    public void Begin(string node = null)
    {
        if (Dialogue.Load(file) is not { } dialogue)
        {
            Warn($"{Entity?.Name}: there's no dialogue file \"{file}\".");
            return;
        }
        conversation?.Stop();
        conversation = new Conversation(dialogue, Entity?.Scene);
        conversation.LineStarted += ShowLine;
        conversation.OptionsShown += ShowChoices;
        conversation.Ended += () => Show(false);
        Show(true);
        ShowChoices(null);
        conversation.Start(string.IsNullOrWhiteSpace(node) ? string.IsNullOrWhiteSpace(startNode) ? null : startNode : node);
    }

    /// <summary>Ends the conversation now.</summary>
    public void End() => conversation?.Stop();

    void Update()
    {
        if (conversation is not { IsDone: false }) return;
        conversation.Tick(Time.Delta);
        if (conversation.Options is { } options)
        {
            var buttons = Buttons();
            var shown = 0;
            for (int i = 0; i < options.Count && shown < buttons.Count; i++)
            {
                if (!options[i].IsAvailable && !showUnavailableChoices) continue;
                if (buttons[shown++].Clicked && options[i].IsAvailable)
                {
                    justChose = true;
                    conversation.Choose(i);
                    if (conversation.Options is null) ShowChoices(null);
                    return;
                }
            }
            return;
        }
        if (conversation.Line is null) return;
        // (The click that picked a choice isn't also a click to move on.)
        var pressed = Input.Pressed(continueAction) || clickToContinue && Input.Pressed("Fire");
        if (justChose) { justChose = false; return; }
        if (!pressed) return;
        if (lineText?.Get<UIText>() is { IsRevealing: true } typing) typing.FinishReveal();
        else conversation.Continue();
    }

    void ShowLine(DialogueLine line)
    {
        var name = speakerText?.Get<UIText>();
        if (name is not null)
        {
            name.Text = line.Speaker ?? "";
            if (speakerText is { } s) s.Active = line.Speaker is not null;
        }
        if (lineText?.Get<UIText>() is { } text)
        {
            text.RevealSpeed = lettersPerSecond;
            text.Text = name is null && line.Speaker is not null ? $"<b>{line.Speaker}:</b> {line.Text}" : line.Text;
            text.RestartReveal();
        }
        ShowChoices(null);
    }

    void ShowChoices(IReadOnlyList<DialogueOption> options)
    {
        var buttons = Buttons();
        if (choices is { } group) group.Active = options is not null;
        var shown = 0;
        if (options is not null)
        {
            foreach (var option in options)
            {
                if (!option.IsAvailable && !showUnavailableChoices) continue;
                if (shown >= buttons.Count)
                {
                    Warn($"{Entity?.Name}: {options.Count} choices but only {buttons.Count} buttons under \"{choices?.Name}\"; add more.");
                    break;
                }
                buttons[shown].Text = option.Text;
                buttons[shown].Interactable = option.IsAvailable;
                buttons[shown].Entity!.Active = true;
                shown++;
            }
            // The last line stays up while choosing, fully typed.
            if (lineText?.Get<UIText>() is { IsRevealing: true } typing) typing.FinishReveal();
        }
        for (int i = shown; i < buttons.Count; i++) buttons[i].Entity!.Active = false;
    }

    List<UIButton> Buttons() =>
        choices is null ? [] : [.. choices.Children.Select(c => c.Get<UIButton>()).Where(b => b is not null)];

    void Show(bool talking)
    {
        if (panel is not null) panel.Active = talking;
        if (!talking)
        {
            if (lineText?.Get<UIText>() is { } text) text.Text = "";
            if (speakerText?.Get<UIText>() is { } name) name.Text = "";
            ShowChoices(null);
        }
    }

    static void Warn(string message) => Geewiz.Core.Log.Warning(message);
}
