using System.Numerics;
using Xunit.Abstractions;

namespace Geewiz.Editor.Tests;

/// <summary>
/// The hierarchy a grown tree writes on its vertices so it sways as one structure (trunk, then branches, then twigs, then leaves), and a copy on the CPU of what the
/// shaders' <c>TreeSway</c> does with it, to check that nothing comes apart in the wind.
/// </summary>
[Collection("Prefabs")]
public class TreeSwayTests(ITestOutputHelper output)
{
    static TreeDefinition Preset(string name, TreeMethod method)
    {
        var d = Trees.BuiltIn(name)!;
        d.Method = method;
        return d;
    }

    static IEnumerable<(TreeSwayData Data, Vector3 Position)> Vertices(Mesh mesh)
    {
        for (var i = 0; i < mesh.Positions.Count; i++)
            yield return (new TreeSwayData(mesh.Dynamics![i], mesh.Anchors?[2 * i] ?? default, mesh.Anchors?[2 * i + 1] ?? default), mesh.Positions[i]);   // (a trunk alone needs no anchors)
    }

    // ---------------------------------------------------------------- the data

    [Theory]
    [InlineData("Oak", TreeMethod.Growth)]
    [InlineData("Pine", TreeMethod.Growth)]
    [InlineData("Oak", TreeMethod.Recipe)]
    [InlineData("Dead Tree", TreeMethod.Recipe)]
    public void EveryBarkVertex_KnowsItsTier_AndTheTrunkHasNoPivots(string preset, TreeMethod method)
    {
        var tree = TreeGenerator.Generate(Preset(preset, method), 3);
        var bark = Vertices(tree.Lods[0].Bark).ToList();
        Assert.All(bark, v => Assert.Contains(v.Data.Tier, new[] { 1, 2, 3 }));
        var trunk = bark.Where(v => v.Data.Tier == 1).ToList();
        Assert.NotEmpty(trunk);
        Assert.All(trunk, v => { Assert.Equal(Vector4.Zero, v.Data.Anchor1); Assert.Equal(Vector4.Zero, v.Data.Anchor2); });
        // The trunk is the lowest part of the tree: its foot is at the ground.
        Assert.InRange(trunk.Min(v => v.Position.Y), -0.1f, 0.05f);
        Assert.Contains(bark, v => v.Data.Tier == 2);
        Assert.Contains(bark, v => v.Data.Tier == 3);
        // Shares along a branch run from 0 at its pivot to 1 at its tip.
        Assert.All(bark, v => { Assert.InRange(v.Data.Anchor1.W, 0, 1); Assert.InRange(v.Data.Anchor2.W, 0, 1); });
        Assert.Contains(bark, v => v.Data.Tier == 2 && v.Data.Anchor1.W > 0.95f);
    }

    [Fact]
    public void ABranchsPivot_IsWhereItLeavesTheTrunk_AndSharesGrowAlongIt()
    {
        var tree = TreeGenerator.Generate(Preset("Oak", TreeMethod.Recipe), 5);
        var branches = Vertices(tree.Lods[0].Bark).Where(v => v.Data.Tier == 2).GroupBy(v => v.Data.Anchor1 with { W = 0 }).ToList();
        Assert.True(branches.Count >= 5, $"{branches.Count} branches");
        foreach (var branch in branches)
        {
            var pivot = new Vector3(branch.Key.X, branch.Key.Y, branch.Key.Z);
            // The pivot is on the trunk: near its axis, not out in the crown.
            Assert.InRange(MathF.Sqrt(pivot.X * pivot.X + pivot.Z * pivot.Z), 0, 1.5f);
            // Further from the pivot, further along: the share grows with distance.
            var near = branch.Where(v => v.Data.Anchor1.W < 0.1f).Average(v => Vector3.Distance(v.Position, pivot));
            var far = branch.Where(v => v.Data.Anchor1.W > 0.9f).Average(v => Vector3.Distance(v.Position, pivot));
            Assert.True(far > near * 3, $"near {near:0.00} far {far:0.00}");
        }
    }

