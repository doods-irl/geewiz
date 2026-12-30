using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The vertex block of a shader, the scene's wind, and the Foliage shader that sways in it.</summary>
public class WindTests
{
    const string Source = """
        shader "Sway"
        properties {
            color Color = #ffffff
            float Amount = 1  range 0..2
            texture Mask = white
        }
        vertex {
            Position += Wind(WorldPosition, LocalPosition.y) * Amount;
        }
        surface { return Color; }
        """;

    [Fact]
    public void AVertexBlock_IsReadWithItsLine_AndAShaderWithoutOneHasNone()
    {
        var shader = Shaders.Parse(Source, "Sway");
        Assert.Null(shader.Error);
        Assert.Contains("Wind(WorldPosition", shader.Vertex);
        Assert.Equal(7, shader.VertexLine);                       // the line of its opening brace, as for surface

        var plain = Shaders.Find("Lit")!;
        Assert.Equal("", plain.Vertex);
        Assert.Equal(Shaders.VertexSource, Shaders.VertexSourceFor(plain));      // exactly the shared one
    }

    [Fact]
    public void TheGeneratedVertexShader_HasTheHookTheWindThePropertiesAndTexturesToReadAtAMipLevel()
    {
        var glsl = Shaders.VertexSourceFor(Shaders.Parse(Source, "Sway"));
        Assert.Contains("void vertex()", glsl);
        Assert.Contains("vec3 Wind(vec3 worldPosition, float bend)", glsl);
        Assert.Contains("uniform float p_Amount;", glsl);
        Assert.Contains("uniform vec4 p_Color;", glsl);
        Assert.Contains("uniform sampler2D t_Mask;", glsl);                      // a texture can be read here, at a level (there are no screen derivatives in a vertex shader)
        Assert.Contains("vec4 SampleLod_Mask(vec2 uv, float level)", glsl);
        Assert.Contains("#line 7", glsl);                                         // errors point at the file
        Assert.Contains("layout(location = 4) in mat4 aWorld;", glsl);            // instanced copies work with it
        Assert.True(glsl.IndexOf("vertex();", StringComparison.Ordinal) < glsl.IndexOf("gl_Position = uViewProjection", StringComparison.Ordinal)); // the hook runs before the vertex is placed
    }

    [Fact]
    public void AVertexBlocksOwnNames_CantBeProperties_ButMayBeInAShaderWithoutOne()
    {
        var clash = Shaders.Parse("shader \"A\"\nproperties { float Scale = 1 }\nvertex { Position.y += Scale; }\nsurface { return vec4(1.0); }", "A");
        Assert.Contains("Scale is a variable in the vertex block", clash.Error);
        Assert.Null(Shaders.Parse("shader \"B\"\nproperties { float Scale = 1 }\nsurface { return vec4(Scale); }", "B").Error);
    }

    [Fact]
    public void FoliageIsBuiltIn_AndSwaysInTheWind()
    {
        var foliage = Shaders.Find("Foliage")!;
        Assert.Null(foliage.Error);
        Assert.Equal(ShaderCull.Off, foliage.Cull);
        Assert.Contains("Wind(", foliage.Vertex);
        Assert.NotNull(foliage.Find("Sway"));
        Assert.NotNull(foliage.Find("Height"));
    }

    [Fact]
    public void TheWindDirection_IsAUnitVector_TowardsMinusZAtZeroDegrees()
    {
        var environment = new EnvironmentSettings { WindDirection = 0 };
        Assert.Equal(new Vector3(0, 0, -1), environment.WindVector());
        environment.WindDirection = 90;
        var east = environment.WindVector();
        Assert.Equal(1f, east.X, 4);
        Assert.Equal(0f, east.Z, 4);
        environment.WindDirection = 37;
        Assert.Equal(1f, environment.WindVector().Length(), 4);
    }

    [Fact]
    public void TheWindSettings_SurviveSavingTheScene()
    {
        var scene = new Scene { Name = "Windy" };
        scene.Environment.WindStrength = 1.7f;
        scene.Environment.WindGustiness = 0.2f;
        scene.Environment.WindDirection = 135;
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).Environment;
        Assert.Equal((1.7f, 0.2f, 135f), (loaded.WindStrength, loaded.WindGustiness, loaded.WindDirection));
    }

    [Fact]
    public void EveryFrame_CarriesTheScenesWind_ToTheShaders()
    {
        var scene = new Scene { Name = "Windy" };
        scene.Environment.WindStrength = 2;
        scene.Environment.WindGustiness = 0.9f;
        scene.Environment.WindSpeed = 12;
        scene.Environment.WindDirection = 90;
        var entity = new Entity { Name = "Bush" };
        entity.Add(new MeshRenderer { Shader = "Foliage" });
        entity.Transform.Position = new Vector3(0, 0, -5);
        scene.Attach(entity, null);
        var context = new RecordingContext();
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 2, 5), new Vector3(0, 0, -5), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);
        SceneRenderer.Render(context, scene, new SceneView(view, new Vector4(0, 0, 0, 1)));
        var wind = Assert.NotNull(context.LastView.Wind);
        Assert.Equal((2f, 0.9f, 12f), (wind.Strength, wind.Gustiness, wind.Speed));
        Assert.Equal(1f, wind.Direction.X, 4);
    }

    [Fact]
    public void TheEnvironmentPanel_HasAWindPage()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        var panel = editor.Panels.Open("geewiz.environment");
        var gui = new FakeGui { Pages = { ["environment"] = "Wind" } };
        panel.OnGui(gui);
        var names = gui.ItemIds.Select(i => i.Split('/').Last()).ToList();
        Assert.Contains("Wind Strength", names);
        Assert.Contains("Wind Gustiness", names);
        Assert.Contains("Wind Direction", names);
    }
}
