using System.Numerics;
using Geewiz.Editor.Host.Graphics;
using Geewiz.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// The Vulkan renderer's effects beyond materials (temporal anti-aliasing, particles, screen shaders, close-range light, ambient occlusion, sunbeams, bloom,
/// reflections, exposure): each recorded through the Game view's recorder as the scene renderer drives it, drawn, read back, and checked to do what it should.
/// Skipped where there is no Vulkan device.
/// </summary>
public class VulkanParityTests
{
    const int Width = 96, Height = 64;

    sealed class Harness : IDisposable
    {
        public readonly VkGpu Gpu;
        public readonly VkSceneRenderer Renderer;
        readonly VkTarget _target;
        public readonly CloudFrameState Clouds = new();
        public readonly TemporalHistory Temporal = new();
        public readonly ScreenLightState ScreenLight = new();
        public readonly ReflectionState Reflections = new();
        public readonly MotionState Motion = new();

        public Harness(VkGpu gpu)
        {
            Gpu = gpu;
            Renderer = new VkSceneRenderer(gpu);
            _target = Renderer.CreateTarget(Width, Height);
        }

        /// <summary>
        /// A floor and a box lit by the sun, seen from above and in front, drawn <paramref name="frames"/> times as the scene renderer would (jittered for TAA),
        /// with <paramref name="post"/>; extra draws through <paramref name="more"/>. The last picture, RGBA.
        /// </summary>
        public byte[] Draw(PostSettings post, int frames = 1, Action<VulkanContext, RenderView>? more = null, string shader = "Lit", Vector3? eye = null, Lighting? lighting = null,
            Func<int, Matrix4x4>? boxAt = null, bool motion = false, params (string Name, float Value)[] set)
        {
            var lit = Shaders.Find(shader)!;
            var values = lit.Properties.Select(p => p.Default).ToArray();
            // A polished surface (PBR traces screen-space reflections only above 0.7 smoothness).
            if (lit.Properties.ToList().FindIndex(p => p.Name == "Smoothness") is >= 0 and var smooth) values[smooth] = new Vector4(0.95f);
            foreach (var (name, value) in set) values[lit.Properties.ToList().FindIndex(p => p.Name == name)] = new Vector4(value);
            var at = eye ?? new Vector3(0, 2.5f, 5);
            var baseVp = Matrix4x4.CreateLookAt(at, new Vector3(0, 0.5f, 0), Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, Width / (float)Height, 0.1f, 100);
            var floor = Primitives.Get(PrimitiveShape.Plane);
            var box = Primitives.Get(PrimitiveShape.Cube);
            var floorWorld = Matrix4x4.CreateScale(10, 1, 10);
            var objects = new ObjectMotion();
            var boxKey = new object();
            for (var f = 0; f < frames; f++)
            {
                var boxWorld = boxAt?.Invoke(f) ?? Matrix4x4.CreateTranslation(0, 0.5f, 0);
                Temporal.Begin();
                using var scratch = new VulkanContext.InstanceScratch();
                var context = new VulkanContext(Width, Height, Renderer, Clouds, Temporal, ScreenLight, Reflections, Motion, motion ? objects : null) { Scratch = scratch };
                var vp = baseVp;
                if (post.Antialiasing == Antialiasing.TAA)
                {
                    var offset = context.TemporalJitter(Guid.Empty);
                    vp *= Matrix4x4.CreateTranslation(2 * offset.X / Width, 2 * offset.Y / Height, 0);
                }
                var view = new RenderView(vp, at, lighting ?? Lighting.Default, f / 60f, Hdr: true, Reflections: post.Reflections);
                context.Clear(new Vector4(0.4f, 0.55f, 0.8f, 1));
                context.PrepareScreenReflections(view, [], post);
                context.DrawMesh(floor, floorWorld, lit, values, view);
                context.DrawMesh(box, boxWorld, lit, values, view);
                context.DrawMotion(boxKey, box, boxWorld, view);
                more?.Invoke(context, view);
                OutlineObject Solid(Mesh mesh, Matrix4x4 world) => new(mesh, world, Vector4.One, 1, 1, 0, 0, false, false, 0);
                context.PostProcess(post, view, [Solid(floor, floorWorld), Solid(box, boxWorld)]);
                Renderer.Draw(_target, context.Frame());
            }
            return Renderer.ReadBack(_target);
        }

