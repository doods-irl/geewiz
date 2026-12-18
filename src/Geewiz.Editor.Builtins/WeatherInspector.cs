namespace Geewiz.Editor.Builtins;

/// <summary>Show only inputs used by the selected weather model.</summary>
public static class WeatherInspector
{
    internal static string ModeName(Weather w) => !w.Procedural ? "Uniform" : w.Simulated ? "Atmosphere" : "Storm cells";
    static readonly string[] Modes=["Uniform","Storm cells","Atmosphere"];

    [ComponentInspector(typeof(Weather))]
    public static void Draw(Gui gui,IEditorContext editor,Weather weather,MemberEditor members)
    {
        var fields=ReflectionInspector.Members(typeof(Weather)).ToDictionary(m=>m.Name);
        void Field(string key,float? low=null,float? high=null) =>
            members.Draw(gui,editor,weather,fields[key],min:low,max:high);
        var scene=weather.Entity?.Scene;
        var director=scene==null ? null : EnvironmentDirector.Of(scene);
        if (scene!=null && Weather.Of(scene)!=weather)
            gui.Paragraph("Only the first enabled Weather in the active hierarchy runs.",TextTone.Warning);
        bool directed=director is { ControlWeather:true } && EnvironmentPreset.Find(director.Preset)!=null;
        if (directed) gui.Paragraph($"The director supplies rain and wind from {director!.Preset}. Its settings take priority at Play.",TextTone.Warning);
        int mode=Array.IndexOf(Modes,ModeName(weather));
        if (gui.Dropdown("Model",ref mode,Modes))
        {
            var before=(weather.Procedural,weather.Simulated);
            var after=(mode!=0,mode==2);
            if (before!=after) editor.Undo.Execute("Weather model",
                ()=>(weather.Procedural,weather.Simulated)=after,
                ()=>(weather.Procedural,weather.Simulated)=before);
        }
        bool air=weather.Procedural && weather.Simulated;
        if (!directed) Field(nameof(Weather.Preset));
        gui.Paragraph(!weather.Procedural ? "One forecast covers the entire scene." :
            air && !directed ? "Time and humidity drive cloud layers and rain. Preset selects the starting conditions." :
            "Storm cells travel with the wind. Rain varies by location.",TextTone.Muted);
        if (weather.Procedural) Field(nameof(Weather.Pace),0,100);
        if (!directed)
        {
            if (air) Field(nameof(Weather.HoursPerMinute),0,24);
            else
            {
                Field(nameof(Weather.TransitionSeconds),0,600);
                Field(nameof(Weather.Changing));
                if (weather.Changing) Field(nameof(Weather.HoldSeconds),1,600);
            }
        }
        if (weather.Procedural || weather.Changing && !directed) Field(nameof(Weather.Seed));
        gui.Heading("Ground response");
        Field(nameof(Weather.Wetness),0,1);
        Field(nameof(Weather.WettingRate),0,1);
        Field(nameof(Weather.DryingRate),0,1);
        gui.Heading("Rain");
        bool cameraRig=false;
        for (var node=Camera.MainIn(scene)?.Entity; node!=null; node=node.Parent)
            if (node==weather.Entity) cameraRig=true;
        if (cameraRig)
            gui.Paragraph("For rain that follows the camera, put Weather and its Particle System on a separate object outside the camera rig.",TextTone.Warning);
        if (weather.Entity?.Get<ParticleSystem>() is { } drops)
        {
            Field(nameof(Weather.RainDrops),0,10000);
            if (!drops.Enabled) gui.Paragraph("Enable the Particle System to see falling drops.",TextTone.Warning);
            if (!cameraRig) gui.Paragraph("This object follows the camera while it emits rain. Keep it separate from the camera and scenery.",TextTone.Muted);
        }
        else if (!cameraRig && weather.Entity is { } owner && editor.PlayMode.State==PlayState.Editing)
        {
            gui.Paragraph("Wet surfaces work without particles. Adding rain makes this object follow the camera during Play.",TextTone.Muted);
            if (gui.Button("Add rain particles"))
            {
                var rain=new ParticleSystem();
                rain.ApplyPreset(ParticlePreset.Rain);
                rain.Rate=0;
                editor.Scenes.AddComponent(owner,rain);
            }
        }
        if (gui.Button("Open Environment")) editor.Panels.Open("geewiz.environment");
    }
}
