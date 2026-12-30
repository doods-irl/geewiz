using System.Numerics;

namespace Geewiz;

/// <summary>
/// The built-in person's moves, made in code: each moment says where the hips, hands and feet are and how the back bends, and the limbs are bent to suit (<see cref="PoseIk"/>), so feet stay on the
/// ground they stand on. Everything a <see cref="CharacterMovement"/> does has one. Any humanoid can play them, as <c>builtin:Humanoid#Walk</c>, and <see cref="Controller"/> plays them all.
/// </summary>
public static class HumanoidMoves
{
    /// <summary>A controller that plays the right move for whatever a <see cref="CharacterMovement"/> is doing: use it for an Animator's <c>Controller</c>.</summary>
    public const string Controller = "builtin:Moves";

    /// <summary>One moment. Places are in metres from between the feet, facing -Z with the left at -X; turns in degrees, where a positive X leans back or swings a limb forward.</summary>
    record struct Stance()
    {
        public Vector3 Hips = new(0, .95f, 0), HipTurn = default, Spine = default, Chest = default, Head = default;
        /// <summary>Where the wrists are: from the shoulders, or with <see cref="Grip"/> 1 from between the feet.</summary>
        public Vector3 LeftHand = new(-.06f, -.5f, -.05f), RightHand = new(.06f, -.5f, -.05f);
        public Vector3 LeftHold = default, RightHold = default;
        public float Grip = 0;
        /// <summary>Which way the elbows and knees point.</summary>
        public Vector3 LeftElbow = new(-.35f, -.1f, 1), RightElbow = new(.35f, -.1f, 1), LeftKnee = new(-.08f, 0, -1), RightKnee = new(.08f, 0, -1);
        public Vector3 LeftFoot = new(-.1f, .09f, 0), RightFoot = new(.1f, .09f, 0);
        /// <summary>How far the toes point up, and how far out.</summary>
        public Vector2 LeftToes = new(0, 6), RightToes = new(0, 6);
        /// <summary>How far the hands bend up from the line of the forearm.</summary>
        public float LeftWrist = 0, RightWrist = 0;

        public static Stance Between(in Stance a, in Stance b, float t) => new()
        {
            Hips = Vector3.Lerp(a.Hips, b.Hips, t), HipTurn = Vector3.Lerp(a.HipTurn, b.HipTurn, t), Spine = Vector3.Lerp(a.Spine, b.Spine, t),
            Chest = Vector3.Lerp(a.Chest, b.Chest, t), Head = Vector3.Lerp(a.Head, b.Head, t),
            LeftHand = Vector3.Lerp(a.LeftHand, b.LeftHand, t), RightHand = Vector3.Lerp(a.RightHand, b.RightHand, t),
            // (Hands that hold nothing have no place to come from.)
            LeftHold = Vector3.Lerp(a.Grip > 0 ? a.LeftHold : b.LeftHold, b.Grip > 0 ? b.LeftHold : a.LeftHold, t),
            RightHold = Vector3.Lerp(a.Grip > 0 ? a.RightHold : b.RightHold, b.Grip > 0 ? b.RightHold : a.RightHold, t), Grip = float.Lerp(a.Grip, b.Grip, t),
            LeftElbow = Vector3.Lerp(a.LeftElbow, b.LeftElbow, t), RightElbow = Vector3.Lerp(a.RightElbow, b.RightElbow, t),
            LeftKnee = Vector3.Lerp(a.LeftKnee, b.LeftKnee, t), RightKnee = Vector3.Lerp(a.RightKnee, b.RightKnee, t),
            LeftFoot = Vector3.Lerp(a.LeftFoot, b.LeftFoot, t), RightFoot = Vector3.Lerp(a.RightFoot, b.RightFoot, t),
            LeftToes = Vector2.Lerp(a.LeftToes, b.LeftToes, t), RightToes = Vector2.Lerp(a.RightToes, b.RightToes, t),
            LeftWrist = float.Lerp(a.LeftWrist, b.LeftWrist, t), RightWrist = float.Lerp(a.RightWrist, b.RightWrist, t),
        };
    }

    static float Wave(float t, float phase = 0) => MathF.Sin(MathF.Tau * (t + phase));
    static float Ease(float t) => t * t * (3 - 2 * t);
    static float Part(float t, float from, float to) => Math.Clamp((t - from) / (to - from), 0, 1);
    static float Round(float t) => t - MathF.Floor(t);

    // ---------------------------------------------------------------- from stances to a clip

    sealed class Maker
    {
        readonly ModelRig _rig;
        readonly ModelPose _pose;
        readonly int _hips, _spine, _chest, _neck, _head;
        readonly (int Upper, int Lower, int Hand, int Thigh, int Shin, int Foot) _left, _right;
        readonly int[] _bones;

