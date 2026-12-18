using System.Numerics;
using System.Runtime.InteropServices;
using Geewiz.Vulkan;

namespace Geewiz.Editor;

internal sealed partial class VulkanContext
{
    VkFog? _fog;

    VkFog? FogFor(PostSettings settings, RenderView view)
    {
        if (settings.FogDensity <= 0 && settings.FogVolumes.Length == 0) return null;
        if (!Matrix4x4.Invert(view.ViewProjection, out var inverse)) return null;
        // Native Vulkan texture coordinates run top to bottom. Invert the ray's
        // Y only, leaving UVs aligned with the depth, fog and scene textures.
        inverse = Matrix4x4.CreateScale(1,-1,1) * inverse;
        if (view.Clouds.HasValue) _clouds = view.Clouds;
        var light = view.Lighting;
        float shade = view.Clouds?.SkyShadeAt(view.CameraPosition) ?? 0;
        var ambient = light.Ambient * Vector3.Lerp(Vector3.One, new Vector3(.48f,.54f,.63f), shade);
        float through = view.Clouds is { ShadowStrength: > 0 } clouds
            ? clouds.ShadowAt(view.CameraPosition) : Math.Clamp(1 - shade / .55f, 0, 1);
        bool probes = UseGrid(view.Probes, light);
        bool shadows = _maps.Any(m => m.Slot == -1);

        return new VkFog((f, combine) =>
        {
            void V(string name, Vector3 v, int i = 0) => f.Set(name, [v.X,v.Y,v.Z], i);
            void M(string name, Matrix4x4 m, int i) =>
                f.Set(name, MemoryMarshal.Cast<Matrix4x4,float>(MemoryMarshal.CreateReadOnlySpan(ref m,1)), i);
            f.Set("uSceneDepthOn", [1]);
            Matrix(f, "uInverseViewProjection", inverse);
            V("uCameraPosition", view.CameraPosition);
            V("uCameraForward", RenderView.ForwardOf(view.ViewProjection));
            V("uSunDirection", light.Direction.LengthSquared() > 0 ? -Vector3.Normalize(light.Direction) : Vector3.UnitY);
            V("uSunColor", light.Color * (combine ? through : 1));
            V("uAmbient", ambient);
            f.Set("uTint", [settings.FogTint.X,settings.FogTint.Y,settings.FogTint.Z]);
            f.Set("uDensity", [settings.FogDensity]);
            f.Set("uAnisotropy", [settings.FogAnisotropy]);
            f.Set("uIntensity", [settings.FogIntensity]);
            f.Set("uMaxDistance", [settings.FogMaxDistance]);
            f.Set("uBaseHeight", [settings.FogBaseHeight]);
            f.Set("uHeightFalloff", [settings.FogHeightFalloff]);
            f.Set("uAmbientAmount", [settings.FogAmbient]);
            if (combine)
            {
                f.Set("uDistant", [settings.FogDistant]);
                if (view.Fog is { Mode: not FogMode.Off } haze)
                {
                    var sun = haze.Mode == FogMode.Atmosphere ? haze.SunColor : haze.Color;
                    f.Set("uHazeAway", [haze.Color.X,haze.Color.Y,haze.Color.Z,1]);
                    f.Set("uHazeToward", [sun.X,sun.Y,sun.Z,1]);
                }
                return;
            }

            if (probes)
            {
                GridBounds(f, view.Probes!.Data);
                f.Set("uProbesOn", [1]);
            }
            f.Set("uSteps", [GraphicsSettings.Current.FogSteps]);
            if (view.Clouds is { } c) Weather(f,c,c.ShadowStrength);
            if (shadows && view.Shadow is { } shadow && shadow.Cascades.Length > 0)
            {
                V("uRenderOrigin", view.Origin);
                int count = Math.Min(4, shadow.Cascades.Length);
                Span<float> ends = stackalloc float[4], bias = stackalloc float[4];
                for (int i = 0; i < count; ++i)
                {
                    var cascade = shadow.Cascades[i];
                    M("uShadowMatrix", cascade.LightViewProjection, i);
                    ends[i] = cascade.End;
                    bias[i] = cascade.Bias;
                }
                f.Set("uShadowOn", [1]);
                f.Set("uCascadeCount", [count]);
                f.Set("uCascadeEnd", ends);
                f.Set("uCascadeBias", bias);
                f.Set("uShadowFade", [Math.Min(shadow.FadeStart, ends[count-1]), ends[count-1]]);
            }

            // The fog takes the few lights nearest the camera (a scene may have hundreds; the surfaces get them all through the clustered lights).
            var eye = view.CameraPosition;
            var nearest = settings.FogLocalLights
                ? light.Locals.Length <= Shaders.MaxFogLights ? light.Locals
                    : [.. light.Locals.OrderBy(l => MathF.Max(0, Vector3.Distance(l.Position, eye) - l.Range)).Take(Shaders.MaxFogLights)]
                : [];
            int lights = nearest.Length;
            f.Set("uLightCount", [lights]);
            for (int i = 0; i < lights; ++i)
            {
                var l = nearest[i];
                V("uLightPosition", l.Position, i);
                V("uLocalColor", l.Color, i);
                V("uSpotDirection", l.Direction, i);
                f.Set("uLightRange", [MathF.Max(l.Range,.01f)], i);
                f.Set("uSpotCone", [l.CosOuter,l.CosInner], i);
            }
            int volumes = Math.Min(settings.FogVolumes.Length, FogVolumeView.Max);
            f.Set("uVolumeCount", [volumes]);
            for (int i = 0; i < volumes; ++i)
            {
                var volume = settings.FogVolumes[i];
                M("uVolumeToLocal", volume.WorldToLocal, i);
                var half = volume.HalfSize;
                f.Set("uVolumeHalf", [half.X,half.Y,half.Z,volume.Sphere ? 1 : 0], i);
                f.Set("uVolumeLook", [volume.Color.X,volume.Color.Y,volume.Color.Z,volume.Density], i);
                f.Set("uVolumeEdge", [volume.EdgeSoftness,volume.HeightFalloff], i);
            }
        });
    }
}
