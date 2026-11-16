// Scripts in a subfolder compile into their own assembly ("Editor.Tools"), so a mistake here
// doesn't stop the scripts in other folders from loading.

public static class DiceCommands
{
    [MenuItem("Tools/Dice/Roll d6", Shortcut = "Cmd+Shift+D")]
    static void RollD6() => Log.Info($"Rolled a d6: {Random.Shared.Next(1, 7)}");

    [MenuItem("Tools/Dice/Roll d20")]
    static void RollD20() => Log.Info($"Rolled a d20: {Random.Shared.Next(1, 21)}");
}
