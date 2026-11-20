using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Geewiz.Core;
using ImGuiNET;
using Silk.NET.OpenGL;

namespace Geewiz.Editor.Host.Graphics;

/// <summary><see cref="IGraphics"/> on OpenGL 3.3 core: framebuffer-backed render textures and a line shader.</summary>
public sealed unsafe partial class GlGraphics(GL gl) : IGraphics
{
    const string VertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec4 aColor;
        uniform mat4 uViewProjection;
        out vec4 vColor;
        void main()
        {
            // System.Numerics matrices are row-major for row vectors; GL reads them transposed,
            // which makes this column-vector multiply equal to Numerics' v * M.
            gl_Position = uViewProjection * vec4(aPosition, 1.0);
            vColor = aColor;
        }
        """;

    const string FragmentShader = """
        #version 330 core
        in vec4 vColor;
        out vec4 fragColor;
        void main() { fragColor = vColor; }
        """;

    const string MeshVertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        uniform mat4 uWorld;
        uniform mat4 uViewProjection;
        uniform mat3 uNormalMatrix;
        out vec3 vNormal;
        void main()
        {
            gl_Position = uViewProjection * (uWorld * vec4(aPosition, 1.0));
            vNormal = uNormalMatrix * aNormal;
        }
        """;

    const string MeshFragmentShader = """
        #version 330 core
        in vec3 vNormal;
        uniform vec4 uColor;
        uniform vec3 uLightDirection;
        uniform vec3 uLightColor;
        uniform vec3 uAmbient;
        out vec4 fragColor;
        void main()
        {
            vec3 n = normalize(vNormal);
            float diffuse = max(dot(n, -normalize(uLightDirection)), 0.0);
            vec3 ambient = uAmbient * (0.7 + 0.3 * n.y);                  // a little brighter from above
            vec3 albedo = pow(uColor.rgb, vec3(2.2));                       // colours are sRGB; light in linear space
            vec3 lit = albedo * (ambient + uLightColor * diffuse);
            fragColor = vec4(pow(lit, vec3(1.0 / 2.2)), uColor.a);
        }
        """;

    // GPU copies of meshes and textures that were thrown away (terrain chunks are rebuilt as you sculpt): they're freed here
    // on the next draw, because the garbage collector runs on another thread, which can't touch the GPU.
    static readonly System.Collections.Concurrent.ConcurrentQueue<(uint Vao, uint Vbo, uint Ebo)> DeadMeshes = new();
    static readonly System.Collections.Concurrent.ConcurrentQueue<uint> DeadTextures = new();

    void ReleaseDeadResources()
    {
        while (DeadMeshes.TryDequeue(out var m))
        {
            gl.DeleteVertexArray(m.Vao);
            gl.DeleteBuffer(m.Vbo);
            gl.DeleteBuffer(m.Ebo);
        }
        while (DeadTextures.TryDequeue(out var t)) gl.DeleteTexture(t);
    }

    sealed class GpuMesh(uint vao, uint vbo, uint ebo, uint indexCount, int version)
    {
        public readonly uint Vao = vao, Vbo = vbo, Ebo = ebo, IndexCount = indexCount;
        /// <summary>Which version of an animated mesh's vertices is in the buffer.</summary>
        public int Version = version;
        ~GpuMesh() => DeadMeshes.Enqueue((Vao, Vbo, Ebo));
    }

    uint _program, _vao, _vbo;
    int _viewProjectionLocation = -1;
    uint _meshProgram;
    int _uWorld, _uMeshViewProjection, _uNormalMatrix, _uColor, _uLightDirection, _uLightColor, _uAmbient;

    // Uploaded once per mesh. Built-in primitives live for the whole session.
    readonly ConditionalWeakTable<Mesh, GpuMesh> _meshes = new();

    internal GL Gl => gl;

    public float PixelDensity => ImGui.GetCurrentContext() != 0 ? MathF.Max(1, ImGui.GetIO().DisplayFramebufferScale.X) : 1f;

    public RenderTexture CreateRenderTexture() => new GlRenderTexture(this);

