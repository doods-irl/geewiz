// Hud: the Physics Playground's on-screen controls. It sits on the Canvas.
// The Reset button calls ResetPlayer() here (set on the button: Target = Canvas, Method = ResetPlayer).

Entity player;      // set in the Inspector
[Hide] Vector3 start;

void Start()
{
    if (player != null) start = player.Transform.Position;
}

void Update()
{
    if (Find("Gravity")?.Get<UISlider>() is { Changed: true } gravity)
    {
        Physics.Gravity = new Vector3(0, -gravity.Value, 0);
        if (Find("Gravity Label")?.Get<UIText>() is { } label) label.Text = $"Gravity: {gravity.Value:0.0}";
    }
    if (Find("Slow Motion")?.Get<UIToggle>() is { Changed: true } slow) Time.Scale = slow.IsOn ? 0.3f : 1f;
}

void ResetPlayer()
{
    if (player == null) return;
    player.Transform.Position = start;
    player.Get<Rigidbody>().Velocity = Vector3.Zero;
    Log("Player reset.");
}
