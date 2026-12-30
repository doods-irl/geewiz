using System.Numerics;

namespace Geewiz;

/// <summary>
/// Fits a clip made for one character to another whose skeleton differs: in its bones' names, which way their axes point, the pose it was modelled in (arms out or down) and its size.
/// Both have to be humanoid (see <see cref="HumanoidBones"/>). It is worked out once, as ordinary tracks for the other skeleton.
/// <para>
/// Each skeleton is first stood, in the mind's eye, with its arms straight out and its legs straight down. How far each of the clip's bones has turned from there, in the world, is how far the
/// other's turns too. The hips travel in proportion to the length of the legs, so feet meet the ground.
/// </para>
/// </summary>
internal static class Retargeting
{
    const float FramesPerSecond = 30, MostFramesPerSecond = 60;

    /// <summary>A skeleton as a body: where its parts are, standing with its arms out.</summary>
    sealed class Body
    {
        public readonly ModelRig Rig;
        public readonly HumanoidBones Bones;
        public readonly Dictionary<string, int> Slots = [];
        /// <summary>Where each bone is, and how it is turned, in the bind pose.</summary>
        public readonly Vector3[] Position;
        public readonly Quaternion[] Rotation;
        /// <summary>How each slot's bone is turned standing with arms out.</summary>
        public readonly Dictionary<string, Quaternion> Standing = [];
        public readonly Vector3 Forward;
        public readonly float LegLength, AnkleHeight;

        public Body(ModelRig rig, HumanoidBones bones)
        {
            (Rig, Bones) = (rig, bones);
            var pose = new ModelPose(rig);
            Position = [.. pose.World().Select(m => m.Translation)];
            Rotation = Turns(pose);
            FindSlots();

            var left = Flat(Position[bones.LeftUpperLeg] - Position[bones.RightUpperLeg]);
            if (left == Vector3.Zero) left = Flat(Position[bones.LeftUpperArm] - Position[bones.RightUpperArm]);
            Forward = Vector3.Cross(left, Vector3.UnitY);
            LegLength = (Leg(bones.LeftUpperLeg, bones.LeftLowerLeg, bones.LeftFoot) + Leg(bones.RightUpperLeg, bones.RightLowerLeg, bones.RightFoot)) / 2;
            AnkleHeight = MathF.Min(Position[bones.LeftFoot].Y, Position[bones.RightFoot].Y);

            var straight = new Dictionary<string, Quaternion>();
            foreach (var (side, outward) in new[] { ("Left", left), ("Right", -left) })
            {
                Straighten(side + "UpperArm", side + "LowerArm", side + "Hand", outward);
                Straighten(side + "UpperLeg", side + "LowerLeg", side + "Foot", -Vector3.UnitY);
                foreach (var slot in Slots.Keys.Where(s => s.StartsWith(side) && !straight.ContainsKey(s) && (s == side + "Hand" || Fingers.Any(s.Contains))).ToList())
                    straight[slot] = straight[side + "LowerArm"];
                // Feet stay flat on the ground as they were, turned to point ahead.
                if (Slots.TryGetValue(side + "Toes", out var toes) && Flat(Position[toes] - Position[Slots[side + "Foot"]]) is var ahead && ahead != Vector3.Zero)
                    straight[side + "Foot"] = straight[side + "Toes"] = IkMaths.FromTo(ahead, Forward);
            }
            foreach (var (slot, bone) in Slots) Standing[slot] = Quaternion.Normalize(straight.GetValueOrDefault(slot, Quaternion.Identity) * Rotation[bone]);

            void Straighten(string upper, string lower, string end, Vector3 to)
            {
                var (a, b, c) = (Position[Slots[upper]], Position[Slots[lower]], Position[Slots[end]]);
                if (Vector3.Distance(a, b) < 1e-5f || Vector3.Distance(b, c) < 1e-5f)
                {
                    straight[upper] = straight[lower] = Quaternion.Identity;
                    return;
                }
                straight[upper] = IkMaths.FromTo(Vector3.Normalize(b - a), to);
                straight[lower] = Quaternion.Normalize(IkMaths.FromTo(Vector3.Normalize(Vector3.Transform(c - b, straight[upper])), to) * straight[upper]);
            }
            float Leg(int a, int b, int c) => Vector3.Distance(Position[a], Position[b]) + Vector3.Distance(Position[b], Position[c]);
        }

        static readonly string[] Fingers = ["Thumb", "Index", "Middle", "Ring", "Little"];

