using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Tyres and cars on real physics: they settle on their springs, drive, steer, brake and slide, on their own or under a Car.</summary>
public class VehicleTests
{
    // ---------------------------------------------------------------- the rig

    sealed class Rig : IDisposable
    {
        public Scene Scene { get; } = new() { Name = "Road" };
        public ScriptRunner Runner { get; }
        public Entity Body { get; }
        public Rigidbody Rigidbody { get; }
        public Car? Car { get; }
        public Tyre[] Tyres { get; }
        public Entity Floor { get; }

        public Rig(Action<Entity>? floor = null, bool withCar = true, float height = 0.65f, Action<Tyre, string>? tyre = null, bool rearDrive = true)
        {
            Floor = new Entity { Name = "Floor" };
            Floor.Transform.Position = new Vector3(0, -0.5f, 0);
            Floor.Transform.Scale = new Vector3(2000, 1, 2000);
            Floor.Add(Collider.Box());
            Scene.Attach(Floor, null);
            floor?.Invoke(Floor);

            Body = new Entity { Name = "Car" };
            Body.Transform.Position = new Vector3(0, height, 0);
            Rigidbody = new Rigidbody { Mass = 1200, AngularDrag = 0.05f };
            Body.Add(Rigidbody);
            Body.Add(Collider.Box(new Vector3(1.8f, 0.4f, 4.2f)));
            if (withCar) { Car = new Car { PlayerControlled = false }; Body.Add(Car); }
            Scene.Attach(Body, null);

            var made = new List<Tyre>();
            foreach (var (name, x, z, steer) in new[] { ("FL", -0.8f, -1.3f, 1f), ("FR", 0.8f, -1.3f, 1f), ("RL", -0.8f, 1.3f, 0f), ("RR", 0.8f, 1.3f, 0f) })
            {
                var entity = new Entity { Name = name };
                entity.Transform.Position = new Vector3(x, -0.3f, z);
                var t = new Tyre { SteerFactor = steer, DriveShare = rearDrive ? (steer == 0 ? 1 : 0) : 1, HandbrakeShare = steer == 0 ? 1 : 0 };
                tyre?.Invoke(t, name);
                entity.Add(t);
                entity.Add(new MeshRenderer { Shape = PrimitiveShape.Cylinder });
                Scene.Attach(entity, Body);
                made.Add(t);
            }
            Tyres = [.. made];
            Runner = new ScriptRunner(Scene);
        }

        public void Run(float seconds, Action? each = null)
        {
            for (var t = 0f; t < seconds - 1e-5f; t += 1f / 60)
            {
                each?.Invoke();
                Runner.Tick(1f / 60);
            }
        }

