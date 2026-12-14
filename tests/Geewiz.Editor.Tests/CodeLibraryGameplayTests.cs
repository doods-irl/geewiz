using System.Numerics;

namespace Geewiz.Editor.Tests;

public class SteeringTests
{
    [Fact]
    public void SeekFleeArrive_HeadTheRightWay_AndArriveSlowsDown()
    {
        var from = Vector3.Zero;
        var target = new Vector3(10, 0, 0);
        Assert.Equal(new Vector3(5, 0, 0), Steering.Seek(from, target, 5));
        Assert.Equal(new Vector3(-5, 0, 0), Steering.Flee(from, target, 5));
        Assert.Equal(5, Steering.Arrive(from, target, 5, 3).Length(), 4);               // far away: full speed
        Assert.Equal(2.5f, Steering.Arrive(new Vector3(8.5f, 0, 0), target, 5, 3).Length(), 3); // half the slow radius: half speed
        Assert.Equal(Vector3.Zero, Steering.Arrive(target, target, 5, 3));
    }

    [Fact]
    public void Pursue_AimsAheadOfAMovingTarget_AndEvadeRunsFromWhereItWillBe()
    {
        var wish = Steering.Pursue(Vector3.Zero, new Vector3(10, 0, 0), new Vector3(0, 0, -5), 5);
        Assert.True(wish.Z < 0, "aims along the target's path");
        Assert.True(wish.X > 0);
        var flee = Steering.Evade(Vector3.Zero, new Vector3(10, 0, 0), new Vector3(0, 0, -5), 5);
        Assert.True(flee.Z > 0);
    }

    [Fact]
    public void Flocking_SeparatesCoheresAndAligns()
    {
        var push = Steering.Separation(Vector3.Zero, [new Vector3(1, 0, 0), new Vector3(0, 0, 1)], 3);
        Assert.True(push.X < 0 && push.Z < 0);
        Assert.Equal(Vector3.Zero, Steering.Separation(Vector3.Zero, [new Vector3(5, 0, 0)], 3)); // too far to matter
        Assert.Equal(Vector3.UnitX, Steering.Cohesion(Vector3.Zero, [new Vector3(2, 0, 0), new Vector3(6, 0, 0)]));
        Assert.Equal(Vector3.UnitZ, Steering.Alignment([new Vector3(0, 0, 3), new Vector3(0, 0, 1)]));
        Assert.Equal(Vector3.Zero, Steering.Cohesion(Vector3.Zero, []));
    }

    [Fact]
    public void AvoidSpheres_PushesAsideFromObstaclesAhead_ButNotBehind()
    {
        var ahead = Steering.AvoidSpheres(Vector3.Zero, new Vector3(0, 0, -5), [(new Vector3(.3f, 0, -5), 1)], 10);
        Assert.True(ahead.X < 0, "swerves away from the obstacle's side");
        Assert.Equal(Vector3.Zero, Steering.AvoidSpheres(Vector3.Zero, new Vector3(0, 0, -5), [(new Vector3(0, 0, 5), 1)], 10));
        Assert.Equal(Vector3.Zero, Steering.AvoidSpheres(Vector3.Zero, new Vector3(0, 0, -5), [(new Vector3(8, 0, -5), 1)], 10)); // well to the side
    }

    [Fact]
    public void Steer_LimitsAcceleration_AndBlendRespectsTopSpeed()
    {
        var v = Steering.Steer(Vector3.Zero, new Vector3(10, 0, 0), maxAcceleration: 4, deltaTime: .5f);
        Assert.Equal(2, v.X, 4);
        Assert.Equal(3, Steering.Blend(3, (new Vector3(10, 0, 0), 1), (new Vector3(0, 0, 10), 1)).Length(), 4);
    }

    [Fact]
    public void Wander_ChangesDirectionGradually_AndIsRepeatable()
    {
        float AngleAfter(int seed)
        {
            var random = new RandomStream((ulong)seed);
            float angle = 0;
            for (var i = 0; i < 10; i++) Steering.Wander(-Vector3.UnitZ, ref angle, random, 2);
            return angle;
        }
        Assert.Equal(AngleAfter(1), AngleAfter(1));
        Assert.NotEqual(AngleAfter(1), AngleAfter(2));
        var random2 = new RandomStream(3);
        float a = 0;
        Assert.Equal(2, Steering.Wander(-Vector3.UnitZ, ref a, random2, 2).Length(), 4);
    }