    internal void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection, bool depthTest)
    {
        if (depthTest)
        {
            DrawLines(vertices, viewProjection);
            return;
        }
        var depthWasOn = gl.IsEnabled(EnableCap.DepthTest);
        gl.Disable(EnableCap.DepthTest);
        DrawLines(vertices, viewProjection);
        if (depthWasOn) gl.Enable(EnableCap.DepthTest);
    }

    internal void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection)
    {
        if (vertices.Length < 2) return;
        EnsureLineResources();

        gl.UseProgram(_program);
        gl.UniformMatrix4(_viewProjectionLocation, 1, false, (float*)&viewProjection);
        gl.BindVertexArray(_vao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        fixed (ColoredVertex* data = vertices)
            gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(vertices.Length * sizeof(ColoredVertex)), data, BufferUsageARB.StreamDraw);
        gl.DrawArrays(PrimitiveType.Lines, 0, (uint)(vertices.Length & ~1));
        gl.BindVertexArray(0);
        gl.UseProgram(0);
    }

    internal void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting)
    {
        if (mesh.Indices.Count == 0) return;
        EnsureMeshProgram();
        var gpu = GpuOf(mesh);
        Profiler.CountDraw((int)gpu.IndexCount / 3);

        // Normals use the inverse-transpose of the world matrix, so non-uniform scale doesn't skew them.
        var normalMatrix = Matrix4x4.Invert(world, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
        Span<float> normal3 =
        [
            normalMatrix.M11, normalMatrix.M12, normalMatrix.M13,
            normalMatrix.M21, normalMatrix.M22, normalMatrix.M23,
            normalMatrix.M31, normalMatrix.M32, normalMatrix.M33,
        ];

        gl.UseProgram(_meshProgram);
        gl.UniformMatrix4(_uWorld, 1, false, (float*)&world);
        gl.UniformMatrix4(_uMeshViewProjection, 1, false, (float*)&viewProjection);
        fixed (float* n = normal3) gl.UniformMatrix3(_uNormalMatrix, 1, false, n);
        gl.Uniform4(_uColor, color.X, color.Y, color.Z, color.W);
        gl.Uniform3(_uLightDirection, lighting.Direction.X, lighting.Direction.Y, lighting.Direction.Z);
        gl.Uniform3(_uLightColor, lighting.Color.X, lighting.Color.Y, lighting.Color.Z);
        gl.Uniform3(_uAmbient, lighting.Ambient.X, lighting.Ambient.Y, lighting.Ambient.Z);

        gl.BindVertexArray(gpu.Vao);
        gl.DrawElements(PrimitiveType.Triangles, gpu.IndexCount, DrawElementsType.UnsignedInt, (void*)0);
        gl.BindVertexArray(0);
        gl.UseProgram(0);
    }

    /// <summary>A compiled surface shader and where its uniforms are.</summary>
    sealed class GpuShader(Shader shader, uint program, GL gl)
    {
        public readonly Shader Shader = shader;
        public readonly uint Program = program;
        public readonly int World = gl.GetUniformLocation(program, "uWorld");
        public readonly int ViewProjection = gl.GetUniformLocation(program, "uViewProjection");
        public readonly int RenderOrigin = gl.GetUniformLocation(program, "uRenderOrigin");
        public readonly int NormalMatrix = gl.GetUniformLocation(program, "uNormalMatrix");
        public readonly int LightDirection = gl.GetUniformLocation(program, "uLightDirection");
        public readonly int LightColor = gl.GetUniformLocation(program, "uLightColor");
        public readonly int Ambient = gl.GetUniformLocation(program, "uAmbient");
        public readonly int AmbientBelow = gl.GetUniformLocation(program, "uAmbientBelow");
        /// <summary>The shader reflects the sky, probes and screen (it calls PBR or SkyReflection).</summary>
        public readonly bool UsesReflections = gl.GetUniformLocation(program, "uSkyCube") >= 0;
        public readonly int FogMode = gl.GetUniformLocation(program, "uFogMode");
        public readonly int FogColor = gl.GetUniformLocation(program, "uFogColor");
        public readonly int FogStart = gl.GetUniformLocation(program, "uFogStart");
        public readonly int FogEnd = gl.GetUniformLocation(program, "uFogEnd");
        public readonly int FogDensity = gl.GetUniformLocation(program, "uFogDensity");
        public readonly int FogBlend = gl.GetUniformLocation(program, "uFogBlend");
        public readonly int FogExtinction = gl.GetUniformLocation(program, "uFogExtinction");
        public readonly int FogSunColor = gl.GetUniformLocation(program, "uFogSunColor");
        public readonly int FogSunDirection = gl.GetUniformLocation(program, "uFogSunDirection");
        public readonly int CameraPosition = gl.GetUniformLocation(program, "uCameraPosition");
        public readonly int CameraRelative = gl.GetUniformLocation(program, "uCameraRelative");
        public readonly int Time = gl.GetUniformLocation(program, "uTime");
        public readonly int ShadowMap = gl.GetUniformLocation(program, "uShadowMap");
        public readonly int ShadowMatrix = gl.GetUniformLocation(program, "uShadowMatrix");
        public readonly int CascadeCount = gl.GetUniformLocation(program, "uCascadeCount");
        public readonly int CascadeEnd = gl.GetUniformLocation(program, "uCascadeEnd");
        public readonly int CascadeTexel = gl.GetUniformLocation(program, "uCascadeTexel");
        public readonly int CascadeBias = gl.GetUniformLocation(program, "uCascadeBias");
        public readonly int CascadeBlend = gl.GetUniformLocation(program, "uCascadeBlend");
        public readonly int ShadowFade = gl.GetUniformLocation(program, "uShadowFade");
        public readonly int CameraForward = gl.GetUniformLocation(program, "uCameraForward");
        public readonly int ShadowTaps = gl.GetUniformLocation(program, "uShadowTaps");
        public readonly int ShadowOn = gl.GetUniformLocation(program, "uShadowOn");
        public readonly int ShadowStrength = gl.GetUniformLocation(program, "uShadowStrength");
        public readonly int ShadowSoft = gl.GetUniformLocation(program, "uShadowSoft");
        public readonly int ShadowTexel = gl.GetUniformLocation(program, "uShadowTexel");
        public readonly int ReceiveShadows = gl.GetUniformLocation(program, "uReceiveShadows");
        public readonly int SunCount = gl.GetUniformLocation(program, "uSunCount");
        public readonly int SunDirection = gl.GetUniformLocation(program, "uSunDirection");
        public readonly int SunColor = gl.GetUniformLocation(program, "uSunColor");
        public readonly int LightCount = gl.GetUniformLocation(program, "uLightCount");
        public readonly int LightPosition = gl.GetUniformLocation(program, "uLightPosition");
        public readonly int LocalColor = gl.GetUniformLocation(program, "uLocalColor");
        public readonly int LightRange = gl.GetUniformLocation(program, "uLightRange");
        public readonly int SpotDirection = gl.GetUniformLocation(program, "uSpotDirection");
        public readonly int SpotCone = gl.GetUniformLocation(program, "uSpotCone");
        public readonly int LightShape = gl.GetUniformLocation(program, "uLightShape");
        public readonly int LightAxisX = gl.GetUniformLocation(program, "uLightAxisX");
        public readonly int LightAxisY = gl.GetUniformLocation(program, "uLightAxisY");
        public readonly int LightAxisZ = gl.GetUniformLocation(program, "uLightAxisZ");
        public readonly int LightExtents = gl.GetUniformLocation(program, "uLightExtents");
        public readonly int LightShadow = gl.GetUniformLocation(program, "uLightShadow");
        public readonly int[] LocalShadowMaps = [.. Enumerable.Range(0, 4).Select(i => gl.GetUniformLocation(program, $"uLocalShadowMap{i}"))];
        public readonly int[] Properties = [.. shader.Properties.Select(p => gl.GetUniformLocation(program, "p_" + p.Name))];
    }

    // By reference, so an edited .shader file replaces (and frees) its old program.
    readonly Dictionary<string, GpuShader> _shaders = new(StringComparer.Ordinal);
    GpuShader? _errorShader;

    internal void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows, ReadOnlySpan<string?> textures = default)
    {
        if (mesh.Indices.Count == 0) return;
        ReleaseDeadResources();
        var program = ProgramFor(shader);
        var gpu = GpuOf(mesh);
        Profiler.CountDraw((int)gpu.IndexCount / 3);

        var normalMatrix = Matrix4x4.Invert(world, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
        Span<float> normal3 =
        [
            normalMatrix.M11, normalMatrix.M12, normalMatrix.M13,
            normalMatrix.M21, normalMatrix.M22, normalMatrix.M23,
            normalMatrix.M31, normalMatrix.M32, normalMatrix.M33,
        ];
        // Relative to the render origin (see RenderView.Origin): exact far from the world's centre.
        var viewProjection = view.RelativeVP;
        var origin = view.Origin;
        world = view.Rebase(world);
        var lighting = view.Lighting;

        gl.UseProgram(program.Program);
        gl.UniformMatrix4(program.World, 1, false, (float*)&world);
        gl.UniformMatrix4(program.ViewProjection, 1, false, (float*)&viewProjection);
        gl.Uniform3(program.RenderOrigin, origin.X, origin.Y, origin.Z);
        fixed (float* n = normal3) gl.UniformMatrix3(program.NormalMatrix, 1, false, n);
        gl.Uniform3(program.LightDirection, lighting.Direction.X, lighting.Direction.Y, lighting.Direction.Z);
        gl.Uniform3(program.LightColor, lighting.Color.X, lighting.Color.Y, lighting.Color.Z);
        gl.Uniform3(program.Ambient, lighting.Ambient.X, lighting.Ambient.Y, lighting.Ambient.Z);
        var below = lighting.AmbientBelow ?? lighting.Ambient * 0.4f;
        gl.Uniform3(program.AmbientBelow, below.X, below.Y, below.Z);
        if (view.Fog is { } fog)
        {
            gl.Uniform1(program.FogMode, (float)fog.Mode);
            gl.Uniform3(program.FogColor, fog.Color.X, fog.Color.Y, fog.Color.Z);
            gl.Uniform1(program.FogStart, fog.Start);
            gl.Uniform1(program.FogEnd, fog.End);
            gl.Uniform1(program.FogDensity, fog.Density);
            gl.Uniform3(program.FogExtinction, fog.Extinction.X, fog.Extinction.Y, fog.Extinction.Z);
            gl.Uniform3(program.FogSunColor, fog.SunColor.X, fog.SunColor.Y, fog.SunColor.Z);
            gl.Uniform3(program.FogSunDirection, fog.SunDirection.X, fog.SunDirection.Y, fog.SunDirection.Z);
        }
        else gl.Uniform1(program.FogMode, 0f);
        gl.Uniform1(program.FogBlend, program.Shader.Blend switch
        {
            ShaderBlend.Additive => 1f,
            ShaderBlend.Multiply => 2f,
            ShaderBlend.Premultiplied => 3f,
            _ => 0f,
        });
        gl.Uniform3(program.CameraPosition, view.CameraPosition.X, view.CameraPosition.Y, view.CameraPosition.Z);
        var cameraRelative = view.CameraPosition - view.Origin; // with the lights and probes: positions are given relative to the render origin
        gl.Uniform3(program.CameraRelative, cameraRelative.X, cameraRelative.Y, cameraRelative.Z);
        gl.Uniform1(program.Time, view.Time);
        SetShadowUniforms(program, view, receiveShadows);
        SetExtraSuns(program, lighting.Suns);
        SetLocalLights(program, lighting.Locals, view.Origin);
        SetCloudUniforms(program.Program, view.Clouds, receiveShadows ? view.Clouds?.ShadowStrength ?? 0 : 0);
        gl.Uniform1(Location(program.Program, "uHdr"), view.Hdr ? 1f : 0f);
        if (program.UsesReflections) SetReflectionUniforms(program, view);
        gl.Uniform3(Location(program.Program, "uSkyTop"), lighting.SkyTop.X, lighting.SkyTop.Y, lighting.SkyTop.Z);
        gl.Uniform3(Location(program.Program, "uSkyHorizon"), lighting.SkyHorizon.X, lighting.SkyHorizon.Y, lighting.SkyHorizon.Z);
        gl.Uniform3(Location(program.Program, "uSkyGround"), lighting.SkyGround.X, lighting.SkyGround.Y, lighting.SkyGround.Z);
        var properties = program.Shader.Properties;
        BindTextures(program, values, textures);
        for (var i = 0; i < properties.Count; i++)
        {
            var value = i < values.Length ? values[i] : properties[i].Default;
            if (properties[i].Kind is ShaderPropertyKind.Float or ShaderPropertyKind.Toggle) gl.Uniform1(program.Properties[i], value.X);
            else gl.Uniform4(program.Properties[i], value.X, value.Y, value.Z, value.W);
        }

        // Blending and culling for this shader; put back the defaults (opaque, back faces culled) afterwards.
        var blend = program.Shader.Blend;
        if (blend != ShaderBlend.Opaque)
        {
            gl.DepthMask(false); // see-through surfaces don't hide what's drawn after them
            if (blend == ShaderBlend.Additive) gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One);
            else if (blend == ShaderBlend.Multiply) gl.BlendFunc(BlendingFactor.DstColor, BlendingFactor.Zero);
            else if (blend == ShaderBlend.Premultiplied) gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        }
        if (program.Shader.Cull == ShaderCull.Off) gl.Disable(EnableCap.CullFace);

        gl.BindVertexArray(gpu.Vao);
        gl.DrawElements(PrimitiveType.Triangles, gpu.IndexCount, DrawElementsType.UnsignedInt, (void*)0);
        gl.BindVertexArray(0);
        gl.UseProgram(0);

        if (blend != ShaderBlend.Opaque)
        {
            gl.DepthMask(true);
            gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        }
        if (program.Shader.Cull == ShaderCull.Off) gl.Enable(EnableCap.CullFace);
    }

    void SetShadowUniforms(GpuShader program, in RenderView view, bool receive)
    {
        var shadow = view.Shadow;
        EnsureShadowTexture(shadow?.Resolution ?? 1);
        gl.ActiveTexture(TextureUnit.Texture1); // unit 0 is ImGui's
        gl.BindTexture(TextureTarget.Texture2DArray, _shadowTexture);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.Uniform1(program.ShadowMap, 1);
        gl.Uniform1(program.ReceiveShadows, receive ? 1f : 0f);
        if (shadow is not { } s)
        {
            gl.Uniform1(program.ShadowOn, 0f);
            return;
        }
        var count = Math.Min(s.Cascades.Length, 4);
        Span<Matrix4x4> matrices = stackalloc Matrix4x4[4];
        Span<float> ends = stackalloc float[4], texels = stackalloc float[4], biases = stackalloc float[4];
        for (var i = 0; i < count; i++)
            (matrices[i], ends[i], texels[i], biases[i]) = (s.Cascades[i].LightViewProjection, s.Cascades[i].End, s.Cascades[i].TexelWorldSize, s.Cascades[i].Bias);
        fixed (Matrix4x4* m = matrices) gl.UniformMatrix4(program.ShadowMatrix, 4, false, (float*)m);
        gl.Uniform1(program.CascadeCount, count);
        gl.Uniform4(program.CascadeEnd, ends[0], ends[1], ends[2], ends[3]);
        gl.Uniform4(program.CascadeTexel, texels[0], texels[1], texels[2], texels[3]);
        gl.Uniform4(program.CascadeBias, biases[0], biases[1], biases[2], biases[3]);
        gl.Uniform1(program.CascadeBlend, s.Blend);
        var last = count > 0 ? ends[count - 1] : 0;
        gl.Uniform2(program.ShadowFade, MathF.Min(s.FadeStart, last), last);
        var forward = RenderView.ForwardOf(view.ViewProjection);
        gl.Uniform3(program.CameraForward, forward.X, forward.Y, forward.Z);
        gl.Uniform1(program.ShadowOn, count > 0 ? 1f : 0f);
        gl.Uniform1(program.ShadowStrength, s.Strength);
        gl.Uniform1(program.ShadowSoft, s.Soft ? 1f : 0f);
        gl.Uniform1(program.ShadowTexel, 1f / Math.Max(1, s.Resolution));
        gl.Uniform1(program.ShadowTaps, s.Taps);
    }

    /// <summary>The directional lights after the main one: their directions and colours (no shadows).</summary>
    void SetExtraSuns(GpuShader program, DirectionalLight[] suns)
    {
        var count = Math.Min(suns.Length, Shaders.MaxExtraSuns);
        gl.Uniform1(program.SunCount, count);
        if (count == 0) return;
        Span<float> directions = stackalloc float[count * 3], colors = stackalloc float[count * 3];
        for (var i = 0; i < count; i++)
        {
            (directions[i * 3], directions[i * 3 + 1], directions[i * 3 + 2]) = (suns[i].Direction.X, suns[i].Direction.Y, suns[i].Direction.Z);
            (colors[i * 3], colors[i * 3 + 1], colors[i * 3 + 2]) = (suns[i].Color.X, suns[i].Color.Y, suns[i].Color.Z);
        }
        fixed (float* p = directions) gl.Uniform3(program.SunDirection, (uint)count, p);
        fixed (float* p = colors) gl.Uniform3(program.SunColor, (uint)count, p);
    }

    void SetLocalLights(GpuShader program, LocalLight[] lights, Vector3 origin)
    {
        var count = Math.Min(lights.Length, Shaders.MaxLocalLights);
        gl.Uniform1(program.LightCount, count);
        BindLocalShadowMaps(program);
        if (count == 0) return;
        Span<float> positions = stackalloc float[count * 3], colors = stackalloc float[count * 3], directions = stackalloc float[count * 3];
        Span<float> ranges = stackalloc float[count], cones = stackalloc float[count * 2];
        for (var i = 0; i < count; i++)
        {
            var l = lights[i];
            (positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]) = (l.Position.X - origin.X, l.Position.Y - origin.Y, l.Position.Z - origin.Z);
            (colors[i * 3], colors[i * 3 + 1], colors[i * 3 + 2]) = (l.Color.X, l.Color.Y, l.Color.Z);
            (directions[i * 3], directions[i * 3 + 1], directions[i * 3 + 2]) = (l.Direction.X, l.Direction.Y, l.Direction.Z);
            ranges[i] = l.Range;
            (cones[i * 2], cones[i * 2 + 1]) = (l.CosOuter, l.CosInner);
        }
        fixed (float* p = positions) gl.Uniform3(program.LightPosition, (uint)count, p);
        fixed (float* p = colors) gl.Uniform3(program.LocalColor, (uint)count, p);
        fixed (float* p = directions) gl.Uniform3(program.SpotDirection, (uint)count, p);
        fixed (float* p = ranges) gl.Uniform1(program.LightRange, (uint)count, p);
        fixed (float* p = cones) gl.Uniform2(program.SpotCone, (uint)count, p);

        Span<float> shapes = stackalloc float[count * 2], ax = stackalloc float[count * 3], ay = stackalloc float[count * 3];
        Span<float> az = stackalloc float[count * 3], extents = stackalloc float[count * 3], shadows = stackalloc float[count * 4];
        for (var i = 0; i < count; i++)
        {
            var l = lights[i];
            (shapes[i * 2], shapes[i * 2 + 1]) = ((float)l.Shape, l.TwoSided ? 1 : 0);
            (ax[i * 3], ax[i * 3 + 1], ax[i * 3 + 2]) = (l.AxisX.X, l.AxisX.Y, l.AxisX.Z);
            (ay[i * 3], ay[i * 3 + 1], ay[i * 3 + 2]) = (l.AxisY.X, l.AxisY.Y, l.AxisY.Z);
            (az[i * 3], az[i * 3 + 1], az[i * 3 + 2]) = (l.AxisZ.X, l.AxisZ.Y, l.AxisZ.Z);
            (extents[i * 3], extents[i * 3 + 1], extents[i * 3 + 2]) = (l.Extents.X, l.Extents.Y, l.Extents.Z);
            var rendered = l.ShadowIndex >= 0 && l.ShadowIndex < 4 && _localShadowReady[l.ShadowIndex];
            (shadows[i * 4], shadows[i * 4 + 1], shadows[i * 4 + 2], shadows[i * 4 + 3]) = (rendered ? l.ShadowIndex : -1, l.ShadowStrength, l.ShadowSoftness, l.ShadowBias);
        }
        fixed (float* p = shapes) gl.Uniform2(program.LightShape, (uint)count, p);
        fixed (float* p = ax) gl.Uniform3(program.LightAxisX, (uint)count, p);
        fixed (float* p = ay) gl.Uniform3(program.LightAxisY, (uint)count, p);
        fixed (float* p = az) gl.Uniform3(program.LightAxisZ, (uint)count, p);
        fixed (float* p = extents) gl.Uniform3(program.LightExtents, (uint)count, p);
        fixed (float* p = shadows) gl.Uniform4(program.LightShadow, (uint)count, p);
    }

    // ---------------------------------------------------------------- local light shadows (cube maps)

    const string CubeDepthVertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        uniform mat4 uWorld;
        uniform mat4 uFaceViewProjection;
        out vec3 vWorld;
        void main()
        {
            vec4 world = uWorld * vec4(aPosition, 1.0);
            vWorld = world.xyz;
            gl_Position = uFaceViewProjection * world;
        }
        """;

    // Stores distance from the light (÷ range) rather than depth, so one comparison works on every face.
    const string CubeDepthFragmentShader = """
        #version 330 core
        in vec3 vWorld;
        uniform vec3 uLightPosition;
        uniform float uRange;
        void main() { gl_FragDepth = clamp(length(vWorld - uLightPosition) / uRange, 0.0, 1.0); }
        """;

    readonly uint[] _localShadowCubes = new uint[4];
    readonly int[] _localShadowSizes = new int[4];
    readonly bool[] _localShadowReady = new bool[4];
    uint _cubeDepthProgram, _cubeFramebuffer;

    /// <summary>The cube maps are on texture units 2–5 (0 is ImGui's, 1 the main shadow map); unused ones get a 1×1 stand-in.</summary>
    void BindLocalShadowMaps(GpuShader program)
    {
        for (var i = 0; i < 4; i++)
        {
            // Select the unit first: creating a cube map binds (then unbinds) it on whichever unit is active.
            gl.ActiveTexture(TextureUnit.Texture2 + i);
            EnsureCube(i, _localShadowReady[i] ? _localShadowSizes[i] : 1);
            gl.BindTexture(TextureTarget.TextureCubeMap, _localShadowCubes[i]);
            gl.Uniform1(program.LocalShadowMaps[i], 2 + i);
        }
        gl.ActiveTexture(TextureUnit.Texture0);
    }

    void EnsureCube(int index, int size)
    {
        if (_localShadowCubes[index] != 0 && (_localShadowSizes[index] == size || size == 1)) return;
        if (_localShadowCubes[index] != 0) gl.DeleteTexture(_localShadowCubes[index]);
        var cube = gl.GenTexture();
        gl.BindTexture(TextureTarget.TextureCubeMap, cube);
        for (var face = 0; face < 6; face++)
            gl.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, InternalFormat.DepthComponent24, (uint)size, (uint)size, 0, PixelFormat.DepthComponent, PixelType.UnsignedInt, null);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureWrapR, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureCompareMode, (int)TextureCompareMode.CompareRefToTexture);
        gl.TexParameter(TextureTarget.TextureCubeMap, TextureParameterName.TextureCompareFunc, (int)DepthFunction.Lequal);
        gl.BindTexture(TextureTarget.TextureCubeMap, 0);
        _localShadowCubes[index] = cube;
        _localShadowSizes[index] = size;
    }

    /// <summary>Forgets last frame's local shadow maps (each view renders its own).</summary>
    internal void BeginLocalShadows() => Array.Clear(_localShadowReady);

    internal void RenderLocalShadow(int index, Vector3 position, float range, int resolution, ReadOnlySpan<ShadowCaster> casters)
    {
        using var profile = Profiler.Scope("Render: Local Shadows");
        if (index is < 0 or > 3) return;
        var size = Math.Clamp(resolution, 64, 2048);
        EnsureCube(index, size);
        if (_cubeDepthProgram == 0)
        {
            _cubeDepthProgram = Link(CubeDepthVertexShader, CubeDepthFragmentShader, "Local shadow depth");
            _cubeFramebuffer = gl.GenFramebuffer();
        }

        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previousFramebuffer);
        Span<int> previousViewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, previousViewport);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _cubeFramebuffer);
        gl.DrawBuffer(DrawBufferMode.None);
        gl.ReadBuffer(ReadBufferMode.None);
        gl.Viewport(0, 0, (uint)size, (uint)size);
        gl.Disable(EnableCap.CullFace);
        gl.UseProgram(_cubeDepthProgram);
        gl.Uniform3(gl.GetUniformLocation(_cubeDepthProgram, "uLightPosition"), position.X, position.Y, position.Z);
        gl.Uniform1(gl.GetUniformLocation(_cubeDepthProgram, "uRange"), range);
        var uWorld = gl.GetUniformLocation(_cubeDepthProgram, "uWorld");
        var uFace = gl.GetUniformLocation(_cubeDepthProgram, "uFaceViewProjection");

        // The six faces, looking along ±X, ±Y, ±Z with GL's cube-map "up" directions.
        (Vector3 Look, Vector3 Up)[] faces =
        [
            (Vector3.UnitX, -Vector3.UnitY), (-Vector3.UnitX, -Vector3.UnitY), (Vector3.UnitY, Vector3.UnitZ),
            (-Vector3.UnitY, -Vector3.UnitZ), (Vector3.UnitZ, -Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitY),
        ];
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, 0.02f, range);
        for (var face = 0; face < 6; face++)
        {
            gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.TextureCubeMapPositiveX + face, _localShadowCubes[index], 0);
            gl.Clear(ClearBufferMask.DepthBufferBit);
            var viewProjection = Matrix4x4.CreateLookAt(position, position + faces[face].Look, faces[face].Up) * projection;
            gl.UniformMatrix4(uFace, 1, false, (float*)&viewProjection);
            foreach (var caster in casters)
            {
                if (caster.Mesh.Indices.Count == 0) continue;
                var gpu = GpuOf(caster.Mesh);
                var world = caster.World;
                gl.UniformMatrix4(uWorld, 1, false, (float*)&world);
                gl.BindVertexArray(gpu.Vao);
                gl.DrawElements(PrimitiveType.Triangles, gpu.IndexCount, DrawElementsType.UnsignedInt, (void*)0);
            }
        }
        gl.BindVertexArray(0);
        gl.UseProgram(0);
        gl.Enable(EnableCap.CullFace);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previousFramebuffer);
        gl.Viewport(previousViewport[0], previousViewport[1], (uint)previousViewport[2], (uint)previousViewport[3]);
        _localShadowReady[index] = true;
    }

    // ---------------------------------------------------------------- sky

    const string SkyVertexShader = """
        #version 330 core
        out vec2 vNdc;
        void main()
        {
            // One triangle covering the screen, made from the vertex number (no vertex data).
            vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2.0 - 1.0;
            vNdc = p;
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    /// <summary>
    /// The sky's light (pass 1, at reduced resolution): the gradient, flat colour or physical atmosphere, with
    /// volumetric clouds over it. Alpha is how much the clouds let through, so suns and moons hide behind them.
    /// </summary>
    static readonly string SkyFragmentShader = """
        #version 330 core
        in vec2 vNdc;
        uniform mat4 uInverseViewProjection;
        uniform float uGradient;
        uniform vec3 uTop, uHorizon, uGround, uFlat;
        uniform float uSharpness;
        uniform float uPhysical;
        uniform vec3 uRayleigh; uniform float uRayleighHeight;
        uniform float uMieScattering, uMieExtinction, uMieHeight, uMieG;
        uniform vec3 uOzone; uniform float uOzoneAltitude, uOzoneThickness;
        uniform float uPlanetRadius, uAtmosphereRadius, uCameraAltitude, uMultipleScattering;
        uniform vec3 uGroundAlbedo, uSunIlluminance, uNightLight, uSunDirection;
        uniform vec3 uCloudSunColor, uCloudAmbient, uCloudSunDirection;
        uniform float uCloudSilverLining;
        uniform int uCloudSteps;
        uniform vec2 uCameraXZ;
        out vec4 fragColor;
        const float PI = 3.14159265;
        """ + "\n" + CloudShaderCode.Uniforms + "\n" + CloudShaderCode.Functions + """

        vec2 RaySphere(vec3 o, vec3 d, float r)
        {
            float b = dot(o, d);
            float c = dot(o, o) - r * r;
            float h = b * b - c;
            if (h < 0.0) return vec2(-1.0);
            h = sqrt(h);
            return vec2(-b - h, -b + h);
        }

        // ------------------------------------------------ physical atmosphere (the same sums as Geewiz.Atmosphere)
        vec3 Density(float h)
        {
            h = max(h, 0.0);
            return vec3(exp(-h / uRayleighHeight), exp(-h / uMieHeight), max(0.0, 1.0 - abs(h - uOzoneAltitude) / (uOzoneThickness * 0.5)));
        }
        vec3 Extinction(vec3 d) { return uRayleigh * d.x + vec3(uMieExtinction * d.y) + uOzone * d.z; }
        vec3 TransmittanceToSun(vec3 p, vec3 s)
        {
            if (RaySphere(p, s, uPlanetRadius).x > 0.0) return vec3(0.0); // the planet is in the way
            float len = RaySphere(p, s, uAtmosphereRadius).y;
            if (len <= 0.0) return vec3(1.0);
            float ds = len / 6.0;
            vec3 depth = vec3(0.0);
            for (int i = 0; i < 6; i++) depth += Density(length(p + s * (ds * (float(i) + 0.5))) - uPlanetRadius) * ds;
            return exp(-Extinction(depth));
        }
        vec3 PhysicalSky(vec3 dir)
        {
            vec3 sun = normalize(uSunDirection);
            vec3 origin = vec3(0.0, uPlanetRadius + max(uCameraAltitude, 0.001), 0.0);
            float end = RaySphere(origin, dir, uAtmosphereRadius).y;
            float ground = RaySphere(origin, dir, uPlanetRadius).x;
            bool hitsGround = ground > 0.0;
            if (hitsGround) end = ground;
            if (end <= 0.0) return uNightLight;

            float mu = dot(dir, sun);
            float rayleighPhase = 3.0 / (16.0 * PI) * (1.0 + mu * mu);
            float g = uMieG;
            float miePhase = 3.0 / (8.0 * PI) * (1.0 - g * g) * (1.0 + mu * mu) / ((2.0 + g * g) * pow(1.0 + g * g - 2.0 * g * mu, 1.5));
            float isotropic = uMultipleScattering / (4.0 * PI);

            float ds = end / 16.0;
            vec3 transmittance = vec3(1.0);
            vec3 light = vec3(0.0);
            for (int i = 0; i < 16; i++)
            {
                vec3 p = origin + dir * (ds * (float(i) + 0.5));
                vec3 d = Density(length(p) - uPlanetRadius);
                vec3 extinction = Extinction(d);
                vec3 through = exp(-extinction * ds);
                vec3 sunlight = TransmittanceToSun(p, sun);
                vec3 scattering = (uRayleigh * d.x * (rayleighPhase + isotropic) + vec3(uMieScattering * d.y * (miePhase + isotropic))) * sunlight;
                light += transmittance * scattering * (1.0 - through) / max(extinction, vec3(1e-7));
                transmittance *= through;
            }
            if (hitsGround)
            {
                vec3 p = origin + dir * end;
                vec3 n = normalize(p);
                light += transmittance * uGroundAlbedo / PI * max(dot(n, sun), 0.0) * TransmittanceToSun(p + n * 0.01, sun);
            }
            return light * uSunIlluminance + uNightLight * (hitsGround ? uGroundAlbedo * 0.5 : vec3(1.0));
        }

        vec3 GradientSky(vec3 dir)
        {
            if (uGradient < 0.5) return uFlat;
            float up = pow(clamp(dir.y, 0.0, 1.0), 1.0 / uSharpness);
            float down = pow(clamp(-dir.y, 0.0, 1.0), 1.0 / (uSharpness * 2.0));
            return dir.y >= 0.0 ? mix(uHorizon, uTop, up) : mix(uHorizon, uGround, down);
        }

        // ------------------------------------------------ volumetric clouds
        float HenyeyGreenstein(float mu, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / (4.0 * PI * pow(1.0 + g2 - 2.0 * g * mu, 1.5));
        }
        // The clouds along a view: rgb their light, a how much they let through; distance to the first cloud in km.
        vec4 Clouds(vec3 dir, out float distance)
        {
            distance = 0.0;
            if (uCloudsOn < 0.5) return vec4(0.0, 0.0, 0.0, 1.0);
            float R = uPlanetRadius;
            float altitude = max(uCameraAltitude, 0.001);
            vec3 origin = vec3(0.0, R + altitude, 0.0);
            vec2 inner = RaySphere(origin, dir, R + uCloudBase / 1000.0);
            vec2 outer = RaySphere(origin, dir, R + (uCloudBase + uCloudThickness) / 1000.0);
            float h0 = altitude * 1000.0;
            float start, end;
            if (h0 < uCloudBase)
            {
                if (RaySphere(origin, dir, R).x > 0.0) return vec4(0.0, 0.0, 0.0, 1.0); // looking at the ground
                start = inner.y; end = outer.y;
            }
            else if (h0 < uCloudBase + uCloudThickness) { start = 0.0; end = inner.x > 0.0 ? inner.x : outer.y; }
            else
            {
                if (outer.x < 0.0) return vec4(0.0, 0.0, 0.0, 1.0);
                start = outer.x; end = inner.x > 0.0 ? inner.x : outer.y;
            }
            end = min(end, start + 40.0); // km: beyond this the haze hides them anyway
            float ds = (end - start) / float(uCloudSteps);
            // A random start per pixel turns step banding into fine noise, which the upscale then smooths.
            float jitter = fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453);
            float mu = dot(dir, uCloudSunDirection);
            float phase = mix(HenyeyGreenstein(mu, uCloudSilverLining), HenyeyGreenstein(mu, -0.25), 0.3);
            vec3 light = vec3(0.0);
            float transmittance = 1.0;
            float first = -1.0;
            for (int i = 0; i < 128; i++)
            {
                if (i >= uCloudSteps) break;
                float t = start + ds * (float(i) + jitter);
                vec3 p = origin + dir * t;
                float height = (length(p) - R) * 1000.0;
                vec2 xz = uCameraXZ + (p.xz - origin.xz) * 1000.0;
                float d = CloudDensityAt(xz, height, true);
                if (d <= 0.002) continue;
                if (first < 0.0) first = t;
                // Sunlight reaching this point: a few growing steps towards the sun.
                float depth = 0.0;
                float step = uCloudThickness * 0.06;
                vec3 q = vec3(xz.x, height, xz.y);
                for (int j = 0; j < 4; j++)
                {
                    q += uCloudSunDirection * step;
                    depth += CloudDensityAt(q.xz, q.y, false) * step;
                    step *= 1.8;
                }
                depth *= CloudExtinction;
                float sunlight = max(exp(-depth), exp(-depth * 0.25) * 0.45); // light scattered many times still gets in
                float f = clamp((height - uCloudBase) / uCloudThickness, 0.0, 1.0);
                vec3 scattered = uCloudSunColor * sunlight * phase + uCloudAmbient * mix(0.3, 1.0, f); // darker undersides
                float through = exp(-d * CloudExtinction * ds * 1000.0);
                light += transmittance * scattered * (1.0 - through);
                transmittance *= through;
                if (transmittance < 0.01) break;
            }
            distance = first < 0.0 ? 0.0 : first;
            return vec4(light, transmittance);
        }

        void main()
        {
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            vec3 sky = uPhysical > 0.5 ? PhysicalSky(dir) : GradientSky(dir);
            float distance;
            vec4 clouds = Clouds(dir, distance);
            // Far clouds fade into the sky's haze.
            float seen = exp(-distance / 35.0);
            vec3 color = mix(sky, clouds.rgb + sky * clouds.a, seen);
            fragColor = vec4(color, mix(1.0, clouds.a, seen));
        }
        """;

    /// <summary>
    /// Pass 2, full resolution: the sky stretched to the view, with suns and moons (sharp, behind the clouds), then
    /// turned into display colours for a physical sky.
    /// </summary>
    const string SkyCompositeShader = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uSky;
        uniform mat4 uInverseViewProjection;
        uniform float uPhysical, uExposure, uOutput; // output: 0 finished colour, 1 the same as light, 2 the sky's light itself
        uniform int uBodyCount;
        uniform vec3 uBodyDirection[4];
        uniform vec3 uBodyDisc[4];
        uniform vec4 uBodyShape[4];   // cos radius, limb darkening, flattening, cos flare reach
        uniform vec4 uBodyFlare[4];   // colour, falloff
        out vec4 fragColor;

        vec3 ToDisplay(vec3 hdr)
        {
            vec3 x = hdr * uExposure;
            vec3 c = clamp(x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0); // ACES fit
            return pow(c, vec3(1.0 / 2.2));
        }

        // Suns and moons: a disc (darker at its edge, squashed near the horizon) and a glow around it.
        vec3 Bodies(vec3 dir)
        {
            vec3 light = vec3(0.0);
            for (int i = 0; i < 4; i++)
            {
                if (i >= uBodyCount) break;
                vec3 body = uBodyDirection[i];
                vec4 shape = uBodyShape[i];
                float mu = dot(dir, body);
                float reach = max((mu - shape.w) / max(1.0 - shape.w, 1e-6), 0.0);
                light += uBodyFlare[i].rgb * pow(reach, uBodyFlare[i].a);
                vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), body) + vec3(1e-5, 0.0, 0.0));
                vec3 up = cross(body, east);
                vec2 offset = vec2(dot(dir, east), dot(dir, up) / shape.z);
                float radius = sqrt(max(1.0 - shape.x * shape.x, 1e-10));
                float r = length(offset) / radius;
                float edge = 1.0 - smoothstep(1.0 - max(fwidth(r), 1e-3) * 1.5, 1.0, r);
                if (mu > 0.0 && edge > 0.0)
                    light += uBodyDisc[i] * edge * (1.0 - shape.y * (1.0 - sqrt(max(1.0 - r * r, 0.0))));
            }
            return light * smoothstep(-0.004, 0.002, dir.y); // nothing below the horizon
        }

        void main()
        {
            vec4 a = uInverseViewProjection * vec4(vNdc, 0.0, 1.0);
            vec4 b = uInverseViewProjection * vec4(vNdc, 1.0, 1.0);
            vec3 dir = normalize(b.xyz / b.w - a.xyz / a.w);
            // Four bilinear taps half a texel apart: a soft upscale that also smooths the clouds' sampling noise.
            vec2 uv = vNdc * 0.5 + 0.5;
            vec2 texel = 0.5 / vec2(textureSize(uSky, 0));
            vec4 sky = (texture(uSky, uv + vec2(-texel.x, -texel.y)) + texture(uSky, uv + vec2(texel.x, -texel.y))
                + texture(uSky, uv + vec2(-texel.x, texel.y)) + texture(uSky, uv + vec2(texel.x, texel.y))) * 0.25;
            vec3 color = sky.rgb + Bodies(dir) * sky.a;
            bool raw = uPhysical > 0.5 && uOutput > 1.5;
            if (raw) color *= uExposure;
            else if (uPhysical > 0.5) color = ToDisplay(color);
            if (uOutput < 0.5) color += (fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233))) * 43758.5453) - 0.5) / 255.0; // against banding
            else if (!raw) color = pow(max(color, 0.0), vec3(2.2));
            fragColor = vec4(color, 1.0);
        }
        """;

    uint _skyProgram, _skyCompositeProgram, _skyVao;
    readonly Dictionary<(int W, int H), (uint Framebuffer, uint Texture)> _skyTargets = [];

    /// <summary>A reduced-resolution HDR target for the sky, one per size in use (the Scene and Game views differ).</summary>
    (uint Framebuffer, uint Texture) SkyTarget(int width, int height)
    {
        if (_skyTargets.TryGetValue((width, height), out var target)) return target;
        if (_skyTargets.Count >= 6)
        {
            foreach (var old in _skyTargets.Values) { gl.DeleteFramebuffer(old.Framebuffer); gl.DeleteTexture(old.Texture); }
            _skyTargets.Clear();
        }
        var texture = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, texture);
        gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba16f, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.HalfFloat, null);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        gl.BindTexture(TextureTarget.Texture2D, 0);
        var framebuffer = gl.GenFramebuffer();
        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previous);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
        gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, 0);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previous);
        return _skyTargets[(width, height)] = (framebuffer, texture);
    }

    internal void DrawSky(in SkyView sky, Matrix4x4 viewProjection)
    {
        using var profile = Profiler.Scope("Render: Sky");
        if (_skyProgram == 0)
        {
            _skyProgram = Link(SkyVertexShader, SkyFragmentShader, "Sky");
            _skyCompositeProgram = Link(SkyVertexShader, SkyCompositeShader, "Sky composite");
            _skyVao = gl.GenVertexArray(); // core profile needs one bound, even with no vertex data
            gl.UseProgram(_skyProgram);
            gl.Uniform1(gl.GetUniformLocation(_skyProgram, "uCloudNoise"), CloudShaderCode.NoiseUnit);
            gl.UseProgram(_skyCompositeProgram);
            gl.Uniform1(gl.GetUniformLocation(_skyCompositeProgram, "uSky"), 7);
        }
        Matrix4x4.Invert(viewProjection, out var inverse);
        var camera = RenderView.CameraPositionOf(viewProjection);

        // Pass 1: the sky's light into a smaller HDR target.
        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previousFramebuffer);
        Span<int> viewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, viewport);
        var scale = _capturing ? 1f : GraphicsSettings.Current.SkyScale; // reflection captures are small already: full detail
        var (width, height) = (Math.Max(1, (int)(viewport[2] * scale)), Math.Max(1, (int)(viewport[3] * scale)));
        var target = SkyTarget(width, height);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.Framebuffer);
        gl.Viewport(0, 0, (uint)width, (uint)height);

        var depthWasOn = gl.IsEnabled(EnableCap.DepthTest);
        var blendWasOn = gl.IsEnabled(EnableCap.Blend);
        gl.Disable(EnableCap.DepthTest);
        gl.Disable(EnableCap.Blend);
        gl.DepthMask(false);
        gl.BindVertexArray(_skyVao);

        gl.UseProgram(_skyProgram);
        int U(string name) => gl.GetUniformLocation(_skyProgram, name);
        void V(string name, Vector3 v) => gl.Uniform3(U(name), v.X, v.Y, v.Z);
        gl.UniformMatrix4(U("uInverseViewProjection"), 1, false, (float*)&inverse);
        gl.Uniform1(U("uGradient"), sky.Gradient ? 1f : 0f);
        V("uTop", sky.Top);
        V("uHorizon", sky.Horizon);
        V("uGround", sky.Ground);
        V("uFlat", sky.Flat);
        gl.Uniform1(U("uSharpness"), sky.Sharpness);
        gl.Uniform1(U("uPhysical"), sky.Physical is null ? 0f : 1f);
        var at = sky.Physical?.Atmosphere ?? DefaultAtmosphere;
        V("uRayleigh", at.Rayleigh);
        gl.Uniform1(U("uRayleighHeight"), at.RayleighHeight);
        gl.Uniform1(U("uMieScattering"), at.MieScattering);
        gl.Uniform1(U("uMieExtinction"), at.MieExtinction);
        gl.Uniform1(U("uMieHeight"), at.MieHeight);
        gl.Uniform1(U("uMieG"), at.MieAnisotropy);
        V("uOzone", at.Ozone);
        gl.Uniform1(U("uOzoneAltitude"), at.OzoneAltitude);
        gl.Uniform1(U("uOzoneThickness"), at.OzoneThickness);
        gl.Uniform1(U("uPlanetRadius"), at.PlanetRadius);
        gl.Uniform1(U("uAtmosphereRadius"), at.AtmosphereRadius);
        gl.Uniform1(U("uMultipleScattering"), at.MultipleScattering);
        V("uGroundAlbedo", at.GroundAlbedo);
        V("uNightLight", sky.Physical is null ? Vector3.Zero : at.NightLight);
        V("uSunIlluminance", sky.Physical?.SunIlluminance ?? Vector3.Zero);
        V("uSunDirection", sky.Physical?.SunDirection ?? Vector3.UnitY);
        gl.Uniform1(U("uCameraAltitude"), camera.Y / 1000f); // metres to km
        gl.Uniform2(U("uCameraXZ"), camera.X, camera.Z);
        SetCloudUniforms(_skyProgram, sky.Clouds, shadowStrength: 0);
        if (sky.Clouds is { } clouds)
        {
            V("uCloudSunColor", clouds.SunColor);
            V("uCloudAmbient", clouds.Ambient);
            V("uCloudSunDirection", clouds.SunDirection);
            gl.Uniform1(U("uCloudSilverLining"), clouds.SilverLining);
            gl.Uniform1(U("uCloudSteps"), Math.Clamp(clouds.Steps, 4, 128));
        }
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        // Pass 2: stretched to the view, with suns and moons.
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previousFramebuffer);
        gl.Viewport(viewport[0], viewport[1], (uint)viewport[2], (uint)viewport[3]);
        gl.UseProgram(_skyCompositeProgram);
        int C(string name) => gl.GetUniformLocation(_skyCompositeProgram, name);
        gl.ActiveTexture(TextureUnit.Texture7);
        gl.BindTexture(TextureTarget.Texture2D, target.Texture);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.UniformMatrix4(C("uInverseViewProjection"), 1, false, (float*)&inverse);
        gl.Uniform1(C("uPhysical"), sky.Physical is null ? 0f : 1f);
        gl.Uniform1(C("uExposure"), sky.Physical?.Exposure ?? 1f);
        gl.Uniform1(C("uOutput"), (float)(int)sky.Output);
        var bodies = sky.Bodies ?? [];
        var count = Math.Min(bodies.Length, SkyView.MaxBodies);
        gl.Uniform1(C("uBodyCount"), count);
        Span<float> directions = stackalloc float[12], discs = stackalloc float[12], shapes = stackalloc float[16], flares = stackalloc float[16];
        for (var i = 0; i < count; i++)
        {
            var body = bodies[i];
            (directions[i * 3], directions[i * 3 + 1], directions[i * 3 + 2]) = (body.Direction.X, body.Direction.Y, body.Direction.Z);
            (discs[i * 3], discs[i * 3 + 1], discs[i * 3 + 2]) = (body.DiscColor.X, body.DiscColor.Y, body.DiscColor.Z);
            (shapes[i * 4], shapes[i * 4 + 1], shapes[i * 4 + 2], shapes[i * 4 + 3]) = (body.CosRadius, body.LimbDarkening, MathF.Max(body.Flattening, 0.05f), body.FlareCos);
            (flares[i * 4], flares[i * 4 + 1], flares[i * 4 + 2], flares[i * 4 + 3]) = (body.FlareColor.X, body.FlareColor.Y, body.FlareColor.Z, body.FlareFalloff);
        }
        fixed (float* d = directions) gl.Uniform3(C("uBodyDirection"), 4, d);
        fixed (float* d = discs) gl.Uniform3(C("uBodyDisc"), 4, d);
        fixed (float* d = shapes) gl.Uniform4(C("uBodyShape"), 4, d);
        fixed (float* d = flares) gl.Uniform4(C("uBodyFlare"), 4, d);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        gl.BindVertexArray(0);
        gl.DepthMask(true);
        if (depthWasOn) gl.Enable(EnableCap.DepthTest);
        if (blendWasOn) gl.Enable(EnableCap.Blend);
        gl.UseProgram(0);
    }

    static readonly Atmosphere DefaultAtmosphere = new();

    // ---------------------------------------------------------------- textures

    /// <summary>Shader textures use units 11–15 (below are ImGui, shadows, clouds, the sky and ink lines).</summary>
    const int FirstTextureUnit = 11, MaxTextures = 5;

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Texture, GpuTexture> _textures = new();
    readonly Dictionary<Vector4, uint> _plainTextures = [];

    sealed class GpuTexture(uint id, int version)
    {
        public readonly uint Id = id;
        public int Version = version;
        ~GpuTexture() => DeadTextures.Enqueue(Id);
    }

    /// <summary>The GPU texture id of an image, for showing it in the editor's own interface (slots show what they hold).</summary>
    public nint InterfaceTextureOf(Texture texture) => (nint)GpuTextureOf(texture).Id;

    /// <summary>The GPU copy of an image, refreshed if its pixels changed since (painted terrain).</summary>
    GpuTexture GpuTextureOf(Texture texture)
    {
        var gpu = _textures.GetValue(texture, UploadTexture);
        if (gpu.Version != texture.Version)
        {
            gl.BindTexture(TextureTarget.Texture2D, gpu.Id);
            fixed (byte* pixels = texture.Pixels)
                gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)texture.Width, (uint)texture.Height, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
            gl.GenerateMipmap(TextureTarget.Texture2D);
            gl.BindTexture(TextureTarget.Texture2D, 0);
            gpu.Version = texture.Version;
        }
        return gpu;
    }

    /// <summary>Binds a shader's textures: each one's image, or a 1×1 stand-in in its fallback colour.</summary>
    void BindTextures(GpuShader program, ReadOnlySpan<Vector4> values, ReadOnlySpan<string?> paths)
    {
        var properties = program.Shader.Properties;
        var slot = 0;
        for (var i = 0; i < properties.Count && slot < MaxTextures; i++)
        {
            if (properties[i].Kind != ShaderPropertyKind.Texture) continue;
            var path = i < paths.Length ? paths[i] : null;
            var texture = string.IsNullOrEmpty(path) ? null : Textures.Load(path);
            gl.ActiveTexture(TextureUnit.Texture0 + FirstTextureUnit + slot);
            gl.BindTexture(TextureTarget.Texture2D, texture is null ? Plain(properties[i].Fallback ?? Vector4.One) : GpuTextureOf(texture).Id);
            slot++;
        }
        gl.ActiveTexture(TextureUnit.Texture0);
    }

    GpuTexture UploadTexture(Texture texture)
    {
        var id = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, id);
        fixed (byte* pixels = texture.Pixels)
            gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)texture.Width, (uint)texture.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        gl.GenerateMipmap(TextureTarget.Texture2D);
        gl.BindTexture(TextureTarget.Texture2D, 0);
        return new GpuTexture(id, texture.Version);
    }

    uint Plain(Vector4 color)
    {
        if (_plainTextures.TryGetValue(color, out var id)) return id;
        id = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, id);
        Span<byte> pixel = [(byte)(Math.Clamp(color.X, 0, 1) * 255), (byte)(Math.Clamp(color.Y, 0, 1) * 255), (byte)(Math.Clamp(color.Z, 0, 1) * 255), (byte)(Math.Clamp(color.W, 0, 1) * 255)];
        fixed (byte* p = pixel) gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        gl.BindTexture(TextureTarget.Texture2D, 0);
        return _plainTextures[color] = id;
    }

    // ---------------------------------------------------------------- ink outlines

    const string InkGBufferVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        uniform mat4 uWorld;
        uniform mat4 uViewProjection;
        uniform mat3 uNormalMatrix;
        uniform vec3 uRenderOrigin; // uWorld and uViewProjection are relative to it (see the surface vertex shader)
        out vec3 vNormal;
        out vec3 vWorld;
        void main()
        {
            vec4 world = uWorld * vec4(aPosition, 1.0);
            vWorld = world.xyz + uRenderOrigin;
            vNormal = uNormalMatrix * aNormal;
            gl_Position = uViewProjection * world;
        }
        """;

    // Per pixel: the surface's normal and 1/depth, its ink, and its ink settings (packed, see InkShape).
    const string InkGBufferFragment = """
        #version 330 core
        in vec3 vNormal;
        in vec3 vWorld;
        uniform vec3 uCameraPosition, uCameraForward;
        uniform vec4 uInk, uInkShape;
        layout(location = 0) out vec4 outNormalDepth;
        layout(location = 1) out vec4 outInk;
        layout(location = 2) out vec4 outShape;
        void main()
        {
            vec3 n = normalize(vNormal);
            if (!gl_FrontFacing) n = -n;
            float depth = max(dot(vWorld - uCameraPosition, uCameraForward), 1e-3);
            outNormalDepth = vec4(n, 1.0 / depth); // 0 where nothing was drawn (the cleared value)
            outInk = uInk;
            outShape = uInkShape;
        }
        """;

    // Finds edges: between a surface and what's behind it (depth steps), and creases (normal changes) within an
    // object, searching outwards up to each surface's line width; inks with the front surface's colour.
    const string InkCompositeFragment = """
        #version 330 core
        in vec2 vNdc;
        uniform sampler2D uNormalDepth, uInk, uShape;
        uniform vec2 uTexel;
        uniform int uMaxRadius;
        uniform float uHdr;
        out vec4 fragColor;

        struct Surface { vec3 n; float d; vec3 ink; float strength; bool thin; float width; float creaseCos; float sensitivity; bool inner; float id; };

        Surface Fetch(vec2 uv)
        {
            vec4 a = texture(uNormalDepth, uv), b = texture(uInk, uv), c = texture(uShape, uv);
            Surface s;
            s.n = a.xyz;
            s.d = a.w > 0.0 ? 1.0 / a.w : 1e9;
            s.ink = b.rgb;
            s.thin = b.a >= 0.495;
            s.strength = clamp((b.a - (s.thin ? 0.5 : 0.0)) / 0.49, 0.0, 1.0);
            s.width = c.x * 16.0;
            s.creaseCos = c.y * 2.0 - 1.0;
            s.inner = c.z >= 0.495;
            s.sensitivity = clamp((c.z - (s.inner ? 0.5 : 0.0)) / 0.49, 0.0, 1.0);
            s.id = c.w;
            return s;
        }

        // Whether a line separates p and q; if so, the front surface (whose ink it is).
        bool Edge(Surface p, Surface q, out Surface front)
        {
            bool pFront = p.d <= q.d;
            front = pFront ? p : q;
            Surface back = pFront ? q : p;
            if (front.strength <= 0.0) return false;
            float jump = (back.d - front.d) / max(front.d, 1e-3);
            float threshold = mix(0.6, 0.015, front.sensitivity);
            bool same = abs(front.id - back.id) < 0.5 / 255.0 && back.d < 1e8;
            if (jump > threshold) return !same || front.inner;
            return front.inner && same && dot(front.n, back.n) < front.creaseCos;
        }

        void main()
        {
            vec2 uv = vNdc * 0.5 + 0.5;
            Surface p = Fetch(uv);
            float best = 1e9;
            vec4 ink = vec4(0.0);
            const vec2 dirs[8] = vec2[8](vec2(1, 0), vec2(-1, 0), vec2(0, 1), vec2(0, -1),
                vec2(0.7071, 0.7071), vec2(-0.7071, 0.7071), vec2(0.7071, -0.7071), vec2(-0.7071, -0.7071));
            for (int r = 1; r <= 8; r++)
            {
                if (r > uMaxRadius || float(r) >= best) break;
                for (int i = 0; i < 8; i++)
                {
                    Surface q = Fetch(uv + dirs[i] * float(r) * uTexel);
                    Surface front;
                    if (!Edge(p, q, front)) continue;
                    float width = front.width * (front.thin ? clamp(10.0 / front.d, 0.35, 1.0) : 1.0);
                    // Lines are drawn either side of the edge, each half as wide.
                    float reach = max(width * 0.5, 0.75);
                    if (float(r) - 0.5 > reach) continue;
                    float coverage = clamp(reach - float(r) + 1.0, 0.0, 1.0);
                    if (float(r) < best || coverage * front.strength > ink.a)
                    {
                        best = float(r);
                        ink = vec4(front.ink, coverage * front.strength);
                    }
                }
            }
            fragColor = vec4(uHdr > 0.5 ? pow(ink.rgb, vec3(2.2)) : ink.rgb, ink.a);
        }
        """;

    uint _inkGBufferProgram, _inkCompositeProgram;
    readonly Dictionary<(int W, int H), (uint Framebuffer, uint[] Textures, uint Depth)> _inkTargets = [];

    (uint Framebuffer, uint[] Textures, uint Depth) InkTarget(int width, int height)
    {
        if (_inkTargets.TryGetValue((width, height), out var target)) return target;
        if (_inkTargets.Count >= 4)
        {
            foreach (var old in _inkTargets.Values)
            {
                gl.DeleteFramebuffer(old.Framebuffer);
                gl.DeleteTextures(old.Textures);
                gl.DeleteRenderbuffer(old.Depth);
            }
            _inkTargets.Clear();
        }
        var framebuffer = gl.GenFramebuffer();
        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previous);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
        var textures = new uint[3];
        for (var i = 0; i < 3; i++)
        {
            textures[i] = gl.GenTexture();
            gl.BindTexture(TextureTarget.Texture2D, textures[i]);
            var (format, type) = i == 0 ? (InternalFormat.Rgba16f, PixelType.HalfFloat) : (InternalFormat.Rgba8, PixelType.UnsignedByte);
            gl.TexImage2D(TextureTarget.Texture2D, 0, format, (uint)width, (uint)height, 0, PixelFormat.Rgba, type, null);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0 + i, TextureTarget.Texture2D, textures[i], 0);
        }
        gl.BindTexture(TextureTarget.Texture2D, 0);
        var depth = gl.GenRenderbuffer();
        gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
        gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)width, (uint)height);
        gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, depth);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previous);
        return _inkTargets[(width, height)] = (framebuffer, textures, depth);
    }

    // The surfaces pass is shared with ambient occlusion: when both run in a frame, it's drawn once.
    (int Width, int Height, uint[] Textures)? _surfaces;

    /// <summary>Draws every solid surface's normal, depth and ink settings into the ink target (once per frame and size).</summary>
    uint[] RenderSurfaces(in RenderView view, ReadOnlySpan<OutlineObject> objects, int width, int height)
    {
        if (_surfaces is { } fresh && fresh.Width == width && fresh.Height == height) return fresh.Textures;
        if (_inkGBufferProgram == 0)
        {
            _inkGBufferProgram = Link(InkGBufferVertex, InkGBufferFragment, "Ink surfaces");
            _inkCompositeProgram = Link(SkyVertexShader, InkCompositeFragment, "Ink lines");
            gl.UseProgram(_inkCompositeProgram);
            for (var i = 0; i < 3; i++) gl.Uniform1(gl.GetUniformLocation(_inkCompositeProgram, i switch { 0 => "uNormalDepth", 1 => "uInk", _ => "uShape" }), 8 + i);
        }
        var target = InkTarget(width, height);
        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previousFramebuffer);
        var blendWasOn = gl.IsEnabled(EnableCap.Blend);
        Span<int> savedViewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, savedViewport);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, target.Framebuffer);
        gl.Viewport(0, 0, (uint)width, (uint)height);
        Span<GLEnum> buffers = [GLEnum.ColorAttachment0, GLEnum.ColorAttachment1, GLEnum.ColorAttachment2];
        gl.DrawBuffers(3, buffers);
        gl.ClearColor(0, 0, 0, 0);
        gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        gl.Enable(EnableCap.DepthTest);
        gl.DepthMask(true);
        gl.Disable(EnableCap.Blend);
        gl.Disable(EnableCap.CullFace); // both sides: thin parts and open meshes still hide what's behind
        gl.UseProgram(_inkGBufferProgram);
        int U(string name) => Location(_inkGBufferProgram, name);
        var viewProjection = view.RelativeVP;
        gl.UniformMatrix4(U("uViewProjection"), 1, false, (float*)&viewProjection);
        gl.Uniform3(U("uRenderOrigin"), view.Origin.X, view.Origin.Y, view.Origin.Z);
        var forward = RenderView.ForwardOf(view.ViewProjection);
        gl.Uniform3(U("uCameraPosition"), view.CameraPosition.X, view.CameraPosition.Y, view.CameraPosition.Z);
        gl.Uniform3(U("uCameraForward"), forward.X, forward.Y, forward.Z);
        foreach (var o in objects)
        {
            if (o.Mesh.Indices.Count == 0) continue;
            var gpu = GpuOf(o.Mesh);
            var world = o.World;
            var normalMatrix = Matrix4x4.Invert(world, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
            Span<float> normal3 =
            [
                normalMatrix.M11, normalMatrix.M12, normalMatrix.M13,
                normalMatrix.M21, normalMatrix.M22, normalMatrix.M23,
                normalMatrix.M31, normalMatrix.M32, normalMatrix.M33,
            ];
            world = view.Rebase(world);
            gl.UniformMatrix4(U("uWorld"), 1, false, (float*)&world);
            fixed (float* n = normal3) gl.UniformMatrix3(U("uNormalMatrix"), 1, false, n);
            // Packed: ink rgb + (strength × 0.49, +0.5 when lines thin with distance); width/16, crease cos, sensitivity (+0.5 for inner lines), id.
            gl.Uniform4(U("uInk"), o.Color.X, o.Color.Y, o.Color.Z, o.Strength * 0.49f + (o.ThinWithDistance ? 0.5f : 0));
            gl.Uniform4(U("uInkShape"), Math.Clamp(o.Width / 16, 0, 1), MathF.Cos(float.DegreesToRadians(o.CreaseAngle)) * 0.5f + 0.5f,
                o.DepthSensitivity * 0.49f + (o.InnerLines ? 0.5f : 0), o.Id / 255f);
            gl.BindVertexArray(gpu.Vao);
            gl.DrawElements(PrimitiveType.Triangles, gpu.IndexCount, DrawElementsType.UnsignedInt, (void*)0);
        }
        gl.BindVertexArray(0);
        gl.Enable(EnableCap.CullFace);
        if (blendWasOn) gl.Enable(EnableCap.Blend);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previousFramebuffer);
        gl.Viewport(savedViewport[0], savedViewport[1], (uint)savedViewport[2], (uint)savedViewport[3]);
        _surfaces = (width, height, target.Textures);
        return target.Textures;
    }

    /// <summary>A new frame: last frame's surfaces pass is out of date.</summary>
    internal void BeginFrame()
    {
        _surfaces = null;
        _ssr = null;
        _probeUse = default;
    }

    internal void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects)
    {
        using var profile = Profiler.Scope("Render: Outlines");
        if (objects.Length == 0) return;
        Span<int> viewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, viewport);
        var (width, height) = (Math.Max(1, viewport[2]), Math.Max(1, viewport[3]));
        var blendWasOn = gl.IsEnabled(EnableCap.Blend);
        var textures = RenderSurfaces(view, objects, width, height);
        var maxWidth = 0f;
        foreach (var o in objects) if (o.Strength > 0) maxWidth = MathF.Max(maxWidth, o.Width);

        // The lines, blended over the frame.
        gl.Viewport(viewport[0], viewport[1], (uint)viewport[2], (uint)viewport[3]);
        gl.Disable(EnableCap.DepthTest);
        gl.DepthMask(false);
        gl.Enable(EnableCap.Blend);
        gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        gl.UseProgram(_inkCompositeProgram);
        for (var i = 0; i < 3; i++)
        {
            gl.ActiveTexture(TextureUnit.Texture8 + i);
            gl.BindTexture(TextureTarget.Texture2D, textures[i]);
        }
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.Uniform2(Location(_inkCompositeProgram, "uTexel"), 1f / width, 1f / height);
        gl.Uniform1(Location(_inkCompositeProgram, "uMaxRadius"), Math.Clamp((int)MathF.Ceiling(maxWidth * 0.5f + 1), 1, 8));
        gl.Uniform1(Location(_inkCompositeProgram, "uHdr"), view.Hdr ? 1f : 0f);
        if (_skyVao == 0) _skyVao = gl.GenVertexArray();
        gl.BindVertexArray(_skyVao);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        gl.BindVertexArray(0);
        gl.DepthMask(true);
        gl.Enable(EnableCap.DepthTest);
        if (!blendWasOn) gl.Disable(EnableCap.Blend);
        gl.UseProgram(0);
    }

    // ---------------------------------------------------------------- clouds

    uint _cloudNoise, _cloudStandIn;

    /// <summary>The cloud noise on its texture unit: the real 3D noise while clouds are on, a 1×1×1 stand-in otherwise.</summary>
    void BindCloudNoise(bool clouds)
    {
        gl.ActiveTexture(TextureUnit.Texture0 + CloudShaderCode.NoiseUnit);
        if (clouds)
        {
            if (_cloudNoise == 0) _cloudNoise = CreateNoise(CloudNoise.Size, CloudNoise.Texture, mipmaps: true);
            gl.BindTexture(TextureTarget.Texture3D, _cloudNoise);
        }
        else
        {
            if (_cloudStandIn == 0) _cloudStandIn = CreateNoise(1, [0, 0, 0, 255], mipmaps: false);
            gl.BindTexture(TextureTarget.Texture3D, _cloudStandIn);
        }
        gl.ActiveTexture(TextureUnit.Texture0);
    }

    uint CreateNoise(int size, byte[] data, bool mipmaps)
    {
        var texture = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture3D, texture);
        fixed (byte* p = data)
            gl.TexImage3D(TextureTarget.Texture3D, 0, InternalFormat.Rgba8, (uint)size, (uint)size, (uint)size, 0, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)(mipmaps ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear));
        gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapR, (int)TextureWrapMode.Repeat);
        if (mipmaps) gl.GenerateMipmap(TextureTarget.Texture3D);
        gl.BindTexture(TextureTarget.Texture3D, 0);
        return texture;
    }

    /// <summary>The clouds' shape uniforms (shared GLSL), on whichever program is in use.</summary>
    void SetCloudUniforms(uint program, CloudView? clouds, float shadowStrength)
    {
        BindCloudNoise(clouds is not null);
        gl.Uniform1(Location(program, "uCloudsOn"), clouds is null ? 0f : 1f);
        gl.Uniform1(Location(program, "uCloudShadow"), shadowStrength);
        if (clouds is not { } c) return;
        gl.Uniform1(Location(program, "uCloudCoverage"), c.Coverage);
        gl.Uniform1(Location(program, "uCloudDensity"), c.Density);
        gl.Uniform1(Location(program, "uCloudBase"), c.Base);
        gl.Uniform1(Location(program, "uCloudThickness"), c.Thickness);
        gl.Uniform1(Location(program, "uCloudSize"), c.Size);
        gl.Uniform1(Location(program, "uCloudDetail"), c.Detail);
        gl.Uniform2(Location(program, "uCloudWind"), c.Wind.X, c.Wind.Y);
    }

    readonly Dictionary<(uint Program, string Name), int> _locations = [];

    int Location(uint program, string name)
    {
        if (!_locations.TryGetValue((program, name), out var location)) _locations[(program, name)] = location = gl.GetUniformLocation(program, name);
        return location;
    }

    /// <summary>
    /// Points a surface program's samplers at their texture units once, when it's linked, so none is ever left on
    /// unit 0 or pointing at a texture of the wrong kind.
    /// </summary>
    void AssignSamplerUnits(uint program, Shader shader)
    {
        gl.UseProgram(program);
        var textures = shader.Properties.Where(p => p.Kind == ShaderPropertyKind.Texture).ToList();
        for (var i = 0; i < textures.Count && i < MaxTextures; i++) gl.Uniform1(gl.GetUniformLocation(program, $"t_{textures[i].Name}"), FirstTextureUnit + i);
        gl.Uniform1(gl.GetUniformLocation(program, "uShadowMap"), 1);
        for (var i = 0; i < 4; i++) gl.Uniform1(gl.GetUniformLocation(program, $"uLocalShadowMap{i}"), 2 + i);
        gl.Uniform1(gl.GetUniformLocation(program, "uCloudNoise"), CloudShaderCode.NoiseUnit);
        gl.Uniform1(gl.GetUniformLocation(program, "uReflectionSky"), SkyCubeUnit);
        gl.Uniform1(gl.GetUniformLocation(program, "uReflectionProbe"), ProbeCubeUnit);
        gl.Uniform1(gl.GetUniformLocation(program, "uSsrNormalDepth"), SsrDepthUnit);
        gl.Uniform1(gl.GetUniformLocation(program, "uSsrColor"), SsrColorUnit);
        gl.UseProgram(0);
    }

    // ---------------------------------------------------------------- shadows

    const string DepthVertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        uniform mat4 uWorld;
        uniform mat4 uLightViewProjection;
        void main() { gl_Position = uLightViewProjection * (uWorld * vec4(aPosition, 1.0)); }
        """;

    const string DepthFragmentShader = """
        #version 330 core
        void main() { }
        """;

    uint _depthProgram, _shadowTexture, _shadowFramebuffer;
    int _uDepthWorld, _uDepthLightViewProjection, _shadowSize;

    /// <summary>The main light's cascades: one depth layer each, in a texture array (all the same size).</summary>
    void EnsureShadowTexture(int size)
    {
        size = Math.Clamp(size, 1, 8192);
        if (_shadowTexture != 0 && (_shadowSize >= size || size == 1)) return;
        if (_shadowTexture != 0) gl.DeleteTexture(_shadowTexture);
        _shadowTexture = gl.GenTexture();
        _shadowSize = size;
        gl.BindTexture(TextureTarget.Texture2DArray, _shadowTexture);
        gl.TexImage3D(TextureTarget.Texture2DArray, 0, InternalFormat.DepthComponent24, (uint)size, (uint)size, GraphicsSettings.MaxCascades, 0,
            PixelFormat.DepthComponent, PixelType.UnsignedInt, null);
        gl.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        // Hardware depth comparison: the shader's texture() answers "lit?" with free 2×2 smoothing.
        gl.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureCompareMode, (int)TextureCompareMode.CompareRefToTexture);
        gl.TexParameter(TextureTarget.Texture2DArray, TextureParameterName.TextureCompareFunc, (int)DepthFunction.Lequal);
        gl.BindTexture(TextureTarget.Texture2DArray, 0);
        if (_shadowFramebuffer == 0) _shadowFramebuffer = gl.GenFramebuffer();
    }

    internal void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters)
    {
        using var profile = Profiler.Scope("Render: Sun Shadows");
        var size = Math.Clamp(shadow.Resolution, 16, 8192);
        if (_shadowTexture == 0 || _shadowSize != size)
        {
            if (_shadowTexture != 0) gl.DeleteTexture(_shadowTexture);
            _shadowTexture = 0;
            EnsureShadowTexture(size);
        }
        if (_depthProgram == 0)
        {
            _depthProgram = Link(DepthVertexShader, DepthFragmentShader, "Shadow depth");
            _uDepthWorld = gl.GetUniformLocation(_depthProgram, "uWorld");
            _uDepthLightViewProjection = gl.GetUniformLocation(_depthProgram, "uLightViewProjection");
        }

        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previousFramebuffer);
        Span<int> previousViewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, previousViewport);

        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFramebuffer);
        gl.DrawBuffer(DrawBufferMode.None);
        gl.ReadBuffer(ReadBufferMode.None);
        gl.Viewport(0, 0, (uint)_shadowSize, (uint)_shadowSize);
        gl.Enable(EnableCap.PolygonOffsetFill);
        gl.PolygonOffset(1.5f, 3f); // pushes depths back a little, against self-shadowing stripes
        gl.Disable(EnableCap.CullFace); // planes and quads cast shadows from both sides
        gl.UseProgram(_depthProgram);

        for (var layer = 0; layer < Math.Min(shadow.Cascades.Length, GraphicsSettings.MaxCascades); layer++)
        {
            gl.FramebufferTextureLayer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, _shadowTexture, 0, layer);
            gl.Clear(ClearBufferMask.DepthBufferBit);
            var viewProjection = shadow.Cascades[layer].LightViewProjection;
            gl.UniformMatrix4(_uDepthLightViewProjection, 1, false, (float*)&viewProjection);
            foreach (var caster in casters)
            {
                if (caster.Mesh.Indices.Count == 0 || !InShadowBox(caster, viewProjection)) continue;
                var gpu = GpuOf(caster.Mesh);
                var world = caster.World;
                gl.UniformMatrix4(_uDepthWorld, 1, false, (float*)&world);
                gl.BindVertexArray(gpu.Vao);
                gl.DrawElements(PrimitiveType.Triangles, gpu.IndexCount, DrawElementsType.UnsignedInt, (void*)0);
            }
        }
        gl.BindVertexArray(0);
        gl.UseProgram(0);

        gl.Disable(EnableCap.PolygonOffsetFill);
        gl.Enable(EnableCap.CullFace);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previousFramebuffer);
        gl.Viewport(previousViewport[0], previousViewport[1], (uint)previousViewport[2], (uint)previousViewport[3]);
    }

    /// <summary>
    /// Whether a caster's bounding sphere overlaps a cascade's box side to side, or lies in front of its far end
    /// (anything between the box and the light still casts into it).
    /// </summary>
    static bool InShadowBox(in ShadowCaster caster, in Matrix4x4 lightViewProjection)
    {
        var w = caster.World;
        var scale = MathF.Sqrt(MathF.Max(new Vector3(w.M11, w.M12, w.M13).LengthSquared(),
            MathF.Max(new Vector3(w.M21, w.M22, w.M23).LengthSquared(), new Vector3(w.M31, w.M32, w.M33).LengthSquared())));
        var bounds = caster.Mesh.Bounds;
        var center = Vector3.Transform(bounds.Center, w);
        var radius = (bounds.Size * 0.5f).Length() * scale;
        var m = lightViewProjection; // orthographic: the same NDC per metre everywhere
        var rx = radius * new Vector3(m.M11, m.M21, m.M31).Length();
        var ry = radius * new Vector3(m.M12, m.M22, m.M32).Length();
        var rz = radius * new Vector3(m.M13, m.M23, m.M33).Length();
        var clip = Vector4.Transform(new Vector4(center, 1), m);
        return MathF.Abs(clip.X) <= 1 + rx && MathF.Abs(clip.Y) <= 1 + ry && clip.Z - rz <= 1;
    }

    GpuShader ProgramFor(Shader shader)
    {
        if (shader.Error is not null) return ErrorShader();
        if (_shaders.TryGetValue(shader.Reference, out var cached))
        {
            if (ReferenceEquals(cached.Shader, shader)) return cached;
            if (cached.Program != (_errorShader?.Program ?? 0)) gl.DeleteProgram(cached.Program);
            _shaders.Remove(shader.Reference);
        }

        var program = TryLink(Shaders.VertexSource, Shaders.FragmentSource(shader), out var error);
        GpuShader result;
        if (program == 0)
        {
            var where = shader.IsBuiltIn ? $"Built-in shader {shader.Name}" : shader.Reference;
            shader.CompileError = error;
            Log.Error($"{where} has errors (lines are in the surface block's file):\n{error}");
            result = new GpuShader(shader, ErrorShader().Program, gl); // its uniform lookups just come back -1
        }
        else
        {
            shader.CompileError = null;
            AssignSamplerUnits(program, shader);
            result = new GpuShader(shader, program, gl);
        }
        _shaders[shader.Reference] = result;
        return result;
    }

    GpuShader ErrorShader() => _errorShader ??= new GpuShader(Shaders.Error, TryLink(Shaders.VertexSource, Shaders.FragmentSource(Shaders.Error), out _), gl);

    /// <summary>Compiles and links; 0 with the GPU's messages when that fails.</summary>
    uint TryLink(string vertexSource, string fragmentSource, out string error)
    {
        error = "";
        var vs = CompileQuiet(ShaderType.VertexShader, vertexSource, ref error);
        var fs = CompileQuiet(ShaderType.FragmentShader, fragmentSource, ref error);
        if (error.Length > 0)
        {
            gl.DeleteShader(vs);
            gl.DeleteShader(fs);
            return 0;
        }
        var program = gl.CreateProgram();
        gl.AttachShader(program, vs);
        gl.AttachShader(program, fs);
        gl.LinkProgram(program);
        gl.DeleteShader(vs);
        gl.DeleteShader(fs);
        gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out var linked);
        if (linked != 0) return program;
        error = gl.GetProgramInfoLog(program).Trim();
        gl.DeleteProgram(program);
        return 0;
    }

    uint CompileQuiet(ShaderType type, string source, ref string error)
    {
        var shader = gl.CreateShader(type);
        gl.ShaderSource(shader, source);
        gl.CompileShader(shader);
        gl.GetShader(shader, ShaderParameterName.CompileStatus, out var ok);
        if (ok == 0) error += gl.GetShaderInfoLog(shader).Trim();
        return shader;
    }

    /// <summary>The GPU copy of a mesh, uploaded on first use and refreshed when an animation has moved its vertices.</summary>
    GpuMesh GpuOf(Mesh mesh)
    {
        var gpu = _meshes.GetValue(mesh, Upload);
        if (gpu.Version != mesh.Version)
        {
            var interleaved = Interleave(mesh);
            gl.BindBuffer(BufferTargetARB.ArrayBuffer, gpu.Vbo);
            fixed (float* data = interleaved)
                gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)(interleaved.Length * sizeof(float)), data);
            gpu.Version = mesh.Version;
        }
        return gpu;
    }

    static float[] Interleave(Mesh mesh)
    {
        // Position, normal, texture coordinate (0,0 where a mesh has none).
        var interleaved = new float[mesh.Positions.Count * 8];
        for (var i = 0; i < mesh.Positions.Count; i++)
        {
            var (p, n) = (mesh.Positions[i], mesh.Normals[i]);
            var uv = mesh.UVs is { } uvs ? uvs[i] : Vector2.Zero;
            interleaved[i * 8 + 0] = p.X; interleaved[i * 8 + 1] = p.Y; interleaved[i * 8 + 2] = p.Z;
            interleaved[i * 8 + 3] = n.X; interleaved[i * 8 + 4] = n.Y; interleaved[i * 8 + 5] = n.Z;
            interleaved[i * 8 + 6] = uv.X; interleaved[i * 8 + 7] = uv.Y;
        }
        return interleaved;
    }

    GpuMesh Upload(Mesh mesh)
    {
        var interleaved = Interleave(mesh);
        var indices = mesh.Indices.ToArray();

        var vao = gl.GenVertexArray();
        var vbo = gl.GenBuffer();
        var ebo = gl.GenBuffer();
        gl.BindVertexArray(vao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        fixed (float* data = interleaved)
            gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(interleaved.Length * sizeof(float)), data, mesh.Skin is null && mesh.Version == 0 ? BufferUsageARB.StaticDraw : BufferUsageARB.DynamicDraw);
        gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, ebo);
        fixed (uint* data = indices)
            gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(indices.Length * sizeof(uint)), data, BufferUsageARB.StaticDraw);
        const uint stride = 8 * sizeof(float);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
        gl.EnableVertexAttribArray(2);
        gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, (void*)(6 * sizeof(float)));
        gl.BindVertexArray(0);
        return new GpuMesh(vao, vbo, ebo, (uint)indices.Length, mesh.Version);
    }

    void EnsureMeshProgram()
    {
        if (_meshProgram != 0) return;
        _meshProgram = Link(MeshVertexShader, MeshFragmentShader, "Mesh");
        _uWorld = gl.GetUniformLocation(_meshProgram, "uWorld");
        _uMeshViewProjection = gl.GetUniformLocation(_meshProgram, "uViewProjection");
        _uNormalMatrix = gl.GetUniformLocation(_meshProgram, "uNormalMatrix");
        _uColor = gl.GetUniformLocation(_meshProgram, "uColor");
        _uLightDirection = gl.GetUniformLocation(_meshProgram, "uLightDirection");
        _uLightColor = gl.GetUniformLocation(_meshProgram, "uLightColor");
        _uAmbient = gl.GetUniformLocation(_meshProgram, "uAmbient");
    }

    uint Link(string vertexSource, string fragmentSource, string name)
    {
        var program = gl.CreateProgram();
        var vs = Compile(ShaderType.VertexShader, vertexSource);
        var fs = Compile(ShaderType.FragmentShader, fragmentSource);
        gl.AttachShader(program, vs);
        gl.AttachShader(program, fs);
        gl.LinkProgram(program);
        gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out var linked);
        if (linked == 0) Log.Error($"{name} shader failed to link: {gl.GetProgramInfoLog(program)}");
        gl.DeleteShader(vs);
        gl.DeleteShader(fs);
        return program;
    }

    void EnsureLineResources()
    {
        if (_program != 0) return;

        _program = Link(VertexShader, FragmentShader, "Line");
        _viewProjectionLocation = gl.GetUniformLocation(_program, "uViewProjection");

        _vao = gl.GenVertexArray();
        _vbo = gl.GenBuffer();
        gl.BindVertexArray(_vao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        var stride = (uint)sizeof(ColoredVertex);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, stride, (void*)Marshal.OffsetOf<ColoredVertex>("<Color>k__BackingField"));
        gl.BindVertexArray(0);
    }

    uint Compile(ShaderType type, string source)
    {
        var shader = gl.CreateShader(type);
        gl.ShaderSource(shader, source);
        gl.CompileShader(shader);
        gl.GetShader(shader, ShaderParameterName.CompileStatus, out var ok);
        if (ok == 0) Log.Error($"{type} failed to compile: {gl.GetShaderInfoLog(shader)}");
        return shader;
    }
}

/// <summary>A colour texture + depth buffer attached to a framebuffer.</summary>
public sealed unsafe class GlRenderTexture(GlGraphics graphics) : RenderTexture
{
    uint _framebuffer, _color, _depth;
    int _width, _height;
    bool _disposed;

    public uint TextureId => _color;
    public override int Width => _width;
    public override int Height => _height;

    public override void Render(int width, int height, Action<IRenderContext> draw)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width != _width || height != _height) Allocate(width, height);

        var gl = graphics.Gl;
        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previousFramebuffer);
        Span<int> previousViewport = stackalloc int[4];
        gl.GetInteger(GetPName.Viewport, previousViewport);
        var depthWasOn = gl.IsEnabled(EnableCap.DepthTest);
        var blendWasOn = gl.IsEnabled(EnableCap.Blend);
        var scissorWasOn = gl.IsEnabled(EnableCap.ScissorTest);
        var cullWasOn = gl.IsEnabled(EnableCap.CullFace);

        try
        {
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
            gl.Viewport(0, 0, (uint)width, (uint)height);
            gl.Disable(EnableCap.ScissorTest);
            gl.Enable(EnableCap.DepthTest);
            gl.DepthFunc(DepthFunction.Lequal);
            gl.Enable(EnableCap.Blend);
            gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            gl.Enable(EnableCap.CullFace);
            gl.CullFace(TriangleFace.Back);
            gl.FrontFace(FrontFaceDirection.Ccw);

            graphics.BeginFrame();
            draw(new Context(graphics, width, height));
        }
        finally
        {
            // Leave GL as the ImGui renderer expects it.
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previousFramebuffer);
            gl.Viewport(previousViewport[0], previousViewport[1], (uint)previousViewport[2], (uint)previousViewport[3]);
            Toggle(gl, EnableCap.DepthTest, depthWasOn);
            Toggle(gl, EnableCap.Blend, blendWasOn);
            Toggle(gl, EnableCap.ScissorTest, scissorWasOn);
            Toggle(gl, EnableCap.CullFace, cullWasOn);
        }
    }

    static void Toggle(GL gl, EnableCap cap, bool on)
    {
        if (on) gl.Enable(cap);
        else gl.Disable(cap);
    }

    void Allocate(int width, int height)
    {
        var gl = graphics.Gl;
        Release();

        _color = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, _color);
        // Half floats: light brighter than white survives until post-processing finishes the frame.
        gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba16f, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.HalfFloat, null);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        gl.BindTexture(TextureTarget.Texture2D, 0);

        _depth = gl.GenRenderbuffer();
        gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depth);
        gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)width, (uint)height);
        gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);

        gl.GetInteger(GetPName.DrawFramebufferBinding, out var previous);
        _framebuffer = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
        gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _color, 0);
        gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _depth);
        var status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete) Log.Error($"Render texture framebuffer incomplete: {status}");
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)previous);

        _width = width;
        _height = height;
    }

    void Release()
    {
        var gl = graphics.Gl;
        if (_framebuffer != 0) gl.DeleteFramebuffer(_framebuffer);
        if (_color != 0) gl.DeleteTexture(_color);
        if (_depth != 0) gl.DeleteRenderbuffer(_depth);
        _framebuffer = _color = _depth = 0;
        _width = _height = 0;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
    }

    sealed class Context(GlGraphics graphics, int width, int height) : IRenderContext
    {
        public int Width => width;
        public int Height => height;

        public void Clear(Vector4 color)
        {
            graphics.Gl.ClearColor(color.X, color.Y, color.Z, color.W);
            graphics.Gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        }

        public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection) =>
            graphics.DrawLines(vertices, viewProjection);

        public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection, bool depthTest) =>
            graphics.DrawLines(vertices, viewProjection, depthTest);

        public void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default) =>
            graphics.DrawMesh(mesh, world, shader, values, view, receiveShadows, textures);

        public void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters) => graphics.RenderShadowMap(shadow, casters);

        public void DrawSky(in SkyView sky, Matrix4x4 viewProjection) => graphics.DrawSky(sky, viewProjection);

        public void DrawParticles(ParticleBatch batch, in RenderView view) => graphics.DrawParticles(batch, view);

        public bool ResetHistory() => graphics.ResetHistory();

        public void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters)
        {
            graphics.BeginLocalShadows();
            for (var i = 0; i < positions.Length; i++) graphics.RenderLocalShadow(i, positions[i], ranges[i], resolutions[i], casters[i]);
        }

        public void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects) => graphics.DrawOutlines(view, objects);

        public void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids) => graphics.PostProcess(settings, view, solids);

        public void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace) =>
            graphics.CaptureProbe(slot, position, resolution, farClip, drawFace);

        public void UseProbe(in ProbeUse probe) => graphics.UseProbe(probe);

        public void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings) =>
            graphics.PrepareScreenReflections(view, solids, settings);

        public void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting) =>
            graphics.DrawMesh(mesh, world, viewProjection, color, lighting);
    }
}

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