        public void Dispose()
        {
            _target.Dispose();
            Renderer.Dispose();
            Gpu.Dispose();
        }
    }

    static Harness? Make()
    {
        var gpu = TestVulkan.Device(out var why);
        if (gpu is null) { Console.WriteLine($"No Vulkan here: {why}"); return null; }
        return new Harness(gpu);
    }

    static double Brightness(byte[] rgba) => rgba.Where((_, i) => i % 4 != 3).Average(b => (double)b);
    static double Difference(byte[] a, byte[] b) => a.Zip(b).Where((_, i) => i % 4 != 3).Average(p => Math.Abs(p.First - p.Second));
    static PostSettings Post() => new() { Tonemapping = Tonemapping.ACES };

    [Fact]
    public void SwitchingScenesInvalidatesAllViewHistories()
    {
        var clouds = new CloudFrameState { Valid = true, Drawn = true };
        var temporal = new TemporalHistory { Valid = true, Drawn = true };
        var screen = new ScreenLightState { Valid = true };
        var reflections = new ReflectionState { Valid = true };
        var motion = new MotionState { Has = true };
        var context = new VulkanContext(Width, Height, null, clouds, temporal, screen, reflections, motion);
        context.ResetHistory();
        Assert.False(clouds.Valid || clouds.Drawn);
        Assert.False(temporal.Valid || temporal.Drawn);
        Assert.False(screen.Valid || reflections.Valid || motion.Has);
    }