    [Fact]
    public void Perception_SeesInsideACone_AndHearsByLoudness()
    {
        var eye = Vector3.Zero;
        var forward = -Vector3.UnitZ;
        Assert.True(Perception.CanSee(eye, forward, new Vector3(0, 0, -10), 90, 20));
        Assert.False(Perception.CanSee(eye, forward, new Vector3(0, 0, 10), 90, 20));            // behind
        Assert.False(Perception.CanSee(eye, forward, new Vector3(0, 0, -30), 90, 20));           // too far
        Assert.False(Perception.CanSee(eye, forward, new Vector3(9, 0, -10), 60, 20));           // outside the cone
        Assert.False(Perception.CanSee(eye, forward, new Vector3(0, 0, -10), 90, 20, (_, _) => true)); // a wall in the way
        Assert.True(Perception.Hears(eye, new Vector3(5, 0, 0), 10));
        Assert.False(Perception.Hears(eye, new Vector3(5, 0, 0), 10, obstruction: .7f));
    }
}

public class GameplayLibraryTests
{
    [Fact]
    public void Stats_LayerModifiers_InAFixedOrder_AndUndoExactly()
    {
        var damage = new Stat(10, min: 0);
        var seen = new List<float>();
        damage.Changed += seen.Add;
        var sword = new object();
        damage.Add(ModifierKind.Add, 5, sword);                     // 15
        var rage = damage.Add(ModifierKind.PercentAdd, .5f);        // 22.5
        damage.Add(ModifierKind.PercentAdd, .5f);                   // +50% and +50% = +100%: 30, not 33.75
        damage.Add(ModifierKind.Multiply, 2);                       // 60
        Assert.Equal(60, damage.Value, 4);
        Assert.True(damage.Remove(rage));
        Assert.Equal(45, damage.Value, 4);
        Assert.Equal(1, damage.RemoveFrom(sword));
        Assert.Equal(30, damage.Value, 4);
        Assert.Equal(6, seen.Count); // each real change reported once
        damage.Add(ModifierKind.Add, -100);
        Assert.Equal(0, damage.Value); // clamped
    }

    [Fact]
    public void TimedModifiers_RunOutOnTheirOwn_AndPermanentOnesDoNot()
    {
        var speed = new Stat(5);
        speed.Add(ModifierKind.Multiply, 2, duration: 3);
        speed.Add(ModifierKind.Add, 1);
        Assert.Equal(12, speed.Value);
        speed.Tick(2);
        Assert.Equal(12, speed.Value);
        speed.Tick(1.5f);
        Assert.Equal(6, speed.Value);
        speed.Tick(100);
        Assert.Equal(6, speed.Value);
        Assert.Single(speed.Modifiers);
        speed.Base = 10;
        Assert.Equal(11, speed.Value);
    }

    [Fact]
    public void InputBuffer_RemembersAPress_ButOnlyOnce()
    {
        var buffer = new InputBuffer(.1f);
        Assert.False(buffer.TryConsume());
        buffer.Press();
        buffer.Tick(.05f);
        Assert.True(buffer.IsBuffered);
        Assert.True(buffer.TryConsume());
        Assert.False(buffer.TryConsume());
        buffer.Press();
        buffer.Tick(.2f);
        Assert.False(buffer.TryConsume()); // too late
    }

    [Fact]
    public void GraceTimer_StaysTrueBrieflyAfterTheConditionStops()
    {
        var coyote = new GraceTimer(.15f);
        Assert.False(coyote.Active);
        coyote.Update(true, .016f);
        Assert.True(coyote.Active);
        coyote.Update(false, .1f);
        Assert.True(coyote.Active);   // just walked off the ledge: can still jump
        coyote.Update(false, .1f);
        Assert.False(coyote.Active);
        coyote.Update(true, .016f);
        coyote.Consume();
        Assert.False(coyote.Active);
    }

    [Fact]
    public void CameraShake_GrowsWithTraumaSquared_AndSettles()
    {
        var shake = new CameraShake(seed: 1);
        Assert.Equal(Vector3.Zero, shake.Offset);
        shake.Add(.5f);
        var small = Enumerable.Range(0, 60).Max(i => { shake.Tick(0); shake.Tick(.001f); return shake.Offset.Length(); });
        var big = new CameraShake(seed: 1);
        big.Add(1f);
        var large = Enumerable.Range(0, 60).Max(i => { big.Tick(.001f); return big.Offset.Length(); });
        Assert.True(large > small * 2.5f, $"{large} vs {small}"); // (1 / 0.5)² = 4 times stronger
        for (var i = 0; i < 200; i++) shake.Tick(.02f);
        Assert.Equal(0, shake.Trauma);
        Assert.Equal(Vector3.Zero, shake.Rotation);
        shake.Add(5);
        Assert.Equal(1, shake.Trauma);
    }

