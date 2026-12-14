using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Shader graphs: their file, how nodes become a shader, and the mistakes it catches.</summary>
public class ShaderGraphTests
{
    static ShaderGraphNode Node(ShaderGraph graph, string id, string type, params (string Key, string Value)[] settings)
    {
        var node = new ShaderGraphNode { Id = id, Type = type };
        foreach (var (k, v) in settings) node.Settings[k] = v;
        graph.Nodes.Add(node);
        return node;
    }

    static void Link(ShaderGraph graph, string from, string fromPort, string to, string toPort) => graph.Links.Add(new ShaderGraphLink(from, fromPort, to, toPort));

    static Shader Read(ShaderGraph graph) => Shaders.FromGraph(graph.ToJson(), "Test", "Assets/Test.shadergraph");

    [Fact]
    public void TheStarter_IsAColourPropertyIntoALitSurface_AndReadsAsAShader()
    {
        var shader = Read(ShaderGraph.Starter("Plain"));
        Assert.Null(shader.Error);
        Assert.Equal("Plain", shader.Name);
        Assert.Equal(ShaderPropertyKind.Color, shader.Find("Color")!.Kind);
        Assert.Contains("PBR(", shader.Surface);
        Assert.True(shader.UsesReflections);
    }

    [Fact]
    public void AFileRoundTrips()
    {
        var graph = ShaderGraph.Starter();
        graph.Nodes[0].Position = new Vector2(-300, 40);
        var again = ShaderGraph.Parse(graph.ToJson());
        Assert.Equal(graph.ToJson(), again.ToJson());
        Assert.Equal(new Vector2(-300, 40), again.Nodes[0].Position);
    }

    [Fact]
    public void Nodes_BecomeGlsl_WithTypesWidenedAndPropertiesDeclaredOnce()
    {
        var graph = new ShaderGraph { Name = "Lava" };
        Node(graph, "surface", "Surface", ("lighting", "Simple"));
        Node(graph, "tex", "TextureProperty", ("name", "Rock"));
        Node(graph, "pan", "Panner");
        Node(graph, "noise", "Noise", ("octaves", "3"));
        Node(graph, "hot", "ColorProperty", ("name", "Hot"), ("value", "#ff6020ff"));
        Node(graph, "hot2", "ColorProperty", ("name", "Hot"));              // the same property twice: one setting
        Node(graph, "mix", "Lerp");
        Node(graph, "glow", "Multiply");
        Link(graph, "pan", "out", "noise", "uv");
        Link(graph, "tex", "rgb", "mix", "a");
        Link(graph, "hot", "rgb", "mix", "b");
        Link(graph, "noise", "out", "mix", "t");
        Link(graph, "mix", "out", "surface", "color");
        Link(graph, "hot2", "rgb", "glow", "a");                            // vec3 × an unjoined number: the number spreads
        Link(graph, "noise", "out", "glow", "b");
        Link(graph, "glow", "out", "surface", "emission");

        var (text, problems) = graph.Compile();
        Assert.Empty(problems);
        Assert.Single(text.Split('\n'), l => l.Trim().StartsWith("color Hot"));
        Assert.Contains("texture Rock = white", text);
        Assert.Contains("Sample_Rock(", text);
        Assert.Contains("Lit(", text);
        Assert.Contains("vec3 n_mix_out = mix(", text);
        Assert.Contains("vec3(n_noise_out)", text);                        // the float widened to the vec3 it is mixed with
        var shader = Read(graph);
        Assert.Null(shader.Error);
        Assert.Equal(2, shader.Properties.Count);
    }

    [Fact]
    public void VertexOffset_MakesAVertexBlock_ButTexturesCantMoveVertices()
    {
        var graph = ShaderGraph.Starter();
        Node(graph, "wind", "Wind");
        Link(graph, "wind", "out", "surface", "offset");
        var (text, problems) = graph.Compile();
        Assert.Empty(problems);
        Assert.Contains("vertex {", text);
        Assert.Contains("Position += n_wind_out;", text);
        Assert.Null(Read(graph).Error);

        Node(graph, "fresnel", "Fresnel");
        graph.Links.RemoveAll(l => l.ToPort == "offset");
        Link(graph, "fresnel", "out", "surface", "offset");
        var (_, wrong) = graph.Compile();
        Assert.Contains(wrong, p => p.Node == "fresnel");
        Assert.NotNull(Read(graph).Error);
    }

    [Fact]
    public void Mistakes_AreNamed_OnTheirNodes()
    {
        var loop = ShaderGraph.Starter();
        Node(loop, "a", "Add");
        Node(loop, "b", "Add");
        Link(loop, "a", "out", "b", "a");
        Link(loop, "b", "out", "a", "a");
        Link(loop, "b", "out", "surface", "metallic");
        Assert.Contains(loop.Compile().Problems, p => p.Message.Contains("comes back round"));

        var badName = ShaderGraph.Starter();
        badName.Nodes[0].Settings["name"] = "2 colours";
        Assert.Contains(badName.Compile().Problems, p => p.Node == "color");

        Assert.Contains(new ShaderGraph().Compile().Problems, p => p.Node is null && p.Message.Contains("Surface"));
    }

    [Fact]
    public void TypedInValues_StandForUnjoinedInputs_AndTheSurfaceSettingsBecomeOptions()
    {
        var graph = ShaderGraph.Starter();
        var surface = graph.Node("surface")!;
        surface.Settings["in.smoothness"] = "0.9";
        surface.Settings["blend"] = "Transparent";
        surface.Settings["cull"] = "Off";
        surface.Settings["alphaClip"] = "0.3";
        var (text, problems) = graph.Compile();
        Assert.Empty(problems);
        Assert.Contains("0.9", text);
        Assert.Contains("options { blend transparent  cull off }", text);
        Assert.Contains("discard", text);
        var shader = Read(graph);
        Assert.Equal((ShaderBlend.Transparent, ShaderCull.Off), (shader.Blend, shader.Cull));
    }

    [Fact]
    public void Conversions_FollowTheUsualRules()
    {
        Assert.Equal("vec3(x)", ShaderGraph.Convert("x", GraphValue.Float, GraphValue.Vector3));
        Assert.Equal("(v).xy", ShaderGraph.Convert("v", GraphValue.Vector4, GraphValue.Vector2));
        Assert.Equal("vec4(v, 1.0)", ShaderGraph.Convert("v", GraphValue.Vector3, GraphValue.Vector4));
        Assert.Equal("(v).x", ShaderGraph.Convert("v", GraphValue.Vector3, GraphValue.Float));
    }
}
