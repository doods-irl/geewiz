using System.Numerics;
using System.Runtime.InteropServices;
using Geewiz.Vulkan;
using Geewiz.Editor.Host.Graphics;

namespace Geewiz.Editor;

internal sealed partial class VulkanContext
{
    static readonly Atmosphere DefaultAir = new();
    static readonly bool Reference = Environment.GetEnvironmentVariable("GEEWIZ_CLOUD_REFERENCE") is { Length: > 0 };
    static readonly bool DisableHistory = Environment.GetEnvironmentVariable("GEEWIZ_CLOUD_HISTORY") == "0";
    VkSky? _sky;
    Action<SpirvBlockWriter>? _skyFog;

    public void DrawSkyFog(in FogView fog, in RenderView view)
    {
        if (_capture != null) { _capture.DrawSkyFog(fog, view); return; }
        if (fog.Mode == FogMode.Off || !Matrix4x4.Invert(view.ViewProjection, out var inverse)) return;
        Vector3 At(float z)
        {
            var p = Vector4.Transform(new Vector4(0,0,z,1), inverse);
            return new Vector3(p.X,p.Y,p.Z) / p.W;
        }
        float reach = Vector3.Distance(At(-1), At(1));
        if (!float.IsFinite(reach)) return;
        var air = fog;
        var eye = view.CameraPosition;
        bool hdr = view.Hdr;
        _skyFog = f =>
        {
            void V(string name, Vector3 v) => f.Set(name, [v.X, v.Y, v.Z]);
            Matrix(f, "uInverseViewProjection", inverse);
            V("uCamera", eye);
            V("uColor", air.Color);
            V("uSunColor", air.SunColor);
            V("uSunDirection", air.SunDirection);
            V("uExtinction", air.Extinction);
            f.Set("uFar", [reach]);
            f.Set("uMode", [(float)air.Mode]);
            f.Set("uDensity", [air.Density]);
            f.Set("uStart", [air.Start]);
            f.Set("uEnd", [air.End]);
            f.Set("uScaleHeight", [air.ScaleHeight]);
            f.Set("uFloor", [air.Floor]);
            f.Set("uMost", [air.Falloff is { } steps ? steps[^1] : 0]);
            f.Set("uHdr", [hdr ? 1 : 0]);
        };
    }

    CloudView? _clouds;

