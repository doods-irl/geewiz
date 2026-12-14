using System.Numerics;
using System.Text.Json;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

public class ParticleTests
{
    static ParticleSystem Make(Action<ParticleSystem>? setup = null)
    {
        var system = new ParticleSystem
        {
            Seed = 7, Rate = 20, LifetimeMin = 10, LifetimeMax = 10, SpeedMin = 0, SpeedMax = 0, Shape = ParticleEmitterShape.Point,
            Turbulence = 0, Gravity = 0, Drag = 0, FadeIn = 0, PlayOnAwake = false,
        };
        setup?.Invoke(system);
        return system;
    }

    static (Scene Scene, Entity Entity, ParticleSystem System) InScene(Action<ParticleSystem>? setup = null, Vector3? at = null)
    {
        var scene = new Scene { Name = "Fx" };
        var entity = new Entity { Name = "Fx" };
        entity.Transform.Position = at ?? Vector3.Zero;
        var system = Make(setup);
        entity.Add(system);
        scene.Attach(entity, null);
        return (scene, entity, system);
    }

    static void Run(ParticleSystem system, float seconds, float step = 1f / 60)
    {
        for (var t = 0f; t < seconds - 1e-5f; t += step) system.Simulate(step);
    }

    static List<ParticleInstance> Alive(ParticleSystem system) => [.. system.Gather(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One)?.Instances ?? []];

    // ---------------------------------------------------------------- on the graphics card

    [Fact]
    public void OnTheGpu_TheSameParticlesAreBorn_AndHandedOverToEndUpWhereTheCpuWouldHaveThem()
    {
        void Setup(ParticleSystem s) { s.SpeedMin = 2; s.SpeedMax = 3; s.Shape = ParticleEmitterShape.Sphere; s.Rate = 50; }
        var (_, _, cpu) = InScene(Setup);
        var (_, _, gpu) = InScene(s => { Setup(s); s.Gpu = true; });
        cpu.Play();
        gpu.Play();
        Run(cpu, 0.5f);
        Run(gpu, 0.5f);
        Assert.Equal(cpu.ParticleCount, gpu.ParticleCount);

        var batch = gpu.Gather(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One)!;
        var work = batch.Gpu!;
        Assert.Empty(batch.Instances);
        Assert.Equal(cpu.ParticleCount, work.Births.Count);
        Assert.Equal(0.5f, work.Seconds, 3);
        // Moved on by the time handed over (no pull, no drag), each newborn is where the CPU has it.
        var expected = Alive(cpu).Select(p => p.Position).ToList();
        var handed = work.Births.Select(b => b.Particle.Position + b.Particle.Velocity * work.Seconds).ToList();
        foreach (var h in handed) Assert.True(expected.Min(e => Vector3.Distance(e, h)) < 1e-3f, $"nothing near {h}"); // (drawn ones come back sorted by distance)
        Assert.Equal(Enumerable.Range(0, work.Births.Count), work.Births.Select(b => b.Slot));

        work.Taken();
        Assert.Empty(work.Births);
        Assert.Equal(0, work.Seconds);
    }

    [Fact]
    public void OnTheGpu_TheRingWrapsWhenFull_TheyDieOnTime_AndClearingEmptiesIt()
    {
        var (_, _, system) = InScene(s => { s.Gpu = true; s.MaxParticles = 30; s.Rate = 20; s.LifetimeMin = s.LifetimeMax = 1; });
        system.Play();
        Run(system, 0.5f);
        Assert.InRange(system.ParticleCount, 9, 11);
        Run(system, 2);
        Assert.InRange(system.ParticleCount, 19, 21);      // a second's worth alive: the older ones have died
        var work = system.Gather(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One)!.Gpu!;
        Assert.True(work.Births.Max(b => b.Slot) < 30);     // round the ring
        system.Stop();
        Run(system, 1.1f);
        Assert.Equal(0, system.ParticleCount);
        Assert.False(system.IsPlaying);

        system.Play();
        Run(system, 0.5f);
        var generation = work.Generation;
        system.Clear();
        Assert.Equal(0, system.ParticleCount);
        Assert.Equal(generation + 1, work.Generation);
        Assert.Empty(work.Births);
    }

    // ---------------------------------------------------------------- emission

    [Fact]
    public void Rate_EmitsThatManyPerSecond()
    {
        var (_, _, system) = InScene();
        system.Play();
        Run(system, 1);
        Assert.InRange(system.ParticleCount, 19, 21);
        Run(system, 1);
        Assert.InRange(system.ParticleCount, 39, 41);
    }

