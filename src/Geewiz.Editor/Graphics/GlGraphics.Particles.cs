using System.Numerics;
using Silk.NET.OpenGL;

namespace Geewiz.Editor.Host.Graphics;

public sealed unsafe partial class GlGraphics
{
    const string ParticleVertex = """
        #version 330 core
        layout(location = 0) in vec4 aPosSize;   // position, size
        layout(location = 1) in vec4 aColor;
        layout(location = 2) in vec4 aVelRot;    // velocity, rotation
        layout(location = 3) in vec4 aFrame;     // sprite-sheet picture
        uniform mat4 uViewProjection;
        uniform vec3 uRight;
        uniform vec3 uUp;
        uniform vec3 uCamera;
        uniform vec3 uRenderOrigin; // uViewProjection is relative to it, so quads stay exact far from the world's centre
        uniform float uStretch;
        uniform float uStretched;
        uniform vec2 uGrid;
        out vec2 vUv;
        out vec2 vLocal;
        out vec4 vColor;
        void main()
        {
            // A strip of four corners: (-1,-1) (1,-1) (-1,1) (1,1).
            vec2 corner = vec2((gl_VertexID & 1) == 0 ? -1.0 : 1.0, (gl_VertexID & 2) == 0 ? -1.0 : 1.0);
            float size = aPosSize.w;
            vec3 axisX = uRight * size * 0.5;
            vec3 axisY = uUp * size * 0.5;
            float speed = length(aVelRot.xyz);
            if (uStretched > 0.5 && speed > 1e-3)
            {
                vec3 along = aVelRot.xyz / speed;
                vec3 side = cross(along, normalize(uCamera - aPosSize.xyz));
                float sideLength = length(side);
                side = sideLength > 1e-4 ? side / sideLength : uRight;
                axisX = side * size * 0.5;
                axisY = along * (size + speed * uStretch) * 0.5;
            }
            else
            {
                float c = cos(aVelRot.w), s = sin(aVelRot.w);
                axisX = (uRight * c + uUp * s) * size * 0.5;
                axisY = (uUp * c - uRight * s) * size * 0.5;
            }
            vec3 world = (aPosSize.xyz - uRenderOrigin) + axisX * corner.x + axisY * corner.y;
            gl_Position = uViewProjection * vec4(world, 1.0);
            vec2 uv = vec2(corner.x * 0.5 + 0.5, 0.5 - corner.y * 0.5);
            vec2 cell = vec2(mod(aFrame.x, uGrid.x), floor(aFrame.x / uGrid.x));
            vUv = (cell + uv) / uGrid;
            vLocal = corner;
            vColor = aColor;
        }
        """;

    const string ParticleFragment = """
        #version 330 core
        in vec2 vUv;
        in vec2 vLocal;
        in vec4 vColor;
        uniform sampler2D uTexture;
        uniform float uSprite;      // 0 soft, 1 circle, 2 square, 3 picture, 4 picture with no alpha (brightness shapes it)
        uniform float uHdr;
        uniform float uIntensity;
        out vec4 fragColor;
        void main()
        {
            float r = length(vLocal);
            vec3 rgb = vColor.rgb;
            float shape = 1.0;
            if (uSprite < 0.5) { float f = clamp(1.0 - r, 0.0, 1.0); shape = f * f * (3.0 - 2.0 * f); }
            else if (uSprite < 1.5) shape = 1.0 - smoothstep(0.65, 1.0, r);
            else if (uSprite > 2.5)
            {
                vec4 t = texture(uTexture, vUv);
                rgb *= t.rgb;
                shape = uSprite > 3.5 ? dot(t.rgb, vec3(0.299, 0.587, 0.114)) : t.a;
            }
            if (uHdr > 0.5) rgb = pow(rgb, vec3(2.2));
            float alpha = vColor.a * shape;
            if (alpha <= 0.002) discard;
            fragColor = vec4(rgb * uIntensity, alpha);
        }
        """;

    /// <summary>A different scene is starting: nothing of the last one may show through (reflections read last frame's picture).</summary>
    internal bool ResetHistory()
    {
        foreach (var targets in _postTargets.Values)
        {
            targets.HasPrevious = false;
            targets.AdaptedStops = float.NaN;
        }
        _ssr = null;
        return true;
    }