    [Theory]
    [InlineData(TreeMethod.Recipe)]
    [InlineData(TreeMethod.Growth)]
    public void ATwig_IsCarriedByItsBranch_WhereItLeavesIt(TreeMethod method)
    {
        var tree = TreeGenerator.Generate(Preset("Oak", method), 4);
        var bark = Vertices(tree.Lods[0].Bark).ToList();
        var branchPivots = bark.Where(v => v.Data.Tier == 2).Select(v => v.Data.Anchor1 with { W = 0 }).ToHashSet();
        var twigs = bark.Where(v => v.Data.Tier == 3 && v.Data.Anchor2.W < 0.02f).ToList();   // twigs' feet
        Assert.NotEmpty(twigs);
        foreach (var (data, position) in twigs)
        {
            // Its branch is one of the tree's branches, and so is its phase...
            Assert.Contains(data.Anchor1 with { W = 0 }, branchPivots);
            // ...and its own pivot is where its foot is.
            Assert.True(Vector3.Distance(new Vector3(data.Anchor2.X, data.Anchor2.Y, data.Anchor2.Z), position) < 0.5f);
            // The branch vertices next to that pivot have the share the twig is carried at.
            var pivot = new Vector3(data.Anchor2.X, data.Anchor2.Y, data.Anchor2.Z);
            var nearest = bark.Where(v => v.Data.Tier == 2 && v.Data.Anchor1 with { W = 0 } == data.Anchor1 with { W = 0 }).MinBy(v => Vector3.Distance(v.Position, pivot));
            Assert.InRange(MathF.Abs(nearest.Data.Anchor1.W - data.Anchor1.W), 0, 0.2f);
        }
    }

    [Theory]
    [InlineData("Oak", TreeMethod.Growth)]
    [InlineData("Birch", TreeMethod.Recipe)]
    [InlineData("Palm", TreeMethod.Recipe)]
    public void Leaves_RideOnTheirBranch_WithTheBranchsPivotAndPhase(string preset, TreeMethod method)
    {
        var tree = TreeGenerator.Generate(Preset(preset, method), 2);
        var leaves = Vertices(tree.Lods[0].Leaves!).ToList();
        var barkPivots = Vertices(tree.Lods[0].Bark).Where(v => v.Data.Tier >= 2).Select(v => v.Data.Anchor1 with { W = 0 }).ToHashSet();
        // Never loose: always on a branch (or a frond of a palm), but for the few on the trunk's own tip, which ride on the trunk.
        var top = tree.Lods[0].Bark.Bounds.Max.Y;
        Assert.All(leaves.Where(v => v.Data.Tier < 2), v => Assert.True(v.Data.Tier == 1 && v.Position.Y > top * 0.75f, $"{v.Data.Tier} at {v.Position}"));
        leaves.RemoveAll(v => v.Data.Tier < 2);
        Assert.True(leaves.Count > 100);
        if (preset != "Palm") Assert.All(leaves, v => Assert.Contains(v.Data.Anchor1 with { W = 0 }, barkPivots));
        else Assert.True(leaves.Select(v => v.Data.Data.Y).Distinct().Count() >= 6, "every frond swings at its own beat");
    }

    [Fact]
    public void TheWindSettings_AreKeptInTheDefinition_AndReachBothMaterials()
    {
        var d = Trees.BuiltIn("Birch")!;
        d.TrunkStiffness = 0.2f; d.BranchSway = 1.7f; d.LeafFlutter = 1.5f;
        var back = TreeDefinition.FromJson(d.ToJson(), out _)!;
        Assert.Equal((0.2f, 1.7f, 1.5f), (back.TrunkStiffness, back.BranchSway, back.LeafFlutter));
        var tree = TreeGenerator.Generate(back, 1);
        Assert.Equal(tree.BarkMaterial.Properties["TrunkFlex"], tree.LeafMaterial.Properties["TrunkFlex"]);
        Assert.Equal(tree.BarkMaterial.Properties["BranchFlex"], tree.LeafMaterial.Properties["BranchFlex"]);
        Assert.Equal(0.75f, tree.LeafMaterial.Properties["Flutter"][0], 3);
        Assert.True(TreeGenerator.TrunkFlex(0.9f) < TreeGenerator.TrunkFlex(0.2f));    // stiffer bends less
        foreach (var shader in new[] { "Bark", "Leaves" })
            foreach (var property in new[] { "TrunkFlex", "BranchFlex" }) Assert.NotNull(Shaders.Find(shader)!.Find(property));
    }

    // ---------------------------------------------------------------- swaying as one