        void FindSlots()
        {
            foreach (var slot in HumanoidBones.Slots)
                if (Bones[slot] >= 0) Slots[slot] = Bones[slot];
            // Skeletons divide the back into anything from one bone to five. What matters is the bone the arms hang from (the chest) and the first one up from the hips.
            var chest = Rig.Parent[Bones.LeftUpperArm];
            while (chest >= 0 && !AnimationMask.IsUnder(Rig, Bones.RightUpperArm, chest)) chest = Rig.Parent[chest];
            if (chest >= 0 && chest != Bones.Hips && AnimationMask.IsUnder(Rig, chest, Bones.Hips))
            {
                var spine = chest;
                while (Rig.Parent[spine] != Bones.Hips) spine = Rig.Parent[spine];
                (Slots["Spine"], Slots["Chest"]) = (spine, chest);
            }
            foreach (var side in new[] { "Left", "Right" })
            {
                var shoulder = Slots[side + "UpperArm"];
                while (Rig.Parent[shoulder] >= 0 && Rig.Parent[shoulder] != Slots.GetValueOrDefault("Chest", -1) && Rig.Parent[shoulder] != Bones.Hips) shoulder = Rig.Parent[shoulder];
                if (shoulder != Slots[side + "UpperArm"] && Slots.ContainsKey("Chest")) Slots[side + "Shoulder"] = shoulder;
                foreach (var finger in Fingers)
                {
                    var bone = Next(Slots[side + "Hand"], finger, anywhereBelow: true);
                    for (var joint = 1; joint <= 3 && bone >= 0; joint++, bone = Next(bone, finger, anywhereBelow: false)) Slots[$"{side}{finger}{joint}"] = bone;
                }
            }

            int Next(int from, string finger, bool anywhereBelow)
            {
                for (var i = 0; i < Rig.Count; i++)
                {
                    if (i == from || (anywhereBelow ? !AnimationMask.IsUnder(Rig, i, from) : Rig.Parent[i] != from)) continue;
                    var name = Rig.Names[i];
                    if (name.Contains("metacarpal", StringComparison.OrdinalIgnoreCase) || name.Contains("inhand", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains(finger, StringComparison.OrdinalIgnoreCase) || finger == "Little" && (name.Contains("pinky", StringComparison.OrdinalIgnoreCase) || name.Contains("pinkie", StringComparison.OrdinalIgnoreCase))) return i;
                }
                return -1;
            }
        }

        static Vector3 Flat(Vector3 v) => v with { Y = 0 } is var flat && flat.LengthSquared() > 1e-8f ? Vector3.Normalize(flat) : Vector3.Zero;
    }

    /// <summary>How every bone is turned in the model's space (leaving scale out of it).</summary>
    static Quaternion[] Turns(ModelPose pose)
    {
        var turns = new Quaternion[pose.Rig.Count];
        foreach (var i in Order(pose.Rig)) turns[i] = pose.Rig.Parent[i] is >= 0 and var up ? Quaternion.Normalize(turns[up] * pose.Rotation[i]) : pose.Rotation[i];
        return turns;
    }

    /// <summary>The bones, parents before their children.</summary>
    static IEnumerable<int> Order(ModelRig rig)
    {
        if (rig.InOrder) return Enumerable.Range(0, rig.Count);
        int Depth(int i) => rig.Parent[i] < 0 ? 0 : 1 + Depth(rig.Parent[i]);
        return Enumerable.Range(0, rig.Count).OrderBy(Depth).ToArray();
    }

    /// <summary>Tracks that make <paramref name="rig"/> move as the clip moves the skeleton it was made for, or null when the clip's own do (the same skeleton, or not two bodies).</summary>
    public static List<BoneTrack>? Fit(AnimationClip clip, ModelRig rig)
    {
        if (clip.Source is not { } model || ReferenceEquals(model, rig.Model) || clip.Tracks.Count == 0) return null;
        var sourceRig = ModelRig.Of(model);
        var (from, to) = (HumanoidBones.Find(sourceRig), HumanoidBones.Find(rig));
        if (!from.IsHumanoid || !to.IsHumanoid) return null;
        var (source, target) = (new Body(sourceRig, from), new Body(rig, to));
        if (source.LegLength < 1e-4f || target.LegLength < 1e-4f) return null;

        var sameBones = SameBones(source, target, out var sameSize);
        if (sameBones && sameSize) return null;

        // Which way each faces: nearly always the same way, or straight round, and then exactly so (one modelled mid-stride isn't turned a few degrees for it).
        var yaw = MathF.Atan2(Vector3.Cross(source.Forward, target.Forward).Y, Vector3.Dot(source.Forward, target.Forward));
        var quarter = MathF.Round(yaw / (MathF.PI / 2)) * (MathF.PI / 2);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Abs(yaw - quarter) < 0.35f ? quarter : yaw);
        var size = target.LegLength / source.LegLength;