    [Fact]
    public void NothingHappens_UntilItPlays()
    {
        var (_, _, system) = InScene();
        Run(system, 1);
        Assert.Equal(0, system.ParticleCount);
        Assert.False(system.IsPlaying);
        system.Emit(5);
        Assert.Equal(5, system.ParticleCount);
        Assert.True(system.IsPlaying);
    }

    [Fact]
    public void Particles_DieAfterTheirLifetime()
    {
        var (_, _, system) = InScene(s => (s.LifetimeMin, s.LifetimeMax) = (0.5f, 0.5f));
        system.Play();
        Run(system, 3);
        Assert.InRange(system.ParticleCount, 9, 11); // a steady 20 × 0.5 s
        system.Stop();
        Run(system, 0.6f);
        Assert.Equal(0, system.ParticleCount);
        Assert.False(system.IsPlaying);
    }

    [Fact]
    public void Burst_FiresOncePerRound_AtItsTime()
    {
        var (_, _, system) = InScene(s => (s.Rate, s.BurstCount, s.BurstTime, s.Duration) = (0, 30, 0.5f, 2));
        system.Play();
        Run(system, 0.4f);
        Assert.Equal(0, system.ParticleCount);
        Run(system, 0.2f);
        Assert.Equal(30, system.ParticleCount);
        Run(system, 1.2f);
        Assert.Equal(30, system.ParticleCount); // not again within the round
        Run(system, 1f); // round two begins at 2 s, its burst at 2.5 s
        Run(system, 0.4f);
        Assert.Equal(60, system.ParticleCount);
    }

    [Fact]
    public void WithoutLoop_ItStopsAfterItsDuration_AndFinishesWhenTheLastParticleDies()
    {
        var (_, _, system) = InScene(s => (s.Loop, s.Duration, s.LifetimeMin, s.LifetimeMax) = (false, 1, 0.5f, 0.5f));
        system.Play();
        Run(system, 1.1f);
        Assert.False(system.IsEmitting);
        Assert.True(system.IsPlaying); // still some fading
        var count = system.ParticleCount;
        Run(system, 0.3f);
        Assert.True(system.ParticleCount < count);
        Run(system, 0.5f);
        Assert.False(system.IsPlaying);
    }

    [Fact]
    public void MaxParticles_IsNeverExceeded()
    {
        var (_, _, system) = InScene(s => (s.Rate, s.MaxParticles) = (1000, 50));
        system.Play();
        Run(system, 2);
        Assert.Equal(50, system.ParticleCount);
    }

    [Fact]
    public void ASlowFrame_IsSteppedInSmallPieces_SoNothingClumps()
    {
        var (_, _, system) = InScene(s => (s.Rate, s.LifetimeMin, s.LifetimeMax, s.Gravity) = (50, 5, 5, 0));
        system.Play();
        system.Simulate(2f); // one long frame
        Assert.InRange(system.ParticleCount, 98, 101);
    }

    [Fact]
    public void Seed_MakesTheSameEffectEveryTime_Zero_DoesNot()
    {
        List<Vector3> Positions(int seed)
        {
            var (_, _, system) = InScene(s => (s.Seed, s.Shape, s.ShapeRadius, s.SpeedMin, s.SpeedMax) = (seed, ParticleEmitterShape.Sphere, 2f, 1f, 3f));
            system.Play();
            Run(system, 0.5f);
            return [.. Alive(system).Select(p => p.Position)];
        }
        Assert.Equal(Positions(42), Positions(42));
        Assert.NotEqual(Positions(42), Positions(43));
        Assert.NotEqual(Positions(0), Positions(0));
    }

    [Fact]
    public void Prewarm_StartsAsIfAlreadyRunning()
    {
        var (_, _, system) = InScene(s => (s.Prewarm, s.Loop, s.Duration, s.LifetimeMin, s.LifetimeMax) = (true, true, 3, 5, 5));
        system.Play();
        Assert.InRange(system.ParticleCount, 55, 65); // 3 s × 20
    }

    // ---------------------------------------------------------------- shapes