    static void Matrix(SpirvBlockWriter writer, string name, Matrix4x4 m) =>
        writer.Set(name, MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref m, 1)));

    static void Weather(SpirvBlockWriter f, CloudView c, float strength)
    {
        f.Set("uCloudsOn", [1]);
        f.Set("uCloudShadow", [strength]);
        f.Set("uStormOn", [c.Storms == null ? 0 : 1]);
        f.Set("uStormTile", [StormField.Tile]);
        f.Set("uCloudCoverage", [c.Coverage]);
        f.Set("uCloudMiddle", [c.Middle]);
        f.Set("uCloudFair", [c.Fair]);
        f.Set("uCloudLayering", [c.Layering]);
        f.Set("uCloudHigh", [c.High]);
        f.Set("uCloudDensity", [c.Density]);
        f.Set("uCloudBase", [c.Base]);
        f.Set("uCloudThickness", [c.Thickness]);
        f.Set("uCloudSize", [c.Size]);
        f.Set("uCloudDetail", [c.Detail]);
        f.Set("uCloudWind", [c.Wind.X, c.Wind.Y]);
    }

    public void DrawSky(in SkyView sky, Matrix4x4 viewProjection)
    {
        if (_capture != null) { _capture.DrawSky(sky, viewProjection); return; }
        if (!Matrix4x4.Invert(viewProjection, out var inverse)) return;
        var camera = RenderView.CameraPositionOf(viewProjection);
        var scale = GraphicsSettings.Current.SkyScale;
        int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
        var state = history ?? new CloudFrameState();
        state.Begin();
        _clouds = sky.Clouds;
        var c = sky.Clouds.GetValueOrDefault();
        bool temporal = history != null && GraphicsSettings.Current.TemporalClouds && sky.Clouds.HasValue
            && !Reference && !DisableHistory && Math.Abs(inverse.M34) > 1e-6f;
        long now = Environment.TickCount64;
        bool reuse = temporal && w == state.Width && h == state.Height && state.Accept(viewProjection,camera,c,now);
        bool cached = temporal && state.Advance(reuse, viewProjection, c, (sky.Physical?.Atmosphere ?? DefaultAir).PlanetRadius);
        var previous = state.VP;
        var drift = c.Wind - state.Clouds.Wind;
        var delta = camera - state.Eye + new Vector3(drift.X,0,drift.Y);
        int stable = state.StableSamples;
        float phase = temporal ? (state.Phase * 7 % 16) / 16f : 0;
        var snapshot = sky;
        Texture? table = history != null && !Reference && sky.Physical is { UseTable:true } physical
            ? (state.SkyTable ??= new()).Update(physical.Atmosphere,physical.SunDirection,camera.Y) : null;
        _sky = new VkSky(w,h,temporal,reuse,cached,
            f => {
                AtmospherePass(f,snapshot,inverse,camera,temporal,cached,phase);
                f.Set("uUseSkyTable",[table == null ? 0 : 1]);
            },
            f => Composite(f,snapshot,inverse),
            f =>
            {
                Matrix(f,"uInverse",inverse);
                Matrix(f,"uPrevious",previous);
                f.Set("uDelta",[delta.X,delta.Y,delta.Z]);
                f.Set("uStable",[stable]);
                f.Set("uReuse",[reuse ? 1 : 0]);
            },table,sky.HasUniverse,SurfacesOf(sky.Spheres));
        state.Width = w;
        state.Height = h;
        state.VP = viewProjection;
        state.Eye = camera;
        state.Clouds = c;
        state.Time = now;
        state.Valid = state.Drawn = temporal;
    }

    static void AtmospherePass(SpirvBlockWriter f, SkyView sky, Matrix4x4 inverse, Vector3 camera, bool temporal, bool cached, float phase)
    {
        void V(string name, Vector3 v) => f.Set(name,[v.X,v.Y,v.Z]);
        Matrix(f,"uInverseViewProjection",inverse);
        f.Set("uGradient", [sky.Gradient ? 1f : 0f]);
        V("uTop", sky.Top);
        V("uHorizon", sky.Horizon);
        V("uGround", sky.Ground);
        V("uFlat", sky.Flat);
        f.Set("uSharpness", [sky.Sharpness]);
        f.Set("uPhysical", [sky.Physical is null ? 0f : 1f]);
        var at = sky.Physical?.Atmosphere ?? DefaultAir;
        V("uRayleigh", at.Rayleigh);
        f.Set("uRayleighHeight", [at.RayleighHeight]);
        f.Set("uMieScattering", [at.MieScattering]);
        f.Set("uMieExtinction", [at.MieExtinction]);
        f.Set("uMieHeight", [at.MieHeight]);
        f.Set("uMieG", [at.MieAnisotropy]);
        V("uOzone", at.Ozone);
        f.Set("uOzoneAltitude", [at.OzoneAltitude]);
        f.Set("uOzoneThickness", [at.OzoneThickness]);
        f.Set("uPlanetRadius", [at.PlanetRadius]);
        f.Set("uAtmosphereRadius", [at.AtmosphereRadius]);
        f.Set("uMultipleScattering", [at.MultipleScattering]);
        V("uGroundAlbedo", at.GroundAlbedo);
        V("uNightLight", sky.Physical is null ? Vector3.Zero : at.NightLight);
        V("uSunIlluminance", sky.Physical?.SunIlluminance ?? Vector3.Zero);
        V("uSunDirection", sky.Physical?.SunDirection ?? Vector3.UnitY);
        f.Set("uCameraAltitude", [camera.Y / 1000f]); // metres to km
        f.Set("uCameraXZ", [camera.X, camera.Z]);
        f.Set("uTemporalClouds", [temporal ? 1 : 0]);
        f.Set("uCached", [cached ? 1 : 0]);
        f.Set("uCloudPhase", [phase]);
        if (sky.Clouds is not { } c) return;
        Weather(f,c,0);
        V("uCloudSunColor",c.SunColor);
        V("uCloudAmbient",c.Ambient);
        V("uCloudSunDirection",c.SunDirection);
        f.Set("uCloudSilverLining",[c.SilverLining]);
        f.Set("uCloudSteps",[Reference ? 1024 : (int)Math.Clamp(c.Steps * Math.Clamp(MathF.Sqrt(c.Thickness/1500),1,2.3f),4,256)]);
        f.Set("uCloudReference",[Reference ? 1 : 0]);
    }

    static readonly Starfield DefaultStars = new();

    /// <summary>The simulated surfaces of the spheres that are drawn: the biggest on the screen have the shader's map slots, and the rest are painted.</summary>
    static PlanetSurface[] SurfacesOf(SkySphere[]? spheres) =>
        spheres is null ? [] : [.. spheres.Take(UniverseSpheres.Max).Where(s => s.Surface is not null && !s.RingsOnly).OrderByDescending(s => s.RadiusRatio).Select(s => s.Surface!).Distinct().Take(UniverseShaderCode.MaxMaps)];

    static float SurfaceSlot(SkySphere[]? spheres, int i)
    {
        if (spheres![i].Surface is not { } surface || PlanetSurface.Relief is null) return -1;
        return Array.IndexOf(SurfacesOf(spheres), surface);
    }

    static Vector3 Rgb(Vector4 c) => new(c.X,c.Y,c.Z);

    static void Composite(SpirvBlockWriter f, SkyView sky, Matrix4x4 inverse)
    {
        void V(string name, Vector3 v, int i = 0) => f.Set(name,[v.X,v.Y,v.Z],i);
        void Q(string name, Vector4 v, int i) => f.Set(name,[v.X,v.Y,v.Z,v.W],i);
        Matrix(f,"uInverseViewProjection",inverse);
        f.Set("uPhysical",[sky.Physical == null ? 0 : 1]);
        f.Set("uExposure",[sky.Physical?.Exposure ?? 1f]);
        f.Set("uOutput",[(int)sky.Output]);
        f.Set("uSpace",[sky.Space ? 1 : 0]);
        int count = Math.Min(sky.Bodies?.Length ?? 0,SkyView.MaxBodies);
        f.Set("uBodyCount",[count]);
        for (int i = 0; i < count; i++)
        {
            var b = sky.Bodies![i];
            V("uBodyDirection",b.Direction,i);
            V("uBodyDisc",b.DiscColor,i);
            Q("uBodyShape",new(b.CosRadius,b.LimbDarkening,MathF.Max(.05f,b.Flattening),b.FlareCos),i);
            Q("uBodyFlare",new(b.FlareColor,b.FlareFalloff),i);
        }
        if (sky.Stars is { } stars)
        {
            f.Set("uStars",[stars.Strength]);
            V("uIcrfX",stars.IcrfX);
            V("uIcrfY",stars.IcrfY);
            V("uIcrfZ",stars.IcrfZ);
            var look = stars.Look ?? DefaultStars;
            void P(string name, float x, float y, float z, float w) => f.Set(name,[x,y,z,w]);
            P("uStarA",look.Seed,look.Density,Math.Clamp(look.Size,.1f,8),Math.Clamp(look.Contrast,0,1));
            P("uStarB",look.Color,look.Twinkle,look.Clustering,look.Spikes);
            P("uGalaxy",look.Galaxy,look.GalaxyWidth,look.GalaxyDust,look.GalaxyWarmth);
            P("uNebula",Math.Clamp(look.Nebula,0,1),Math.Clamp(look.NebulaScale,.2f,12),Math.Clamp(look.NebulaDetail,0,1),look.NebulaBrightness);
            V("uNebulaA",Rgb(look.NebulaColorA));
            V("uNebulaB",Rgb(look.NebulaColorB));
        }
        f.Set("uSpaceTime",[sky.Time % 3600]);
        int n = Math.Min(sky.Spheres?.Length ?? 0,UniverseSpheres.Max);
        f.Set("uSphereCount",[n]);
        for (int i = 0; i < n; i++)
        {
            var s = sky.Spheres![i];
            V("uSphereDir",s.Direction,i);
            V("uSphereAxis",s.Axis,i);
            V("uSpherePrime",s.Prime,i);
            V("uSphereSun",s.Sun,i);
            V("uSphereColorA",s.ColorA,i);
            V("uSphereColorB",s.ColorB,i);
            Q("uSphereShape",new(s.RadiusRatio,s.RadiusKm,s.RingsOnly ? 1 : 0,s.Style),i);
            Q("uSphereParams",s.Params,i);
            Q("uSphereAtmos",s.Atmosphere,i);
            Q("uSphereLight",s.Light,i);
            Q("uSphereShine",s.Shine,i);
            Q("uSphereOcc0",s.Occluder0,i);
            Q("uSphereOcc1",s.Occluder1,i);
            Q("uSphereMore",s.More,i);
            Q("uSphereExtra",s.Extra,i);
            V("uSphereColorC",s.ColorC,i);
            f.Set("uSphereMap",[SurfaceSlot(sky.Spheres,i)],i);
            V("uSphereTint",s.Tint,i);
            for (int j = 0; j < SkySphere.MaxRingBands; j++)
            {
                int k = i * SkySphere.MaxRingBands + j;
                if (s.RingBands is { } r && j < r.Length) Q("uSphereRing",r[j],k);
                if (s.RingColors is { } colors && j < colors.Length) V("uSphereRingColor",colors[j],k);
            }
        }
    }
}
