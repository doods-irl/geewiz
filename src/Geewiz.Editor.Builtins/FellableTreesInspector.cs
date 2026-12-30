namespace Geewiz.Editor.Builtins;

/// <summary>Turns felling on for trees where they are edited, and says what the settings come to for real trees and cars.</summary>
public static class FellableTreesInspector
{
    [ComponentInspector(typeof(FellableTrees))]
    public static void Draw(Gui gui, IEditorContext editor, FellableTrees trees, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(FellableTrees)).ToDictionary(m => m.Name);
        void Field(string name, string tip) { members.Draw(gui, editor, trees, all[name]); gui.Tooltip(tip); }
        var entity = trees.Entity;
        var painted = entity?.SelfAndDescendants().SelectMany(e => e.Components).ToList() ?? [];
        var count = painted.OfType<Tree>().Count() + painted.OfType<PaintedInstances>().Sum(p => p.Items.Items.Count(i => (uint)i.Brush < p.Palette.Count && !string.IsNullOrEmpty(p.Palette[i.Brush].Tree)));
        if (count == 0) gui.Callout("There are no trees on this object or under it. Put this on a forest, a tree, or the terrain they belong to.", TextTone.Warning);
        else gui.Text($"{count:N0} tree{(count == 1 ? "" : "s")} can be felled while the game runs.", TextTone.Muted);
        Field(nameof(FellableTrees.Strength), "The damage it takes to cut through a trunk 30 cm thick. One twice as thick takes four times as much. A Bullet does its Damage; scripts call FellableTrees.Chop");
        gui.Text($"A 20 cm trunk takes {trees.Strength * .444f:0} damage, a 60 cm one {trees.Strength * 4:0}.", TextTone.Muted);
        Field(nameof(FellableTrees.CanBeKnockedOver), "Heavy bodies break the trees they run into");
        if (trees.CanBeKnockedOver)
        {
            Field(nameof(FellableTrees.BreakingMomentum), "Kilograms times metres a second that breaks a trunk 30 cm thick");
            gui.Text($"A 1,200 kg car breaks a 30 cm trunk at {trees.BreakingMomentum / 1200 * 3.6f:0} km/h.", TextTone.Muted);
        }
        Field(nameof(FellableTrees.LeaveStump), "Leave the foot of the trunk in the ground");
        if (trees.LeaveStump) Field(nameof(FellableTrees.StumpHeight), "How high it is cut, in metres");
        Field(nameof(FellableTrees.Topple), "How fast it starts to tip, in degrees a second; gravity does the rest");
        Field(nameof(FellableTrees.FallenFor), "Seconds a fallen tree lies there (0: for good)");
    }

    /// <summary>A checkbox that puts a <see cref="FellableTrees"/> on an object or takes it off (or says which object above it has one).</summary>
    public static void Toggle(Gui gui, IEditorContext editor, Entity? entity)
    {
        if (entity is null) return;
        var own = entity.Get<FellableTrees>();
        if (own is null && FellableTrees.Over(entity) is { Entity: { } above })
        {
            gui.Text($"Can be felled: set on {above.Name}.", TextTone.Muted);
            return;
        }
        var on = own is not null;
        if (gui.Toggle("Can Be Felled", ref on))
        {
            if (on) editor.Scenes.AddComponent(entity, new FellableTrees());
            else editor.Scenes.RemoveComponent(entity, own!);
        }
        gui.Tooltip("While the game runs these trees are solid, can be cut down by bullets and scripts, and are knocked over by heavy bodies. Its settings are on the Fellable Trees component");
    }
}
