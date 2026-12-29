using System.Numerics;
using Silk.NET.Vulkan;

namespace Geewiz.Vulkan;

/// <summary>
/// The frame's lens flares (GlGraphics.Lens.cs): the energy and flare shaders (passed in), and per flaring light where it is (0..1, y up; radius; 0 sun, 1 lamp), a
/// lamp's light and the depth of its bulb, where it is on the picture (−1..1) and how strong its parts are (ghosts, halo, starburst, veil); the ghosts' places,
/// sizes, brightness and tints; the aperture (blades, their rotation, the starburst's points and length).
/// </summary>
public sealed record VkFlares(string SourceShader, string FlareShader, Vector4[] Sources, Vector4[] Lamps, Vector4[] Places, Vector4[] Parts, Vector4[] Ghosts, Vector3[] GhostTints,
    float Blades, float BladeRotation, float Points, float StarLength);

/// <summary>Bent air (see Distortion): where each is on the picture (its middle, and half its width and height in picture heights), and its kind, strength, phase and the depth of its near side; and its ripples.</summary>
public sealed record VkDistortions(Vector4[] Places, Vector4[] Looks, Vector4[] Ripples);

/// <summary>Motion blur (GlGraphics.RenderMotionBlur): the shader (passed in), this frame's inverse view and last frame's (relative to this frame's origin), and the share of the motion the shutter saw.</summary>
public sealed record VkMotionBlur(string Shader, Matrix4x4 Inverse, Matrix4x4 Previous, float Share);

public sealed unsafe partial class VkSceneRenderer
{
    VkMaterial? _flareSource, _flare, _motionBlur;
    VkTarget? _flareEnergy, _flarePicture, _motionBlurred;

    /// <summary>
    /// The flares at half size (light to add, and in alpha the light they throw on the lens), kept bottom row first; how bright each light is comes from the
    /// frame (a sun's disc as the scene shows it, a lamp's bulb as far as the depth shows it unhidden). <paramref name="exposure"/>: what white is.
    /// </summary>
    VkTarget RenderFlares(CommandBuffer cmd, VkTarget scene, VkTarget? depth, VkFlares flares, float exposure)
    {
        var lit = Shaders.Find("Lit")!;
        // The scene's light and depth are top-down: their reads turn y.
        _flareSource ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, flares.SourceShader
            .Replace("textureLod(uScene, uv, 0.0)", "textureLod(uScene, vec2(uv.x, 1.0 - uv.y), 0.0)")
            .Replace("texture(uDepth, uv).r", "texture(uDepth, vec2(uv.x, 1.0 - uv.y)).r"));
        _flare ??= new VkMaterial(_gpu, _screenPass, lit, BottomUpVertex, flares.FlareShader);
        var count = flares.Sources.Length;
        var energy = Scratch(ref _flareEnergy, 8, 1);
        var picture = Scratch(ref _flarePicture, Math.Max(1, scene.Width / 2), Math.Max(1, scene.Height / 2));

        if (depth is not null) SceneDepthReadable(cmd, depth);
        _inputs["uScene"] = (scene.ColorView, _textures.Clamp);
        _inputs["uDepth"] = (depth?.DepthView ?? scene.ColorView, _textures.Nearest);
        var f = _flareSource.FragmentWriter();
        f.Set("uHasDepth", [depth is not null ? 1f : 0f]);
        f.Set("uAspect", [scene.Width / (float)scene.Height]);
        f.Set("uThreshold", [1.5f / Math.Clamp(exposure, 1e-6f, 1e6f)]);   // half again as bright as white comes out
        f.Set("uSource", Flatten(flares.Sources, 8));
        f.Set("uLamp", Flatten(flares.Lamps, 8));
        ScreenPass(cmd, _flareSource, scene, energy, _screenPass, f);

        _inputs["uEnergy"] = (energy.ColorView, _textures.Nearest);
        f = _flare.FragmentWriter();
        f.Set("uCount", [count]);
        f.Set("uFlare", Flatten(flares.Places, 8));
        f.Set("uParts", Flatten(flares.Parts, 8));
        f.Set("uGhost", Flatten(flares.Ghosts, 6));
        f.Set("uGhostTint", flares.GhostTints.SelectMany(t => new[] { t.X, t.Y, t.Z }).ToArray());
        f.Set("uAspect", [scene.Width / (float)scene.Height]);
        f.Set("uBlades", [flares.Blades]);
        f.Set("uBladeRotation", [flares.BladeRotation]);
        f.Set("uPoints", [flares.Points]);
        f.Set("uStarLength", [flares.StarLength]);
        ScreenPass(cmd, _flare, energy, picture, _screenPass, f);
        return picture;
    }

    static float[] Flatten(Vector4[] values, int length)
    {
        var flat = new float[length * 4];
        for (var i = 0; i < Math.Min(values.Length, length); i++) (flat[i * 4], flat[i * 4 + 1], flat[i * 4 + 2], flat[i * 4 + 3]) = (values[i].X, values[i].Y, values[i].Z, values[i].W);
        return flat;
    }

    /// <summary>Each pixel smeared along the way its surface moved on the picture since last frame, by the share of that the shutter saw (the camera's own motion).</summary>
    VkTarget ApplyMotionBlur(CommandBuffer cmd, VkTarget scene, VkTarget depth, VkMotionBlur blur)
    {
        // Drawn top-down with OpenGL's coordinates (y up): the reads turn y, and so does the smear's direction.
        _motionBlur ??= new VkMaterial(_gpu, _screenPass, Shaders.Find("Lit")!, SkyVertex(flip: true), blur.Shader
            .Replace("texture(uDepth, uv).r", "texture(uDepth, vec2(uv.x, 1.0 - uv.y)).r")
            .Replace("texture(uScene, uv + moved * t).rgb", "texture(uScene, vec2(uv.x, 1.0 - uv.y) + vec2(moved.x, -moved.y) * t).rgb")
            .Replace("texture(uScene, uv).rgb", "texture(uScene, vec2(uv.x, 1.0 - uv.y)).rgb"));
        var output = Scratch(ref _motionBlurred, scene.Width, scene.Height);
        SceneDepthReadable(cmd, depth);
        _inputs["uScene"] = (scene.ColorView, _textures.Clamp);
        _inputs["uDepth"] = (depth.DepthView, _textures.Nearest);
        var f = _motionBlur.FragmentWriter();
        f.Set("uInverseViewProjection", Matrix(blur.Inverse));
        f.Set("uPreviousViewProjection", Matrix(blur.Previous));
        f.Set("uShare", [blur.Share]);
        f.Set("uMaxLength", [0.06f]);
        f.Set("uTexel", [1f / scene.Width, 1f / scene.Height]);
        ScreenPass(cmd, _motionBlur, scene, output, _screenPass, f);
        return output;
    }

    static float[] Matrix(Matrix4x4 m) =>
        [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];

    void DisposeLens()
    {
        _flareSource?.Dispose();
        _flare?.Dispose();
        _motionBlur?.Dispose();
    }
}