    [Fact]
    public void Sphere_EmitsOutwardsFromInsideTheBall()
    {
        var (_, _, system) = InScene(s => (s.Shape, s.ShapeRadius, s.SpeedMin, s.SpeedMax, s.Rate) = (ParticleEmitterShape.Sphere, 2f, 1f, 1f, 500));
        system.Play();
        system.Simulate(0.02f);
        Assert.NotEmpty(Alive(system));
        foreach (var p in Alive(system))
        {
            Assert.True(p.Position.Length() <= 2.05f);
            Assert.Equal(1f, p.Velocity.Length(), 2);
            Assert.True(Vector3.Dot(Vector3.Normalize(p.Velocity), Vector3.Normalize(p.Position + p.Velocity * 1e-3f)) > 0.9f || p.Position.Length() < 0.1f);
        }
    }

    [Fact]
    public void Hemisphere_NeverGoesDown_AndBoxStaysInsideItsSize()
    {
        var (_, _, half) = InScene(s => (s.Shape, s.SpeedMin, s.SpeedMax, s.Rate) = (ParticleEmitterShape.Hemisphere, 2f, 2f, 500));
        half.Play();
        half.Simulate(0.02f);
        Assert.All(Alive(half), p => Assert.True(p.Velocity.Y >= -1e-4f));

        var (_, _, box) = InScene(s => (s.Shape, s.ShapeSize, s.Rate) = (ParticleEmitterShape.Box, new Vector3(4, 2, 6), 500));
        box.Play();
        box.Simulate(0.02f);
        Assert.All(Alive(box), p => Assert.True(MathF.Abs(p.Position.X) <= 2.01f && MathF.Abs(p.Position.Y) <= 1.01f && MathF.Abs(p.Position.Z) <= 3.01f));
    }

    [Fact]
    public void Cone_StraysNoFurtherThanItsAngle_FromUp()
    {
        var (_, _, system) = InScene(s => (s.Shape, s.ShapeAngle, s.ShapeRadius, s.SpeedMin, s.SpeedMax, s.Rate) = (ParticleEmitterShape.Cone, 20f, 0.2f, 3f, 3f, 800));
        system.Play();
        system.Simulate(0.02f);
        var directions = Alive(system).Select(p => Vector3.Normalize(p.Velocity)).ToList();
        Assert.NotEmpty(directions);
        Assert.All(directions, d => Assert.True(MathF.Acos(Math.Clamp(d.Y, -1, 1)) <= float.DegreesToRadians(20.1f)));
        Assert.Contains(directions, d => d.Y < 0.99f); // not all dead straight
    }

    [Fact]
    public void TheObjectsTransform_AimsAndPlacesTheShape()
    {
        var (_, entity, system) = InScene(s => (s.Shape, s.ShapeAngle, s.ShapeRadius, s.SpeedMin, s.SpeedMax, s.Rate) = (ParticleEmitterShape.Cone, 0f, 0.01f, 2f, 2f, 100), at: new Vector3(10, 5, 0));
        entity.Transform.Rotation = new Vector3(0, 0, -90); // up becomes +X (or -X)
        system.Play();
        system.Simulate(0.05f);
        var particles = Alive(system);
        Assert.All(particles, p => Assert.InRange(MathF.Abs(p.Velocity.X), 1.9f, 2.1f));
        Assert.All(particles, p => Assert.InRange(p.Position.Y, 4.9f, 5.1f));
        Assert.All(particles, p => Assert.InRange(MathF.Abs(p.Position.X), 9f, 12f));
    }

    // ---------------------------------------------------------------- over a life

    [Fact]
    public void Gravity_PullsDown_Negative_Rises_Drag_SlowsThem()
    {
        float VelocityY(float gravity, float drag, float seconds)
        {
            var (_, _, system) = InScene(s => (s.Gravity, s.Drag, s.SpeedMin, s.SpeedMax, s.Shape, s.ShapeAngle, s.Rate) = (gravity, drag, 5f, 5f, ParticleEmitterShape.Cone, 0f, 1000));
            system.Emit(1);
            Run(system, seconds);
            return Alive(system)[0].Velocity.Y;
        }
        Assert.Equal(5f - 9.81f, VelocityY(1, 0, 1), 1);
        Assert.True(VelocityY(-0.5f, 0, 1) > 5);
        Assert.Equal(5f, VelocityY(0, 0, 1), 3);
        Assert.Equal(5f * MathF.Exp(-1), VelocityY(0, 1, 1), 1);
    }

    [Fact]
    public void Turbulence_PushesThemOffTheirPath_RepeatablyWithASeed()
    {
        Vector3 Position(float turbulence)
        {
            var (_, _, system) = InScene(s => (s.Turbulence, s.SpeedMin, s.SpeedMax, s.Shape) = (turbulence, 0f, 0f, ParticleEmitterShape.Point));
            system.Emit(1);
            Run(system, 1);
            return Alive(system)[0].Position;
        }
        Assert.Equal(Vector3.Zero, Position(0));
        Assert.True(Position(3).Length() > 0.05f);
        Assert.Equal(Position(3), Position(3));
    }