    /// <summary>What the shaders' TreeSway does (see Shader.cs), with the wind along x, the tree upright and unscaled, at one moment.</summary>
    static Vector3 Sway(TreeSwayData v, Vector3 p0, float height, float trunkFlex, float branchFlex, float time)
    {
        var (wind, up) = (Vector3.UnitX, Vector3.UnitY);
        var across = Vector3.Cross(up, wind);
        const float Strength = 1.5f, Phase = 0.37f;
        var t = time;
        var lean = 1 + 0.35f * MathF.Sin(t * 2.3f + Phase * 6.2831f) + 0.15f * MathF.Sin(t * 3.9f + Phase * 19);
        var push = (wind * lean + across * (0.25f * MathF.Sin(t * 1.6f + Phase * 11))) * (Strength * trunkFlex * height);
        Vector3 Bend(Vector3 p)
        {
            var y = Vector3.Dot(p, up);
            var h = Math.Clamp(y / height, 0, 1.25f);
            var d = push * (h * h);
            return p + d - up * (Vector3.Dot(d, d) / (2 * MathF.Max(y, 0.1f * height)));
        }
        static Vector3 Rotate(Vector3 v, Vector3 axis, float angle) =>
            v * MathF.Cos(angle) + Vector3.Cross(axis, v) * MathF.Sin(angle) + axis * Vector3.Dot(axis, v) * (1 - MathF.Cos(angle));
        static Vector3 Turn(Vector3 rel, Vector3 dir, Vector3 force, float amount)
        {
            var len = dir.Length();
            if (len < 1e-4f || amount <= 0) return rel;
            var axis = Vector3.Cross(dir / len, force);
            var a = axis.Length();
            return a < 1e-6f ? rel : Rotate(rel, axis / a, MathF.Min(a * amount, 0.9f));
        }
        Vector3 Force(float phase, float tt) =>
            (wind * (0.7f + 0.5f * MathF.Sin(tt * (4 + 3 * Frac(phase * 7.31f)) + phase * 40)) + across * (0.45f * MathF.Sin(tt * (3 + 2.5f * Frac(phase * 3.17f)) + phase * 17))
             + up * (0.35f * MathF.Sin(tt * (5 + 2 * Frac(phase * 5.3f)) + phase * 23))) * Strength;
        static float Frac(float x) => x - MathF.Floor(x);
        static Vector3 Xyz(Vector4 a) => new(a.X, a.Y, a.Z);

        var q = Bend(p0);
        if (v.Data.X > 1.5f)
        {
            var twig = v.Data.X > 2.5f;
            var (p1, p2) = (Bend(Xyz(v.Anchor1)), Bend(Xyz(v.Anchor2)));
            var f1 = Force(v.Data.Y, t);
            var dir1 = twig ? p2 - p1 : q - p1;
            var a1 = branchFlex * v.Anchor1.W;
            q = p1 + Turn(q - p1, dir1, f1, a1);
            if (twig)
            {
                p2 = p1 + Turn(p2 - p1, dir1, f1, a1);
                q = p2 + Turn(q - p2, q - p2, Force(v.Data.Z, t * 1.4f), branchFlex * 1.5f * v.Anchor2.W);
            }
        }
        return q - p0;
    }

    static bool SameBranch(TreeSwayData a, TreeSwayData b) => a.Anchor1 with { W = 0 } == b.Anchor1 with { W = 0 } && a.Data.Y == b.Data.Y;
    static bool SameTwig(TreeSwayData a, TreeSwayData b) => a.Anchor2 with { W = 0 } == b.Anchor2 with { W = 0 } && a.Data.Z == b.Data.Z;