    [Fact]
    public void Colours_ConvertAndBlendSensibly()
    {
        var orange = Colors.FromHsv(30, 1, 1);
        Assert.Equal(1, orange.R, 3);
        Assert.Equal(.5f, orange.G, 3);
        var (h, s, v) = Colors.ToHsv(orange);
        Assert.Equal(30, h, 2);
        Assert.Equal((1f, 1f), (s, v));
        Assert.Equal(Colors.FromHsv(150, 1, 1).G, Colors.ShiftHue(Colors.FromHsv(30, 1, 1), 120).G, 3);

        var round = Colors.FromOklab(Colors.ToOklab(new Color(.2f, .5f, .8f)));
        Assert.Equal(.2f, round.R, 2);
        Assert.Equal(.5f, round.G, 2);
        Assert.Equal(.8f, round.B, 2);
        Assert.Equal(.5f, Colors.FromLinear(Colors.ToLinear(new Color(.5f, .5f, .5f))).R, 4);

        // Red to green blended perceptually stays bright in the middle; a straight RGB mix goes darker.
        var perceptual = Colors.Luminance(Colors.Mix(Color.Red, Color.Green, .5f));
        var naive = Colors.Luminance(Color.Lerp(Color.Red, Color.Green, .5f));
        Assert.True(perceptual > naive * .9f);
        Assert.Equal(21, Colors.Contrast(Color.Black, Color.White), 0);
        var palette = Colors.Palette(.3f, new Vector3(.5f), new Vector3(.5f), new Vector3(1), new Vector3(0, .33f, .67f));
        Assert.InRange(palette.R, 0f, 1f);
    }
}

public class SimulationLibraryTests
{
    [Fact]
    public void TwoBoneIk_ReachesWhatItCan_AndBendsTowardsThePole()
    {
        var (mid, end) = Ik.TwoBone(Vector3.Zero, new Vector3(1.2f, 0, 0), 1, 1, pole: new Vector3(0, 5, 0));
        Assert.Equal(1.2f, end.X, 4);
        Assert.Equal(1, mid.Length(), 3);                       // the first bone keeps its length
        Assert.Equal(1, Vector3.Distance(mid, end), 3);         // and so does the second
        Assert.True(mid.Y > 0, "the knee bends towards the pole");
        var (_, farEnd) = Ik.TwoBone(Vector3.Zero, new Vector3(10, 0, 0), 1, 1, new Vector3(0, 5, 0));
        Assert.InRange(farEnd.X, 1.99f, 2.0f);                  // too far: straight towards it
    }

    [Fact]
    public void Fabrik_ReachesTheTarget_KeepingEveryBoneLength()
    {
        var joints = Enumerable.Range(0, 6).Select(i => new Vector3(i, 0, 0)).ToArray();
        var reached = Ik.Fabrik(joints, new Vector3(2, 3, 1), tolerance: .001f);
        Assert.True(reached);
        Assert.Equal(Vector3.Zero, joints[0]);
        Assert.True(Vector3.Distance(joints[^1], new Vector3(2, 3, 1)) < .01f);
        for (var i = 0; i < 5; i++) Assert.Equal(1, Vector3.Distance(joints[i], joints[i + 1]), 3);

        var chain = Enumerable.Range(0, 4).Select(i => new Vector3(i, 0, 0)).ToArray();
        Assert.False(Ik.Fabrik(chain, new Vector3(50, 0, 0)));                      // out of reach: stretched straight
        Assert.Equal(3, chain[^1].X, 3);
    }

