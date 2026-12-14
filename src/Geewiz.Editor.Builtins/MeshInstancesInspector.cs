namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="MeshInstances"/>: how the copies are scattered, and how many there are and how many are in view.</summary>
public static class MeshInstancesInspector
{
    [ComponentInspector(typeof(MeshInstances))]
    public static void Draw(Gui gui, IEditorContext editor, MeshInstances field, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(MeshInstances)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, field, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        if (field.Entity?.Get<MeshRenderer>() is null)
            gui.Callout("This draws the object's MeshRenderer once for every copy, and the object has none: add a MeshRenderer and pick the shape and shader there.", TextTone.Warning);

        Field(nameof(MeshInstances.Scatter), "Scatter Count copies over the area. Off: only the copies a script adds");
        if (field.Scatter)
        {
            Field(nameof(MeshInstances.Count), "How many copies", 0, 200_000);
            Field(nameof(MeshInstances.Seed), "The same seed and settings always give the same field");
            Field(nameof(MeshInstances.Area), "Width and depth of the area the copies are scattered over, centred on this object, in metres", 1, 100_000);
            Field(nameof(MeshInstances.MinScale), "The smallest size a copy gets", 0.01f, 100);
            Field(nameof(MeshInstances.MaxScale), "The largest size a copy gets", 0.01f, 100);
            Field(nameof(MeshInstances.RandomYaw), "Turn each copy a random way round");
            Field(nameof(MeshInstances.Tilt), "How far, in degrees, each copy may lean in a random direction", 0, 90);
            Field(nameof(MeshInstances.OnTerrain), "Stand the copies on the terrain under them");
            if (field.OnTerrain)
            {
                Field(nameof(MeshInstances.AlignToSlope), "Tip each copy to the slope it stands on");
                Field(nameof(MeshInstances.MaxSlope), "The steepest ground, in degrees, a copy may stand on", 0, 90);
            }
            Field(nameof(MeshInstances.GroundOffset), "How far above (or below) the ground, or this object, each copy sits", -10, 10);
        }
        Field(nameof(MeshInstances.DrawDistance), "Copies further than this from the camera aren't drawn (0: no limit)", 0, 100_000);
        members.Draw(gui, editor, field, all[nameof(MeshInstances.Levels)]);
        gui.Tooltip("Coarser meshes for copies further from the camera: from Distance metres, a copy uses a simplified mesh with Detail of the triangles (or a lower-detail Model you give). A mesh too small to simplify has none");

        var drawn = editor.PlayMode.State != PlayState.Editing || field.DrawnLast > 0 ? $" · {field.DrawnLast:N0} drawn last frame" : "";
        gui.Text($"{field.InstanceCount:N0} copies in {field.CellCount:N0} cells{drawn}", TextTone.Muted);
        var meshes = field.LevelMeshes;
        if (meshes.Count > 1)
        {
            var share = field.DrawnByLevel.Length == meshes.Count ? string.Join(" / ", field.DrawnByLevel.Select(c => c.ToString("N0"))) : "";
            gui.Text($"{meshes.Count} levels: {string.Join(" / ", meshes.Select(m => m.TriangleCount.ToString("N0")))} triangles" + (share.Length > 0 ? $" · drawn {share}" : ""), TextTone.Muted);
            if (field.TrianglesLast > 0) gui.Text($"{field.TrianglesLast:N0} triangles last frame", TextTone.Muted);
        }
        if (gui.Button("Scatter Again##instances")) { field.Rebuild(); editor.Scenes.MarkDirty(); }
        gui.Tooltip("Scatters again at once (after editing the terrain under the copies)");
        gui.Paragraph("Draws this object's MeshRenderer once per copy, in one draw call, and only those in view. The object's own mesh isn't drawn. Copies don't take part in ink outlines, ambient occlusion or screen-space reflections.", TextTone.Muted);
    }
}
