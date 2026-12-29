using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Geewiz;

/// <summary>
/// The bones of a two-legged, two-armed character found in a <see cref="ModelRig"/> by their names (Unity's "LeftUpperLeg", Mixamo's "mixamorig:LeftUpLeg", Blender's "thigh.L" and "UpperArm_R", Biped's
/// "Bip01 L Thigh" and the like): -1 for one that is not there.
/// </summary>
public sealed class HumanoidBones
{
    public int Hips = -1, Spine = -1, Chest = -1, Neck = -1, Head = -1;
    public int LeftUpperLeg = -1, LeftLowerLeg = -1, LeftFoot = -1, LeftToes = -1, RightUpperLeg = -1, RightLowerLeg = -1, RightFoot = -1, RightToes = -1;
    public int LeftUpperArm = -1, LeftLowerArm = -1, LeftHand = -1, RightUpperArm = -1, RightLowerArm = -1, RightHand = -1;

    /// <summary>Whether both legs were found (hip to ankle): enough for feet IK.</summary>
    public bool HasLegs => Hips >= 0 && LeftUpperLeg >= 0 && LeftLowerLeg >= 0 && LeftFoot >= 0 && RightUpperLeg >= 0 && RightLowerLeg >= 0 && RightFoot >= 0;

    public bool HasArms => LeftUpperArm >= 0 && LeftLowerArm >= 0 && LeftHand >= 0 && RightUpperArm >= 0 && RightLowerArm >= 0 && RightHand >= 0;

    /// <summary>The spine, chest, neck and head bones that exist, from the bottom up: what looking turns.</summary>
    public int[] LookChain => new[] { Spine, Chest, Neck, Head }.Where(b => b >= 0).Distinct().ToArray();

    /// <summary>Every bone a body can have, by the name corrections use, in the order the Inspector lists them.</summary>
    public static readonly string[] Slots =
    [
        nameof(Hips), nameof(Spine), nameof(Chest), nameof(Neck), nameof(Head),
        nameof(LeftUpperArm), nameof(LeftLowerArm), nameof(LeftHand), nameof(RightUpperArm), nameof(RightLowerArm), nameof(RightHand),
        nameof(LeftUpperLeg), nameof(LeftLowerLeg), nameof(LeftFoot), nameof(LeftToes), nameof(RightUpperLeg), nameof(RightLowerLeg), nameof(RightFoot), nameof(RightToes),
    ];

    /// <summary>A bone by its slot's name (one of <see cref="Slots"/>): its place in the rig, or -1.</summary>
    public int this[string slot]
    {
        get => Slot(slot);
        set => Slot(slot) = value;
    }

    ref int Slot(string slot)
    {
        switch (slot)
        {
            case nameof(Hips): return ref Hips;
            case nameof(Spine): return ref Spine;
            case nameof(Chest): return ref Chest;
            case nameof(Neck): return ref Neck;
            case nameof(Head): return ref Head;
            case nameof(LeftUpperArm): return ref LeftUpperArm;
            case nameof(LeftLowerArm): return ref LeftLowerArm;
            case nameof(LeftHand): return ref LeftHand;
            case nameof(RightUpperArm): return ref RightUpperArm;
            case nameof(RightLowerArm): return ref RightLowerArm;
            case nameof(RightHand): return ref RightHand;
            case nameof(LeftUpperLeg): return ref LeftUpperLeg;
            case nameof(LeftLowerLeg): return ref LeftLowerLeg;
            case nameof(LeftFoot): return ref LeftFoot;
            case nameof(LeftToes): return ref LeftToes;
            case nameof(RightUpperLeg): return ref RightUpperLeg;
            case nameof(RightLowerLeg): return ref RightLowerLeg;
            case nameof(RightFoot): return ref RightFoot;
            case nameof(RightToes): return ref RightToes;
            default: throw new ArgumentException($"There's no humanoid bone called {slot}.", nameof(slot));
        }
    }

    /// <summary>Whether it is enough of a body to share animations with others: hips, both legs and both arms.</summary>
    public bool IsHumanoid => HasLegs && HasArms;

    static readonly ConditionalWeakTable<ModelRig, HumanoidBones> Cache = new();

    /// <summary>
    /// The bones of a rig, found by name, with the corrections saved for its model (see <see cref="Model.BoneNames"/>). The same object is given each time until those change.
    /// </summary>
    public static HumanoidBones Find(ModelRig rig)
    {
        var names = rig.Model.BoneNames;
        if (Cache.TryGetValue(rig, out var known) && ReferenceEquals(known._corrections, names)) return known;
        var bones = FindByName(rig);
        bones._corrections = names;
        foreach (var (slot, bone) in names)
            if (Slots.Contains(slot)) bones[slot] = bone.Length == 0 ? -1 : rig.IndexOf(bone);
        Cache.AddOrUpdate(rig, bones);
        return bones;
    }

    IReadOnlyDictionary<string, string>? _corrections;