    [Fact]
    public void Gather_BlendsSizeAndColor_OverTheLife_AndFadesIn()
    {
        var (_, _, system) = InScene(s =>
        {
            (s.LifetimeMin, s.LifetimeMax, s.SizeMin, s.SizeMax, s.EndSize) = (2f, 2f, 1f, 1f, 3f);
            (s.StartColor, s.StartColor2, s.EndColor, s.FadeIn) = (new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(0, 0, 1, 0), 0.25f);
        });
        system.Emit(1);
        Run(system, 0.25f); // an eighth of its life: halfway through its fade in
        var early = Alive(system)[0];
        Assert.Equal(0.5f * (1 - 0.125f), early.Color.W, 2); // half faded in, an eighth of the way to transparent
        Run(system, 0.75f); // half way
        var mid = Alive(system)[0];
        Assert.Equal(2f, mid.Size, 2);
        Assert.Equal(0.5f, mid.Color.X, 2);
        Assert.Equal(0.5f, mid.Color.Z, 2);
        Assert.Equal(0.5f, mid.Color.W, 2);
    }

    [Fact]
    public void RandomValues_StayBetweenTheirMinAndMax()
    {
        var (_, _, system) = InScene(s => (s.Rate, s.SizeMin, s.SizeMax, s.LifetimeMin, s.LifetimeMax, s.EndSize) = (500f, 0.2f, 0.6f, 5f, 8f, 1f));
        system.Play();
        system.Simulate(0.02f);
        var sizes = Alive(system).Select(p => p.Size).ToList();
        Assert.All(sizes, size => Assert.InRange(size, 0.2f, 0.6f));
        Assert.True(sizes.Max() - sizes.Min() > 0.1f);
    }

    [Fact]
    public void SpriteSheets_StepThroughTheFrames_OrKeepARandomOne()
    {
        var (_, _, animated) = InScene(s => (s.Columns, s.Rows, s.AnimateFrames, s.LifetimeMin, s.LifetimeMax) = (2, 2, true, 4f, 4f));
        animated.Emit(1);
        Assert.Equal(0, Alive(animated)[0].Frame);
        Run(animated, 2.1f);
        Assert.Equal(2, Alive(animated)[0].Frame);
        Run(animated, 1.8f);
        Assert.Equal(3, Alive(animated)[0].Frame);

        var (_, _, fixedFrames) = InScene(s => (s.Columns, s.Rows, s.AnimateFrames, s.Rate) = (4, 1, false, 400));
        fixedFrames.Play();
        fixedFrames.Simulate(0.05f);
        var before = Alive(fixedFrames).Select(p => p.Frame).ToList();
        Run(fixedFrames, 0.5f);
        Assert.All(before, f => Assert.InRange(f, 0, 3));
        Assert.True(before.Distinct().Count() > 1);
    }

    // ---------------------------------------------------------------- space

    [Fact]
    public void WorldSpace_LeavesParticlesBehind_LocalSpaceCarriesThemAlong()
    {
        Vector3 After(ParticleSpace space)
        {
            var (_, entity, system) = InScene(s => (s.Space, s.Rate) = (space, 0));
            entity.Transform.Position = Vector3.Zero;
            system.Emit(1);
            entity.Transform.Position = new Vector3(10, 0, 0);
            return Alive(system)[0].Position;
        }
        Assert.Equal(Vector3.Zero, After(ParticleSpace.World));
        Assert.Equal(new Vector3(10, 0, 0), After(ParticleSpace.Local));
    }

    [Fact]
    public void AMovingEmitter_LeavesASmoothTrail_NotClumps()
    {
        var (_, entity, system) = InScene(s => (s.Rate, s.LifetimeMin, s.LifetimeMax) = (30f, 5f, 5f));
        system.Play();
        for (var i = 0; i < 60; i++)
        {
            entity.Transform.Position += new Vector3(0.1f, 0, 0); // 6 m/s
            system.Simulate(1f / 60);
        }
        var xs = Alive(system).Select(p => p.Position.X).Order().ToList();
        Assert.InRange(xs.Count, 28, 32);
        var gaps = xs.Zip(xs.Skip(1), (a, b) => b - a).ToList();
        Assert.InRange(gaps.Max(), 0.1f, 0.4f); // about 6 m ÷ 30 apart; no big holes, no piles
        Assert.True(gaps.Min() > 0.02f);
    }

