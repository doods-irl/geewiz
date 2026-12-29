using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Builtins;

internal static class RiverBakeControls
{
    sealed class Controls
    {
        public string? Message;
        public float Time, Scale = 1;
    }
    static readonly ConditionalWeakTable<Scene, Controls> States = new();

    public static void Draw(Gui gui, IEditorContext editor, Component component, InspectorPage page = default)
    {
        if (editor.IsPlayer || editor.PlayMode.IsPlaying || component.Entity?.Scene is not { } scene) return;
        var state = States.GetOrCreateValue(scene);
        if (!page.Section(gui, "River authoring")) return;
        gui.Paragraph("Bake the active rivers and runoff on a copy of this scene. Save the scene to keep the result. Bake again after changing the course, rocks or terrain.", TextTone.Muted);
        void Bake(bool clear, bool erosion)
        {
            try
            {
                var changes = RiverBake.Build(scene, clear);
                void Set(bool use)
                {
                    if (erosion) changes.ApplyErosion(use);
                    changes.Apply(use);
                    editor.Scenes.MarkDirty();
                }
                editor.Undo.Execute(clear ? "Clear river bake" : erosion ? "Apply watershed erosion" : "Bake rivers",
                    () => Set(true), () => Set(false));
                state.Time = 0;
                state.Message = null;
            }
            catch (InvalidOperationException error) { state.Message = error.Message; }
        }
        if (gui.Button("Bake rivers##riverBake")) Bake(false, false);
        if (gui.Button("Clear baked rivers##clearRiverBake")) Bake(true, false);
        if (component is Watershed { UpdateTerrain: true })
        {
            gui.Paragraph("Apply writes heights on every active watershed with Update Terrain enabled. Undo restores the previous ground.", TextTone.Warning);
            if (gui.Button("Apply erosion and bake##applyRiverBed")) Bake(false, true);
        }
        if (component is ShallowWater { JoinRiver: true, BakedFlow: { } frames } patch)
        {
            gui.Text($"{frames.Count} samples · {frames.Frames.Length/1024} KiB · Final deposit {frames.Deposited:0.000000} m³");
            if (gui.Slider("Preview seconds##localFrame", ref state.Time, 0, (frames.Count-1)/12f))
                patch.Preview(state.Time);
            if (gui.Button(patch.ShowDeposits ? "Show water##deposits" : "Show sediment##deposits"))
                patch.ShowDeposits = !patch.ShowDeposits;
            gui.Tooltip("Gold shows accumulated sediment on the local bed. This overlay is editor only.");
            gui.Slider("Deposit multiplier##localScale", ref state.Scale, 1, 1000);
            gui.Tooltip("Exaggerate thin layers for art direction. A value of one preserves the measured thickness.");
            if (gui.Button("Apply final deposits to terrain##stamp"))
            {
                var land = scene.Active<Terrain>().FirstOrDefault(t => t.Enabled && t.Contains(frames.Centre));
                if (land == null) state.Message = "Place the patch over a terrain.";
                else
                {
                    var before = land.Capture();
                    if (patch.StampDeposits(land, state.Scale))
                    {
                        var after = land.Capture();
                        void Restore(TerrainState value) { land.Restore(value); editor.Scenes.MarkDirty(); }
                        editor.Undo.Record(new UndoableAction("Stamp river sediment", () => Restore(after), () => Restore(before)));
                        editor.Scenes.MarkDirty();
                        state.Message = null;
                    }
                    else state.Message = "No height changed. Check terrain spacing, sediment input and deposit multiplier.";
                }
            }
        }
        if (state.Message != null) gui.Paragraph(state.Message, TextTone.Warning);
    }
}
