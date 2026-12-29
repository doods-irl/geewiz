using System.Numerics;

namespace Geewiz;

/// <summary>One point of a grown tree's skeleton: where a shoot's growth put a bud, joined to the one before it.</summary>
public sealed class TreeNode
{
    public int Parent = -1;
    /// <summary>The next node along the same branch (the one the shoot kept growing into), and the side branch that left here (−1: none).</summary>
    public int Main = -1, Lateral = -1;
    public Vector3 Position, Direction;
    /// <summary>0 for the trunk, 1 for branches that leave it, 2 for theirs...</summary>
    public int Order;
    public int Cycle;
    public float Radius;
    /// <summary>The side bud has been used (grown, or given up on).</summary>
    public bool BudSpent;
    public bool Removed;
    /// <summary>Which branch this node is on (nodes along one run share it), how far along it, and how long the branch is: for the sway.</summary>
    public int Axis;
    public float Along, AxisLength;
    /// <summary>Where this point sits in the sway hierarchy (see <see cref="TreeSwayData"/>): what the mesh's vertices here carry.</summary>
    public TreeSwayData Hierarchy;
    /// <summary>The place in the sway hierarchy of the branch this node is on.</summary>
    public TreeSwayFrame Frame;
}

/// <summary>A tree as nodes: a skeleton grown from the ground up (<see cref="TreeGrowth.Grow"/>), which the mesh is then built round.</summary>
public sealed class TreeSkeleton
{
    public List<TreeNode> Nodes { get; } = [];
    public float Height { get; set; }
    /// <summary>How many shoots end in a growing tip (where the leaves are).</summary>
    public int Tips => Nodes.Count(n => !n.Removed && n.Main < 0);
}

/// <summary>
/// Grows a tree the way a tree grows (after Palubicki's self-organising tree models): from a seedling, year after year, every bud asks how much light it gets
/// (what is above it in the crown shades it), the plant shares its growth out to the buds in proportion to their light (the main shoot gets more or less of it
/// according to <see cref="TreeDefinition.Apical"/>), buds that got enough grow a shoot of a few segments, and a side bud sprouts where the light is. Branches in the
/// shade stop growing and are shed. Pipe-model thickness (a branch is as thick as the branches it carries) comes last. Random but seeded: the same seed, the same tree,
/// and no two trees alike.
/// </summary>
public static class TreeGrowth
{
    const int MaxNodes = 9000;

