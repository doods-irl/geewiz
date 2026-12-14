using System.Numerics;

namespace Geewiz.Editor.Host.Graphics;

/// <summary>Headless stand-in (tests, or before a GL context exists): renders nothing.</summary>
public sealed class NullGraphics : IGraphics
{
    public float PixelDensity => 1f;
    public RenderTexture CreateRenderTexture() => new NullRenderTexture();

    sealed class NullRenderTexture : RenderTexture, IRenderContext
    {
        public override int Width => _width;
        public override int Height => _height;
        int _width, _height;

        public override void Render(int width, int height, Action<IRenderContext> draw)
        {
            _width = Math.Max(1, width);
            _height = Math.Max(1, height);
            draw(this);
        }

        public void Clear(Vector4 color) { }
        public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection) { }
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting) { }
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default) { }
        public void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters) { }
        public void DrawSky(in SkyView sky, Matrix4x4 viewProjection) { }
        public void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters) { }
        public void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects) { }
        public void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids) { }
        public void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace) { }
        public void UseProbe(in ProbeUse probe) { }
        public void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings) { }
        public override void Dispose() { }
    }
}