    [Theory]
    [InlineData("Oak", TreeMethod.Growth)]
    [InlineData("Birch", TreeMethod.Growth)]
    [InlineData("Pine", TreeMethod.Growth)]
    [InlineData("Oak", TreeMethod.Recipe)]
    [InlineData("Palm", TreeMethod.Recipe)]
    public void InAStrongWind_NothingComesApart_AndTheCrownMovesMoreThanTheFoot(string preset, TreeMethod method)
    {
        var d = Preset(preset, method);
        var tree = TreeGenerator.Generate(d, 6);
        var (trunkFlex, branchFlex) = (tree.BarkMaterial.Properties["TrunkFlex"][0], tree.BarkMaterial.Properties["BranchFlex"][0]);
        var height = tree.BarkMaterial.Properties["Height"][0];
        var bark = Vertices(tree.Lods[0].Bark).ToList();
        var leaves = Vertices(tree.Lods[0].Leaves!).ToList();
        var uvs = tree.Lods[0].Leaves!.UVs!;
        foreach (var time in new[] { 0.7f, 3.1f, 9.4f })
        {
            var barkMoves = bark.Select(v => Sway(v.Data, v.Position, height, trunkFlex, branchFlex, time)).ToArray();
            // The foot stays put, and the crown moves.
            var foot = bark.Select((v, i) => (v, i)).Where(x => x.v.Position.Y < 0.3f).Max(x => barkMoves[x.i].Length());
            var most = barkMoves.Max(m => m.Length());
            Assert.True(foot < 0.02f && most > 0.2f, $"foot {foot:0.000}, most {most:0.00}");

            // A branch's foot moves as the trunk (or branch) it leaves does there.
            var worstJoint = 0f;
            for (var i = 0; i < bark.Count; i++)
            {
                var (data, position) = bark[i];
                var isFoot = data.Tier == 2 && data.Anchor1.W < 1e-4f || data.Tier == 3 && data.Anchor2.W < 1e-4f && data.Anchor1.W > 0;
                if (!isFoot) continue;
                var parentTier = data.Tier - 1;
                var nearest = Enumerable.Range(0, bark.Count).Where(j => bark[j].Data.Tier == parentTier && (parentTier == 1 || SameBranch(bark[j].Data, data))).MinBy(j => Vector3.DistanceSquared(bark[j].Position, position));
                if (Vector3.Distance(bark[nearest].Position, position) > 0.6f) continue;
                worstJoint = MathF.Max(worstJoint, Vector3.Distance(barkMoves[i], barkMoves[nearest]));
            }
            // A leaf's stalk moves as the bark next to it does.
            var worstStalk = 0f;
            var stalks = 0;
            for (var i = 0; i < leaves.Count; i++)
            {
                var along = uvs[i].Y - MathF.Floor(uvs[i].Y);
                if (along > 0.02f) continue;   // only the point each leaf hangs from
                var (data, position) = leaves[i];
                var own = Enumerable.Range(0, bark.Count).Where(j => bark[j].Data.Tier == data.Tier && SameBranch(bark[j].Data, data) && (data.Tier < 3 || SameTwig(bark[j].Data, data))).ToList();
                if (own.Count == 0) continue;
                // The bark there is drawn between the two rings either side of where the leaf hangs: it moves as the blend of theirs.
                float Share(TreeSwayData x) => x.Tier == 3 ? x.Anchor2.W : x.Anchor1.W;
                var share = Share(data);
                var below = own.Where(j => Share(bark[j].Data) <= share + 1e-5f).ToList();
                var above = own.Where(j => Share(bark[j].Data) >= share - 1e-5f).ToList();
                if (below.Count == 0 || above.Count == 0) continue;
                var (lowShare, highShare) = (below.Max(j => Share(bark[j].Data)), above.Min(j => Share(bark[j].Data)));
                var a = below.Where(j => Share(bark[j].Data) == lowShare).MinBy(j => Vector3.DistanceSquared(bark[j].Position, position));
                var b = above.Where(j => Share(bark[j].Data) == highShare).MinBy(j => Vector3.DistanceSquared(bark[j].Position, position));
                var blend = highShare > lowShare ? (share - lowShare) / (highShare - lowShare) : 0;
                var barkThere = Vector3.Lerp(bark[a].Position, bark[b].Position, blend);
                if (Vector3.Distance(barkThere, position) > 0.5f) continue;
                stalks++;
                var gap = Vector3.Distance(Sway(data, position, height, trunkFlex, branchFlex, time), Vector3.Lerp(barkMoves[a], barkMoves[b], blend));
                // (The thinnest twig ends have no bark drawn: the nearest is then some way off, and turns a little differently.)
                worstStalk = MathF.Max(worstStalk, gap - .15f * Vector3.Distance(barkThere, position));
            }
            output.WriteLine($"{preset} {method} t={time}: crown moves {most:0.00} m, foot {foot:0.000}, worst joint {worstJoint:0.000}, worst stalk {worstStalk:0.000} ({stalks} stalks)");
            Assert.True(worstJoint < 0.05f + 0.1f * most, $"a branch came off its parent by {worstJoint:0.000} m");
            if (stalks > 0) Assert.True(worstStalk < 0.06f + 0.12f * most, $"a leaf came off its twig by {worstStalk:0.000} m");
        }
    }
}