    [Fact]
    public void RendererReleasesOutstandingTargetsAndViewHistoriesOnShutdown()
    {
        using var gpu = TestVulkan.Device(out var why);
        if (gpu == null) { Console.WriteLine(why); return; }
        using var renderer = new VkSceneRenderer(gpu);
        var target = renderer.CreateTarget(Width, Height);
        var key = new object();
        var frame = new VulkanContext(Width,Height,renderer).Frame() with
        {
            HistoryKey = key,
            Temporal = new VkTemporal(Matrix4x4.Identity, Matrix4x4.Identity, Vector2.Zero, Vector2.Zero, false)
        };
        renderer.Draw(target,frame);
        var history = renderer.HistoryFor(target,frame);
        Assert.True(history.TemporalValid);
        renderer.Dispose();
        Assert.Null(target.OwnerTargets);
        Assert.False(history.TemporalValid);
        Assert.All(history.Temporal, image => Assert.Null(image));
        target.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndirectOcclusionPreservesDirectSunAndShadesAmbient(bool horizon)
    {
        using var h = Make();
        if (h is null) return;
        var settings = new PostSettings { Tonemapping = Tonemapping.ACES, IndirectOcclusion = true, HorizonSampling = horizon,
            AmbientOcclusion = 1, AmbientOcclusionRadius = .8f };
        var sun = new Lighting(-Vector3.UnitY, Vector3.One, Vector3.Zero);
        var direct = h.Draw(Post(), lighting: sun);
        Assert.Equal(direct, h.Draw(settings, 4, lighting: sun));
        var ambient = new Lighting(-Vector3.UnitY, Vector3.Zero, new Vector3(.35f));
        var open = h.Draw(Post(), 3, lighting: ambient);
        var shaded = h.Draw(settings, 4, lighting: ambient);
        Assert.True(Brightness(shaded) < Brightness(open) - .05, $"{Brightness(shaded)} vs {Brightness(open)}");
    }

    [Fact]
    public void AmbientOcclusion_DarkensWhereTheBoxMeetsTheFloor()
    {
        using var h = Make();
        if (h is null) return;
        var plain = h.Draw(Post());
        var occluded = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, AmbientOcclusion = 1, AmbientOcclusionRadius = 0.8f });
        Assert.True(Brightness(occluded) < Brightness(plain) - 0.2, $"{Brightness(occluded)} vs {Brightness(plain)}");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    public void InkCompositeKeepsSceneDepthForFogAndShafts(float beams, float bounce)
    {
        using var h = Make();
        if (h is null) return;
        var light = Lighting.Default with { Direction = Vector3.Normalize(new Vector3(0, -0.15f, 1)) };
        var post = new PostSettings
        {
            Tonemapping = Tonemapping.ACES, FogDensity = .15f, FogMaxDistance = 10, FogAmbient = 1,
            ShaftIntensity = beams, ScreenBounce = bounce, AmbientOcclusion = 1, AmbientOcclusionRadius = .8f, Reflections = 1
        };
        var plain = h.Draw(post, frames: 3, lighting: light);
        var ink = h.Draw(post, frames: 3, lighting: light, more: (context, view) =>
            context.DrawOutlines(view, [new OutlineObject(Primitives.Get(PrimitiveShape.Cube),
                Matrix4x4.CreateTranslation(0, .5f, 0), Vector4.UnitX, 4, 1, 45, 1, true, false, 1)]));
        Assert.True(Brightness(ink) > 1);
        Assert.True(Difference(plain, ink) > .01);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedMapsReuseCompletedImagesAndShowTheLatestVersion(bool floating)
    {
        using var h = Make();
        if (h is null) return;
        var key = Guid.NewGuid().ToString();
        var texture = floating ? Texture.OfFloats(key, 7, 5, new float[140]) : new Texture(key, 7, 5, new byte[140]);
        var shader = Shaders.Parse("properties { texture Picture = white } surface { return vec4(Picture.rgb, 1); }", "ChangingMap");
        Textures.AddEmbedded(key, texture);
        try
        {
            byte[]? dark = null, bright = null;
            for (int i = 0; i < 9; i++)
            {
                bool on = i % 2 == 1;
                if (texture.Floats is { } f) Array.Fill(f, on ? 1f : 0f);
                else Array.Fill(texture.Pixels, (byte)(on ? 255 : 0));
                texture.Touch();
                var pixels = h.Draw(Post(), more: (c,v) => c.DrawMesh(Primitives.Get(PrimitiveShape.Cube),
                    Matrix4x4.CreateTranslation(1.4f, 1, 0), shader, [], v, textures: [key]));
                if (on) Assert.Equal(bright ??= pixels, pixels);
                else Assert.Equal(dark ??= pixels, pixels);
            }
            Assert.True(Difference(dark!, bright!) > 1);
            Assert.True(h.Renderer.DynamicImageReuses >= 5);
        }
        finally { Textures.RemoveEmbedded(key); }
    }

    [Fact]
    public void InterfaceBatchesUploadsAndRetiresTargetsAcrossPresenterSlots()
    {
        using var h = Make();
        if (h is null) return;
        using var presenter = new VkPresenter(h.Gpu, 64, 64, vsync: false, offscreen: true);
        using var ui = new VkInterface(h.Gpu, presenter.Pass);
        var texture = new Texture("thumbnail", 2, 2, new byte[16]);
        for (int i = 0; i < 10; i++)
        {
            Assert.True(presenter.Begin(64, 64, Vector4.Zero));
            ui.BeginFrame(presenter.Slot);
            var target = h.Renderer.CreateTarget(32+i, 32+i);
            h.Renderer.Draw(target, new VkFrame([], Matrix4x4.Identity, Vector3.UnitY, Vector3.One, Vector3.Zero, Vector3.Zero, Vector4.One));
            var id = ui.IdOf(target);
            ui.Retire(target);
            texture.Touch();
            var first = ui.IdOf(texture);
            Array.Fill(texture.Pixels, (byte)255);
            texture.Touch();
            var second = ui.IdOf(texture);
            Assert.NotEqual(first, second);
            var clip = new Vector4(0, 0, 64, 64);
            ui.Draw(presenter.Commands, new byte[60], [0,1,2],
                [new VkUiDraw(id, clip, 3, 0, 0), new VkUiDraw(first, clip, 3, 0, 0), new VkUiDraw(second, clip, 3, 0, 0)],
                Vector2.Zero, new Vector2(64), Vector2.One, 64, 64);
            ui.FlushUploads();
            presenter.End();
        }
    }

    [Fact]
    public void BloomAndSunbeams_AddLight()
    {
        using var h = Make();
        if (h is null) return;
        var plain = h.Draw(Post());
        var bloom = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, BloomIntensity = 1, BloomThreshold = 0.3f });
        Assert.True(Brightness(bloom) > Brightness(plain) + 0.5, $"bloom {Brightness(bloom)} vs {Brightness(plain)}");
        // The sun ahead (light travelling towards the camera, a little down): beams from the open sky round it.
        var towards = Lighting.Default with { Direction = Vector3.Normalize(new Vector3(0, -0.15f, 1)) };
        var noBeams = h.Draw(Post(), lighting: towards);
        var beams = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, ShaftIntensity = 2 }, lighting: towards);
        Assert.True(Brightness(beams) > Brightness(noBeams) + 0.1, $"beams {Brightness(beams)} vs {Brightness(noBeams)}");
    }

    [Fact]
    public void TemporalAntialiasing_KeepsItsHistory_AndStaysCloseToTheSharpPicture()
    {
        using var h = Make();
        if (h is null) return;
        var sharp = h.Draw(Post());
        var resolved = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Antialiasing = Antialiasing.TAA }, frames: 8);
        Assert.True(h.Temporal.Valid, "the history is kept from frame to frame");
        var difference = Difference(sharp, resolved);
        Assert.True(difference is > 0 and < 6, $"mean difference {difference}");
    }

    [Theory]
    [InlineData("Foliage")]
    [InlineData("Terrain")]
    [InlineData("Leaves")]
    public void GpuVisibility_PreservesVisibleGeometryAndRejectsEmptyBatches(string name)
    {
        using var h = Make();
        if (h is null) return;
        var shader = Shaders.Find(name)!;
        var values = shader.Properties.Select(p => p.Default).ToArray();
        var cube = Primitives.Get(PrimitiveShape.Cube);
        var copies = Enumerable.Repeat(Matrix4x4.CreateTranslation(1000, 0, 0), 257).ToArray();
        void Extra(VulkanContext context, RenderView view)
        {
            if (name == "Terrain")
                foreach (var m in copies) context.DrawMesh(cube, m, shader, values, view);
            else context.DrawMeshInstanced(cube, copies, shader, values, view with { Origin = new Vector3(256, 0, -256) });
        }
        var baseline = h.Draw(Post());
        h.Renderer.GpuCulling = true;
        Assert.Equal(baseline, h.Draw(Post(), more: Extra));
        copies[^1] = Matrix4x4.CreateTranslation(1.4f, 1, 0);
        copies[^1].M14 = 55;
        if (name == "Terrain") copies[^1].M14 = 0;
        var culled = h.Draw(Post(), more: Extra);
        h.Renderer.GpuCulling = false;
        var direct = h.Draw(Post(), more: Extra);
        Assert.True(Difference(baseline, direct) > 0.01);
        Assert.Equal(direct, culled);
    }

    [Fact]
    public void CrowdOcclusionUsesCurrentDepthAndRevealsActorsImmediately()
    {
        using var h=Make();
        if (h==null || !h.Gpu.SupportsCompute) return;
        var model=new Model("Actor",[new ModelPart("Root",Primitives.Get(PrimitiveShape.Cube),Matrix4x4.Identity,-1,Vector4.One)]);
        var skin=SkinnedModel.For(model);
        var mesh=skin.CreateMesh();
        skin.Skin(new ModelPose(ModelRig.Of(model)),mesh);
        var shader=Shaders.Find("Lit")!;
        var values=shader.Properties.Select(p=>p.Default).ToArray();
        var copies=Enumerable.Repeat(Matrix4x4.CreateScale(.15f)*Matrix4x4.CreateTranslation(0,-.4f,0),128).ToArray();
        void Extra(VulkanContext c,RenderView v)=>c.DrawMeshInstanced(mesh,copies,shader,values,v);
        var empty=h.Draw(Post());
        h.Renderer.GpuCulling=true;
        h.Renderer.CrowdOcclusion=true;
        Assert.Equal(empty,h.Draw(Post(),more:Extra));
        h.Renderer.Wait();
        Assert.Equal(128,h.Renderer.HiddenActors);
        copies[12]=Matrix4x4.CreateScale(.75f)*Matrix4x4.CreateTranslation(1.5f,.6f,0);
        var revealed=h.Draw(Post(),more:Extra);
        h.Renderer.Wait();
        Assert.Equal(255,h.Renderer.HiddenActors);
        h.Renderer.CrowdOcclusion=false;
        Assert.Equal(revealed,h.Draw(Post(),more:Extra));
        Assert.True(Difference(revealed,empty)>.01);
    }

    [Fact]
    public void SkinnedMotionMatchesRigidMotionAndCullingPreservesHistory()
    {
        using var device=TestVulkan.Device(out _);
        if (device==null || !device.SupportsCompute) return;
        var model=new Model("Rigid joint",[new ModelPart("Bone",Primitives.Get(PrimitiveShape.Cube),
            Matrix4x4.Identity,-1,Vector4.One)]);
        var clip=new AnimationClip("Slide",1,[new BoneTrack("Bone")
        {
            PositionTimes=[0,1], Positions=[Vector3.Zero,new Vector3(6,0,0)]
        }]);
        var shader=Shaders.Find("Lit")!;
        var values=shader.Properties.Select(p=>p.Default).ToArray();
        var post=new PostSettings { Tonemapping=Tonemapping.ACES,Antialiasing=Antialiasing.TAA };
        byte[] Run(bool deform,bool cull,bool visible)
        {
            using var h=Make()!;
            h.Renderer.GpuCulling=cull;
            h.Renderer.GpuSkinning=true;
            var worlds=Enumerable.Range(0,64).Select(i=>Matrix4x4.CreateTranslation(300+i,0,0)).ToArray();
            var crowd=new AnimatedCrowd();
            if (visible) worlds[63]=Matrix4x4.CreateTranslation(-2,.5f,0);
            crowd.Configure(model,clip,worlds,1);
            var mesh=crowd.InstanceLayers().Single().Field.LevelMeshes.Single();
            int frame=0;
            var result=h.Draw(post,12,motion:true,more:(context,view)=>
            {
                if (deform) crowd.Advance(frame==0 ? 0 : 1f/60,null);
                else if (visible)
                {
                    worlds[63]=Matrix4x4.CreateTranslation(-2+frame*.1f,.5f,0);
                    crowd.SetTransforms(worlds);
                }
                context.DrawMeshInstanced(mesh,worlds,shader,values,view);
                context.DrawCrowdMotion(crowd,mesh,worlds,view);
                frame++;
            });
            Assert.Equal(deform ? 11 : 0,h.Renderer.DeformationMotionDraws);
            Assert.Equal(cull ? 12 : 0,h.Renderer.CrowdCullDispatches);
            if (cull && deform) Assert.Equal(11,h.Renderer.MotionCullDispatches);
            return result;
        }
        var direct=Run(true,false,true);
        Assert.Equal(direct,Run(true,true,true));
        Assert.True(Difference(direct,Run(false,false,true))<.15);
        Assert.True(Difference(direct,Run(true,true,false))>.05);
    }

    [Fact]
    public void TemporalAntialiasing_FollowsAMovingObject()
    {
        var h = Make();
        if (h is null) return;
        var taa = new PostSettings { Tonemapping = Tonemapping.ACES, Antialiasing = Antialiasing.TAA };
        // A box sliding across the floor, a tenth of a unit a frame: it ends where the still one stands.
        Matrix4x4 Sliding(int f) => Matrix4x4.CreateTranslation(-1.2f + f * 0.1f, 0.5f, 0);
        const int frames = 12;
        // (A harness each: its temporal history and jitter start afresh.)
        h.Dispose();
        byte[] Run(Func<int, Matrix4x4> boxAt, bool motion)
        {
            using var fresh = Make()!;
            return fresh.Draw(taa, frames, boxAt: boxAt, motion: motion);
        }
        var still = Run(_ => Sliding(frames - 1), false);
        var followed = Run(Sliding, true);
        var unfollowed = Run(Sliding, false);
        // Followed, the moving box keeps its history and comes out close to the still one; not followed, its history is thrown away (or smeared).
        var withMotion = Difference(still, followed);
        var withoutMotion = Difference(still, unfollowed);
        Console.WriteLine($"TAA moving box: {withMotion:F3} from the still box with motion vectors, {withoutMotion:F3} without");
        Assert.True(withMotion < withoutMotion * 0.8, $"with motion {withMotion:F3}, without {withoutMotion:F3}");
    }

    [Fact]
    public void CloseRangeLight_IsReadByTheNextFrame()
    {
        using var h = Make();
        if (h is null) return;
        var plain = h.Draw(Post(), frames: 3);
        var close = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, ContactShadows = 1, ScreenBounce = 1 }, frames: 3);
        Assert.True(h.ScreenLight.Valid);
        Assert.True(Difference(plain, close) > 0.05, $"difference {Difference(plain, close)}");
    }

    [Fact]
    public void ScreenSpaceReflections_TraceLastFramesLight()
    {
        using var h = Make();
        if (h is null) return;
        var plain = h.Draw(Post(), frames: 3, shader: "PBR");
        var reflected = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Reflections = 1 }, frames: 3, shader: "PBR");
        Assert.True(h.Reflections.Valid);
        Assert.True(Difference(plain, reflected) > 0.01, $"difference {Difference(plain, reflected)}");
    }

    [Fact]
    public void ALayeredSurface_ShowsItsCoat_ItsSheen_AndTheLightThroughIt()
    {
        using var h = Make();
        if (h is null) return;
        byte[] Draw(params (string, float)[] set) => h.Draw(Post(), shader: "Layered", set: [("Smoothness", .2f), ("Coat", 0), .. set]);
        var plain = Draw();
        // Without its layers it is what PBR draws.
        Assert.Equal(Draw(), plain);
        Assert.True(Brightness(Draw(("Coat", 1))) > Brightness(plain), "a coat mirrors the sky");
        Assert.True(Brightness(Draw(("Sheen", 1))) > Brightness(plain), "sheen adds light at the edges");
        Assert.True(Difference(plain, Draw(("Through", 1))) > .2, "light comes through");
        Assert.True(Difference(plain, Draw(("Flakes", 1))) > .2, "flakes catch the light");
    }

    [Fact]
    public void APhysicalCamera_ExposesByItsSettings()
    {
        using var h = Make();
        if (h is null) return;
        // Sunny 16 against a much slower shutter: the slower one takes far more light.
        var fast = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Lens = new LensSettings(16, 1 / 100f, 100, 35, 24, false, -6, 21, 3, 0, false, 10) });
        var slow = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Lens = new LensSettings(16, 1 / 10f, 100, 35, 24, false, -6, 21, 3, 0, false, 10) });
        Assert.True(Brightness(slow) > Brightness(fast) + 10, $"slow {Brightness(slow)} vs fast {Brightness(fast)}");
    }

    [Fact]
    public void AutomaticExposure_AdaptsTowardsMiddleGrey()
    {
        using var h = Make();
        if (h is null) return;
        var dark = Lighting.Default with { Color = new Vector3(0.05f), Ambient = new Vector3(0.01f) };
        var fixedExposure = h.Draw(Post(), lighting: dark);
        var adapted = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, ExposureMode = ExposureMode.Automatic, ExposureMaximum = 6, ExposureSpeed = 50 }, frames: 12, lighting: dark);
        Assert.True(Brightness(adapted) > Brightness(fixedExposure) + 5, $"adapted {Brightness(adapted)} vs fixed {Brightness(fixedExposure)}");
    }

    [Fact]
    public void DepthOfField_BlursWhatIsOutOfFocus()
    {
        using var h = Make();
        if (h is null) return;
        var sharp = h.Draw(Post());
        // Focused far behind the box: the box and the floor near it blur.
        var blurred = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, FocusDistance = 40, FocusRange = 1, BlurSize = 0.05f });
        Assert.True(Difference(sharp, blurred) > 0.5, $"difference {Difference(sharp, blurred)}");
    }

    [Fact]
    public void ALampsFlare_AddsLightToThePicture()
    {
        using var h = Make();
        if (h is null) return;
        var plain = h.Draw(Post());
        // A bright lamp just above the box, unhidden: ghosts, a halo, a starburst and a veil.
        var lamp = new FlareSource(false, new Vector3(0, 1.6f, 0), new Vector3(4000), 0.1f, 20, 1, 1, 1, 1, 1);
        var flared = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Flares = [lamp] });
        Assert.True(Brightness(flared) > Brightness(plain) + 1, $"flared {Brightness(flared)} vs {Brightness(plain)}");
    }

    [Fact]
    public void RainOnTheLens_BendsThePicture()
    {
        using var h = Make();
        if (h is null) return;
        var plain = h.Draw(Post());
        var rained = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Overlay = new LensOverlay(0, 1, 0, 1) });
        Assert.True(Difference(plain, rained) > 0.5, $"difference {Difference(plain, rained)}");
    }

    [Fact]
    public void MotionBlur_SmearsThePictureWhenTheCameraMoves()
    {
        using var h = Make();
        if (h is null) return;
        var lens = new LensSettings(16, 1 / 100f, 100, 35, 24, false, -6, 21, 3, 0, false, 10);
        var sharp = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Lens = lens }, eye: new Vector3(0.4f, 2.5f, 5));
        // Last frame from a little to the left, this one from the right: the shutter sees the camera move.
        h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Lens = lens with { MotionBlur = true } }, eye: new Vector3(-0.4f, 2.5f, 5));
        var blurred = h.Draw(new PostSettings { Tonemapping = Tonemapping.ACES, Lens = lens with { MotionBlur = true } }, eye: new Vector3(0.4f, 2.5f, 5));
        Assert.True(Difference(sharp, blurred) > 0.08, $"difference {Difference(sharp, blurred)}");
    }

    [Fact]
    public void Particles_AreDrawnFacingTheCamera()
    {
        using var h = Make();
        if (h is null) return;
        var plain = h.Draw(Post());
        var right = Vector3.UnitX;
        var up = Vector3.Normalize(new Vector3(0, 5, -2.5f));
        var batch = new ParticleBatch([new ParticleInstance(new Vector3(0, 1.6f, 0), 1.5f, new Vector4(1, 0.2f, 0.2f, 1), Vector3.Zero, 0, 0)], 1,
            ParticleBlend.Additive, ParticleFacing.Billboard, ParticleSprite.Square, null, 1, 1, 0, 4, right, up);
        var withParticle = h.Draw(Post(), more: (context, view) => context.DrawParticles(batch, view));
        // The particle sits above the box, a little up from the middle of the picture: redder there.
        int Red(byte[] p) => p[((Height / 2 - 8) * Width + Width / 2) * 4];
        Assert.True(Red(withParticle) > Red(plain) + 30, $"red {Red(withParticle)} vs {Red(plain)}");
    }

    [Fact]
    public void EveryBuiltInScreenShader_CompilesForVulkan_AndChangesThePicture()
    {
        using var h = Make();
        if (h is null) return;
        var screens = Shaders.BuiltIns.Where(s => s.IsScreen).ToList();
        Assert.NotEmpty(screens);
        foreach (var shader in screens) Assert.True(h.Renderer.ScreenMaterial(shader) is not null, $"{shader.Name}: {shader.CompileError}");
        var plain = h.Draw(Post());
        var posterize = screens.First(s => s.Name == "Posterize");
        var styled = h.Draw(new PostSettings
        {
            Tonemapping = Tonemapping.ACES,
            ScreenShaders = [new ScreenPass(posterize, posterize.Properties.Select(p => p.Default).ToArray(), new string?[posterize.Properties.Count])],
        });
        Assert.True(Difference(plain, styled) > 0.5, $"difference {Difference(plain, styled)}");
    }
}
