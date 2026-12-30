namespace Geewiz;

/// <summary>Tells a character's Animator what it is doing: Speed, VerticalSpeed, ClimbSpeed, MoveState, Grounded, and a tick for each <see cref="MoveState"/>, whichever of them its controller has.</summary>
internal static class MoveTelling
{
    static readonly MoveState[] States = Enum.GetValues<MoveState>();
    static readonly string[] Names = [.. States.Select(s => s.ToString())];

    public static void Tell(Animator? animator, MoveState state, float speed, float vertical, float climb)
    {
        if (animator?.Loaded is not { } controller) return;
        void Number(string name, float value) { if (controller.ParamIndex(name) >= 0) animator.SetFloat(name, value); }
        void Tick(string name, bool value) { if (controller.ParamIndex(name) >= 0) animator.SetBool(name, value); }
        Number("Speed", speed);
        Number("VerticalSpeed", vertical);
        Number("ClimbSpeed", climb);
        Number("MoveState", (int)state);
        Tick("Grounded", state is MoveState.Walking or MoveState.Crouching or MoveState.Sliding);
        for (var i = 0; i < States.Length; i++) Tick(Names[i], state == States[i]);
    }
}
