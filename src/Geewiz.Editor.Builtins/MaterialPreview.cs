using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// A small picture of what a MeshRenderer looks like (its shape or model with its whole shader stack and textures), drawn by the real
/// renderer into a little scene of its own: the object slowly turning under a light. Redrawn every frame, so changing a setting shows at once.
/// </summary>
public static class MaterialPreview
{
    /// <summary>The picture's size in pixels (shown smaller, so it stays crisp).</summary>
    public const int Pixels = 256;

    /// <summary>How much of the picture the object fills (its largest side, as a share of the view).</summary>
    public const float Fill = 0.8f;

    sealed class State(IGraphics graphics)
    {
        public readonly IGraphics Graphics = graphics;
        public readonly RenderTexture Target = graphics.CreateRenderTexture();
        public readonly Scene Scene = new() { Name = "Material Preview" };
        public readonly Entity Object = new() { Name = "Preview" };
        public readonly MeshRenderer Renderer = new();
        public readonly Stopwatch Clock = Stopwatch.StartNew();
    }

    // One preview at a time: only one renderer is inspected at once.
    [ThreadStatic] static State? _state;

    static State Ensure(IGraphics graphics)
    {
        if (_state is { } existing && ReferenceEquals(existing.Graphics, graphics)) return existing;
        _state?.Target.Dispose();
        var state = new State(graphics);
        state.Object.Add(state.Renderer);
        state.Renderer.CastShadows = false;
        state.Scene.Attach(state.Object, null);

        // A key light from the upper left front, over the default sky's ambient light.
        var light = new Entity { Name = "Light" };
        light.Transform.Rotation = new Vector3(-38, 32, 0);
        light.Add(new Light { Kind = LightType.Directional, Intensity = 1.25f, Shadows = ShadowMode.None });
        state.Scene.Attach(light, null);
        return _state = state;
    }

    /// <summary>Copies what the renderer looks like onto the preview's own renderer (shape or model, the shader stack, settings and textures).</summary>
    public static void Copy(MeshRenderer from, MeshRenderer to)
    {
        to.Shape = from.Shape;
        to.Model = from.Model;
        to.ModelPart = from.ModelPart;
        to.Shader = from.Shader;
        to.Properties = Clone(from.Properties);
        to.Textures = new(from.Textures);
        to.Layers = [.. from.Layers.Select(l => new ShaderLayer { Shader = l.Shader, Enabled = l.Enabled, Properties = Clone(l.Properties), Textures = new(l.Textures) })];
        to.ReceiveShadows = false;
    }

    static Dictionary<string, float[]> Clone(Dictionary<string, float[]> source) => source.ToDictionary(p => p.Key, p => (float[])p.Value.Clone());

    /// <summary>
    /// The radius (in view units) of the sphere the object is scaled to fit inside: the preview camera sits 3.4 away with a 30 degree view, so a sphere
    /// of radius 3.4 × sin 15° ≈ 0.88 just fits; <see cref="Fill"/> of that leaves a margin. A sphere, not a box, so a corner turning towards the camera isn't cut off.
    /// </summary>
    public static readonly float FitRadius = 3.4f * MathF.Sin(MathF.PI / 12) * Fill;

    /// <summary>The scale and (unrotated) offset that put an object of these <paramref name="bounds"/> in the middle of the view, its farthest point (<paramref name="radius"/> from the centre; by default its box's corner) inside <see cref="FitRadius"/>.</summary>
    public static (float Scale, Vector3 Centre) Framing(BoundingBox bounds, float? radius = null)
    {
        var reach = MathF.Max(radius ?? bounds.Size.Length() / 2, 1e-4f);
        return (FitRadius / reach, bounds.Center);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mesh, object> Radii = [];

    /// <summary>The farthest any vertex of the mesh is from the middle of its bounds (cached per mesh).</summary>
    public static float RadiusOf(Mesh mesh)
    {
        if (Radii.TryGetValue(mesh, out var known)) return (float)known;
        var centre = mesh.Bounds.Center;
        var radius = 0f;
        foreach (var p in mesh.Positions) radius = MathF.Max(radius, Vector3.DistanceSquared(p, centre));
        radius = MathF.Sqrt(radius);
        Radii.AddOrUpdate(mesh, radius);
        return radius;
    }

    /// <summary>Where the object must sit so its middle stays at the origin while it turns: −(rotation applied to the scaled centre).</summary>
    public static Vector3 PositionFor(Vector3 centre, float scale, Quaternion rotation) => -Vector3.Transform(centre * scale, rotation);

    /// <summary>The preview's camera: a little above, looking at the origin.</summary>
    public static Matrix4x4 ViewProjection() =>
        Matrix4x4.CreateLookAt(new Vector3(0, 0.55f, 3.4f), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 6, 1, 0.1f, 50);

    /// <summary>Draws the preview in the Inspector, <paramref name="height"/> pixels tall and as wide as there is room for.</summary>
    public static void Draw(Gui gui, IEditorContext editor, MeshRenderer renderer, float height = 132)
    {
        State state;
        try { state = Ensure(editor.Graphics); }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { return; }

        Copy(renderer, state.Renderer);
        var mesh = state.Renderer.Mesh();
        var (scale, centre) = Framing(mesh.Bounds, RadiusOf(mesh));
        var turn = Quaternion.CreateFromYawPitchRoll(Maths.Radians((float)(state.Clock.Elapsed.TotalSeconds * 28 % 360)), 0, 0);
        state.Object.Transform.Scale = new Vector3(scale);
        state.Object.Transform.Rotation = Transform.ToEulerDegrees(turn);
        state.Object.Transform.Position = PositionFor(centre, scale, turn);

        var view = new SceneView(ViewProjection(), new Vector4(0.05f, 0.055f, 0.06f, 1), Sky: false, Fog: false, PostProcessing: false);
        state.Target.Render(Pixels, Pixels, context => SceneRenderer.RenderPreview(context, state.Scene, view));
        gui.Viewport("##materialPreview", state.Target, new Vector2(MathF.Max(gui.AvailableWidth, 40), height), aspect: 1);
    }
}