        // The moments to work it out at: as close together as the clip's own, within reason.
        var keys = clip.Tracks.Max(t => Math.Max(t.PositionTimes.Length, t.RotationTimes.Length));
        var rate = Math.Clamp(keys / MathF.Max(clip.Duration, 1e-3f), FramesPerSecond, MostFramesPerSecond);
        var count = clip.Duration <= 0 ? 1 : (int)MathF.Ceiling(clip.Duration * rate) + 1;
        var times = new float[count];
        for (var k = 1; k < count; k++) times[k] = clip.Duration * k / (count - 1);

        // The clip on its own skeleton.
        var mixer = new PoseMixer(sourceRig);
        var pose = new ModelPose(sourceRig);
        var (turns, places) = (new Quaternion[count][], new Vector3[count][]);
        var locals = new Quaternion[count][];
        for (var k = 0; k < count; k++)
        {
            mixer.Clear();
            mixer.Add(clip, times[k], 1);
            mixer.Resolve(pose);
            turns[k] = Turns(pose);
            places[k] = [.. pose.World().Select(m => m.Translation)];
            locals[k] = [.. pose.Rotation];
        }

        var slotOf = new Dictionary<int, string>();
        foreach (var (slot, bone) in target.Slots)
            if (source.Slots.ContainsKey(slot)) slotOf[bone] = slot;
        var between = sameBones ? [] : Between(target, slotOf);

        // Travel: where a skeleton has a bone at the ground above the hips, that is what carries a walk (and what root motion reads).
        var sourceRoot = TravellingRoot(source, places, turns);
        var hips = target.Bones.Hips;
        var targetRoot = rig.Root >= 0 && rig.Root != hips && AnimationMask.IsUnder(rig, hips, rig.Root) ? rig.Root : -1;
        // Feet are on the ground at 0 in nearly every file; for one where they aren't, go by how far the hips move from where they were bound.
        bool Grounded(Body b) => b.AnkleHeight > -0.05f * b.LegLength && b.AnkleHeight < 0.3f * b.LegLength;
        var lift = Grounded(source) && Grounded(target) ? target.AnkleHeight - source.AnkleHeight * size
            : target.Position[hips].Y - source.Position[source.Bones.Hips].Y * size;

        var rotations = new Dictionary<int, Quaternion[]>();
        var positions = new Dictionary<int, Vector3[]>();
        var order = Order(rig).ToArray();
        var world = new Quaternion[rig.Count];
        var matrix = new Matrix4x4[rig.Count];
        for (var k = 0; k < count; k++)
            foreach (var i in order)
            {
                var parent = rig.Parent[i];
                var parentTurn = parent >= 0 ? world[parent] : Quaternion.Identity;
                var parentMatrix = parent >= 0 ? matrix[parent] : Matrix4x4.Identity;
                var (local, place) = (rig.BindRotation[i], rig.BindPosition[i]);
                Quaternion? turned = null;
                Vector3? moved = null;
                if (i == hips)
                {
                    turned = sameBones ? turn * turns[k][source.Bones.Hips] : Turned("Hips", k);
                    moved = Vector3.Transform(places[k][source.Bones.Hips], turn) * size + new Vector3(0, lift, 0);
                }
                else if (i == targetRoot)
                {
                    if (sourceRoot >= 0)
                    {
                        turned = turn * turns[k][sourceRoot] * Quaternion.Conjugate(source.Rotation[sourceRoot]) * Quaternion.Conjugate(turn) * target.Rotation[i];
                        moved = target.Position[i] + Vector3.Transform(places[k][sourceRoot] - source.Position[sourceRoot], turn) * size;
                    }
                    else moved = target.Position[i] + (Vector3.Transform(places[k][source.Bones.Hips] - source.Position[source.Bones.Hips], turn) * size) with { Y = 0 };
                }
                else if (sameBones)
                {
                    if (AnimationMask.IsUnder(rig, i, hips) && sourceRig.IndexOf(rig.Names[i]) is >= 0 and var same && clip.Track(rig.Names[i]) is { HasRotation: true }) turned = parentTurn * locals[k][same];
                }
                else if (slotOf.TryGetValue(i, out var slot)) turned = Turned(slot, k);
                else if (between.TryGetValue(i, out var b))
                    turned = Quaternion.Slerp(Delta(b.Below, k), Delta(b.Above, k), b.Share) * target.Rotation[i];

                if (turned is { } t)
                {
                    local = Quaternion.Normalize(Quaternion.Conjugate(parentTurn) * t);
                    if (!rotations.TryGetValue(i, out var values)) rotations[i] = values = new Quaternion[count];
                    values[k] = local;
                }
                if (moved is { } m && Matrix4x4.Invert(parentMatrix, out var inverse))
                {
                    place = Vector3.Transform(m, inverse);
                    if (!positions.TryGetValue(i, out var values)) positions[i] = values = new Vector3[count];
                    values[k] = place;
                }
                world[i] = Quaternion.Normalize(parentTurn * local);
                matrix[i] = Matrix4x4.CreateScale(rig.BindScale[i]) * Matrix4x4.CreateFromQuaternion(local) * Matrix4x4.CreateTranslation(place) * parentMatrix;
            }

