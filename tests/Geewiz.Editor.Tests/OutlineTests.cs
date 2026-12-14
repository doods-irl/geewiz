using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Records what the scene renderer asks to draw.</summary>
sealed class RecordingContext : IRenderContext
{
    public List<OutlineObject[]> Outlines { get; } = [];
    public int Meshes;
    public int Width => 800;
    public Vector2 Jitter;
    public Vector2 TemporalJitter(Guid camera) => Jitter;
    public int Height => 600;
    public Vector4 Cleared;
    public SkyOutput? Sky;
    public RenderView LastView;
    public void Clear(Vector4 color) => Cleared = color;
    public List<(int Lines, bool DepthTest)> LineBatches { get; } = [];
    public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection) => LineBatches.Add((vertices.Length / 2, true));
    public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection, bool depthTest) => LineBatches.Add((vertices.Length / 2, depthTest));
    public void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting) => Meshes++;
    public void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default) { Meshes++; LastView = view; }
    public List<(Mesh Mesh, int Count, Matrix4x4 First)> Instanced { get; } = [];
    public void DrawMeshInstanced(Mesh mesh, ReadOnlySpan<Matrix4x4> worlds, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default)
    {
        Instanced.Add((mesh, worlds.Length, worlds.Length > 0 ? worlds[0] : default));
        LastView = view;
    }
    public List<ShadowCaster> ShadowCasters { get; } = [];
    public ShadowView? LastShadow;
    public void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters) { LastShadow = shadow; ShadowCasters.AddRange(casters.ToArray()); }
    public void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters) { }
    public void DrawSky(in SkyView sky, Matrix4x4 viewProjection) => Sky = sky.Output;
    public void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects) => Outlines.Add(objects.ToArray());
    public PostSettings? Post;
    public RenderView PostView;
    public void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids) => (Post, PostView) = (settings, view);
    public List<(int Slot, Vector3 Position, int Resolution)> Captures { get; } = [];
    public List<ProbeUse> Probes { get; } = [];
    public bool Prepared;
    public int Resets;
    public bool KeepsHistory; // only the scene-switch test pretends to be a GPU that keeps pictures between frames
    public bool ResetHistory() { if (!KeepsHistory) return false; Resets++; return true; }
    public List<ParticleBatch> Particles { get; } = [];
    public void DrawParticles(ParticleBatch batch, in RenderView view) => Particles.Add(batch);
    public void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace)
    {
        Captures.Add((slot, position, resolution));
        // As the GPU would: once per direction. Each face here sees everything (a huge box), so tests count draws without caring which way a face looks.
        for (var face = 0; face < 6; face++) drawFace(Matrix4x4.CreateOrthographicOffCenter(-1e6f, 1e6f, -1e6f, 1e6f, -1e6f, 1e6f));
    }
    public void UseProbe(in ProbeUse probe) => Probes.Add(probe);
    public OutlineObject[] PreparedSolids = [];
    public void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings) { Prepared = true; PreparedSolids = solids.ToArray(); }
}

public class OutlineTests
{
    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    static Entity Add(Scene scene, string name, Entity? parent = null, params Component[] components)
    {
        var entity = new Entity { Name = name };
        foreach (var c in components) entity.Add(c);
        scene.Attach(entity, parent);
        return entity;
    }

    [Fact]
    public void NoOutlines_NoInkPass()
    {
        var scene = new Scene();
        Add(scene, "Cube", null, new MeshRenderer());
        var context = new RecordingContext();
        SceneRenderer.DrawMeshes(context, scene, View);
        Assert.Empty(context.Outlines);
        Assert.Equal(1, context.Meshes);
    }

    [Fact]
    public void Outlines_InkTheirObjectAndChildren_OthersOnlyHideLines()
    {
        var scene = new Scene();
        var outline = new Outline { Width = 3, Color = new Vector4(1, 0, 0, 1), CreaseAngle = 30, InnerLines = false };
        var head = Add(scene, "Head", null, outline);
        Add(scene, "Skull", head, new MeshRenderer { Shape = PrimitiveShape.Sphere });
        Add(scene, "Nose", head, new MeshRenderer { Shape = PrimitiveShape.Capsule });
        Add(scene, "Wall", null, new MeshRenderer());
        Add(scene, "Glass", null, new MeshRenderer { Shader = "Transparent" });

        var context = new RecordingContext();
        SceneRenderer.DrawMeshes(context, scene, View);
        var objects = Assert.Single(context.Outlines);
        Assert.Equal(3, objects.Length); // the see-through glass takes no part
        var (skull, nose, wall) = (objects[0], objects[1], objects[2]);
        Assert.Equal((3f, 1f, new Vector4(1, 0, 0, 1), 30f, false), (skull.Width, skull.Strength, skull.Color, skull.CreaseAngle, skull.InnerLines));
        Assert.Equal(skull.Id, nose.Id);  // one object to ink: lines between its parts only where they overlap
        Assert.Equal(0, wall.Strength);   // hides lines behind it, has none of its own
        Assert.NotEqual(wall.Id, skull.Id);

        outline.Enabled = false;
        context = new RecordingContext();
        SceneRenderer.DrawMeshes(context, scene, View);
        Assert.Empty(context.Outlines);
    }