        public Vector3 Forward => Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, Body.Transform.WorldMatrix()));
        public Vector3 Up => Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, Body.Transform.WorldMatrix()));
        public float Speed => Vector3.Dot(Rigidbody.Velocity, Forward);
        public Vector3 Position => Body.Transform.WorldPosition();
        public float Heading => MathF.Atan2(Forward.X, -Forward.Z) * 180 / MathF.PI; // 0 = the way it was facing; positive turns right

        public void Dispose() => Runner.Dispose();
    }

    static void AssertFinite(Rig rig)
    {
        Assert.True(float.IsFinite(rig.Position.X + rig.Position.Y + rig.Position.Z), "position went to NaN");
        Assert.True(float.IsFinite(rig.Rigidbody.Velocity.Length()), "velocity went to NaN");
        Assert.All(rig.Tyres, t => Assert.True(float.IsFinite(t.Rpm) && float.IsFinite(t.Load)));
    }

    // ---------------------------------------------------------------- at rest

    [Fact]
    public void ACarSettlesOnItsSprings_CarryingItsWeightEvenlyAcrossTheWheels()
    {
        using var rig = new Rig();
        rig.Run(3);

        Assert.All(rig.Tyres, t => Assert.True(t.IsGrounded));
        Assert.InRange(rig.Position.Y, 0.68f, 0.76f);                                       // on its springs, not on the ground or the sky
        Assert.True(rig.Rigidbody.Velocity.Length() < 0.05f, $"still moving at {rig.Rigidbody.Velocity.Length()}");
        var weight = 1200 * 9.81f;
        Assert.InRange(rig.Tyres.Sum(t => t.Load), weight * 0.93f, weight * 1.07f);       // the springs hold the car up
        Assert.All(rig.Tyres, t => Assert.InRange(t.Load, weight / 4 * 0.8f, weight / 4 * 1.2f));
        Assert.True(rig.Up.Y > 0.999f);                                                    // level
        AssertFinite(rig);
    }

    [Fact]
    public void ACarLeftAlone_StaysWhereItIs()
    {
        using var rig = new Rig();
        rig.Run(2);
        var start = rig.Position;
        rig.Run(6);
        Assert.True(Vector3.Distance(start, rig.Position) < 0.05f, "it crept");
    }

    [Fact]
    public void DroppedFromHeight_TheWheelsHangUntilTheyLand_ThenItSettles()
    {
        using var rig = new Rig(height: 2.5f);
        rig.Run(0.3f);
        Assert.All(rig.Tyres, t => Assert.False(t.IsGrounded));
        rig.Run(4);
        Assert.All(rig.Tyres, t => Assert.True(t.IsGrounded));
        Assert.InRange(rig.Position.Y, 0.68f, 0.76f);
        Assert.True(rig.Rigidbody.Velocity.Length() < 0.1f);
        AssertFinite(rig);
    }

    // ---------------------------------------------------------------- driving

    [Fact]
    public void WithThrottle_TheCarAccelerates_StraightAhead_AndShiftsUp()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Car!.Throttle = 1;
        rig.Run(6);

        Assert.True(rig.Speed > 12, $"only {rig.Speed} m/s after 6 s");
        Assert.True(rig.Position.Z < -20, "it should have gone forwards (-Z)");
        Assert.True(MathF.Abs(rig.Position.X) < 0.4f, $"it wandered {rig.Position.X} m sideways");
        Assert.True(rig.Car.Gear >= 2, "the gearbox should have changed up");
        Assert.True(rig.Car.Rpm is > 900 and <= 6500 * 1.06f);
        Assert.True(rig.Up.Y > 0.99f);
        AssertFinite(rig);
    }

    [Fact]
    public void ARearDriveCar_DrivesOnlyItsRearWheels()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Car!.Throttle = 1;
        rig.Run(0.2f);
        Assert.All(rig.Tyres.Where(t => t.SteerFactor > 0), t => Assert.Equal(0, t.DriveTorque));
        Assert.All(rig.Tyres.Where(t => t.SteerFactor == 0), t => Assert.True(t.DriveTorque > 100));
    }

    [Fact]
    public void AllWheelDrive_SplitsTheTorqueByShares()
    {
        using var rig = new Rig(rearDrive: false, tyre: (t, name) => { if (name.StartsWith('R')) t.DriveShare = 3; });
        rig.Car!.EngineTorque = 60;                                         // far below what the tyres can grip, so nothing is held back
        rig.Run(1);
        rig.Car.Throttle = 1;
        rig.Run(0.2f);
        var front = rig.Tyres.First(t => t.SteerFactor > 0).DriveTorque;
        var rear = rig.Tyres.First(t => t.SteerFactor == 0).DriveTorque;
        Assert.True(front > 50);
        Assert.Equal(3, rear / front, 1);
    }

    [Fact]
    public void ThrottleBackwards_ReversesTheCar()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Car!.Throttle = -1;
        rig.Run(4);
        Assert.True(rig.Speed < -4, $"speed {rig.Speed}");
        Assert.Equal(-1, rig.Car.Gear);
        Assert.True(rig.Position.Z > 4);
    }

    [Fact]
    public void Brakes_StopTheCar_WithoutPushingItBackwards()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Rigidbody.Velocity = rig.Forward * 20;
        rig.Car!.Brake = 1;
        var slowest = 20f;
        rig.Run(7, () => slowest = MathF.Min(slowest, rig.Speed));
        Assert.True(MathF.Abs(rig.Speed) < 0.3f, $"still at {rig.Speed}");
        Assert.True(slowest > -0.4f, $"it went backwards to {slowest}");
        Assert.True(rig.Position.Z > -80, "stopping took too far");                        // from 20 m/s (72 km/h)
        AssertFinite(rig);
    }

    [Fact]
    public void LockedBrakesSkid_AndFlagIt()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Rigidbody.Velocity = rig.Forward * 25;
        rig.Car!.Brake = 1;
        var skidded = false;
        rig.Run(1.2f, () => skidded |= rig.Tyres.Any(t => t.IsSkidding));
        Assert.True(skidded, "hard braking from 90 km/h should lock a wheel");
    }

    [Fact]
    public void WheelSpin_ShowsOnAHardLaunchOnSlipperyGround()
    {
        using var rig = new Rig(floor: f => f.Get<Collider>()!.Friction = 0.15f);
        rig.Car!.TractionControl = 0;                                      // let it spin
        rig.Run(1);
        rig.Car.Throttle = 1;
        var spun = false;
        rig.Run(1.5f, () => spun |= rig.Tyres.Any(t => t.IsSkidding && t.SlipRatio > 1));
        Assert.True(spun);
    }

    [Fact]
    public void SlipperyGround_AcceleratesLess_ThanGrippyGround()
    {
        float Run(float friction)
        {
            using var rig = new Rig(floor: f => f.Get<Collider>()!.Friction = friction);
            rig.Run(1);
            rig.Car!.Throttle = 1;
            rig.Run(3);
            return rig.Speed;
        }
        Assert.True(Run(0.1f) < Run(0.5f) * 0.8f);
    }

    // ---------------------------------------------------------------- steering

    [Fact]
    public void Steering_TurnsTheCarRight_AndItStaysUpright()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Rigidbody.Velocity = rig.Forward * 10;
        rig.Car!.Throttle = 0.4f;
        rig.Car.Steer = 1;
        rig.Run(2.5f);

        Assert.True(rig.Heading > 20, $"heading only {rig.Heading}°");
        Assert.True(rig.Position.X > 2, "it should have moved to the right");
        Assert.True(rig.Up.Y > 0.85f, "it rolled too far");
        Assert.True(rig.Tyres.Count(t => t.IsGrounded) >= 3);
        AssertFinite(rig);
    }

    [Fact]
    public void SteeringLeft_TurnsTheOtherWay()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Rigidbody.Velocity = rig.Forward * 10;
        rig.Car!.Throttle = 0.4f;
        rig.Car.Steer = -1;
        rig.Run(2.5f);
        Assert.True(rig.Heading < -20);
        Assert.True(rig.Position.X < -2);
    }

    [Fact]
    public void TheFrontWheels_TurnWithTheSteering_TheInnerOneMore()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Car!.Steer = 1;
        rig.Run(1);
        var left = rig.Tyres.First(t => t.Entity!.Name == "FL");
        var right = rig.Tyres.First(t => t.Entity!.Name == "FR");
        Assert.True(right.SteerAngle > left.SteerAngle, "turning right, the right wheel is the inner one");
        Assert.InRange((left.SteerAngle + right.SteerAngle) / 2, 25f, 40f);
        Assert.All(rig.Tyres.Where(t => t.SteerFactor == 0), t => Assert.Equal(0, t.SteerAngle));
    }

    [Fact]
    public void WithoutAckermann_BothFrontWheelsTurnTheSame()
    {
        using var rig = new Rig();
        rig.Car!.Ackermann = 0;
        rig.Run(1);
        rig.Car.Steer = 1;
        rig.Run(1);
        var angles = rig.Tyres.Where(t => t.SteerFactor > 0).Select(t => t.SteerAngle).ToList();
        Assert.Equal(angles[0], angles[1], 2);
    }

    [Fact]
    public void Steering_FadesWithSpeed()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Car!.Steer = 1;
        rig.Run(0.5f);
        var slow = rig.Tyres[0].SteerAngle;
        rig.Rigidbody.Velocity = rig.Forward * 35;
        rig.Run(1);
        Assert.True(rig.Tyres[0].SteerAngle < slow * 0.6f);
    }

    [Fact]
    public void FourWheelSteering_TurnsTheRearTheOtherWay()
    {
        using var rig = new Rig(tyre: (t, name) => { if (name.StartsWith('R')) t.SteerFactor = -0.3f; });
        rig.Run(1);
        rig.Car!.Steer = 1;
        rig.Run(1);
        Assert.All(rig.Tyres.Where(t => t.Entity!.Name.StartsWith('R')), t => Assert.True(t.SteerAngle < -3));
    }

    // ---------------------------------------------------------------- the handbrake and anti-roll

    [Fact]
    public void TheHandbrake_LocksTheRearWheels()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Rigidbody.Velocity = rig.Forward * 15;
        rig.Car!.Handbrake = 1;
        rig.Run(0.5f);
        Assert.All(rig.Tyres.Where(t => t.SteerFactor == 0), t => Assert.True(t.BrakeTorque >= 1400));
        Assert.All(rig.Tyres.Where(t => t.SteerFactor > 0), t => Assert.Equal(0, t.BrakeTorque));
        Assert.True(rig.Tyres.Where(t => t.SteerFactor == 0).All(t => MathF.Abs(t.Rpm) < 80), "the rear wheels should be nearly stopped");
    }

    [Fact]
    public void AntiRoll_PushesBackOnTheMoreSquashedSideOfAnAxle()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Car!.Steer = 1;
        rig.Rigidbody.Velocity = rig.Forward * 15;
        rig.Car.Throttle = 0.5f;
        rig.Run(1.5f);
        var (left, right) = (rig.Tyres.First(t => t.Entity!.Name == "RL"), rig.Tyres.First(t => t.Entity!.Name == "RR"));
        Assert.Equal(0, left.AntiRollForce + right.AntiRollForce, 1);                      // equal and opposite
        Assert.True(left.Compression > right.Compression == left.AntiRollForce > right.AntiRollForce);
    }

    // ---------------------------------------------------------------- a Tyre on its own

    [Fact]
    public void TyresWorkWithoutACar_DrivenByAScript()
    {
        using var rig = new Rig(withCar: false);
        rig.Run(1);
        foreach (var tyre in rig.Tyres.Where(t => t.SteerFactor == 0)) tyre.DriveTorque = 700;
        rig.Run(4);
        Assert.True(rig.Speed > 5, $"speed {rig.Speed}");
        Assert.Null(rig.Body.Get<Car>());
    }

    [Fact]
    public void ATrike_OfThreeTyresAndNoCar_StandsUpAndDrives()
    {
        var scene = new Scene { Name = "Trike" };
        var floor = new Entity { Name = "Floor" };
        floor.Transform.Position = new Vector3(0, -0.5f, 0);
        floor.Transform.Scale = new Vector3(2000, 1, 2000);
        floor.Add(Collider.Box());
        scene.Attach(floor, null);

        var body = new Entity { Name = "Trike" };
        body.Transform.Position = new Vector3(0, 0.7f, 0);
        body.Add(new Rigidbody { Mass = 300 });
        body.Add(Collider.Box(new Vector3(1.2f, 0.3f, 2.0f)));
        scene.Attach(body, null);
        var tyres = new List<Tyre>();
        foreach (var (name, x, z, steer, drive) in new[] { ("Front", 0f, -0.9f, 1f, 0f), ("RL", -0.6f, 0.8f, 0f, 1f), ("RR", 0.6f, 0.8f, 0f, 1f) })
        {
            var wheel = new Entity { Name = name };
            wheel.Transform.Position = new Vector3(x, -0.35f, z);
            var tyre = new Tyre { SteerFactor = steer, DriveShare = drive, SpringRate = 14000, Damper = 1500 };
            wheel.Add(tyre);
            scene.Attach(wheel, body);
            tyres.Add(tyre);
        }
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 120; i++) runner.Tick(1f / 60);
        Assert.All(tyres, t => Assert.True(t.IsGrounded));                               // three points hold it up
        Assert.True(Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, body.Transform.WorldMatrix())).Y > 0.99f);

        foreach (var tyre in tyres.Where(t => t.DriveShare > 0)) tyre.DriveTorque = 250; // driven straight from a script
        for (var i = 0; i < 240; i++) runner.Tick(1f / 60);
        Assert.True(body.Transform.WorldPosition().Z < -4, "it should have driven forwards");
        Assert.True(Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, body.Transform.WorldMatrix())).Y > 0.95f);
    }

    [Fact]
    public void ATyreWithNoBodyToPush_DoesNothing_ButIsAdvised()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Lonely" };
        entity.Transform.Position = new Vector3(0, 1, 0);
        var tyre = new Tyre();
        entity.Add(tyre);
        scene.Attach(entity, null);
        using var runner = new ScriptRunner(scene);
        for (var i = 0; i < 30; i++) runner.Tick(1f / 60);
        Assert.False(tyre.IsGrounded);
        Assert.Null(tyre.Body);
    }

    [Fact]
    public void ATyreReportsItsContact()
    {
        using var rig = new Rig();
        rig.Run(2);
        var tyre = rig.Tyres[0];
        Assert.True(tyre.IsGrounded);
        Assert.Same(rig.Floor, tyre.Ground);
        Assert.True(Vector3.Distance(tyre.ContactPoint, new Vector3(-0.8f, 0, -1.3f)) < 0.2f, $"contact at {tyre.ContactPoint}");
        Assert.True(tyre.ContactNormal.Y > 0.99f);
        Assert.InRange(tyre.Compression, 0.02f, 0.3f);
        Assert.True(MathF.Abs(tyre.Rpm) < 5);
    }

    [Fact]
    public void ACarStaysOutOfItsOwnWay_ItsBodyIsNotGroundToItsTyres()
    {
        using var rig = new Rig(height: 0.45f);                     // body collider closer than the wheels' rays reach
        rig.Run(2);
        Assert.All(rig.Tyres, t => Assert.Same(rig.Floor, t.Ground));
    }

    [Fact]
    public void WheelsRollWithTheCar_SoTheirSpeedMatchesTheGround()
    {
        using var rig = new Rig(withCar: false);
        rig.Run(1);
        rig.Rigidbody.Velocity = rig.Forward * 10;
        rig.Run(3);
        // Free rolling: the rubber's speed is close to the car's.
        var rolling = rig.Tyres.Average(t => t.Rpm * MathF.Tau / 60 * t.Radius);
        Assert.InRange(rolling, rig.Speed * 0.8f, rig.Speed * 1.2f);
    }

    // ---------------------------------------------------------------- how it is drawn

    [Fact]
    public void TheMeshIsDrawnOnItsSuspension_WhileTheObjectStaysOnTheBody()
    {
        using var rig = new Rig();
        var tyre = rig.Tyres[0];
        var entity = tyre.Entity!;
        var renderer = entity.Get<MeshRenderer>()!;
        rig.Run(2);

        // The object is still where it was mounted on the body...
        Assert.Equal(new Vector3(-0.8f, -0.3f, -1.3f), entity.Transform.Position);
        // ...and the mesh is drawn at the wheel's middle, which rides its spring.
        Assert.True(Vector3.Distance(renderer.DrawMatrix().Translation, tyre.WheelCentre) < 0.02f);
        Assert.True(MathF.Abs(tyre.WheelCentre.Y - tyre.Radius) < 0.05f, "a settled wheel's middle is a radius above the ground");
    }

    [Fact]
    public void TheWheelDropsWhenTheCarLeavesTheGround()
    {
        using var rig = new Rig(height: 3);
        var tyre = rig.Tyres[0];
        var renderer = tyre.Entity!.Get<MeshRenderer>()!;
        rig.Run(0.5f);
        var hanging = renderer.DrawMatrix().Translation.Y - tyre.Entity.Transform.WorldPosition().Y;
        Assert.True(hanging < -0.1f, $"a hanging wheel should be below its rest place, offset {hanging}");
    }

    [Fact]
    public void ASteeredWheelIsDrawnTurned_AndASpinningOneRotatesOnItsAxle()
    {
        using var rig = new Rig();
        rig.Run(1);
        rig.Car!.Steer = 1;
        rig.Car.Throttle = 0.3f;
        rig.Rigidbody.Velocity = rig.Forward * 6;
        rig.Run(0.8f);
        var tyre = rig.Tyres.First(t => t.SteerFactor > 0);
        var drawn = tyre.Entity!.Get<MeshRenderer>()!.DrawMatrix();
        var axle = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, drawn));
        var body = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, rig.Body.Transform.WorldMatrix()));
        Assert.True(Vector3.Dot(axle, body) < 0.97f, "a steered wheel's axle should have turned");

        var before = tyre.Pose;
        rig.Run(0.1f);
        Assert.NotEqual(before, tyre.Pose);                                                     // rolling spins the mesh
    }

    [Fact]
    public void AMeshRotation_StandsAcylinderOnItsSide()
    {
        var tyre = new Tyre { MeshRotation = new Vector3(0, 0, 90) };
        var pose = tyre.Pose!.Value;
        var up = Vector3.TransformNormal(Vector3.UnitY, pose);       // the cylinder's own axis
        Assert.True(MathF.Abs(MathF.Abs(up.X) - 1) < 1e-3f);          // now along X, the axle
    }

    [Fact]
    public void ObjectsWithoutAPose_AreDrawnWhereTheyAre()
    {
        var scene = new Scene();
        var entity = new Entity { Name = "Box" };
        entity.Transform.Position = new Vector3(3, 2, 1);
        entity.Transform.Scale = new Vector3(2, 1, 1);
        var renderer = new MeshRenderer();
        entity.Add(renderer);
        scene.Attach(entity, null);
        Assert.Equal(entity.Transform.WorldMatrix(), renderer.DrawMatrix());
    }

    // ---------------------------------------------------------------- driving it as a player

    [Fact]
    public void ThePlayerDrivesWithTheMoveAndHandbrakeActions()
    {
        using var rig = new Rig();
        rig.Car!.PlayerControlled = true;
        var previous = Input.Settings;
        Input.Settings = new InputSettings();
        try
        {
            Input.Reset();
            var frame = new InputFrame();
            frame.Values["W"] = 1;
            frame.Values["D"] = 1;
            frame.Values["Space"] = 1;
            Input.Update(frame);
            rig.Run(0.1f);
            Assert.True(rig.Car.Throttle > 0.65f);      // forward and right together: a diagonal, so neither is the full 1
            Assert.True(rig.Car.Steer > 0.65f);
            Assert.Equal(1, rig.Car.Handbrake);
        }
        finally { Input.Settings = previous; Input.Reset(); }
    }

    [Fact]
    public void ReversingWhileRolling_BrakesFirst()
    {
        using var rig = new Rig();
        rig.Car!.PlayerControlled = true;
        var previous = Input.Settings;
        Input.Settings = new InputSettings();
        try
        {
            rig.Run(1);
            rig.Rigidbody.Velocity = rig.Forward * 15;
            Input.Reset();
            var frame = new InputFrame();
            frame.Values["S"] = 1;
            Input.Update(frame);
            rig.Run(0.1f);
            Assert.True(rig.Car.Brake > 0.9f);
            Assert.Equal(0, rig.Car.Throttle);
        }
        finally { Input.Settings = previous; Input.Reset(); }
    }

    // ---------------------------------------------------------------- manual gears and saving

    [Fact]
    public void ManualGears_ChangeOnlyWhenAsked()
    {
        using var rig = new Rig();
        rig.Car!.Automatic = false;
        rig.Run(1);
        rig.Car.Throttle = 1;
        rig.Run(5);
        Assert.Equal(1, rig.Car.Gear);
        rig.Car.ShiftUp();
        Assert.Equal(2, rig.Car.Gear);
        rig.Car.ShiftDown();
        rig.Car.ShiftDown();
        Assert.Equal(-1, rig.Car.Gear);
    }

    [Fact]
    public void CarsAndTyres_SurviveSavingTheScene()
    {
        using var rig = new Rig();
        rig.Car!.EngineTorque = 600;
        rig.Car.MaxSteerAngle = 40;
        rig.Car.Gears = [3f, 2f, 1f];
        rig.Tyres[0].SpringRate = 42000;
        rig.Tyres[0].MeshRotation = new Vector3(0, 0, 90);

        var copy = SceneFile.Copy(rig.Scene);
        var car = copy.All().First(e => e.Name == "Car");
        Assert.Equal(600, car.Get<Car>()!.EngineTorque);
        Assert.Equal(40, car.Get<Car>()!.MaxSteerAngle);
        Assert.Equal([3f, 2f, 1f], car.Get<Car>()!.Gears);
        Assert.Equal(0.55f, car.Get<Car>()!.TorqueCurve.Evaluate(0), 2);
        var tyre = copy.All().First(e => e.Name == "FL").Get<Tyre>()!;
        Assert.Equal(42000, tyre.SpringRate);
        Assert.Equal(new Vector3(0, 0, 90), tyre.MeshRotation);
        Assert.Equal(1, tyre.SteerFactor);
    }

    [Fact]
    public void TheCarFindsItsTyres_AndSkipsAnotherCarsWheels()
    {
        using var rig = new Rig();
        Assert.Equal(4, rig.Car!.Tyres.Count);
        var trailer = new Entity { Name = "Trailer" };
        trailer.Add(new Car { PlayerControlled = false });
        rig.Scene.Attach(trailer, rig.Body);
        var wheel = new Entity { Name = "TrailerWheel" };
        wheel.Add(new Tyre());
        rig.Scene.Attach(wheel, trailer);
        Assert.Equal(4, rig.Car.Tyres.Count);
        Assert.Single(trailer.Get<Car>()!.Tyres);
    }
}