        var tracks = rotations.Keys.Union(positions.Keys).Select(i => new BoneTrack(rig.Names[i])
        {
            RotationTimes = rotations.ContainsKey(i) ? times : [], Rotations = rotations.GetValueOrDefault(i) ?? [],
            PositionTimes = positions.ContainsKey(i) ? times : [], Positions = positions.GetValueOrDefault(i) ?? [],
        }).ToList();
        // Faces: blend shapes go by their part's name, as they did.
        tracks.AddRange(clip.Tracks.Where(t => t.HasWeights && rig.IndexOf(t.Bone) is >= 0 and var part && !rotations.ContainsKey(part) && !positions.ContainsKey(part)));
        return tracks;

        // How far a bone has turned from standing with arms out, as the target faces.
        Quaternion Delta(string slot, int k) => turn * turns[k][source.Slots[slot]] * Quaternion.Conjugate(source.Standing[slot]) * Quaternion.Conjugate(turn);
        Quaternion Turned(string slot, int k) => Delta(slot, k) * target.Standing[slot];
    }

    /// <summary>
    /// Whether two skeletons are the same but for their size: the bones of the body have the same names, and each sits the same way from the one above it, which means their axes agree.
    /// Then turns carry straight over (and it doesn't matter what pose a file was saved in).
    /// </summary>
    static bool SameBones(Body source, Body target, out bool sameSize)
    {
        sameSize = true;
        foreach (var (slot, bone) in target.Slots)
        {
            if (!source.Slots.TryGetValue(slot, out var other) || source.Rig.Names[other] != target.Rig.Names[bone]) return false;
            var (up, otherUp) = (target.Rig.Parent[bone], source.Rig.Parent[other]);
            if (slot == "Hips")
            {
                sameSize &= (up < 0) == (otherUp < 0) && MathF.Abs(source.LegLength / target.LegLength - 1) < 0.01f
                    && (up < 0 || MathF.Abs(Quaternion.Dot(target.Rotation[up], source.Rotation[otherUp])) > 0.9999f && Vector3.Distance(target.Position[up], source.Position[otherUp]) < 0.01f * target.LegLength);
                continue;
            }
            if (up < 0 || otherUp < 0 || target.Rig.Names[up] != source.Rig.Names[otherUp]) return false;
            var (a, b) = (target.Rig.BindPosition[bone], source.Rig.BindPosition[other]);
            var (la, lb) = (a.Length(), b.Length());
            if (la < 1e-5f || lb < 1e-5f) continue;
            if (Vector3.Dot(a, b) / (la * lb) < 0.95f) return false;
            sameSize &= Vector3.Distance(a, b) < 0.01f * MathF.Max(la, lb);
        }
        return true;
    }

    /// <summary>The bones of the back and neck that lie between ones that are matched: they share the turn from one to the next, so a back of five bones bends as smoothly as one of two.</summary>
    static Dictionary<int, (string Below, string Above, float Share)> Between(Body target, Dictionary<int, string> slotOf)
    {
        var found = new Dictionary<int, (string, string, float)>();
        foreach (var slot in new[] { "Chest", "Neck", "Head" })
        {
            if (!target.Slots.TryGetValue(slot, out var top) || slotOf.GetValueOrDefault(top) != slot) continue;
            var chain = new List<int>();
            var i = target.Rig.Parent[top];
            for (; i >= 0 && !slotOf.ContainsKey(i); i = target.Rig.Parent[i]) chain.Add(i);
            if (i < 0) continue;
            for (var k = 0; k < chain.Count; k++) found[chain[k]] = (slotOf[i], slot, (chain.Count - k) / (chain.Count + 1f));
        }
        return found;
    }

    /// <summary>The highest bone above the hips that the clip moves or turns, or -1 when the hips do all the travelling.</summary>
    static int TravellingRoot(Body source, Vector3[][] places, Quaternion[][] turns)
    {
        var found = -1;
        for (var i = source.Rig.Parent[source.Bones.Hips]; i >= 0; i = source.Rig.Parent[i])
            if (places.Any(p => Vector3.Distance(p[i], places[0][i]) > 0.01f * source.LegLength) || turns.Any(t => MathF.Abs(Quaternion.Dot(t[i], turns[0][i])) < 0.9997f)) found = i;
        return found;
    }
}
