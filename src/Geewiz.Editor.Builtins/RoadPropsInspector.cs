namespace Geewiz.Editor.Builtins;

/// <summary>The Inspector for <see cref="RoadProps"/>: the layers of props along the road (add a preset or edit the list), the chosen layer's material, and a count of what there is.</summary>
public static class RoadPropsInspector
{
    [ThreadStatic] static int _layer;

    [ComponentInspector(typeof(RoadProps))]
    public static void Draw(Gui gui, IEditorContext editor, RoadProps props, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(RoadProps)).ToDictionary(m => m.Name);
        if (props.Entity?.Get<Road>() is null)
            gui.Paragraph("Props stand along the Road on this object: add one (Add Component > Road), or put this component on the road's object.", TextTone.Warning);

        // Presets: each adds a layer set up for that kind of prop.
        gui.Text("Add:", TextTone.Muted);
        foreach (var (kind, label, tip) in new[]
        {
            (RoadPropKind.LampPost, "Lamp Posts", "Street lamps on both sides, alternating"),
            (RoadPropKind.GuardRail, "Guard Rails", "A continuous guard rail on both sides"),
            (RoadPropKind.Sign, "Signs", "Road signs now and then on the right"),
            (RoadPropKind.Bollard, "Bollards", "Short posts along both edges"),
            (RoadPropKind.Custom, "Custom", "Any shape or model you choose, scattered along the road with some variety"),
        })
        {
            if (gui.Button($"{label}##addprop{kind}")) Add(editor, props, RoadPropLayer.Preset(kind));
            gui.Tooltip(tip);
        }

        if (props.Layers.Count == 0) gui.Callout("No layers yet: add one with the buttons above.", TextTone.Warning);

        // The list: reorder, remove, and every setting of each layer.
        members.Draw(gui, editor, props, all[nameof(RoadProps.Layers)]);

        // The chosen layer's material (its colour and shader).
        if (props.Layers.Count > 0)
        {
            _layer = Math.Clamp(_layer, 0, props.Layers.Count - 1);
            if (props.Layers.Count > 1)
            {
                var chosen = _layer;
                if (gui.Dropdown("Material of##roadprops", ref chosen, props.Layers.Select(l => l.Name).ToList())) _layer = chosen;
            }
            var layer = props.Layers[_layer];
            if (gui.Section($"{layer.Name}: material", defaultOpen: true))
            {
                using var indent = gui.Indent();
                MeshRendererInspector.DrawSettings(gui, editor, layer, members, null);
            }
        }

        var counts = Enumerable.Range(0, props.Layers.Count).Select(i => $"{props.Layers[i].Name} {props.Count(i):N0}");
        gui.Text(props.Total == 0 ? "No props yet" : $"{props.Total:N0} props · " + string.Join(" · ", counts) + (props.DrawnLast > 0 ? $" · {props.DrawnLast:N0} drawn" : ""), TextTone.Muted);
        gui.Paragraph("Props stand beyond the road's shoulder (Offset), turn to run with it, and are left out near junctions and the ends, on other roads, and on steep ground. They follow the road, the junctions and the terrain when those change, and are drawn instanced with shadows.", TextTone.Muted);
    }

    static void Add(IEditorContext editor, RoadProps props, RoadPropLayer layer)
    {
        editor.Undo.Execute($"Add {layer.Name}", () => { props.Layers.Add(layer); props.Rebuild(); editor.Scenes.MarkDirty(); }, () => { props.Layers.Remove(layer); props.Rebuild(); editor.Scenes.MarkDirty(); });
    }
}
