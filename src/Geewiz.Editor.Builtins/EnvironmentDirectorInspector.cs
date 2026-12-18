namespace Geewiz.Editor.Builtins;

/// <summary>The Environment Director: a preset to pick (each described), how long changes take, what it is in charge of, and a button to see the look now.</summary>
public static class EnvironmentDirectorInspector
{
    [ComponentInspector(typeof(EnvironmentDirector))]
    public static void Draw(Gui gui, IEditorContext editor, EnvironmentDirector director, MemberEditor members)
    {
        var fields = ReflectionInspector.Members(typeof(EnvironmentDirector)).ToDictionary(m => m.Name);
        var available = EnvironmentPreset.Available();
        var index = available.ToList().FindIndex(p => string.Equals(p, director.Preset, StringComparison.OrdinalIgnoreCase));
        if (index<0)
        {
            index=available.Count;
            available=[..available,director.Preset];
        }
        if (gui.Dropdown("Preset", ref index, [.. available.Select(Shaders.DisplayName)]) && available[index] != director.Preset)
        {
            var (before, after) = (director.Preset, available[index]);
            editor.Undo.Execute("Environment Preset", () => { director.Preset = after; editor.Scenes.MarkDirty(); }, () => { director.Preset = before; editor.Scenes.MarkDirty(); });
        }
        gui.Tooltip("The look to have. While the game runs, a new preset blends in over the transition time");
        if (EnvironmentPreset.Find(director.Preset) is { } preset)
        {
            if (preset.Description.Length > 0) gui.Paragraph(preset.Description, TextTone.Muted);
        }
        else gui.Callout($"There's no preset called \"{director.Preset}\".", TextTone.Warning);

        members.Draw(gui, editor, director, fields[nameof(EnvironmentDirector.TransitionSeconds)], min: 0, max: 600);
        gui.Tooltip("Seconds a change of preset takes to blend in (0: at once)");
        gui.Heading("In charge of");
        members.Draw(gui, editor, director, fields[nameof(EnvironmentDirector.ControlTimeOfDay)]);
        members.Draw(gui, editor, director, fields[nameof(EnvironmentDirector.ControlClouds)]);
        members.Draw(gui, editor, director, fields[nameof(EnvironmentDirector.ControlWeather)]);
        gui.Tooltip("Rain and wind. With a Weather component on the scene, its rain falls and wets things; without one, only the wind is set");
        members.Draw(gui, editor, director, fields[nameof(EnvironmentDirector.ControlAir)]);
        gui.Tooltip("Haze, and mist lying close to the ground");

        if (editor.PlayMode.State == PlayState.Editing && director.Entity?.Scene is { } scene && EnvironmentPreset.Find(director.Preset) is { } preview && gui.Button("Show in Scene"))
        {
            var environment = scene.Environment;
            var props = typeof(EnvironmentSettings).GetProperties().Where(p => p.CanRead && p.CanWrite).ToArray();
            object?[] Snap() => [.. props.Select(p => p.GetValue(environment))];
            void Put(object?[] values) { for (var i = 0; i < props.Length; i++) props[i].SetValue(environment, values[i]); editor.Scenes.MarkDirty(); }
            var before = Snap();
            // Preview only persistent scene settings. Applying a live director here
            // also mutates Weather.Override and the director's transition history.
            preview.ApplyTo(scene,director.ControlTimeOfDay,director.ControlClouds,false,director.ControlAir);
            if (director.ControlWeather)
            {
                environment.WindStrength=MathF.Max(preview.Wind,0);
                environment.WindGustiness=Math.Clamp(preview.Gustiness,0,1);
            }
            var after = Snap();
            editor.Undo.Record(new UndoableAction("Show Environment Preset", () => Put(after), () => Put(before)));
            editor.Scenes.MarkDirty();
        }
        gui.Tooltip("Set the scene's surroundings to this preset now, to see it while editing (undoable). While the game runs it is applied by itself");
        gui.Paragraph("From a script: Get<EnvironmentDirector>().Play(\"Heavy Rainfall\", 30) blends to it over 30 seconds. Presets are built in or .environment files in Assets.", TextTone.Muted);
    }
}