    [Fact]
    public void LocalGravity_StillPullsDownInTheWorld_WhenTheObjectIsTilted()
    {
        var (_, entity, system) = InScene(s => (s.Space, s.Gravity, s.SpeedMin, s.SpeedMax, s.Rate) = (ParticleSpace.Local, 1f, 0f, 0f, 0));
        entity.Transform.Rotation = new Vector3(0, 0, 90);
        system.Emit(1);
        Run(system, 0.5f);
        var particle = Alive(system)[0]; // world position
        Assert.True(particle.Position.Y < -0.5f);
        Assert.InRange(MathF.Abs(particle.Position.X), 0, 0.05f);
    }

    // ---------------------------------------------------------------- drawing

    [Fact]
    public void AlphaParticles_ComeBackFarToNear()
    {
        var (_, entity, system) = InScene(s => (s.Blend, s.Rate, s.SpeedMin, s.SpeedMax, s.Shape, s.ShapeSize) = (ParticleBlend.Alpha, 200f, 0f, 0f, ParticleEmitterShape.Box, new Vector3(0, 0, 20)));
        system.Play();
        system.Simulate(0.1f);
        var camera = new Vector3(0, 0, 30);
        var distances = system.Gather(camera, Vector3.UnitX, Vector3.UnitY, Vector3.One)!.Instances.Select(i => Vector3.Distance(i.Position, camera)).ToList();
        Assert.True(distances.Count > 5);
        Assert.Equal(distances.OrderByDescending(d => d), distances);
    }

    [Fact]
    public void LocalSpace_GathersWorldPositions()
    {
        var (_, entity, system) = InScene(s => (s.Space, s.SpeedMin, s.SpeedMax) = (ParticleSpace.Local, 0f, 0f), at: new Vector3(3, 0, 0));
        system.Emit(1);
        Assert.Equal(new Vector3(3, 0, 0), Alive(system)[0].Position);
        entity.Transform.Position = new Vector3(0, 7, 0);
        Assert.Equal(new Vector3(0, 7, 0), Alive(system)[0].Position);
    }

    [Fact]
    public void Batch_CarriesTheDrawingSettings()
    {
        var (_, _, system) = InScene(s => (s.Blend, s.Facing, s.Stretch, s.Intensity, s.Texture, s.Columns, s.Rows) = (ParticleBlend.Additive, ParticleFacing.Stretched, 0.3f, 2.5f, "Assets/Textures/Spark.png", 4, 2));
        system.Emit(3);
        var batch = system.Gather(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One)!;
        Assert.Equal(3, batch.Count);
        Assert.Equal((ParticleBlend.Additive, ParticleFacing.Stretched, 0.3f, 2.5f), (batch.Blend, batch.Facing, batch.Stretch, batch.Intensity));
        Assert.Equal(("Assets/Textures/Spark.png", 4, 2), (batch.Texture, batch.Columns, batch.Rows));
        Assert.Null(Make().Gather(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One)); // none alive: nothing to draw
    }

    // ---------------------------------------------------------------- presets

    static string Signature(ParticleSystem system)
    {
        var scene = new Scene { Name = "S" };
        var entity = new Entity { Name = "E" };
        entity.Add(system);
        scene.Attach(entity, null);
        return SceneFile.Serialize(scene);
    }

    [Fact]
    public void EveryPreset_MakesParticlesWithinASecond_AndDiffersFromTheRest()
    {
        var seen = new HashSet<string>();
        foreach (var preset in Enum.GetValues<ParticlePreset>())
        {
            var system = new ParticleSystem { Seed = 3 };
            system.ApplyPreset(preset);
            system.Play();
            Run(system, 1);
            Assert.True(system.ParticleCount > 0, preset.ToString());
            Assert.True(seen.Add(Signature(system)), $"{preset} is the same as another preset");
        }
    }

    [Fact]
    public void ApplyPreset_KeepsPlayOnAwakeAndSpace_AndResetsEverythingElse()
    {
        var system = new ParticleSystem { PlayOnAwake = false, Space = ParticleSpace.Local, Rate = 999, Texture = "x.png", Intensity = 9 };
        system.ApplyPreset(ParticlePreset.Fire);
        Assert.False(system.PlayOnAwake);
        Assert.Equal(ParticleSpace.Local, system.Space);
        Assert.Equal(ParticleBlend.Additive, system.Blend);
        Assert.Null(system.Texture);
        Assert.Equal(40, system.Rate);
        system.ApplyPreset(ParticlePreset.Smoke);
        Assert.Equal(ParticleBlend.Alpha, system.Blend); // nothing left over from fire
        Assert.Equal(1f, system.Intensity);
        Assert.True(system.Lit);
    }