        public Maker(Model body)
        {
            _rig = ModelRig.Of(body);
            _pose = new ModelPose(_rig);
            int Of(string bone) => _rig.IndexOf(bone);
            (_hips, _spine, _chest, _neck, _head) = (Of("Hips"), Of("Spine"), Of("Chest"), Of("Neck"), Of("Head"));
            (int, int, int, int, int, int) Side(string s) => (Of(s + "UpperArm"), Of(s + "LowerArm"), Of(s + "Hand"), Of(s + "UpperLeg"), Of(s + "LowerLeg"), Of(s + "Foot"));
            (_left, _right) = (Side("Left"), Side("Right"));
            _bones = [_hips, _spine, _chest, _neck, _head, .. Limbs(_left), .. Limbs(_right)];
            static int[] Limbs((int A, int B, int C, int D, int E, int F) s) => [s.A, s.B, s.C, s.D, s.E, s.F];
        }

        void Take(in Stance s)
        {
            _pose.Reset();
            _pose.Position[_hips] = s.Hips;
            _pose.Rotation[_hips] = Turn(s.HipTurn);
            _pose.Rotation[_spine] = Turn(s.Spine);
            _pose.Rotation[_chest] = Turn(s.Chest);
            _pose.Rotation[_neck] = Turn(s.Head * .4f);
            _pose.Rotation[_head] = Turn(s.Head * .6f);
            Leg(_left, s.LeftFoot, s.LeftKnee, s.LeftToes.X, s.LeftToes.Y);
            Leg(_right, s.RightFoot, s.RightKnee, s.RightToes.X, -s.RightToes.Y);
            Arm(_left, s.LeftHand, s.LeftHold, s.Grip, s.LeftElbow, s.LeftWrist);
            Arm(_right, s.RightHand, s.RightHold, s.Grip, s.RightElbow, s.RightWrist);
        }

        void Leg((int Upper, int Lower, int Hand, int Thigh, int Shin, int Foot) side, Vector3 foot, Vector3 knee, float up, float outward)
        {
            _pose.SolveTwoBone(side.Thigh, side.Shin, side.Foot, foot, knee);
            var wanted = Turn(new(up, outward, 0));
            _pose.RotateWorld(side.Foot, wanted * Quaternion.Inverse(_pose.WorldRotationOf(side.Foot)));
        }

        void Arm((int Upper, int Lower, int Hand, int Thigh, int Shin, int Foot) side, Vector3 free, Vector3 hold, float grip, Vector3 elbow, float wrist)
        {
            var target = Vector3.Lerp(_pose.PositionOf(side.Upper) + free, hold, grip);
            _pose.SolveTwoBone(side.Upper, side.Lower, side.Hand, target, elbow);
            _pose.Rotation[side.Hand] = Turn(new(wrist, 0, 0));
        }

        public AnimationClip Clip(string name, float seconds, int steps, Func<float, Stance> at)
        {
            var times = new float[steps + 1];
            var turns = _bones.Select(_ => new Quaternion[steps + 1]).ToArray();
            var places = new Vector3[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                times[i] = seconds * i / steps;
                Take(at(i / (float)steps));
                places[i] = _pose.Position[_hips];
                for (var b = 0; b < _bones.Length; b++)
                {
                    var q = _pose.Rotation[_bones[b]];
                    turns[b][i] = i > 0 && Quaternion.Dot(q, turns[b][i - 1]) < 0 ? Quaternion.Negate(q) : q;
                }
            }
            return new AnimationClip(name, seconds, [.. _bones.Select((bone, b) => bone == _hips
                ? new BoneTrack(_rig.Names[bone]) { RotationTimes = times, Rotations = turns[b], PositionTimes = times, Positions = places }
                : new BoneTrack(_rig.Names[bone]) { RotationTimes = times, Rotations = turns[b] })]);
        }

        /// <summary>A move that comes round to where it began.</summary>
        public AnimationClip Cycle(string name, float seconds, Func<float, Stance> at) => Clip(name, seconds, Math.Clamp((int)MathF.Ceiling(seconds * 60), 24, 120), t => at(t >= 1 ? 0 : t));

        /// <summary>A move from one stance to the next, easing into each.</summary>
        public AnimationClip Moments(string name, float seconds, params (float At, Stance Stance)[] moments) => Clip(name, seconds, Math.Max((int)MathF.Ceiling(seconds * 60), 12), t =>
        {
            for (var i = 1; i < moments.Length; i++)
                if (t <= moments[i].At) return Stance.Between(moments[i - 1].Stance, moments[i].Stance, Ease(Part(t, moments[i - 1].At, moments[i].At)));
            return moments[^1].Stance;
        });
    }