    [Fact]
    public void VerletChain_HangsFromItsPin_KeepsItsLength_AndCollides()
    {
        var rope = new VerletChain(new Vector3(0, 10, 0), new Vector3(5, 10, 0), links: 10);
        rope.Pin(0, new Vector3(0, 10, 0));
        for (var i = 0; i < 600; i++) rope.Step(1 / 60f, new Vector3(0, -9.8f, 0), damping: .98f, iterations: 12);
        Assert.Equal(new Vector3(0, 10, 0), rope.Points[0]);
        Assert.True(rope.Points[^1].Y < 6.5f, $"it swung down: {rope.Points[^1]}");
        for (var i = 0; i < 10; i++) Assert.InRange(Vector3.Distance(rope.Points[i], rope.Points[i + 1]), .5f * .95f, .5f * 1.1f);

        var floor = new VerletChain(new Vector3(0, 3, 0), new Vector3(3, 3, 0), links: 6);
        floor.Pin(0, new Vector3(0, 3, 0));
        for (var i = 0; i < 600; i++) floor.Step(1 / 60f, new Vector3(0, -9.8f, 0), collide: p => p.Y < 1 ? new Vector3(p.X, 1, p.Z) : p);
        Assert.All(floor.Points, p => Assert.True(p.Y >= .999f));
    }

    static Field2D Cone(int size)
    {
        var c = (size - 1) / 2f;
        return new Field2D(size, size).Fill((x, y) => 1 - MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c);
    }

    [Fact]
    public void Field2D_SamplesBlendsAndMeasures()
    {
        var ramp = new Field2D(8, 8).Fill((x, y) => x);
        Assert.Equal(2.5f, ramp.Sample(2.5f, 3), 4);
        Assert.Equal(new Vector2(1, 0), ramp.Gradient(3, 3));
        Assert.Equal(1, ramp.Slope(3, 3), 4);
        Assert.Equal(7, ramp[100, 0]); // outside is the nearest edge
        var (min, max) = ramp.Range();
        Assert.Equal((0f, 7f), (min, max));
        ramp.Normalize(-1, 1);
        Assert.Equal(-1, ramp[0, 0]);
        Assert.Equal(1, ramp[7, 3]);
    }

    [Fact]
    public void Blur_SoftensASpike_WithoutLosingIt()
    {
        var field = new Field2D(21, 21);
        field[10, 10] = 100;
        field.Blur(2);
        Assert.True(field[10, 10] < 20);
        Assert.True(field[10, 10] > field[12, 10]);
        Assert.Equal(100, field.Data.Sum(), 1); // total is conserved away from the edges
    }

    [Fact]
    public void ThermalErosion_SettlesACliff_AndKeepsTheMaterial()
    {
        var cliff = new Field2D(24, 24).Fill((x, y) => x < 12 ? 10 : 0);
        var before = cliff.Data.Sum();
        var steepBefore = MathF.Abs(cliff[12, 5] - cliff[11, 5]);
        cliff.ThermalErode(60, talus: .5f);
        Assert.Equal(before, cliff.Data.Sum(), 2);
        Assert.True(MathF.Abs(cliff[12, 5] - cliff[11, 5]) < steepBefore * .3f);
    }

    [Fact]
    public void HydraulicErosion_IsRepeatable_AndCarvesTheSlopes()
    {
        Field2D Hill(int seed) => new Field2D(64, 64).Fill((x, y) => new NoiseSource(1).Fbm(x * .05f, y * .05f) * .5f + .5f).HydraulicErode(8000, seed);
        var a = Hill(1);
        var b = Hill(1);
        Assert.Equal(a.Data, b.Data);
        Assert.NotEqual(a.Data, Hill(2).Data);

        var original = new Field2D(64, 64).Fill((x, y) => new NoiseSource(1).Fbm(x * .05f, y * .05f) * .5f + .5f);
        Assert.NotEqual(original.Data, a.Data);
        Assert.All(a.Data, v => Assert.True(float.IsFinite(v)));
        Assert.InRange(a.Data.Sum() / original.Data.Sum(), .9, 1.1); // soil moves, it isn't created or destroyed (within the drops that leave the map)
    }

    [Fact]
    public void FlowAccumulation_GathersRainIntoValleys()
    {
        var valley = new Field2D(21, 21).Fill((x, y) => MathF.Abs(x - 10) * .5f + (20 - y) * .02f); // a V-shaped valley draining towards y = 20
        var flow = valley.FlowAccumulation();
        Assert.True(flow[10, 19] > flow[3, 19] * 5, "the valley floor collects far more than its sides");
        Assert.True(flow[10, 20] >= flow[10, 10]);
        Assert.Equal(1, flow[0, 0]);
        var cone = Cone(21).FlowAccumulation();
        Assert.True(cone.Data.Max() > 20);
    }
}