    [Fact]
    public void Rain_FallsFastAndIsStretched_Explosion_IsAOneShotBurst()
    {
        var rain = new ParticleSystem();
        rain.ApplyPreset(ParticlePreset.Rain);
        Assert.Equal(ParticleFacing.Stretched, rain.Facing);
        Assert.True(rain.Gravity > 1);

        var boom = new ParticleSystem { Seed = 1 };
        boom.ApplyPreset(ParticlePreset.Explosion);
        Assert.False(boom.Loop);
        boom.Play();
        Run(boom, 0.1f);
        Assert.Equal(60, boom.ParticleCount);
        Run(boom, 3);
        Assert.False(boom.IsPlaying);
    }

    [Fact]
    public void CopySettings_CopiesSettings_NotParticles()
    {
        var a = Make(s => (s.Rate, s.Texture, s.EndColor) = (77f, "t.png", new Vector4(1, 2, 3, 4)));
        a.Emit(5);
        var b = new ParticleSystem();
        b.CopySettings(a);
        Assert.Equal((77f, "t.png", new Vector4(1, 2, 3, 4)), (b.Rate, b.Texture, b.EndColor));
        Assert.Equal(0, b.ParticleCount);
        Assert.True(b.Enabled);
    }

    // ---------------------------------------------------------------- scenes and games

    [Fact]
    public void Scenes_SaveAndLoad_TheSettings_WithoutTheParticles()
    {
        var (scene, entity, system) = InScene(s => (s.Rate, s.Shape, s.ShapeAngle, s.Blend, s.StartColor, s.Texture, s.Columns) = (33f, ParticleEmitterShape.Box, 12f, ParticleBlend.Additive, new Vector4(0.1f, 0.2f, 0.3f, 0.4f), "Assets/Textures/S.png", 4));
        system.Emit(10);
        var json = SceneFile.Serialize(scene);
        Assert.DoesNotContain("particleCount", json, StringComparison.OrdinalIgnoreCase);
        var loaded = SceneFile.Deserialize(json).Find(entity.Id)!.Get<ParticleSystem>()!;
        Assert.Equal((33f, ParticleEmitterShape.Box, 12f, ParticleBlend.Additive, new Vector4(0.1f, 0.2f, 0.3f, 0.4f), "Assets/Textures/S.png", 4),
            (loaded.Rate, loaded.Shape, loaded.ShapeAngle, loaded.Blend, loaded.StartColor, loaded.Texture, loaded.Columns));
        Assert.Equal(0, loaded.ParticleCount);
    }

    [Fact]
    public void InAGame_PlayOnAwakeStarts_AndItKeepsRunning()
    {
        var (scene, _, system) = InScene(s => s.PlayOnAwake = true);
        using var runner = new ScriptRunner(scene);
        runner.Tick(1 / 60f);
        Assert.True(system.IsEmitting);
        for (var i = 0; i < 60; i++) runner.Tick(1 / 60f);
        Assert.InRange(system.ParticleCount, 18, 24);
    }

