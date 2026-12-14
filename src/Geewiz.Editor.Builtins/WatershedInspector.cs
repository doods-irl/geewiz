namespace Geewiz.Editor.Builtins;

public static class WatershedInspector
{
    [ComponentInspector(typeof(Watershed))]
    public static void Draw(Gui gui, IEditorContext editor, Watershed basin, MemberEditor members)
    {
        if (basin.Entity?.Get<Terrain>() == null)
            gui.Paragraph("Place Watershed on the same object as a Terrain.", TextTone.Warning);
        RiverBakeControls.Draw(gui, editor, basin);
        var fields = ReflectionInspector.Members(typeof(Watershed)).ToDictionary(m => m.Name);
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, basin, fields[name], min: min, max: max);
            gui.Tooltip(tip);
        }
        if (gui.Section("Rain and runoff"))
        {
            Field(nameof(Watershed.TargetCellSize), "Target spacing in metres. Large terrains use up to 129 samples per side. Changing spacing resets the budget.", 1, 100);
            if (basin.Resolution > 0) gui.Text($"Drainage grid {basin.Resolution} × {basin.Resolution}");
            Field(nameof(Watershed.UseWeather), "Read local storm cells or the scene Weather. Turn off for steady rainfall.");
            Field(nameof(Watershed.RainMmPerHour), "Millimetres per hour at full rain, or the steady rate when Weather is off.", 0, 1000);
            Field(nameof(Watershed.BakeSeconds), "Length of the weather sequence in seconds before recording the local water.", .25f, 600);
            Field(nameof(Watershed.TimeScale), "Catchment seconds per second of the bake. Zero pauses this watershed.", 0, 240);
            Field(nameof(Watershed.SoilCapacityMm), "How much rain the soil can store, in millimetres.", 0, 300);
            Field(nameof(Watershed.InfiltrationMmPerHour), "Maximum absorption in millimetres per hour.", 0, 200);
            Field(nameof(Watershed.DrainageHours), "How slowly stored water seeps back into the catchment, in hours.", 0.01f, 48);
        }
        if (gui.Section("Sediment and erosion"))
        {
            Field(nameof(Watershed.Erodibility), "How quickly moving water picks up sediment. Zero prevents new erosion.", 0, 10);
            Field(nameof(Watershed.MaxBedChange), "Maximum rise or fall of the bed in metres.", 0, 5);
            Field(nameof(Watershed.UpdateTerrain), "Include height edits in the bake copy. Apply erosion writes the result to the terrain. Off keeps height changes in the simulation only.");
        }
        if (basin.BakedRunoff != null) gui.Text($"Baked runoff map {basin.Map?.Width} × {basin.Map?.Height}");
        if (basin.Resolution == 0) return;
        gui.Text($"Water stored {basin.SurfaceVolume:0.0} m³ · Soil {basin.SoilVolume:0.0} m³");
        gui.Text($"Outlet {basin.OutletFlow:0.00} m³/s · Rivers {basin.ConnectedRivers}");
        gui.Text($"Eroded {basin.Eroded:0.00} m³ · Deposited {basin.Deposited:0.00} m³");
        gui.Text($"Suspended {basin.Suspended:0.00} m³ · Exported {basin.Exported:0.00} m³");
    }
}