    static readonly Regex Words = new("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+", RegexOptions.Compiled);

    // The lower-case words a bone's name is made of ("mixamorig:LeftUpLeg" gives mixamorig, left, up, leg), and which side it is on.
    static (HashSet<string> Words, string Joined, int Side) Parse(string name)
    {
        var words = Words.Matches(name).Select(m => m.Value.ToLowerInvariant()).ToHashSet();
        var joined = string.Concat(words);
        var side = 0;
        if (words.Contains("left") || words.Contains("l")) side = -1;
        else if (words.Contains("right") || words.Contains("r")) side = 1;
        else if (Regex.IsMatch(name, @"(^|[^a-z])L[^a-z]|[a-z]L$", RegexOptions.None)) side = -1;
        else if (Regex.IsMatch(name, @"(^|[^a-z])R[^a-z]|[a-z]R$", RegexOptions.None)) side = 1;
        return (words, joined, side);
    }

    /// <summary>Finds the bones of a rig by their names alone, without any corrections.</summary>
    public static HumanoidBones FindByName(ModelRig rig)
    {
        var bones = new HumanoidBones();
        var parsed = rig.Names.Select(Parse).ToArray();

        int Pick(int side, Func<string, HashSet<string>, bool> match, Func<string, bool>? not = null)
        {
            for (var i = 0; i < parsed.Length; i++)
            {
                var (words, joined, s) = parsed[i];
                if (s != side || !match(joined, words) || (not?.Invoke(joined) ?? false)) continue;
                return i;
            }
            return -1;
        }
        // Helper bones (twist bones, and the targets Unreal keeps for inverse kinematics) aren't parts of the body.
        for (var i = 0; i < parsed.Length; i++)
            if (parsed[i].Words.Contains("twist") || parsed[i].Words.Contains("ik") || parsed[i].Words.Contains("roll")) parsed[i] = ([], "", 2);
        static bool Has(string joined, params string[] parts) => parts.Any(joined.Contains);

        foreach (var side in new[] { -1, 1 })
        {
            var upperLeg = Pick(side, (j, _) => Has(j, "upleg", "upperleg", "thigh"));
            var lowerLeg = Pick(side, (j, _) => Has(j, "lowerleg", "calf", "shin") || (j.EndsWith("leg") && !Has(j, "upleg", "upperleg", "thigh")));
            var foot = Pick(side, (j, _) => Has(j, "foot", "ankle"), j => Has(j, "toe"));
            var toes = Pick(side, (j, _) => Has(j, "toe", "ball"));
            var upperArm = Pick(side, (j, _) => Has(j, "upperarm", "uparm") || (Has(j, "arm") && !Has(j, "forearm", "lowerarm", "uparm", "upperarm")), j => Has(j, "forearm", "lowerarm", "twist"));
            var lowerArm = Pick(side, (j, _) => Has(j, "forearm", "lowerarm"), j => Has(j, "twist"));
            // Some rigs (Synty's, say) call the upper arm the shoulder, below a clavicle, and the lower arm the elbow.
            if (upperArm < 0 && Pick(side, (j, _) => Has(j, "clavicle", "collar")) >= 0) upperArm = Pick(side, (j, _) => Has(j, "shoulder"));
            if (lowerArm < 0) lowerArm = Pick(side, (j, _) => Has(j, "elbow"));
            if (lowerLeg < 0) lowerLeg = Pick(side, (j, _) => Has(j, "knee"));
            var hand = Pick(side, (j, _) => Has(j, "hand", "wrist"), j => Has(j, "finger", "thumb", "index", "middle", "ring", "pinky"));
            if (side < 0) (bones.LeftUpperLeg, bones.LeftLowerLeg, bones.LeftFoot, bones.LeftToes, bones.LeftUpperArm, bones.LeftLowerArm, bones.LeftHand) = (upperLeg, lowerLeg, foot, toes, upperArm, lowerArm, hand);
            else (bones.RightUpperLeg, bones.RightLowerLeg, bones.RightFoot, bones.RightToes, bones.RightUpperArm, bones.RightLowerArm, bones.RightHand) = (upperLeg, lowerLeg, foot, toes, upperArm, lowerArm, hand);
        }

        bones.Hips = Pick(0, (j, _) => Has(j, "hips", "pelvis"));
        bones.Head = Pick(0, (j, _) => Has(j, "head"), j => Has(j, "headtop", "end", "top"));
        bones.Neck = Pick(0, (j, _) => Has(j, "neck"));
        bones.Chest = Pick(0, (j, _) => Has(j, "chest", "upperchest"));
        var spines = Enumerable.Range(0, parsed.Length).Where(i => parsed[i].Side == 0 && parsed[i].Joined.Contains("spine")).ToArray();
        if (spines.Length > 0)
        {
            bones.Spine = spines[0];
            if (bones.Chest < 0 && spines.Length > 1) bones.Chest = spines[^1];
        }
        return bones;
    }
}