    [Fact]
    public void InAGame_SwitchedOffObjects_Pause_AndPlayOnAwakeOffWaitsForAScript()
    {
        var (scene, entity, system) = InScene(s => s.PlayOnAwake = false);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 30; i++) runner.Tick(1 / 60f);
        Assert.Equal(0, system.ParticleCount);
        system.Play();
        for (var i = 0; i < 30; i++) runner.Tick(1 / 60f);
        var count = system.ParticleCount;
        Assert.True(count > 5);
        entity.Active = false;
        for (var i = 0; i < 30; i++) runner.Tick(1 / 60f);
        Assert.Equal(count, system.ParticleCount);
    }

    [Fact]
    public void DestroyWhenFinished_RemovesTheObject_AndSpawnPlaysOneOffs()
    {
        var scene = new Scene { Name = "Game" };
        using var runner = new ScriptRunner(scene);
        var effect = ParticleSystem.Spawn(ParticlePreset.Explosion, new Vector3(1, 2, 3))!;
        Assert.Equal(new Vector3(1, 2, 3), effect.Entity!.Transform.Position);
        Assert.False(effect.Loop);
        Assert.True(effect.DestroyWhenFinished);
        for (var i = 0; i < 60 * 5; i++) runner.Tick(1 / 60f);
        Assert.DoesNotContain(effect.Entity, scene.All());
    }

    [Fact]
    public void Spawn_NeedsARunningGame()
    {
        new ScriptRunner(new Scene()).Dispose(); // a game another test left running on this thread is over
        Assert.Null(ParticleSystem.Spawn(ParticlePreset.Fire, Vector3.Zero));
    }

    // ---------------------------------------------------------------- rendering and the editor

    static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(new Vector3(0, 2, 8), Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 100);

    [Fact]
    public void SceneRenderer_DrawsEachSystemWithParticles_AfterTheMeshes_FarOnesFirst()
    {
        var scene = new Scene { Name = "Draw" };
        ParticleSystem Add(string name, Vector3 at, bool emit)
        {
            var e = new Entity { Name = name };
            e.Transform.Position = at;
            var s = Make(); e.Add(s); scene.Attach(e, null);
            if (emit) s.Emit(4);
            return s;
        }
        Add("Near", new Vector3(0, 0, 4), true);
        Add("Far", new Vector3(0, 0, -6), true);
        Add("Idle", Vector3.Zero, false);
        var disabled = Add("Disabled", Vector3.Zero, true);
        disabled.Enabled = false;

        var context = new RecordingContext();
        SceneRenderer.Render(context, scene, new SceneView(View, new Vector4(0, 0, 0, 1)));

        Assert.Equal(2, context.Particles.Count);
        Assert.True(context.Particles[0].Instances[0].Position.Z < context.Particles[1].Instances[0].Position.Z); // far, then near
    }

    [Fact]
    public void CameraAxes_AreTheCamerasRightAndUp()
    {
        var (right, up) = SceneRenderer.CameraAxes(View);
        Assert.Equal(1f, right.X, 2);
        Assert.Equal(0f, right.Z, 2);
        Assert.True(up.Y > 0.9f);
        Assert.InRange(Vector3.Dot(right, up), -0.01f, 0.01f);
    }

    [Fact]
    public void Preview_PlaysWhatIsSelected_AndClearsItWhenDeselected()
    {
        var (scene, entity, system) = InScene(s => (s.PlayOnAwake, s.Rate) = (true, 50f));
        var other = Make();
        ParticlePreview.Tick([entity], playing: false, seconds: 0.5f);
        Assert.True(system.ParticleCount > 10);

        ParticlePreview.Tick([], playing: false, seconds: 0.1f);
        Assert.Equal(0, system.ParticleCount);
        Assert.False(system.IsPlaying);

        ParticlePreview.Tick([entity], playing: false, seconds: 0.5f);
        Assert.True(system.IsPlaying);
        ParticlePreview.Tick([entity], playing: true, seconds: 0.1f); // the game is running: no previews
        Assert.Equal(0, system.ParticleCount);
        Assert.Equal(0, other.ParticleCount);
        _ = scene;
    }

    [Fact]
    public void Preview_WaitsForPlay_WhenNotPlayOnAwake()
    {
        var (_, entity, system) = InScene(s => s.PlayOnAwake = false);
        ParticlePreview.Tick([entity], playing: false, seconds: 0.5f);
        Assert.Equal(0, system.ParticleCount);
        system.Play(); // the Inspector's Play button
        ParticlePreview.Tick([entity], playing: false, seconds: 0.5f);
        Assert.True(system.ParticleCount > 5);
    }

    static (EditorContext Editor, Entity Entity) EditorWith(Action<Entity> setup)
    {
        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        return (editor, editor.Scenes.CreateEntity("Fx", setup: setup));
    }

    static FakeGui DrawInspector(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void Inspector_ShowsTheSections_AndTheShapeFieldsThatApply()
    {
        var (editor, entity) = EditorWith(e => e.Add(new ParticleSystem { Shape = ParticleEmitterShape.Cone }));
        var names = DrawInspector(editor).Drawn.Select(d => d.Replace(" ", "")).ToList();
        foreach (var field in new[] { "Rate", "Shape", "ShapeRadius", "ShapeAngle", "Lifetime(s)", "StartColor", "SizeOverLife", "ColorOverLife", "Gravity", "Blend", "Intensity", "Playback", "Emission", "Rendering" })
            Assert.Contains(field, names);
        Assert.DoesNotContain("ShapeSize", names);
        Assert.DoesNotContain("BurstTime", names);

        entity.Get<ParticleSystem>()!.Shape = ParticleEmitterShape.Box;
        var box = DrawInspector(editor).Drawn.Select(d => d.Replace(" ", "")).ToList();
        Assert.Contains("ShapeSize", box);
        Assert.DoesNotContain("ShapeAngle", box);
    }

    [Fact]
    public void ApplyingAPresetFromTheInspector_IsUndoable()
    {
        var (editor, entity) = EditorWith(e => e.Add(new ParticleSystem { Rate = 5 }));
        var system = entity.Get<ParticleSystem>()!;
        PresetLibrary.Apply(editor, entity, system, ComponentPreset.BuiltIn.First(p => p.Name == "Sparks"));
        var applied = entity.Get<ParticleSystem>()!;
        Assert.Equal(25, applied.Rate);
        Assert.Equal(ParticleFacing.Stretched, applied.Facing);
        editor.Undo.Undo();
        Assert.Equal(5, entity.Get<ParticleSystem>()!.Rate);
        Assert.Equal(ParticleFacing.Billboard, entity.Get<ParticleSystem>()!.Facing);
    }

    [Fact]
    public void DroppingAnImage_SetsTheTexture_Undoably()
    {
        var (editor, entity) = EditorWith(e => e.Add(new ParticleSystem()));
        var system = entity.Get<ParticleSystem>()!;
        DrawInspector(editor, g => g.Drop[ProjectPanel.FileDragKind] = "Assets/Textures/Spark.png");
        Assert.Equal("Assets/Textures/Spark.png", system.Texture);
        editor.Undo.Undo();
        Assert.Null(system.Texture);
        DrawInspector(editor, g => g.Drop[ProjectPanel.FileDragKind] = "Assets/Sounds/Hit.wav");
        Assert.Null(system.Texture);
    }

    [Fact]
    public void Menus_OfferEveryPreset_AndTheAddComponentList()
    {
        Assert.Contains(typeof(ParticleSystem), EntityInspector.ComponentTypes);
        foreach (var preset in Enum.GetValues<ParticlePreset>()) Assert.Contains(SceneCommands.Creators, c => c.Label == $"{preset} Particles");

        var editor = new EditorContext();
        new Geewiz.Editor.Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var rain = SceneCommands.CreateParticles(editor, ParticlePreset.Rain);
        Assert.Equal(ParticleBlend.Alpha, rain.Get<ParticleSystem>()!.Blend);
        Assert.True(rain.Transform.Position.Y > 5); // up in the air
    }

    [Fact]
    public void SceneIcons_ShowAParticleIcon_AndSelectedSystemsDrawTheirShape()
    {
        var (scene, entity, _) = InScene(s => s.Shape = ParticleEmitterShape.Cone, at: new Vector3(0, 0, -5));
        var icons = SceneIcons.Place(scene, Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100), new Vector2(400, 400));
        Assert.Equal(SceneIcons.Kind.Particles, icons.Single().Kind);

        var recorder = new LineRecorder();
        SceneRenderer.DrawGizmos(recorder, scene, [entity], View);
        Assert.True(recorder.Lines > 10, $"lines {recorder.Lines}"); // the cone's rings and sides
    }

    sealed class LineRecorder : IRenderContext
    {
        public int Lines;
        public int Width => 1;
        public int Height => 1;
        public void Clear(Vector4 color) { }
        public void DrawLines(ReadOnlySpan<ColoredVertex> vertices, Matrix4x4 viewProjection) => Lines += vertices.Length / 2;
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Matrix4x4 viewProjection, Vector4 color, Lighting lighting) { }
        public void DrawMesh(Mesh mesh, Matrix4x4 world, Shader shader, ReadOnlySpan<Vector4> values, in RenderView view, bool receiveShadows = true, ReadOnlySpan<string?> textures = default) { }
        public void RenderShadowMap(in ShadowView shadow, ReadOnlySpan<ShadowCaster> casters) { }
        public void RenderLocalShadows(Vector3[] positions, float[] ranges, int[] resolutions, ShadowCaster[][] casters) { }
        public void DrawOutlines(in RenderView view, ReadOnlySpan<OutlineObject> objects) { }
        public void PostProcess(PostSettings settings, in RenderView view, ReadOnlySpan<OutlineObject> solids) { }
        public void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace) { }
        public void UseProbe(in ProbeUse probe) { }
        public void PrepareScreenReflections(in RenderView view, ReadOnlySpan<OutlineObject> solids, PostSettings settings) { }
        public void DrawSky(in SkyView sky, Matrix4x4 viewProjection) { }
    }
}