    [Fact]
    public void OutlineSettings_Save()
    {
        var scene = new Scene();
        Add(scene, "Thing", null, new MeshRenderer { Shader = "Cel" }, new Outline { Width = 5, ThinWithDistance = false });
        var loaded = SceneFile.Deserialize(SceneFile.Serialize(scene)).Roots[0];
        Assert.Equal((5f, false), (loaded.Get<Outline>()!.Width, loaded.Get<Outline>()!.ThinWithDistance));
        Assert.Equal("Cel", loaded.Get<MeshRenderer>()!.Shader);
    }

    [Fact]
    public void ToonAndCel_DrawInkLines_FromTheirOwnSettings()
    {
        foreach (var name in new[] { "Toon", "Cel" })
        {
            var shader = Shaders.Find(name)!;
            Assert.True(shader.Outline, name);
            Assert.All(new[] { "OutlineColor", "OutlineWidth", "OutlineCrease", "OutlineInner" }, p => Assert.NotNull(shader.Find(p)));
        }
        Assert.False(Shaders.Find("Lit")!.Outline);

        var scene = new Scene();
        var ball = Add(scene, "Ball", null, new MeshRenderer { Shape = PrimitiveShape.Sphere, Shader = "Toon" });
        var flat = Add(scene, "Flat", null, new MeshRenderer { Shader = "Cel" }); // width 0: no lines
        flat.Get<MeshRenderer>()!.Set("OutlineWidth", new Vector4(0, 0, 0, 0), ShaderPropertyKind.Float);
        var plain = Add(scene, "Plain", null, new MeshRenderer());

        var context = new RecordingContext();
        SceneRenderer.DrawMeshes(context, scene, View);
        var objects = Assert.Single(context.Outlines);
        var (inked, off, none) = (objects[0], objects[1], objects[2]);
        Assert.Equal((2.5f, 1f, 40f, true), (inked.Width, inked.Strength, inked.CreaseAngle, inked.InnerLines));
        Assert.Equal(new Vector4(0.0509804f, 0.0509804f, 0.0705882f, 1), inked.Color, new Vector4Comparer(0.001f));
        Assert.Equal((0f, 0f), (off.Strength, none.Strength));

        // Changing the settings changes the lines; an Outline component on the object wins over the shader.
        ball.Get<MeshRenderer>()!.Set("OutlineWidth", new Vector4(7, 0, 0, 0), ShaderPropertyKind.Float);
        context = new RecordingContext();
        SceneRenderer.DrawMeshes(context, scene, View);
        Assert.Equal(7f, context.Outlines[0][0].Width);
        ball.Add(new Outline { Width = 3, Color = new Vector4(1, 0, 0, 1) });
        context = new RecordingContext();
        SceneRenderer.DrawMeshes(context, scene, View);
        Assert.Equal((3f, new Vector4(1, 0, 0, 1)), (context.Outlines[0][0].Width, context.Outlines[0][0].Color));
    }

    sealed class Vector4Comparer(float tolerance) : IEqualityComparer<Vector4>
    {
        public bool Equals(Vector4 a, Vector4 b) => Vector4.Distance(a, b) <= tolerance;
        public int GetHashCode(Vector4 v) => 0;
    }

    [Fact]
    public void CustomShaders_CanAskForOutlines()
    {
        Assert.True(Shaders.Parse("options { outline on }\nsurface { return vec4(1); }", "Inky").Outline);
        Assert.False(Shaders.Parse("options { outline off }\nsurface { return vec4(1); }", "Plain").Outline);
        Assert.NotNull(Shaders.Parse("options { outline maybe }\nsurface { return vec4(1); }", "Bad").Error);
    }

    [Fact]
    public void CelShader_HasBandsAndNoBuiltInOutline()
    {
        var cel = Shaders.Find("Cel")!;
        Assert.Null(cel.Error);
        Assert.Contains(cel.Properties, p => p.Name == "Bands");
        Assert.DoesNotContain(cel.Properties, p => p.Name == "Outline"); // (its ink lines are OutlineWidth and friends)
        Assert.Contains("Diffuse()", Shaders.FragmentSource(cel));
    }
}