    public static TreeSkeleton Grow(TreeDefinition def, int seed)
    {
        var rnd = new RandomStream((ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 0x51ED270B);
        var height = MathF.Max(def.Height, 0.2f);
        var cycles = Math.Clamp(def.GrowthCycles, 3, 40);
        var cell = MathF.Max(height / 22f, 0.1f);
        // Each year the trunk should gain about a cycle's share of the height, in a few segments: that fixes how long a segment is.
        var segment = height / (cycles * 2.6f);
        var skeleton = new TreeSkeleton { Height = height };
        var nodes = skeleton.Nodes;

        var lean = MathF.Tan(def.TrunkLean * MathF.PI / 180);
        var lean2 = rnd.InsideCircle();
        var start = Vector3.Normalize(new Vector3(lean2.X * lean, 1, lean2.Y * lean));
        nodes.Add(new TreeNode { Position = Vector3.Zero, Direction = start, Order = 0, Cycle = 0 });
        AddShoot(nodes, 0, 2, rnd, def, segment, 0, null, height, lateral: false);

        var shadow = new Dictionary<(int, int, int), float>();
        var q = new float[MaxNodes];
        var qSub = new float[MaxNodes];
        var v = new float[MaxNodes];
        var apical = 0.55f + 0.4f * Math.Clamp(def.Apical, 0, 1);   // (the main shoot must always win a little, or the trunk starves before it is established)

        for (var cycle = 1; cycle < cycles && nodes.Count < MaxNodes - 40; cycle++)
        {
            // 1. The shade: every node shades the cells under it, less the further down.
            shadow.Clear();
            foreach (var n in nodes)
            {
                var c = Cell(n.Position, cell);
                for (var d = 0; d <= 3; d++)
                {
                    var key = (c.x, c.y - d, c.z);
                    shadow[key] = shadow.GetValueOrDefault(key) + MathF.Pow(0.62f, d);
                }
            }

            // 2. Each bud's light: what is in the cells above it, and whether it is inside the crown's outline.
            float Light(Vector3 at)
            {
                var c = Cell(at, cell);
                var s = 0f;
                for (var d = 1; d <= 3; d++)
                    for (var dx = -1; dx <= 1; dx++)
                        for (var dz = -1; dz <= 1; dz++)
                            s += shadow.GetValueOrDefault((c.x + dx, c.y + d, c.z + dz)) * (dx == 0 && dz == 0 ? 1f : 0.35f) / d;
                var light = MathF.Exp(-s * 0.11f * def.Competition);
                return light * Envelope(def, at, height);
            }

            // 3. Light of each node's buds (the apical bud at a tip, the side bud where none has grown), then summed up the tree.
            var count = nodes.Count;
            var aQ = new float[count];
            var lQ = new float[count];
            for (var i = count - 1; i >= 0; i--)
            {
                var n = nodes[i];
                if (n.Removed) continue;
                if (n.Main < 0) aQ[i] = Light(n.Position + n.Direction * segment);
                if (n.Lateral < 0 && !n.BudSpent && n.Cycle < cycle) lQ[i] = Light(n.Position + LateralDirection(def, n, i, rnd, peek: true) * segment) * (n.Order >= 2 ? 0.75f : 1f);
                var qm = n.Main >= 0 ? qSub[n.Main] : aQ[i];
                var ql = n.Lateral >= 0 ? qSub[n.Lateral] : lQ[i];
                qSub[i] = qm + ql;
            }

            // 4. Share the growth out from the root: the main shoot gets its share by the apical control, the side branch the rest.
            var rootGrowth = def.Vigour * (4f + 1.5f * qSub[0]);
            v[0] = rootGrowth;
            for (var i = 0; i < count; i++)
            {
                var n = nodes[i];
                if (n.Removed) continue;
                var qm = n.Main >= 0 ? qSub[n.Main] : aQ[i];
                var ql = n.Lateral >= 0 ? qSub[n.Lateral] : lQ[i];
                var total = apical * qm + (1 - apical) * ql;
                var (vm, vl) = total > 1e-5f ? (v[i] * apical * qm / total, v[i] * (1 - apical) * ql / total) : (0f, 0f);
                if (n.Main >= 0) v[n.Main] = vm;
                if (n.Lateral >= 0) v[n.Lateral] = vl;
            }

            // 5. Grow: tips that got a whole segment's worth extend; side buds that got enough sprout.
            for (var i = 0; i < count && nodes.Count < MaxNodes - 40; i++)
            {
                var n = nodes[i];
                if (n.Removed) continue;
                var qm = n.Main >= 0 ? qSub[n.Main] : aQ[i];
                var ql = n.Lateral >= 0 ? qSub[n.Lateral] : lQ[i];
                var total = apical * qm + (1 - apical) * ql;
                if (total <= 1e-5f) continue;
                if (n.Main < 0)
                {
                    var share = v[i] * apical * qm / total;
                    if (share >= 1f && aQ[i] > 0.02f)
                        AddShoot(nodes, i, Math.Min((int)share, n.Order == 0 ? 5 : 4), rnd, def, segment, cycle, Gradient(shadow, n.Position, cell), height, lateral: false);
                }
                if (n.Lateral < 0 && !n.BudSpent && n.Cycle < cycle)
                {
                    var share = v[i] * (1 - apical) * ql / total;
                    if (share >= 1f && lQ[i] > 0.04f)
                    {
                        n.BudSpent = true;
                        AddShoot(nodes, i, Math.Min((int)share, 3), rnd, def, segment, cycle, Gradient(shadow, n.Position, cell), height, lateral: true);
                    }
                    else if (rnd.Chance(0.1f)) n.BudSpent = true;   // a bud that gets nothing year after year dies
                }
            }
        }

        Shed(skeleton, def, shadow, cell, height);
        var tallest = nodes.Where(n => !n.Removed).Max(n => n.Position.Y);
        if (tallest > 1e-3f)
        {
            var fit = height / tallest;   // exactly the asked height, whatever the last year's shoot reached
            foreach (var n in nodes) n.Position *= fit;
        }
        if (def.CrownLean != 0)
            foreach (var n in nodes)
            {
                float weight = Maths.SmoothStep(def.BranchStart * .7f, .85f, n.Position.Y / height);
                n.Position += Vector3.UnitX * (height * def.Reach * def.CrownLean * weight);
            }
        Thicken(skeleton, def);
        Axes(skeleton, def);
        return skeleton;
    }

    static (int x, int y, int z) Cell(Vector3 p, float cell) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));

    /// <summary>Which way the shade is thinnest from a point: where a shoot reaches for light.</summary>
    static Vector3 Gradient(Dictionary<(int, int, int), float> shadow, Vector3 at, float cell)
    {
        var c = Cell(at, cell);
        float S(int dx, int dy, int dz) => shadow.GetValueOrDefault((c.x + dx, c.y + dy, c.z + dz));
        var g = new Vector3(S(-1, 0, 0) - S(1, 0, 0), S(0, -1, 0) - S(0, 1, 0), S(0, 0, -1) - S(0, 0, 1));
        return g.LengthSquared() < 1e-6f ? Vector3.Zero : Vector3.Normalize(g);
    }

    /// <summary>1 inside the crown's outline, falling to 0 outside it, and 0 above the tree's height: the shape of the kind of tree.</summary>
    static float Envelope(TreeDefinition def, Vector3 p, float height)
    {
        if (p.Y > height * 1.02f) return 0;
        var u = Math.Clamp((p.Y / height - def.BranchStart * 0.6f) / MathF.Max(1 - def.BranchStart * 0.6f, 0.05f), 0, 1);
        var radius = height * def.Reach * def.Crown switch
        {
            TreeCrown.Conical => 1.1f * (1 - u * 0.92f),
            TreeCrown.Round => 0.35f + 0.65f * MathF.Sqrt(MathF.Max(0, 1 - (2 * u - 0.9f) * (2 * u - 0.9f))),
            TreeCrown.Columnar => 0.45f,
            TreeCrown.Umbrella => 0.3f + 0.8f * u,
            _ => 0.9f,
        };
        var d = MathF.Sqrt(p.X * p.X + p.Z * p.Z);
        // The trunk itself is always inside; the outline is soft.
        var ratio = d / MathF.Max(radius, 0.15f);
        return ratio <= 0.85f ? 1 : MathF.Max(0, 1 - (ratio - 0.85f) / 0.35f);
    }

    static Vector3 Leave(Vector3 tangent, float angle, float azimuth)
    {
        var n = Vector3.Normalize(Vector3.Cross(tangent, MathF.Abs(tangent.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var b = Vector3.Cross(tangent, n);
        return Vector3.Normalize(tangent * MathF.Cos(angle) + (n * MathF.Cos(azimuth) + b * MathF.Sin(azimuth)) * MathF.Sin(angle));
    }

    /// <summary>The way a side shoot would leave this node: about the branch angle off the branch, round it by the golden angle from the one before.</summary>
    static Vector3 LateralDirection(TreeDefinition def, TreeNode n, int index, RandomStream rnd, bool peek)
    {
        // A fixed pseudo-random per node, so asking twice (to judge the light, then to grow) gives the same direction.
        var h = (uint)(index * 2654435761u) ^ 0x85EBCA6Bu;
        var jitter = ((h >> 8) & 0xFFFF) / 65535f * 2 - 1;
        var jitter2 = ((h >> 4) & 0xFFFF) / 65535f * 2 - 1;
        // Scaffold branches spread out. Secondary forks use the recipe's child
        // angle and progressively less scatter as their twigs approach the tips.
        var spread = n.Order==0 ? def.BranchAngle : def.ChildAngle;
        var variance = def.BranchAngleVariance / (1 + .25f*n.Order);
        var angle = Math.Clamp(spread + jitter*variance, 1, 175) * MathF.PI / 180;
        var azimuth = index * 2.399963f + jitter2 * def.Twist * MathF.PI / 180;
        return Leave(n.Direction, angle, azimuth);
    }

    /// <summary>
    /// How steeply a branch may come to point down, as the sine of the angle. The sag is added at every segment, and nothing else ends it: a willow's hang straight down, as they should, but the
    /// boughs of a needle tree are stiff wood that dips a little and carries its twigs out level. Left to add up, a tall pine's folded over and hung down its trunk like the ribs of a broken umbrella.
    /// </summary>
    static float Dip(TreeDefinition def, int order) => order == 0 || def.Leaves != LeafKind.Spray ? 1 : order == 1 ? .2f : .34f;

    static Vector3 NoLower(Vector3 d, float dip)
    {
        if (d.Y >= -dip) return d;
        var level = new Vector3(d.X, 0, d.Z);
        var length = level.Length();
        return length < 1e-3f ? d : level / length * MathF.Sqrt(1 - dip * dip) - Vector3.UnitY * dip;
    }

    /// <summary>Adds a shoot of <paramref name="count"/> segments growing from a node: its direction wandering a little, reaching up for light, sagging under its weight.</summary>
    static void AddShoot(List<TreeNode> nodes, int from, int count, RandomStream rnd, TreeDefinition def, float segment, int cycle, Vector3? open, float height, bool lateral)
    {
        var parent = nodes[from];
        var d = parent.Direction;
        var order = parent.Order;
        var attach = from;
        if (lateral)
        {
            d = LateralDirection(def, parent, from, rnd, peek: false);
            order = parent.Order + 1;
        }
        var wander = MathF.Tan(def.TrunkBend * MathF.PI / 180);
        var dip = Dip(def, order);
        if (lateral) d = NoLower(d, dip);
        for (var k = 0; k < count; k++)
        {
            d += rnd.OnSphere() * wander;
            if (order == 0) d += Vector3.UnitY * 0.1f;                                         // the trunk straightens itself up
            else d += Vector3.UnitY * ((def.Upward * 0.28f) - def.Gravity * 0.22f * Math.Min(order, 3));
            if (open is { } toLight && toLight != Vector3.Zero) d += toLight * def.Phototropism * 0.35f;
            d = NoLower(Vector3.Normalize(d), dip);
            var node = new TreeNode { Parent = attach, Position = nodes[attach].Position + d * segment * rnd.Range(0.85f, 1.15f), Direction = d, Order = order, Cycle = cycle };
            nodes.Add(node);
            var index = nodes.Count - 1;
            if (k == 0 && lateral) nodes[attach].Lateral = index; else nodes[attach].Main = index;
            attach = index;
        }
    }

    /// <summary>Drops the branches that never got light, and low side branches on the trunk.</summary>
    static void Shed(TreeSkeleton skeleton, TreeDefinition def, Dictionary<(int, int, int), float> shadow, float cell, float height)
    {
        var nodes = skeleton.Nodes;
        var count = nodes.Count;
        // Light each node sat in, now the tree is done; a branch's average decides it.
        var sum = new float[count];
        var size = new int[count];
        float Shade(Vector3 at)
        {
            var c = Cell(at, cell);
            var s = 0f;
            for (var d = 1; d <= 3; d++)
                for (var dx = -1; dx <= 1; dx++)
                    for (var dz = -1; dz <= 1; dz++)
                        s += shadow.GetValueOrDefault((c.x + dx, c.y + d, c.z + dz)) * (dx == 0 && dz == 0 ? 1f : 0.35f) / d;
            return MathF.Exp(-s * 0.11f);
        }
        for (var i = count - 1; i >= 0; i--)
        {
            sum[i] += Shade(nodes[i].Position);
            size[i] += 1;
            if (nodes[i].Parent >= 0) { sum[nodes[i].Parent] += sum[i]; size[nodes[i].Parent] += size[i]; }
        }
        var threshold = def.Shedding * 0.45f;
        var clear = def.BranchStart * height * 0.85f;
        for (var i = 0; i < count; i++)
        {
            var n = nodes[i];
            if (n.Removed || n.Lateral < 0) continue;
            var shed = n.Order == 0 && n.Position.Y < clear
                || (size[n.Lateral] > 1 && sum[n.Lateral] / size[n.Lateral] < threshold);
            if (shed) Remove(nodes, n.Lateral);
        }
        // A lone twig of one node is nothing but a stub: drop those too.
        for (var i = 0; i < count; i++)
        {
            var n = nodes[i];
            if (n.Removed) continue;
            if (n.Main >= 0 && nodes[n.Main].Removed) n.Main = -1;
            if (n.Lateral >= 0 && nodes[n.Lateral].Removed) n.Lateral = -1;
        }
    }

    static void Remove(List<TreeNode> nodes, int root)
    {
        var stack = new Stack<int>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var i = stack.Pop();
            var n = nodes[i];
            n.Removed = true;
            if (n.Main >= 0) stack.Push(n.Main);
            if (n.Lateral >= 0) stack.Push(n.Lateral);
        }
    }

    /// <summary>Thickness by the pipe model: a branch is as thick as the branches it carries together; scaled so the trunk has the asked radius.</summary>
    static void Thicken(TreeSkeleton skeleton, TreeDefinition def)
    {
        var nodes = skeleton.Nodes;
        var r = new float[nodes.Count];
        const float Exponent = 2.4f;
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var n = nodes[i];
            if (n.Removed) continue;
            var sum = 0f;
            if (n.Main >= 0 && !nodes[n.Main].Removed) sum += MathF.Pow(r[n.Main], Exponent);
            if (n.Lateral >= 0 && !nodes[n.Lateral].Removed) sum += MathF.Pow(r[n.Lateral], Exponent);
            r[i] = sum > 0 ? MathF.Pow(sum, 1 / Exponent) : 1f;
        }
        var scale = MathF.Max(def.TrunkRadius, 0.005f) / MathF.Max(r[0], 1e-3f);
        // A tip is a thin twig however big the tree: no thicker than a hand's width grown, no thinner than a stalk.
        var tip = Math.Clamp(scale, 0.004f, 0.03f);
        var taper = Math.Clamp(def.TrunkTaper, 0.02f, 1f);
        var trunkLength = 0f;
        for (var i = 0; i >= 0 && i < nodes.Count; i = nodes[i].Main) { trunkLength = nodes[i].Position.Y; if (nodes[i].Main < 0) break; }
        for (var i = 0; i < nodes.Count; i++)
            if (!nodes[i].Removed) nodes[i].Radius = MathF.Max(r[i] * scale, tip);
        // The trunk narrows at least as much as asked towards its top.
        for (var i = 0; i >= 0; i = nodes[i].Main)
        {
            var share = trunkLength > 0 ? nodes[i].Position.Y / trunkLength : 0;
            nodes[i].Radius = MathF.Max(nodes[i].Radius, MathF.Max(def.TrunkRadius, 0.005f) * Maths.Lerp(1, taper, share));
            if (nodes[i].Main < 0) break;
        }
    }

    /// <summary>Works out each node's branch, how far along it and its place in the sway hierarchy (see <see cref="TreeNode.Hierarchy"/>).</summary>
    static void Axes(TreeSkeleton skeleton, TreeDefinition def)
    {
        var nodes = skeleton.Nodes;
        var axis = 0;
        void Walk(int start, int parentNode)
        {
            // One branch: this run of nodes joined by Main, which begins at start (its first node) and hangs off parentNode.
            var run = new List<int>();
            for (var i = start; i >= 0 && !nodes[i].Removed; i = nodes[i].Main) run.Add(i);
            if (run.Count == 0) return;
            var id = ++axis;
            var length = 0f;
            var previous = parentNode >= 0 ? nodes[parentNode].Position : nodes[run[0]].Position;
            foreach (var i in run) { length += Vector3.Distance(previous, nodes[i].Position); previous = nodes[i].Position; }
            // The branch turns about the point where it leaves its parent, carried there by the parent's own motion.
            var frame = parentNode < 0
                ? TreeSwayFrame.Trunk
                : nodes[parentNode].Frame.Child(nodes[parentNode].Position, nodes[parentNode].AxisLength > 1e-4f ? nodes[parentNode].Along / nodes[parentNode].AxisLength : 1, Hash01(id * 7919 + 13));
            var along = 0f;
            previous = parentNode >= 0 ? nodes[parentNode].Position : nodes[run[0]].Position;
            foreach (var i in run)
            {
                var n = nodes[i];
                along += Vector3.Distance(previous, n.Position);
                previous = n.Position;
                n.Axis = id;
                n.Along = along;
                n.AxisLength = length;
                n.Frame = frame;
                n.Hierarchy = frame.At(length > 1e-4f ? along / length : 1);
            }
            foreach (var i in run)
                if (nodes[i].Lateral >= 0 && !nodes[nodes[i].Lateral].Removed) Walk(nodes[i].Lateral, i);
        }
        Walk(0, -1);
    }

    static float Hash01(int x)
    {
        var h = (uint)x * 2654435761u;
        h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
        return (h & 0xFFFFFF) / (float)0x1000000;
    }
}
