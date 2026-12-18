// DialogueStage: commands for the Dialogue Demo's conversation (Assets/Dialogue/Welcome.dialogue).
// <<hop Logo 1.2>> in a dialogue calls Hop with the object named Logo and 1.2. It returns a routine,
// so the conversation waits until the hop has landed before it carries on.

[DialogueCommand("hop")]
async Routine Hop(Entity what, float height = 1)
{
    var start = what.Transform.Position;
    for (float t = 0; t < 1; t += Time.Delta / 0.6f)
    {
        what.Transform.Position = start + Vector3.Up * height * 4 * t * (1 - t);
        await Wait.Frame();
    }
    what.Transform.Position = start;
}
