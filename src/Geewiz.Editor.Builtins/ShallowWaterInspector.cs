namespace Geewiz.Editor.Builtins;

public static class ShallowWaterInspector
{
    [ComponentInspector(typeof(ShallowWater))]
    public static void Draw(Gui gui, IEditorContext editor, ShallowWater water, MemberEditor members)
    {
        if (water.JoinRiver) RiverBakeControls.Draw(gui, editor, water);
        var fields = ReflectionInspector.Members(typeof(ShallowWater)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, water, fields[name], min: min, max: max);
            gui.Tooltip(tip);
        }
        Field(nameof(water.JoinRiver), "Bake local flow around obstacles. Centre this object over a river.");
        Field(nameof(water.Size), "Width and length in metres along world X and Z. Put the edges in straight reaches.");
        Field(nameof(water.CellSize), "Metres per cell. Halving this can cost eight times as much.", .1f, 20);
        Field(nameof(water.Roughness), "Bed friction. Start around 0.03 for earth.", 0, .2f);
        Field(nameof(water.Spring), "Additional source or drain at the centre in cubic metres per second.");
        if (water.JoinRiver)
        {
            if (!water.RiverConnected)
                gui.Paragraph("Centre this patch on a River and bake. Use one patch per river. Include dry ground on both banks for flooding.", TextTone.Muted);
            Field(nameof(water.FloodRise), "Peak rise at incoming edges during a three-second flood pulse. Zero records steady inflow.", 0, 3);
            Field(nameof(water.LoopPlayback), "Repeat the six-second recording. Leave off to hold the final flood state.");
            Field(nameof(water.SettlingSpeed), "Settling velocity in metres per second in calm water.", 0, .2f);
            Field(nameof(water.BackgroundSilt), "Additional incoming sediment by volume. Zero uses only the river load.", 0, .05f);
            if (water.RiverConnected && water.BakedFlow == null)
            {
                gui.Text($"Stored water {water.Volume:0.0} m³ · Peak speed {water.FastestFlow:0.00} m/s");
                gui.Text($"Suspended {water.SuspendedVolume:0.000} m³ · Deposited {water.DepositedVolume:0.000} m³");
            }
        }
        else
        {
            Field(nameof(water.FillLevel), "Initial water level relative to this object.");
            Field(nameof(water.OpenEdges), "Allow water to leave the patch.");
            Field(nameof(water.JoinSea), "Use the sea level where the patch meets a water surface.");
            Field(nameof(water.FoamFrom), "Speed where foam starts forming in metres per second.");
            Field(nameof(water.ShallowColor), "Colour of thin water.");
            Field(nameof(water.DeepColor), "Colour of deep water.");
        }
        Field(nameof(water.FoamSeconds), "Foam lifetime in seconds.", .1f, 15);
    }
}