    static Quaternion Turn(Vector3 degrees) =>
        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, float.DegreesToRadians(degrees.Z)) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(degrees.Y))
        * Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(degrees.X));

    // ---------------------------------------------------------------- the moves

    /// <summary>Every move, for a body with the built-in skeleton.</summary>
    internal static IReadOnlyList<AnimationClip> For(Model body)
    {
        var make = new Maker(body);
        return
        [
            Steps(make.Cycle("Walk", 1, t => Gait(t, new(1.4f, 1, .6f, .11f, .045f, 5, .17f, .16f, 4)))),
            make.Cycle("Idle", 4, Idle),
            Steps(make.Cycle("Run", .54f, t => Gait(t, new(6.5f, .54f, .3f, .34f, .07f, 14, .34f, .85f, 9)))),
            Steps(make.Cycle("Jog", .68f, t => Gait(t, new(3.5f, .68f, .38f, .2f, .055f, 8, .24f, .8f, 7)))),
            make.Cycle("CrouchIdle", 3.4f, CrouchIdle),
            Steps(make.Cycle("CrouchWalk", .95f, CrouchWalk)),
            make.Moments("Jump", .45f, (0, Crouched(.8f)), (.3f, Leap), (1, Aloft(0))),
            make.Cycle("Fall", .9f, Aloft),
            make.Moments("Land", .4f, (0, Aloft(0) with { LeftFoot = new(-.13f, .09f, -.06f), RightFoot = new(.13f, .09f, .05f) }), (.3f, Crouched(.66f)), (1, Idle(0))),
            make.Cycle("Slide", .8f, Slide),
            make.Cycle("Hang", 2.6f, t => Hang(t, 0)),
            make.Cycle("ShimmyLeft", .8f, t => Hang(Round(1 - t), 1)),
            make.Cycle("ShimmyRight", .8f, t => Hang(t, 1)),
            ClimbUp(make),
            Vault(make),
            make.Cycle("LadderHold", 2, _ => Ladder(.12f)),
            make.Cycle("LadderUp", Rungs / LadderPace, Ladder),
            make.Cycle("LadderDown", Rungs / LadderPace, t => Ladder(Round(1 - t))),
            make.Cycle("TreadWater", 1.6f, TreadWater),
            make.Cycle("Swim", 1.3f, Swim),
            make.Cycle("Dive", 1.5f, Dive),
            make.Moments("Wave", 1.8f, (0, Idle(0)), (.2f, Waving(-.1f)), (.36f, Waving(.12f)), (.5f, Waving(-.1f)), (.64f, Waving(.12f)), (.78f, Waving(-.06f)), (1, Idle(0))),
        ];
    }

    /// <summary>A clip that says when each foot comes down, for <see cref="Footsteps"/>.</summary>
    static AnimationClip Steps(AnimationClip clip) => new(clip.Name, clip.Duration, clip.Tracks) { Events = [new(.03f * clip.Duration, "Step"), new(.53f * clip.Duration, "Step")] };

    static Stance Idle(float t)
    {
        var breath = Wave(t * 2 % 1);
        var sway = Wave(t);
        return new()
        {
            Hips = new(.012f * sway, .942f + .002f * breath, 0), HipTurn = new(0, 0, .6f * sway), Spine = new(-.6f + 1.1f * breath, 0, -1.2f * sway),
            Head = new(-1.5f, 4 * Wave(t, .1f), 0),
            LeftHand = new(-.07f, -.505f + .004f * breath, -.03f), RightHand = new(.07f, -.505f + .004f * breath, -.05f),
            LeftFoot = new(-.11f, .09f, .02f), RightFoot = new(.11f, .09f, -.03f), LeftToes = new(0, 10), RightToes = new(0, 8), LeftWrist = 8, RightWrist = 8,
        };
    }

    /// <summary>What makes one way of going on two legs differ from another.</summary>
    /// <param name="Pace">Metres a second.</param>
    /// <param name="Seconds">For two steps.</param>
    /// <param name="Down">The share of the time each foot is on the ground.</param>
    /// <param name="Lift">How high the foot comes behind, over the ankle's own height.</param>
    /// <param name="Bob">How far the hips go up and down.</param>
    /// <param name="Lean">Forward, in degrees.</param>
    /// <param name="Swing">How far the hands go forward and back.</param>
    /// <param name="Bend">How bent the elbows are, 0 to 1.</param>
    /// <param name="Twist">Of the hips one way and the chest the other, in degrees.</param>
    readonly record struct Going(float Pace, float Seconds, float Down, float Lift, float Bob, float Lean, float Swing, float Bend, float Twist);

    /// <summary>Two legs taking turns. The foot on the ground goes back at the pace the body goes forward, so it stays where it was put.</summary>
    static Stance Gait(float t, Going g)
    {
        var reach = g.Pace * g.Down * g.Seconds;
        var (front, back) = (-.42f * reach, .58f * reach);
        var running = g.Down < .5f;
        var strike = running ? 4 : 18;
        (Vector3 Foot, float Toes) Step(float p, float side)
        {
            p = Round(p);
            if (p < g.Down)
            {
                var on = p / g.Down;
                var toes = strike * (1 - Part(on, 0, .18f)) - 42 * Ease(Part(on, .55f, 1));
                var z0 = float.Lerp(front, back, on);
                // The heel comes up about the toes, which stay where they are.
                return toes >= 0 ? (new(side, .09f + .012f * toes / 18, z0), toes) : (OverToes(side, z0, toes), toes);
            }
            var by = (p - g.Down) / (1 - g.Down);
            var off = OverToes(side, back, -42);
            var z = float.Lerp(off.Z, front, Ease(by) * .75f + by * .25f) + (running ? .1f * MathF.Sin(MathF.PI * by) : 0);
            var y = .09f + (off.Y - .09f) * (1 - Ease(Part(by, 0, .6f))) + g.Lift * MathF.Sin(MathF.PI * MathF.Pow(by, .8f));
            return (new(side, y, z), float.Lerp(running ? -70 : -48, strike, Ease(Part(by, .15f, .95f))) * (by < .15f ? float.Lerp(42 / (running ? 70f : 48f), 1, by / .15f) : 1));
        }
        static Vector3 OverToes(float side, float z, float toes)
        {
            var (sin, cos) = MathF.SinCos(toes * MathF.PI / 180);
            return new(side, .03f + .06f * cos - .14f * sin, z - .14f + .06f * sin + .14f * cos);
        }
        var narrow = running ? .055f : .085f;
        var (left, leftToes) = Step(t, -narrow);
        var (right, rightToes) = Step(t + .5f, narrow);
        // The body is lowest just after a foot comes down when walking... and highest between the steps when running.
        var middle = g.Down / 2;
        var height = MathF.Cos(MathF.Tau * 2 * (t - middle)) * (running ? -1 : 1);
        var swing = MathF.Cos(MathF.Tau * (t + .02f));                                     // 1 as the left foot comes down in front
        var hand = new Vector3(.05f, float.Lerp(-.5f, -.26f, g.Bend), float.Lerp(-.03f, -.14f, g.Bend));
        Vector3 Hand(float side, float forward) => new(side * hand.X * (1 - .7f * g.Bend * MathF.Max(forward, 0)), hand.Y + (g.Bend * .16f + .02f) * forward * (forward > 0 ? 1 : -.15f), hand.Z - g.Swing * forward);
        return new()
        {
            Hips = new(.018f * (running ? .5f : 1) * -MathF.Sin(MathF.Tau * (t + .12f)), (running ? .885f : .9f) + g.Bob / 2 * height, 0),
            HipTurn = new(-g.Lean * .4f, -g.Twist * swing, 2.2f * MathF.Sin(MathF.Tau * (t + .05f))), Spine = new(-g.Lean * .4f, g.Twist * swing, -1.5f * MathF.Sin(MathF.Tau * (t + .05f))),
            Chest = new(-g.Lean * .2f, g.Twist * .9f * swing, 0), Head = new(g.Lean * .7f, -g.Twist * .8f * swing, 0),
            LeftHand = Hand(-1, -swing), RightHand = Hand(1, swing),
            LeftFoot = left, RightFoot = right, LeftToes = new(leftToes, 4), RightToes = new(rightToes, 4),
            LeftWrist = 10, RightWrist = 10,
        };
    }

    static Stance Crouched(float hips) => new()
    {
        Hips = new(0, hips, .1f + (.95f - hips) * .25f), HipTurn = new(-18, 0, 0), Spine = new(-20, 0, 0), Chest = new(-8, 0, 0), Head = new(28, 0, 0),
        LeftHand = new(-.08f, -.36f, .1f), RightHand = new(.08f, -.36f, .1f), LeftFoot = new(-.14f, .09f, -.03f), RightFoot = new(.14f, .09f, .06f),
        LeftKnee = new(-.3f, 0, -1), RightKnee = new(.3f, 0, -1),
    };

    static Stance CrouchIdle(float t)
    {
        var breath = Wave(t);
        return new()
        {
            Hips = new(0, .52f + .004f * breath, .12f), HipTurn = new(-14, 12, 0), Spine = new(-20, -6, 0), Chest = new(-10 + breath, -6, 0), Head = new(36, 0, 0),
            LeftHand = new(.02f, -.3f, -.26f), RightHand = new(-.02f, -.28f, -.24f), LeftElbow = new(-.7f, -.6f, .4f), RightElbow = new(.7f, -.6f, .4f),
            LeftFoot = new(-.14f, .09f, -.16f), RightFoot = new(.15f, .15f, .26f), LeftToes = new(0, 10), RightToes = new(-38, 12), LeftKnee = new(-.3f, 0, -1), RightKnee = new(.3f, 0, -1),
        };
    }

    static Stance CrouchWalk(float t)
    {
        var step = Gait(t, new(1.8f, .95f, .56f, .1f, .03f, 0, .1f, .75f, 5));
        return step with
        {
            Hips = step.Hips with { Y = step.Hips.Y - .33f, Z = .08f }, HipTurn = step.HipTurn + new Vector3(-16, 0, 0), Spine = step.Spine + new Vector3(-20, 0, 0),
            Chest = step.Chest + new Vector3(-10, 0, 0), Head = step.Head + new Vector3(38, 0, 0), LeftKnee = new(-.22f, 0, -1), RightKnee = new(.22f, 0, -1),
            LeftHand = step.LeftHand + new Vector3(0, 0, -.1f), RightHand = step.RightHand + new Vector3(0, 0, -.1f),
        };
    }

    // Off the ground with everything stretched, arms thrown up.
    static readonly Stance Leap = new()
    {
        Hips = new(0, 1.0f, 0), HipTurn = new(-4, 0, 0), Spine = new(-2, 0, 0), Chest = new(5, 0, 0), Head = new(8, 0, 0),
        LeftHand = new(-.16f, .08f, -.42f), RightHand = new(.16f, .12f, -.4f), LeftElbow = new(-1, -.6f, 0), RightElbow = new(1, -.6f, 0),
        LeftFoot = new(-.09f, .2f, -.12f), RightFoot = new(.09f, .16f, .12f), LeftToes = new(-40, 5), RightToes = new(-58, 5),
    };

    static Stance Aloft(float t) => new()
    {
        Hips = new(0, .95f, 0), HipTurn = new(-8, 0, 0), Spine = new(-6, 3 * Wave(t), 0), Chest = new(-3, 0, 0), Head = new(-4, 0, 0),
        LeftHand = new(-.4f, -.12f + .05f * Wave(t), -.12f + .05f * Wave(t, .25f)), RightHand = new(.4f, -.1f + .05f * Wave(t, .5f), -.1f + .05f * Wave(t, .7f)),
        LeftElbow = new(-.4f, -.5f, 1), RightElbow = new(.4f, -.5f, 1),
        LeftFoot = new(-.13f, .32f + .03f * Wave(t, .3f), -.2f), RightFoot = new(.13f, .2f + .03f * Wave(t, .8f), .14f), LeftToes = new(-18, 6), RightToes = new(-44, 6),
        LeftWrist = 14, RightWrist = 14,
    };

    // On one hip, a leg out in front and the other folded under, a hand behind on the ground.
    static Stance Slide(float t)
    {
        var shake = .008f * Wave(t * 2 % 1);
        return new()
        {
            Hips = new(.04f, .2f + shake, .18f), HipTurn = new(40, 14, 6), Spine = new(-6, -6, 0), Chest = new(-12, -6, 0), Head = new(-14, -4, 0),
            LeftHand = new(-.22f, -.05f + shake * 2, -.42f), RightHand = new(.22f, -.42f, .22f), LeftElbow = new(-.6f, -1, 0), RightElbow = new(.6f, .1f, 1),
            LeftFoot = new(-.1f, .13f + shake, -.6f), RightFoot = new(.02f, .12f, -.12f), LeftToes = new(38, 0), RightToes = new(-30, 60), LeftKnee = new(0, 1, -.2f), RightKnee = new(1, .35f, -.4f),
            RightWrist = 50, LeftWrist = 10,
        };
    }

    const float Edge = 1.95f, Wall = -.36f;                          // the ledge it hangs from, as a CharacterMovement hangs

    static Stance Hang(float t, float along)
    {
        // Along a ledge the hands take turns: together, then one reaches out, then the other comes after it.
        var spread = .2f + along * .1f * (1 - MathF.Cos(MathF.Tau * t)) * .5f;
        float Up(float p) => along * .05f * MathF.Max(0, Wave(p));
        var sway = along > 0 ? .05f * MathF.Sin(MathF.Tau * t) : .012f * Wave(t);
        return new()
        {
            Hips = new(sway, .97f + .004f * Wave(t), -.06f), HipTurn = new(6, 0, sway * 60), Spine = new(-2, 0, -sway * 30), Chest = new(-2, 0, 0), Head = new(20, 0, 0), Grip = 1,
            LeftHold = new(-spread, Edge - .02f + Up(t + .5f), Wall + .04f), RightHold = new(spread, Edge - .02f + Up(t), Wall + .04f), LeftElbow = new(-.6f, -1, .2f), RightElbow = new(.6f, -1, .2f),
            LeftFoot = new(-.1f - sway * .4f, .24f, -.16f), RightFoot = new(.1f - sway * .4f, .3f, -.18f), LeftToes = new(-30, 6), RightToes = new(-24, 6), LeftWrist = 35, RightWrist = 35,
        };
    }

    // Straight up with the hands staying on the edge, a knee over it, and up onto the feet.
    static AnimationClip ClimbUp(Maker make)
    {
        Stance Held(float edge, Stance s) => s with { Grip = 1, LeftHold = new(-.24f, edge, Wall + .02f), RightHold = new(.24f, edge, Wall + .02f), LeftWrist = 60, RightWrist = 60 };
        return make.Moments("ClimbUp", .8f,
            (0, Hang(0, 0)),
            (.25f, Held(1.5f, new() { Hips = new(0, .94f, 0), HipTurn = new(-6, 0, 0), Spine = new(-6, 0, 0), Head = new(16, 0, 0), LeftElbow = new(-.8f, -.6f, .6f), RightElbow = new(.8f, -.6f, .6f),
                LeftFoot = new(-.11f, .4f, -.2f), RightFoot = new(.11f, .16f, .02f), LeftToes = new(-10, 6), RightToes = new(-40, 6) })),
            (.5f, Held(.98f, new() { Hips = new(0, .92f, .08f), HipTurn = new(-24, 0, 0), Spine = new(-22, 0, 0), Chest = new(-8, 0, 0), Head = new(30, 0, 0), LeftElbow = new(-.8f, .2f, 1), RightElbow = new(.8f, .2f, 1),
                LeftFoot = new(-.13f, .7f, -.12f), RightFoot = new(.1f, .16f, .1f), LeftToes = new(0, 10), RightToes = new(-45, 6), LeftKnee = new(-.5f, .3f, -1) })),
            (.72f, Held(.3f, new() { Hips = new(0, .66f, .08f), HipTurn = new(-34, 0, 0), Spine = new(-32, 0, 0), Chest = new(-12, 0, 0), Head = new(44, 0, 0), LeftElbow = new(-.8f, .2f, 1), RightElbow = new(.8f, .2f, 1),
                LeftFoot = new(-.13f, .12f, -.12f), RightFoot = new(.13f, .2f, .28f), LeftToes = new(0, 10), RightToes = new(-50, 6), LeftKnee = new(-.4f, 0, -1), RightKnee = new(.3f, 0, -1) })),
            (1, Idle(0)));
    }

    // Over on one hand, legs tucked and swung past it.
    static AnimationClip Vault(Maker make) => make.Moments("Vault", .5f,
        (0, Gait(.1f, new(3.5f, .68f, .38f, .2f, .055f, 8, .24f, .8f, 7)) with { LeftHand = new(-.1f, -.4f, -.2f) }),
        (.22f, new() { Hips = new(.04f, .84f, .02f), HipTurn = new(-24, 6, -8), Spine = new(-14, 0, 0), Head = new(20, 0, 0), Grip = .6f, LeftHold = new(-.3f, .84f, -.46f), RightHold = new(.42f, 1.1f, -.2f),
            LeftHand = new(-.1f, -.3f, -.4f), RightHand = new(.4f, -.05f, -.1f), LeftFoot = new(-.05f, .34f, .3f), RightFoot = new(.18f, .56f, -.1f), LeftToes = new(-60, 0), RightToes = new(-10, 0) }),
        (.52f, new() { Hips = new(.1f, .62f, .02f), HipTurn = new(-18, 14, -34), Spine = new(-10, 0, 8), Chest = new(-4, 0, 6), Head = new(16, -6, 16), Grip = 1, LeftHold = new(-.34f, .1f, -.06f), RightHold = new(.62f, .98f, -.16f),
            LeftHand = new(-.1f, -.5f, 0), RightHand = new(.4f, -.05f, -.1f), LeftElbow = new(-1, .2f, .5f), LeftFoot = new(.24f, .32f, -.28f), RightFoot = new(.42f, .44f, -.3f), LeftToes = new(-20, 0), RightToes = new(-10, 0),
            LeftKnee = new(.5f, .8f, -1), RightKnee = new(.6f, .8f, -1), LeftWrist = 60 }),
        (.8f, new() { Hips = new(.03f, .84f, .04f), HipTurn = new(-6, 4, -8), Spine = new(-6, 0, 0), Head = new(6, 0, 0), Grip = .2f, LeftHold = new(-.36f, .5f, .2f), RightHold = new(.5f, 1.1f, -.2f),
            LeftHand = new(-.2f, -.35f, .16f), RightHand = new(.36f, -.12f, -.16f), LeftFoot = new(-.04f, .3f, .1f), RightFoot = new(.12f, .22f, -.34f), LeftToes = new(-40, 0), RightToes = new(8, 0) }),
        (1, Gait(.5f, new(3.5f, .68f, .38f, .2f, .055f, 8, .24f, .8f, 7))));

    const float LadderPace = 1.9f, Rungs = .9f;

    // A hand and the opposite foot go up while the others hold still on their rungs, which carries the body up between them: three rungs (90 cm) each time round.
    static Stance Ladder(float t)
    {
        const float far = -.42f;
        (float Up, float Off) Limb(float p)
        {
            p = Round(p);
            // Down past the body at the speed it climbs for most of the time, then quickly up to the next hold.
            const float hold = .62f;
            if (p < hold) return (Rungs * (hold - p), 0);
            var by = (p - hold) / (1 - hold);
            return (Rungs * hold * Ease(by), MathF.Sin(MathF.PI * by));
        }
        var (a, aOff) = Limb(t);
        var (b, bOff) = Limb(t + .5f);
        var sway = .03f * MathF.Cos(MathF.Tau * (t - .3f));
        return new()
        {
            Hips = new(sway, .93f, .02f), HipTurn = new(-6, -sway * 90, sway * 90), Spine = new(-4, 0, -sway * 80), Chest = new(-2, 0, 0), Head = new(16, 0, 0), Grip = 1,
            LeftHold = new(-.19f, 1.22f + a, far + .07f * aOff), RightHold = new(.19f, 1.22f + b, far + .07f * bOff), LeftElbow = new(-1, -.8f, .3f), RightElbow = new(1, -.8f, .3f),
            LeftFoot = new(-.11f, .1f + b, far + .15f + .1f * bOff), RightFoot = new(.11f, .1f + a, far + .15f + .1f * aOff), LeftToes = new(4, 8), RightToes = new(4, 8),
            LeftKnee = new(-.45f, 0, -1), RightKnee = new(.45f, 0, -1), LeftWrist = 30, RightWrist = 30,
        };
    }

    static Stance TreadWater(float t)
    {
        var (a, b) = (MathF.Tau * t, MathF.Tau * (t + .5f));
        return new()
        {
            Hips = new(0, .9f + .02f * Wave(t * 2 % 1), .04f), HipTurn = new(-12, 0, 0), Spine = new(-2, 4 * Wave(t), 0), Chest = new(4, 0, 0), Head = new(10, 0, 0),
            LeftHand = new(-.26f - .1f * MathF.Cos(a * 2), -.14f - .03f * MathF.Sin(a * 2), -.28f - .06f * MathF.Sin(a * 2)),
            RightHand = new(.26f + .1f * MathF.Cos(a * 2), -.14f - .03f * MathF.Sin(a * 2), -.28f - .06f * MathF.Sin(a * 2)), LeftElbow = new(-.7f, -1, .4f), RightElbow = new(.7f, -1, .4f),
            LeftFoot = new(-.16f - .08f * MathF.Cos(a), .3f + .07f * MathF.Cos(a), .04f - .24f * MathF.Sin(a)), RightFoot = new(.16f + .08f * MathF.Cos(b), .3f + .07f * MathF.Cos(b), .04f - .24f * MathF.Sin(b)),
            LeftKnee = new(-.4f, 0, -1), RightKnee = new(.4f, 0, -1), LeftToes = new(-30 - 20 * MathF.Sin(a), 10), RightToes = new(-30 - 20 * MathF.Sin(b), 10),
        };
    }

    // Front crawl: lying along the surface, an arm reaching over as the other pulls through, feet fluttering.
    static Stance Swim(float t)
    {
        const float hips = 1.36f;
        (Vector3 Hand, Vector3 Elbow) Stroke(float p, float side)
        {
            // Round from stretched out ahead, down and back under the body, and over through the air.
            p = Round(p);
            var under = p < .6f;
            var by = under ? p / .6f : (p - .6f) / .4f;
            var z = under ? float.Lerp(-.52f, .4f, Ease(by) * .5f + by * .5f) : float.Lerp(.4f, -.52f, Ease(by));
            var y = under ? -.42f * MathF.Sin(MathF.PI * by) : .24f * MathF.Sin(MathF.PI * by);
            return (new(side * (.03f + (under ? 0 : .12f * MathF.Sin(MathF.PI * by))), y, z), Vector3.Lerp(new(side, .5f, -.1f), new(side, .5f, .15f), under ? 0 : MathF.Sin(MathF.PI * by)));
        }
        var (left, leftElbow) = Stroke(t, -1);
        var (right, rightElbow) = Stroke(t + .5f, 1);
        var roll = 22 * Wave(t, .02f);
        Vector3 Foot(float side, float p) => new(side * .08f, hips - .03f + .11f * Wave(p * 3 % 1), .885f);
        return new()
        {
            Hips = new(0, hips, .1f), HipTurn = new(-84, 0, 0), Spine = new(3, roll * .5f, 0), Chest = new(4, roll * .5f, 0), Head = new(26, -roll * .6f, 0),
            LeftHand = left, RightHand = right, LeftElbow = leftElbow, RightElbow = rightElbow, LeftFoot = Foot(-1, t), RightFoot = Foot(1, t + 1 / 6f),
            LeftKnee = new(-.1f, -1, 0), RightKnee = new(.1f, -1, 0), LeftToes = new(-160, 0), RightToes = new(-160, 0),
        };
    }

    // Breast stroke under water: glide, sweep the arms wide and back, draw the feet up, kick.
    static Stance Dive(float t)
    {
        var sweep = Ease(Part(t, .15f, .5f));
        var back = Ease(Part(t, .5f, .8f));
        var draw = Ease(Part(t, .35f, .62f)) - Ease(Part(t, .66f, .86f));
        var wide = MathF.Sin(MathF.PI * Part(t, .15f, .5f));
        var kick = MathF.Sin(MathF.PI * Part(t, .62f, .88f));
        Vector3 Hand(float side)
        {
            var pulled = Vector3.Lerp(new(side * -.12f, .02f, -.5f), new(side * .08f, -.14f, .02f), sweep) + new Vector3(side * .4f * wide, -.06f * wide, 0);
            return Vector3.Lerp(pulled, new(side * -.12f, .02f, -.5f), back) + new Vector3(side * -.05f, -.12f, 0) * MathF.Sin(MathF.PI * back);
        }
        Vector3 Foot(float side) => new(side * (.08f + .1f * draw + .2f * kick), 1.01f + .1f * draw, .88f - .42f * draw);
        return new()
        {
            Hips = new(0, 1.05f - .03f * wide, .08f), HipTurn = new(-84 + 8 * draw, 0, 0), Spine = new(2 + 8 * wide, 0, 0), Chest = new(2 + 8 * wide, 0, 0), Head = new(30 + 10 * wide, 0, 0),
            LeftHand = Hand(-1), RightHand = Hand(1), LeftElbow = new(-1, .1f, .2f), RightElbow = new(1, .1f, .2f), LeftFoot = Foot(-1), RightFoot = Foot(1),
            LeftKnee = new(-.8f, -1, 0), RightKnee = new(.8f, -1, 0), LeftToes = new(-160 + 60 * draw, 40 * draw), RightToes = new(-160 + 60 * draw, 40 * draw),
        };
    }

    static Stance Waving(float side) => Idle(0) with { RightHand = new(.2f + side, .32f, -.1f), RightElbow = new(1, -.6f, .3f), Head = new(2, -6, -3), Spine = new(-1, 0, 2), RightWrist = 0 };

    // ---------------------------------------------------------------- the controller

    /// <summary>What <see cref="Controller"/> says: a file of your own can begin as a copy of it.</summary>
    public const string ControllerText = """
        # Plays the right move for whatever a Character Movement is doing. It sets every parameter here by itself.
        # The clips are the built-in person's and fit any humanoid. Swap any of them for your own.
        animator Moves

        param Speed float = 0
        param VerticalSpeed float = 0
        param ClimbSpeed float = 0
        param Walking bool = true
        param Falling bool = false
        param Crouching bool = false
        param Sliding bool = false
        param Hanging bool = false
        param Climbing bool = false
        param Vaulting bool = false
        param OnLadder bool = false
        param Swimming bool = false
        param Diving bool = false

        default Ground

        # The numbers are the metres a second each was made for, so feet don't slip.
        state Ground
          blend Speed
            0 "builtin:Humanoid#Idle"
            1.4 "builtin:Humanoid#Walk"
            3.5 "builtin:Humanoid#Jog"
            6.5 "builtin:Humanoid#Run"

        state Crouch
          blend Speed
            0 "builtin:Humanoid#CrouchIdle"
            1.8 "builtin:Humanoid#CrouchWalk"

        state Jump
          clip "builtin:Humanoid#Jump"
          once

        state Fall
          clip "builtin:Humanoid#Fall"

        state Land
          clip "builtin:Humanoid#Land"
          once

        state Slide
          clip "builtin:Humanoid#Slide"

        state Hang
          blend ClimbSpeed
            -1.1 "builtin:Humanoid#ShimmyLeft"
            0 "builtin:Humanoid#Hang"
            1.1 "builtin:Humanoid#ShimmyRight"

        state ClimbUp
          clip "builtin:Humanoid#ClimbUp"
          once

        state Vault
          clip "builtin:Humanoid#Vault"
          once

        state Ladder
          blend ClimbSpeed
            -1.9 "builtin:Humanoid#LadderDown"
            0 "builtin:Humanoid#LadderHold"
            1.9 "builtin:Humanoid#LadderUp"

        state Swim
          blend Speed
            0 "builtin:Humanoid#TreadWater"
            2.2 "builtin:Humanoid#Swim"

        state Dive
          blend Speed
            0 "builtin:Humanoid#TreadWater"
            2.2 "builtin:Humanoid#Dive"

        transition any -> Vault when Vaulting fade 0.08
        transition any -> ClimbUp when Climbing fade 0.12
        transition any -> Hang when Hanging fade 0.15
        transition any -> Ladder when OnLadder fade 0.18
        transition any -> Swim when Swimming fade 0.35
        transition any -> Dive when Diving fade 0.35
        transition any -> Slide when Sliding fade 0.12
        transition any -> Crouch when Crouching fade 0.18

        transition Ground -> Jump when Falling and VerticalSpeed > 1 fade 0.06
        transition Ground -> Fall when Falling and VerticalSpeed <= 1 fade 0.25
        transition Jump -> Fall exit 0.98 when Falling fade 0.2
        transition Crouch -> Fall when Falling fade 0.2
        transition Slide -> Fall when Falling fade 0.2
        transition Hang -> Fall when Falling fade 0.15
        transition Ladder -> Fall when Falling fade 0.15
        transition Vault -> Fall exit 0.95 when Falling fade 0.15
        transition ClimbUp -> Fall when Falling fade 0.15
        transition Swim -> Fall when Falling fade 0.25
        transition Dive -> Fall when Falling fade 0.25

        transition Fall -> Land when Walking and Speed < 1.5 fade 0.06
        transition Fall -> Ground when Walking and Speed >= 1.5 fade 0.12
        transition Jump -> Ground when Walking fade 0.12
        transition Land -> Ground when Walking and Speed > 1.5 fade 0.15
        transition Land -> Ground exit 0.9 fade 0.15
        transition Land -> Fall when Falling fade 0.15
        transition Crouch -> Ground when Walking fade 0.2
        transition Slide -> Ground when Walking fade 0.2
        transition Hang -> Ground when Walking fade 0.15
        transition ClimbUp -> Ground when Walking fade 0.15
        transition Vault -> Ground when Walking fade 0.12
        transition Ladder -> Ground when Walking fade 0.2
        transition Swim -> Ground when Walking fade 0.35
        transition Dive -> Ground when Walking fade 0.35
        """;
}
