namespace Geewiz.Editor.Builtins;

/// <summary>Character Movement's Inspector: its settings, what it needs beside it, and what it is doing while the game runs.</summary>
public static class CharacterMovementInspector
{
    [ComponentInspector(typeof(CharacterMovement))]
    public static void Draw(Gui gui, IEditorContext editor, CharacterMovement moves, MemberEditor members)
    {
        var entity = moves.Entity!;
        if (entity.Get<CharacterController>() is not { } controller)
        {
            gui.Callout("It needs a Character Controller beside it to walk with.", TextTone.Warning);
            if (gui.Button("Add Character Controller##movement")) editor.Scenes.AddComponent(entity, new CharacterController());
        }
        else if (moves.CanCrouch && moves.CrouchHeight >= controller.Height)
            gui.Callout("Crouch Height is as tall as the character stands, so crouching does nothing.", TextTone.Warning);

        if (editor.PlayMode.State != PlayState.Editing)
        {
            var breath = moves.State == MoveState.Diving && !float.IsInfinity(moves.BreathLeft) ? $" · {moves.BreathLeft:0} s of breath" : "";
            gui.Text($"{Texts.Humanize(moves.State.ToString())} for {moves.StateTime:0.0} s · {moves.Speed:0.0} m/s{breath}", TextTone.Muted);
        }
        foreach (var member in ReflectionInspector.Members(typeof(CharacterMovement))) members.Draw(gui, editor, moves, member);
        gui.Paragraph("An Animator on it, or under it, is told Speed, VerticalSpeed, ClimbSpeed, Grounded, MoveState, and a tick named after each state (Crouching, Hanging, OnLadder…), for those its controller has.", TextTone.Muted);
        gui.Paragraph("From a script: Go(way, run) each frame, Jump(), Crouch(), LetGo(); State says what it's doing.", TextTone.Muted);
    }
}