    uint _particleProgram, _particleVao, _particleVbo;
    int _particleCapacity;

    internal void DrawParticles(ParticleBatch batch, in RenderView view)
    {
        using var profile = Profiler.Scope("Render: Particles");
        if (batch.Count == 0) return;
        if (_particleProgram == 0)
        {
            _particleProgram = Link(ParticleVertex, ParticleFragment, "Particle");
            _particleVao = gl.GenVertexArray();
            _particleVbo = gl.GenBuffer();
            gl.BindVertexArray(_particleVao);
            gl.BindBuffer(BufferTargetARB.ArrayBuffer, _particleVbo);
            const uint stride = 64;
            for (uint i = 0; i < 4; i++)
            {
                gl.EnableVertexAttribArray(i);
                gl.VertexAttribPointer(i, 4, VertexAttribPointerType.Float, false, stride, (void*)(i * 16));
                gl.VertexAttribDivisor(i, 1);
            }
            gl.BindVertexArray(0);
        }

        // The particles' pictures: an image from the project, or the built-in sprites.
        var texture = string.IsNullOrEmpty(batch.Texture) ? null : Textures.Load(batch.Texture);
        var sprite = texture is not null ? (texture.HasAlpha ? 3f : 4f) : batch.Sprite switch { ParticleSprite.Soft => 0f, ParticleSprite.Circle => 1f, _ => 2f };

        gl.UseProgram(_particleProgram);
        var viewProjection = view.RelativeVP;
        gl.UniformMatrix4(Location(_particleProgram, "uViewProjection"), 1, false, (float*)&viewProjection);
        gl.Uniform3(Location(_particleProgram, "uRenderOrigin"), view.Origin.X, view.Origin.Y, view.Origin.Z);
        gl.Uniform3(Location(_particleProgram, "uRight"), batch.Right.X, batch.Right.Y, batch.Right.Z);
        gl.Uniform3(Location(_particleProgram, "uUp"), batch.Up.X, batch.Up.Y, batch.Up.Z);
        gl.Uniform3(Location(_particleProgram, "uCamera"), view.CameraPosition.X, view.CameraPosition.Y, view.CameraPosition.Z);
        gl.Uniform1(Location(_particleProgram, "uStretch"), batch.Stretch);
        gl.Uniform1(Location(_particleProgram, "uStretched"), batch.Facing == ParticleFacing.Stretched ? 1f : 0f);
        gl.Uniform2(Location(_particleProgram, "uGrid"), (float)batch.Columns, (float)batch.Rows);
        gl.Uniform1(Location(_particleProgram, "uSprite"), sprite);
        gl.Uniform1(Location(_particleProgram, "uHdr"), view.Hdr ? 1f : 0f);
        gl.Uniform1(Location(_particleProgram, "uIntensity"), batch.Intensity);
        gl.Uniform1(Location(_particleProgram, "uTexture"), FirstTextureUnit);
        gl.ActiveTexture(TextureUnit.Texture0 + FirstTextureUnit);
        gl.BindTexture(TextureTarget.Texture2D, texture is null ? Plain(Vector4.One) : GpuTextureOf(texture).Id);
        gl.ActiveTexture(TextureUnit.Texture0);

        gl.BindVertexArray(_particleVao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _particleVbo);
        var bytes = (nuint)(batch.Count * sizeof(ParticleInstance));
        fixed (ParticleInstance* data = batch.Instances)
        {
            if (batch.Count > _particleCapacity)
            {
                gl.BufferData(BufferTargetARB.ArrayBuffer, bytes, data, BufferUsageARB.StreamDraw);
                _particleCapacity = batch.Count;
            }
            else
            {
                gl.BufferData(BufferTargetARB.ArrayBuffer, bytes, null, BufferUsageARB.StreamDraw); // orphan, so the last draw isn't waited for
                gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, bytes, data);
            }
        }

        gl.DepthMask(false);
        gl.Disable(EnableCap.CullFace);
        gl.BlendFunc(BlendingFactor.SrcAlpha, batch.Blend == ParticleBlend.Additive ? BlendingFactor.One : BlendingFactor.OneMinusSrcAlpha);
        gl.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, (uint)batch.Count);
        gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        gl.Enable(EnableCap.CullFace);
        gl.DepthMask(true);
        gl.BindVertexArray(0);
        gl.UseProgram(0);
    }
}
