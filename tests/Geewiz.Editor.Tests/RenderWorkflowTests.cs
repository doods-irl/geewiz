using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

[Collection("Sea")]
public class RenderWorkflowTests
{
    [Fact]
    public void PostEffectsBelongToTheRenderingCamera()
    {
        var scene=new Scene();
        var other=scene.Create("Preview");
        other.Add(new Camera { PhysicalLens=true });
        scene.Create("Game").Add(new Camera { Priority=10 });
        Assert.Null(PostSettings.Blend(scene,Vector3.Zero).Lens);
        Assert.NotNull(PostSettings.Blend(scene,Vector3.Zero,Antialiasing.None,other.Id).Lens);
    }

    [Fact]
    public void DirectorReleasesRainAndPreservesCloudLayers()
    {
        var scene=new Scene();
        var weather=new Weather { Procedural=true, Simulated=false };
        scene.Create("Weather").Add(weather);
        var director=new EnvironmentDirector { Preset="Heavy Rainfall" };
        scene.Create("Director").Add(director);
        director.Step(.1f);
        Weather.StepAll(scene,.1f);
        Assert.True(weather.Storms!.SteadyRain>0);
        Assert.Equal(.8f,scene.Environment.CloudMiddle);
        director.ControlWeather=false;
        Weather.StepAll(scene,.1f);
        Assert.Null(weather.Override);
        Assert.Null(weather.Storms!.Overcast);
        Assert.Equal(0,weather.Storms.SteadyRain);
        weather.Simulated=true;
        Weather.StepAll(scene,.1f);
        Assert.Equal(13,scene.Environment.TimeOfDay);
        Assert.Equal(450,scene.Environment.CloudBase);
        weather.Enabled=false;
        Weather.StepAll(scene,.1f);
        Assert.Null(scene.Environment.Storms);
        Assert.Null(scene.Environment.CloudDrift);
    }

    [Fact]
    public void RainCannotMoveItsOwnCameraRig()
    {
        var scene=new Scene();
        var rig=scene.Create("Rig");
        rig.Add(new ParticleSystem());
        rig.Add(new Weather());
        scene.Create("Camera",rig).Add(new Camera());
        Weather.StepAll(scene,.1f);
        Assert.Equal(Vector3.Zero,rig.Transform.WorldPosition());
    }

    [Fact]
    public void OutdoorPresetUndoesAndRoundTrips()
    {
        var editor=new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly,"Standard");
        var scene=editor.Scenes.Active;
        scene.Environment.PhysicalSkyLight=false;
        editor.Panels.Open("geewiz.environment").OnGui(new FakeGui { Click={"Outdoor"} });
        Assert.True(scene.Environment.PhysicalSkyLight);
        editor.Undo.Undo();
        Assert.False(scene.Environment.PhysicalSkyLight);
        editor.Undo.Redo();
        var loaded=SceneFile.Deserialize(SceneFile.Serialize(scene)).Environment;
        Assert.True(loaded.PhysicalSkyLight && loaded.SkyViewLut && loaded.AerialPerspectiveLut);
    }

    [Fact]
    public void InspectorChangesUndoAndPreviewLeavesWeatherAlone()
    {
        var editor=new EditorContext();
        var scene=editor.Scenes.Active;
        var weather=new Weather { Procedural=true,Simulated=true };
        var owner=scene.Create("Rain");
        owner.Add(weather);
        WeatherInspector.Draw(new FakeGui { DropdownChoice={["Model"]=0} },editor,weather,new MemberEditor());
        Assert.False(weather.Procedural);
        editor.Undo.Undo();
        Assert.True(weather.Procedural && weather.Simulated);
        WeatherInspector.Draw(new FakeGui { Click={"Add rain particles"} },editor,weather,new MemberEditor());
        Assert.NotNull(owner.Get<ParticleSystem>());
        editor.Undo.Undo();
        Assert.Null(owner.Get<ParticleSystem>());
        var director=new EnvironmentDirector { Preset="Heavy Rainfall" };
        scene.Create("Director").Add(director);
        EnvironmentDirectorInspector.Draw(new FakeGui { Click={"Show in Scene"} },editor,director,new MemberEditor());
        Assert.Equal(450,scene.Environment.CloudBase);
        Assert.Null(weather.Override);
        Assert.Null(director.Current);
    }
}
