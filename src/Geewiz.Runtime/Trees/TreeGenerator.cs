using System.Numerics;

namespace Geewiz;

/// <summary>One level of detail of a grown tree: its bark and its leaves (a tree with no leaves has no leaf mesh).</summary>
public sealed record TreeLod(Mesh Bark, Mesh? Leaves)
{
    public int Triangles => Bark.TriangleCount + (Leaves?.TriangleCount ?? 0);
}

/// <summary>A tree grown from a <see cref="TreeDefinition"/> and a seed: meshes at three levels of detail and the materials to draw them with.</summary>
public sealed class GeneratedTree
{
    public required TreeLod[] Lods { get; init; }

    /// <summary>The bark's and the leaves' shader settings: the definition's, with the shader's Height set to this tree's so the tops sway most.</summary>
    public required ShaderLayer BarkMaterial { get; init; }
    public required ShaderLayer LeafMaterial { get; init; }

    /// <summary>The box round the full tree.</summary>
    public BoundingBox Bounds { get; init; }

    public int Seed { get; init; }

    /// <summary>Whether its leaves are sprays of needles.</summary>
    public bool Needles { get; init; }

    /// <summary>How far from the camera, in metres, the tree is drawn as a <see cref="Billboard"/> instead of meshes (0: never).</summary>
    public float BillboardDistance { get; init; }

    /// <summary>Where the hand-over to the billboard starts and ends: the cards are drawn from <see cref="BillboardFrom"/>, the meshes until <see cref="BillboardTo"/>, and across the gap each fades as the other comes in.</summary>
    public float BillboardFrom { get; init; }
    public float BillboardTo { get; init; }

    /// <summary>The tree as a few cards for great distances: drawn the first time it is asked for (null when <see cref="BillboardDistance"/> is 0).</summary>
    /// <summary>Pictures each way for a far tree that is right from every side, and how wide each is. See <see cref="TreeDefinition.BillboardViews"/>.</summary>
    public int BillboardViews { get; init; }
    public int BillboardPixels { get; init; } = 160;

    public TreeBillboard? Billboard => BillboardDistance > 0 ? _billboard ??= TreeBillboard.Bake(this) : null;
    TreeBillboard? _billboard;
}

/// <summary>
/// Grows trees: a trunk bends up as a tube, branches leave it at angles that fit the kind of tree and grow branches of their own, and the last generation
/// carries the leaves. Every branch draws its random numbers from a stream of its own (made from the seed and the branch's place in the tree), so the same seed
/// always grows the same tree, and the simpler levels of detail keep exactly the trunk and branches of the full one, just without its finest twigs.
/// </summary>
public static class TreeGenerator
{
    /// <summary>The full tree and two simpler ones for distance.</summary>
    public const int LodCount = 3;

    public static GeneratedTree Generate(TreeDefinition definition, int seed)
    {
        var lods = new TreeLod[LodCount];
        // A grown tree is grown once and every level of detail is built from the same skeleton (the finer levels leave the thin branches out).
        var skeleton = definition.Method == TreeMethod.Growth ? TreeGrowth.Grow(definition, seed) : null;
        for (var i = 0; i < LodCount; i++) lods[i] = new Grower(definition, seed, i, skeleton).Grow();
        // The bark casts its shadow a level simpler: the same branches but for the thinnest twigs, whose shadow is lost in the leaves' (a tree without leaves keeps them).
        if (lods[0].Leaves is not null) lods[0].Bark.ShadowProxy = lods[1].Bark;
        var height = MathF.Max(definition.Height, 0.1f);
        // The hand-over to the billboard: centred on its distance (at least a little past the last mesh level), as wide as asked but not reaching back past that level.
        var far = MathF.Max(definition.BillboardDistance, definition.LodDistance2 + 10);
        var width = Math.Clamp(definition.BillboardFade, 0, 2 * (far - definition.LodDistance2));
        var (fadeFrom, fadeTo) = definition.BillboardDistance > 0 ? (far - width / 2, far + width / 2) : (0f, 0f);
        ShaderLayer Material(ShaderLayer source, BoundingBox? crown = null)
        {
            var copy = new ShaderLayer { Shader = source.Shader, Properties = new(source.Properties), Textures = new(source.Textures) };
            copy.Properties["Height"] = [height];
            copy.Properties["Pivot"] = [0f];
            if (source.Shader is "Bark" or "Leaves")
            {
                // The wind's hierarchy is the tree's, not the material's: bark and leaves get the same numbers, so the leaves stay on the branches that carry them.
                copy.Properties["TrunkFlex"] = [TrunkFlex(definition.TrunkStiffness)];
                copy.Properties["BranchFlex"] = [BranchFlex(definition.BranchSway)];
                if (source.Shader == "Leaves") copy.Properties["Flutter"] = [Math.Clamp(definition.LeafFlutter, 0, 3) * 0.5f];
            }
            if (fadeTo > fadeFrom && source.Shader is "Bark" or "Leaves") { copy.Properties["FadeFrom"] = [fadeFrom]; copy.Properties["FadeTo"] = [fadeTo]; }   // the meshes fade out across the hand-over
            if (crown is { } box && source.Shader == "Leaves")
            {
                // Keep artist-supplied cards. Generate a fallback for untextured recipes.
                if ((definition.Leaves is LeafKind.Cluster or LeafKind.Spray) && string.IsNullOrWhiteSpace(copy.Textures.GetValueOrDefault("Cutout"))) copy.Textures["Cutout"] = LeafTextures.Ensure(definition.Leaves);
                // Where the crown is and how far it reaches, so the leaves shader can darken the inside and lighten the outside.
                var (centre, half) = (box.Center, box.Size * 0.5f);
                copy.Properties["Crown"] = [centre.X, centre.Y, centre.Z, 0f];
                copy.Properties["CrownSize"] = [MathF.Max(half.X, 0.1f), MathF.Max(half.Y, 0.1f), MathF.Max(half.Z, 0.1f), 0f];
            }
            return copy;
        }
        return new GeneratedTree
        {
            Lods = lods, Seed = seed, Needles = definition.Leaves == LeafKind.Spray, BillboardViews = definition.BillboardViews, BillboardPixels = definition.BillboardPixels, BillboardDistance = definition.BillboardDistance, BillboardFrom = fadeFrom, BillboardTo = fadeTo, BarkMaterial = Material(definition.Bark), LeafMaterial = Material(definition.Leaf, lods[0].Leaves?.Bounds),
            Bounds = lods[0].Leaves is { } leaves ? Union(lods[0].Bark.Bounds, leaves.Bounds) : lods[0].Bark.Bounds,
        };
    }

    /// <summary>How far the top of the trunk moves, in metres for each metre of height, at a wind strength of 1 (what the Bark and Leaves shaders' TrunkFlex is).</summary>
    public static float TrunkFlex(float stiffness)
    {
        var give = 1 - Math.Clamp(stiffness, 0, 1);
        return 0.004f + 0.16f * give * give;
    }

    /// <summary>How far a branch turns about its pivot, in radians at a wind strength of 1 (what the Bark and Leaves shaders' BranchFlex is).</summary>
    public static float BranchFlex(float sway) => Math.Clamp(sway, 0, 3) * 0.22f;

    static BoundingBox Union(BoundingBox a, BoundingBox b) => new(Vector3.Min(a.Min, b.Min), Vector3.Max(a.Max, b.Max));

    // Deterministic mixing (HashCode is different every run, so it can't make a tree the same every time).
    static ulong Mix(ulong a, ulong b)
    {
        var z = a * 0x9E3779B97F4A7C15UL + b + 0x632BE59BD9B4E019UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    sealed class Grower
    {
        readonly TreeDefinition _def;
        readonly int _seed, _lod, _maxLevel, _barkLevel, _sides;
        // The leaves of the simpler levels are some of the full tree's own, where they are there, each grown to cover for the ones left out: so the crown keeps its shape and its gaps as levels change.
        readonly float _share, _cover;
        // The full tree's cards as they cast shadows: flat, as the fold of a card does not show in one.
        readonly MeshBuilder _flat = new();
        readonly float _segment, _height;
        readonly MeshBuilder _bark = new(), _leaves = new();
        readonly Vector3 _crownCentre;
        const float SoftNormals = 0.7f, SoftCards = 0.62f;
        int _leafId;

        readonly TreeSkeleton? _skeleton;

        public Grower(TreeDefinition def, int seed, int lod, TreeSkeleton? skeleton = null)
        {
            (_def, _seed, _lod, _skeleton) = (def, seed, lod, skeleton);
            _height = MathF.Max(def.Height, 0.1f);
            // Each simpler level drops a generation of branches (but never the first), takes sides off the tubes and makes the steps longer.
            var levels = Math.Clamp(def.Levels, 0, 3);
            _maxLevel = levels;
            _barkLevel = levels == 0 ? 0 : Math.Max(1, levels - lod);
            _share = lod switch { 0 => 1, 1 => 0.62f, _ => 0.4f };
            _cover = lod switch { 0 => 1, 1 => 1.25f, _ => 1.53f };
            _sides = Math.Max(lod == 0 ? 3 : 4, def.Sides >> lod);
            _segment = MathF.Max(def.SegmentLength, 0.1f);
            _crownCentre = new Vector3(0, _height * 0.65f, 0);
        }

        RandomStream Stream(int id, int salt = 0) => new(Mix(Mix((ulong)(uint)_seed, (ulong)(uint)id), (ulong)salt));

        public TreeLod Grow()
        {
            if (_skeleton is not null) return GrowFromSkeleton(_skeleton);
            var rnd = Stream(0, 7);
            var lean = MathF.Tan(_def.TrunkLean * MathF.PI / 180);
            var lean2 = rnd.InsideCircle();
            var up = Vector3.Normalize(new Vector3(lean2.X * lean, 1, lean2.Y * lean));
            var trunkRadius = MathF.Max(_def.TrunkRadius, 0.005f);
            Branch(Vector3.Zero, up, _height, trunkRadius, MathF.Max(trunkRadius * _def.TrunkTaper, 0.004f), 0, 1, rnd.Range(0, MathF.Tau), TreeSwayFrame.Trunk);
            return Done();
        }

        // ---------------------------------------------------------------- from a grown skeleton

        TreeLod GrowFromSkeleton(TreeSkeleton skeleton)
        {
            var nodes = skeleton.Nodes;
            // Each simpler level leaves out the thin branches (and the sides of the tubes).
            var minRadius = _lod switch { 0 => 0f, 1 => 0.02f, _ => 0.045f } * MathF.Max(1, _height / 8);
            bool Keep(int i) => i >= 0 && !nodes[i].Removed && (nodes[i].Order == 0 || nodes[i].Radius >= minRadius);
            Branches(skeleton, Keep);

            // Leaves on the tips of the twigs, those too thin to draw at this level as well: a few segments back from each end, spread over them.
            bool Alive(int i) => i >= 0 && !nodes[i].Removed;
            var tips = new List<int>();
            for (var i = 0; i < nodes.Count; i++)
                if (Alive(i) && i > 0 && !Alive(nodes[i].Main) && nodes[i].Cycle >= 0) tips.Add(i);   // (the trunk's own tip too, or it stands out of the crown as a bare stick)
            if (_def.Leaves != LeafKind.None && tips.Count > 0)
            {
                var perTip = (float)_def.Foliage / tips.Count;
                var rnd = Stream(0, 23);
                foreach (var tip in tips)
                {
                    // The twig: this tip and a few nodes back along its branch.
                    var chain = new List<Vector3>();
                    var chainNodes = new List<int>();
                    for (var i = tip; i >= 0 && chain.Count < 4; i = nodes[i].Parent)
                    {
                        chain.Add(nodes[i].Position);
                        chainNodes.Add(i);
                        if (nodes[i].Order == 0 && nodes[tip].Order != 0) break;
                    }
                    chain.Reverse();
                    chainNodes.Reverse();
                    if (chain.Count < 2) { chain.Insert(0, nodes[tip].Position - nodes[tip].Direction * 0.3f); chainNodes.Insert(0, tip); }
                    var count = (int)perTip + (rnd.Chance(perTip - (int)perTip) ? 1 : 0);
                    if (count <= 0) continue;
                    // Each leaf rides on the node of the twig nearest where it grows (carried rigidly by it, so it moves exactly as the twig does there).
                    var points = chain.ToArray();
                    TreeSwayData Sway(float s) => nodes[chainNodes[NearestPoint(points, s)]].Hierarchy;
                    Leafy(points, 1, tip * 7 + 1, Sway, nodes[tip].Frame, nodes[tip].AxisLength > 1e-4f ? nodes[tip].Along / nodes[tip].AxisLength : 1, count);
                }
                default(TreeSwayData).Apply(_leaves);
            }
            return Done();
        }

        TreeLod Done()
        {
            var bark = _bark.ToMesh("Tree bark");
            if (_lod == 1) _leaves.SortDownwards();     // (what the sun draws of the crown: the full tree's flat cards, and this level's)
            _flat.SortDownwards();
            var leaves = _leaves.VertexCount > 0 ? _leaves.ToMesh("Tree leaves") : null;
            if (leaves is not null && _flat.VertexCount > 0) leaves.ShadowProxy = _flat.ToMesh("Tree leaves' shadow");
            return new TreeLod(bark, leaves);
        }

        /// <summary>How many sides a branch gets: the trunk all of them, others fewer the thinner they are beside it.</summary>
        int SidesOf(float radius, int order) => order == 0 ? _sides : Math.Clamp((int)MathF.Ceiling(_sides * MathF.Sqrt(radius / MathF.Max(_def.TrunkRadius, 0.005f)) * 0.9f), 3, _sides);

        /// <summary>The outline a branch's tube has. A trunk with sides enough isn't quite round: it is fluted where its great roots run up into it.</summary>
        Vector2[] Outline(int sides, bool trunk)
        {
            var lobed = trunk && _def.Levels > 0 && _def.Sides >= 9;
            var turn = Stream(0, 41).Range(0, MathF.Tau);
            return [.. Enumerable.Range(0, sides).Select(k =>
            {
                var a = MathF.Tau * k / sides;
                var r = lobed ? 1 + 0.055f * MathF.Cos(3 * a + turn) + 0.035f * MathF.Cos(5 * a - turn * 2) : 1;
                return new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
            })];
        }

        bool LeftOut(int id, int k) => _share < 1 && (Mix(Mix((ulong)(uint)_seed, (ulong)(uint)id), (ulong)(uint)(k + 77)) >> 40) / (float)(1 << 24) >= _share;

        /// <summary>The bark: every branch is one tube, from where it joins the branch it grew from to its tip.</summary>
        void Branches(TreeSkeleton skeleton, Func<int, bool> keep)
        {
            var nodes = skeleton.Nodes;
            for (var start = 0; start < nodes.Count; start++)
            {
                var n = nodes[start];
                // A branch starts at the root, or at a side shoot's first node (the parent's Lateral points at it).
                var isStart = start == 0 || (n.Parent >= 0 && nodes[n.Parent].Lateral == start);
                if (!isStart || !keep(start)) continue;
                var run = new List<int>();
                for (var i = start; keep(i); i = nodes[i].Main) run.Add(i);
                var points = new List<Vector3>();
                var radii = new List<float>();
                var data = new List<TreeSwayData>();
                if (n.Parent >= 0)
                {
                    // The branch's foot is where it leaves its parent: there it is the pivot, and moves only as its parent carries it.
                    points.Add(nodes[n.Parent].Position);
                    radii.Add(nodes[run[0]].Radius * 1.05f);
                    data.Add(nodes[run[0]].Frame.At(0));
                }
                foreach (var i in run) { points.Add(nodes[i].Position); radii.Add(nodes[i].Radius); data.Add(nodes[i].Hierarchy); }
                if (points.Count < 2) continue;
                var cumulative = new float[points.Count];
                for (var i = 1; i < points.Count; i++) cumulative[i] = cumulative[i - 1] + Vector3.Distance(points[i - 1], points[i]);
                var total = MathF.Max(cumulative[^1], 1e-4f);
                (int Index, float Blend) Find(float t)
                {
                    var d = t * total;
                    var i = 1;
                    while (i < points.Count - 1 && cumulative[i] < d) i++;
                    var span = MathF.Max(cumulative[i] - cumulative[i - 1], 1e-5f);
                    return (i, Math.Clamp((d - cumulative[i - 1]) / span, 0, 1));
                }
                float Radius(float t)
                {
                    var (i, b) = Find(t);
                    var r = Maths.Lerp(radii[i - 1], radii[i], b);
                    return n.Order == 0 && start == 0 ? r * (1 + _def.Flare * MathF.Exp(-t * 14)) : r;
                }
                TreeSwayData Data(float t)
                {
                    var (i, b) = Find(t);
                    return TreeSwayData.Lerp(data[i - 1], data[i], b);
                }
                var profile = Outline(SidesOf(radii[0], n.Order), n.Order == 0);
                _bark.Sweep(profile, PathFrames.Build(points), closedProfile: true, metresPerV: MathF.Max(radii[0] * 6, 0.5f), scale: Radius, data: t => Data(t).Data, anchors: t => { var d = Data(t); return (d.Anchor1, d.Anchor2); });
            }
            default(TreeSwayData).Apply(_bark);
        }

        /// <summary>Grows one branch (the trunk is level 0): a bent path, its tube, then its children, or its leaves if it is a last generation.</summary>
        void Branch(Vector3 origin, Vector3 direction, float length, float radiusStart, float radiusEnd, int level, int id, float turn, TreeSwayFrame frame)
        {
            var rnd = Stream(id);
            var steps = Math.Clamp((int)MathF.Ceiling(length / _segment), level == 0 ? 3 : 2, 48);
            var points = new Vector3[steps + 1];
            points[0] = origin;
            var d = direction;
            var bend = MathF.Tan((level == 0 ? _def.TrunkBend : _def.TrunkBend * 1.6f) * MathF.PI / 180);
            for (var i = 1; i <= steps; i++)
            {
                var t = (float)i / steps;
                d += rnd.OnSphere() * bend;
                if (level == 0) d += Vector3.UnitY * 0.12f;                               // the trunk straightens itself up
                else d += Vector3.UnitY * ((_def.Upward - _def.Gravity * t) * 0.22f);      // branches sag towards their tips, or reach for the light
                d = Vector3.Normalize(d);
                points[i] = points[i - 1] + d * (length / steps);
            }

            // The tube. Its radius thins along the branch; the trunk flares at the foot.
            float Radius(float t)
            {
                var r = radiusStart + (radiusEnd - radiusStart) * MathF.Pow(t, 0.85f);
                return level == 0 ? r * (1 + _def.Flare * MathF.Exp(-t * 14)) : r;
            }
            // Every vertex knows its place in the sway hierarchy: this branch's pivot and how far along it is, and what carries it. (A simpler level: the same path in longer steps.)
            var path = _lod == 0 ? points : [.. points.Where((_, i) => i % (1 + _lod) == 0 || i == steps)];
            if (level <= _barkLevel) _bark.Sweep(Outline(SidesOf(radiusStart, level), level == 0), PathFrames.Build(path), closedProfile: true, metresPerV: MathF.Max(radiusStart * 6, 0.5f), scale: Radius,
                data: t => frame.At(t).Data, anchors: t => { var d = frame.At(t); return (d.Anchor1, d.Anchor2); });
            default(TreeSwayData).Apply(_bark);

            if (level < _maxLevel)
            {
                var count = level == 0 ? _def.Branches : _def.ChildBranches;
                var start = level == 0 ? _def.BranchStart : 0.25f;
                var end = level == 0 ? _def.BranchEnd : 0.95f;
                for (var j = 0; j < count; j++)
                {
                    var childRandom = Stream(id * 31 + j + 1, 3);
                    // Evenly up the branch, each a little off its place; the first of the trunk's are lowest.
                    var s = Math.Clamp(start + (end - start) * ((j + childRandom.Range(0.1f, 0.9f)) / count), 0, 1);
                    var (at, tangent) = Along(points, s);
                    var crown = level == 0 ? CrownScale((s - start) / MathF.Max(end - start, 1e-3f), childRandom) : 1;
                    var childLength = level == 0
                        ? _height * _def.BranchLength * crown
                        : length * _def.ChildLength * childRandom.Range(0.8f, 1.2f);
                    if (childLength < 0.05f) continue;
                    var angle = (level == 0 ? _def.BranchAngle : _def.ChildAngle) + childRandom.Range(-1, 1) * _def.BranchAngleVariance;
                    var azimuth = turn + j * 2.399963f + childRandom.Range(-1, 1) * _def.Twist * MathF.PI / 180; // the golden angle between neighbours
                    var childDirection = Leave(tangent, angle * MathF.PI / 180, azimuth);
                    var r0 = Radius(s) * (level == 0 ? _def.BranchRadius : _def.ChildRadius);
                    var childId = id * 31 + j + 1;
                    Branch(at, childDirection, childLength, MathF.Max(r0, 0.01f), MathF.Max(r0 * 0.22f, 0.004f), level + 1, childId, azimuth + 1.3f, frame.Child(at, s, TreeSwayFrame.PhaseOf(childId)));
                }
            }
            if (level == _maxLevel && _def.Leaves != LeafKind.None)
            {
                Leafy(points, level, id, frame.At, frame, 1);
                default(TreeSwayData).Apply(_leaves);
            }
        }

        /// <summary>How long a trunk branch is at a place up the crown (0 the first branch, 1 the last), as a share of the full length.</summary>
        float CrownScale(float h, RandomStream rnd) => _def.Crown switch
        {
            TreeCrown.Conical => 1.05f - 0.97f * h,
            TreeCrown.Round => 0.3f + 0.8f * MathF.Sqrt(MathF.Max(0, 1 - (2 * h - 1) * (2 * h - 1))),
            TreeCrown.Columnar => 0.4f + 0.12f * MathF.Sin(h * 6),
            TreeCrown.Umbrella => 0.3f + 0.75f * h,
            _ => rnd.Range(0.35f, 1.1f),
        };

        /// <summary>Which of a path's points is nearest the place a share of the way along it (by length).</summary>
        static int NearestPoint(Vector3[] points, float s)
        {
            var total = 0f;
            for (var i = 1; i < points.Length; i++) total += Vector3.Distance(points[i - 1], points[i]);
            var (target, run, best, bestDistance) = (s * total, 0f, 0, float.MaxValue);
            for (var i = 0; i < points.Length; i++)
            {
                if (i > 0) run += Vector3.Distance(points[i - 1], points[i]);
                if (MathF.Abs(run - target) < bestDistance) (best, bestDistance) = (i, MathF.Abs(run - target));
            }
            return best;
        }

        /// <summary>The point a share of the way along a path (by length), and which way the path runs there.</summary>
        static (Vector3 Point, Vector3 Tangent) Along(Vector3[] points, float s)
        {
            var total = 0f;
            for (var i = 1; i < points.Length; i++) total += Vector3.Distance(points[i - 1], points[i]);
            var target = s * total;
            for (var i = 1; i < points.Length; i++)
            {
                var segment = Vector3.Distance(points[i - 1], points[i]);
                if (target <= segment || i == points.Length - 1)
                {
                    var f = segment > 1e-6f ? Math.Clamp(target / segment, 0, 1) : 0;
                    return (Vector3.Lerp(points[i - 1], points[i], f), Maths.Normalize(points[i] - points[i - 1]));
                }
                target -= segment;
            }
            return (points[^1], Vector3.UnitY);
        }

        /// <summary>A direction <paramref name="angle"/> away from <paramref name="tangent"/>, turned <paramref name="azimuth"/> round it.</summary>
        static Vector3 Leave(Vector3 tangent, float angle, float azimuth)
        {
            var n = Vector3.Cross(tangent, MathF.Abs(tangent.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            n = Vector3.Normalize(n);
            var b = Vector3.Cross(tangent, n);
            return Vector3.Normalize(tangent * MathF.Cos(angle) + (n * MathF.Cos(azimuth) + b * MathF.Sin(azimuth)) * MathF.Sin(angle));
        }

        // ---------------------------------------------------------------- leaves

        /// <summary>The leaves of one branch. <paramref name="sway"/> gives the place in the sway hierarchy of a point a share of the way along the branch (each leaf takes that of
        /// where it grows, so it rides on its branch); fronds instead each become a branch of their own leaving <paramref name="carrier"/> at <paramref name="carrierShare"/>.</summary>
        void Leafy(Vector3[] points, int level, int id, Func<float, TreeSwayData> sway, TreeSwayFrame carrier, float carrierShare, int countOverride = -1)
        {
            var rnd = Stream(id, 11);
            var count = _def.Leaves == LeafKind.Frond
                ? (level == 0 ? _def.LeavesPerBranch : 0)
                : Math.Clamp(_def.LeavesPerBranch, 2, 45);
            if (countOverride >= 0) count = countOverride;
            var size = _def.LeafSize * (_def.Leaves == LeafKind.Frond ? 1 : _cover);   // (fronds keep their number)
            if (_def.Leaves == LeafKind.Frond) { Fronds(points[^1], count, size, rnd, carrier, carrierShare, id); return; }
            if (_def.Leaves is LeafKind.Cluster or LeafKind.Spray)
            {
                for (var k = 0; k < count; k++)
                {
                    var s = 0.25f + 0.75f * ((k + rnd.Range(0.05f, 0.95f)) / MathF.Max(count, 1));
                    var (at, tangent) = Along(points, s);
                    sway(s).Apply(_leaves);
                    var (forward, side) = Held(at, tangent, k, k == count - 1, rnd, Vector3.Normalize(tangent * 0.45f + rnd.OnSphere() * 0.9f + Vector3.UnitY * 0.15f));
                    // (Sprays get shorter up a spire, so that it ends in a point.)
                    var spire = _skeleton is null && _def.Crown == TreeCrown.Conical ? Maths.Lerp(1, 0.38f, Math.Clamp((at.Y / _height - 0.55f) / 0.45f, 0, 1)) : 1;
                    var (off, large, fold) = (rnd.OnSphere() * 0.04f, size * spire * rnd.Range(0.8f, 1.2f), rnd.Range(0.08f, 0.26f));
                    if (LeftOut(id, k)) { NextLeaf(); continue; }
                    Card(at + off - forward * (large * (1 - 1 / _cover) * 0.5f), forward, side, large, fold);   // (grown about its middle)
                }
                return;
            }
            for (var k = 0; k < count; k++)
            {
                var s = 0.2f + 0.8f * ((k + rnd.Range(0.05f, 0.95f)) / MathF.Max(count, 1));
                var (at, tangent) = Along(points, s);
                sway(s).Apply(_leaves);
                var (forward, side) = Held(at, tangent, k, k == count - 1, rnd, Vector3.Normalize(tangent * 0.5f + rnd.OnSphere() * 0.85f));
                var length = size * rnd.Range(0.75f, 1.25f);
                var position = at + rnd.OnSphere() * 0.05f - forward * (length * (1 - 1 / _cover) * 0.5f);
                if (LeftOut(id, k)) { if (_def.Leaves == LeafKind.Tuft) _leafId += 2; NextLeaf(); continue; }
                if (_def.Leaves == LeafKind.Tuft)
                    for (var arm = 0; arm < 3; arm++)
                    {
                        var turn = Quaternion.CreateFromAxisAngle(forward, arm * MathF.PI / 3);
                        Kite(position, forward, Vector3.Transform(side, turn), length, length * 0.5f);
                    }
                else if (_lod == 0) CurvedLeaf(position, forward, side, length, length * 0.62f);
                else Kite(position, forward, side, length, length * 0.62f);
            }
        }

        int NextLeaf() => _leafId++ % 4000;

        /// <summary>
        /// Which way a leaf (or card of them) points and lies. A plant turns its leaves to the light: on top of the crown they lie near level, at its sides they tilt outwards, and no two
        /// quite alike (measured broadleaf trees hold most of theirs well short of upright). They leave the twig to one side and then the other, the last one onwards, so that each has
        /// its own place in the light instead of standing in its neighbour's. <paramref name="anyWay"/> is how it would point if nothing turned it.
        /// </summary>
        (Vector3 Forward, Vector3 Side) Held(Vector3 at, Vector3 tangent, int number, bool last, RandomStream rnd, Vector3 anyWay)
        {
            var facing = Math.Clamp(_def.LeafFacing, 0, 1);
            var loose = rnd.OnSphere();
            if (facing <= 0) return (anyWay, Vector3.Normalize(Vector3.Cross(anyWay, loose)));
            var spread = MathF.Max(_height * (_skeleton is null ? _def.BranchLength : _def.Reach), 0.1f);
            var outwards = new Vector3(at.X, 0, at.Z) / spread;
            if (outwards.Length() > 1) outwards = Vector3.Normalize(outwards);
            var normal = Vector3.Normalize(Vector3.Lerp(loose, Vector3.Normalize(Vector3.UnitY + outwards * 1.1f) + loose * 0.38f, facing));
            // Along the twig as it lies in the leaf's own plane; a twig that points at the light carries its leaves round it, each a golden angle on from the last.
            var along = tangent - normal * Vector3.Dot(tangent, normal);
            var flat = along.Length();
            var turn = last ? rnd.Range(-0.25f, 0.25f) : ((number & 1) == 0 ? 1 : -1) * rnd.Range(0.55f, 1.15f);
            if (flat < 0.35f)
            {
                along = Vector3.Cross(normal, MathF.Abs(normal.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ);
                turn = number * 2.39996f + rnd.Range(-0.3f, 0.3f);
            }
            var forward = Vector3.Transform(Vector3.Normalize(along), Quaternion.CreateFromAxisAngle(normal, turn));
            // Weight: the far end sinks, and on a weeping tree hangs.
            forward = Vector3.Normalize(forward - Vector3.UnitY * (Math.Clamp(_def.LeafDroop, 0, 1) * rnd.Range(1.2f, 2.4f)));
            forward = Vector3.Normalize(Vector3.Lerp(anyWay, forward, MathF.Sqrt(facing)));
            var side = Vector3.Cross(forward, normal);
            return (forward, side.LengthSquared() > 1e-4f ? Vector3.Normalize(side) : Vector3.Normalize(Vector3.Cross(forward, loose)));
        }

        /// <summary>
        /// A card of leaves: a quad standing from <paramref name="at"/> along <paramref name="forward"/>, its picture's twig growing out of the foot, bending a little under its
        /// weight. Up close its two halves fall away from the twig (<paramref name="fold"/> of its size at the edges), so it isn't one flat sheet. Normals lean to the crown's
        /// outside as for leaves, so a crown of cards lights as one soft mass.
        /// </summary>
        void Card(Vector3 at, Vector3 forward, Vector3 side, float size, float fold = 0)
        {
            var normal = Vector3.Normalize(Vector3.Cross(side, forward));
            if (_lod == 0 && fold > 0) { Folded(at, forward, side, normal, size, fold); return; }
            var id = NextLeaf();
            var half = side * (size * 0.5f);
            var tip = at + forward * size - Vector3.UnitY * (size * 0.12f);
            Vector3[] corners = [at - half * 0.35f, at + half * 0.35f, tip + half, tip - half];
            (float U, float T)[] coordinates = [(0, 0), (1, 0), (1, 1), (0, 1)];
            var indices = new int[4];
            for (var i = 0; i < 4; i++)
            {
                var radial = Maths.Normalize(corners[i] - _crownCentre);
                var n = Maths.Normalize(Vector3.Lerp(normal * (Vector3.Dot(normal, radial) < 0 ? -1 : 1), radial, SoftCards));
                indices[i] = _leaves.AddVertex(corners[i], n, new Vector2(coordinates[i].U, LeafV(id, coordinates[i].T)));
            }
            _leaves.AddTriangle(indices[0], indices[1], indices[2]);
            _leaves.AddTriangle(indices[0], indices[2], indices[3]);
        }

        void Folded(Vector3 at, Vector3 forward, Vector3 side, Vector3 normal, float size, float fold)
        {
            var id = NextLeaf();
            var half = side * (size * 0.5f);
            var tip = at + forward * size - Vector3.UnitY * (size * 0.12f);
            var fall = (normal.Y >= 0 ? normal : -normal) * (-size * fold);
            Span<int> indices = stackalloc int[6];
            for (var i = 0; i < 6; i++)
            {
                var (across, end) = (i % 3 - 1, i / 3);           // left, middle, right, at the foot and then at the tip
                var p = end == 0 ? at + half * (0.35f * across) + fall * (0.35f * MathF.Abs(across)) : tip + half * across + fall * MathF.Abs(across);
                var facing = Vector3.Normalize(normal + side * (normal.Y >= 0 ? 1 : -1) * (2 * fold * across));
                var radial = Maths.Normalize(p - _crownCentre);
                var n = Maths.Normalize(Vector3.Lerp(facing * (Vector3.Dot(facing, radial) < 0 ? -1 : 1), radial, SoftCards));
                indices[i] = _leaves.AddVertex(p, n, new Vector2(0.5f + 0.5f * across, LeafV(id, end)));
            }
            for (var k = 0; k < 2; k++)
            {
                _leaves.AddTriangle(indices[k], indices[k + 1], indices[k + 4]);
                _leaves.AddTriangle(indices[k], indices[k + 4], indices[k + 3]);
            }
            int Flat(int across, int end) => _flat.AddVertex((end == 0 ? at + half * (0.35f * across) + fall * 0.175f : tip + half * across + fall * 0.5f), normal, new Vector2(0.5f + 0.5f * across, LeafV(id, end)));
            var (a, b, c, d) = (Flat(-1, 0), Flat(1, 0), Flat(1, 1), Flat(-1, 1));
            _flat.AddTriangle(a, b, c);
            _flat.AddTriangle(a, c, d);
        }
        static float LeafV(int id, float t) => id + 0.01f + 0.97f * t;

        /// <summary>
        /// A leaf with a shape: a point at the twig, widest 40% out, narrowing to the tip, cupped a little (the edges raised) and drooping at the tip under its weight,
        /// in six points and four triangles. Normals as for <see cref="Kite"/>.
        /// </summary>
        void CurvedLeaf(Vector3 at, Vector3 forward, Vector3 side, float length, float width)
        {
            var normal = Vector3.Normalize(Vector3.Cross(side, forward));
            var up = normal.Y >= 0 ? normal : -normal;
            Vector3 Shaped(float t, float across, float cup) =>
                at + forward * (length * t) + side * (width * 0.5f * across) + up * (length * cup) - Vector3.UnitY * (length * 0.2f * t * t);
            (Vector3 Point, float T, float U)[] points =
            [
                (Shaped(0, 0, 0), 0, 0.5f),
                (Shaped(0.4f, -1, 0.07f), 0.4f, 0),
                (Shaped(0.4f, 1, 0.07f), 0.4f, 1),
                (Shaped(0.75f, -0.5f, 0.05f), 0.75f, 0.15f),
                (Shaped(0.75f, 0.5f, 0.05f), 0.75f, 0.85f),
                (Shaped(1, 0, 0), 1, 0.5f),
            ];
            var id = NextLeaf();
            var indices = new int[points.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var radial = Maths.Normalize(points[i].Point - _crownCentre);
                var n = Maths.Normalize(Vector3.Lerp(normal * (Vector3.Dot(normal, radial) < 0 ? -1 : 1), radial, SoftNormals));
                indices[i] = _leaves.AddVertex(points[i].Point, n, new Vector2(points[i].U, LeafV(id, points[i].T)));
            }
            _leaves.AddTriangle(indices[0], indices[1], indices[2]);
            _leaves.AddTriangle(indices[1], indices[3], indices[2]);
            _leaves.AddTriangle(indices[2], indices[3], indices[4]);
            _leaves.AddTriangle(indices[3], indices[5], indices[4]);
        }

        /// <summary>One leaf: a flat diamond from <paramref name="at"/> along <paramref name="forward"/>, widest a little way out. Its normals lean towards the crown's outside so the foliage lights as a soft mass.</summary>
        void Kite(Vector3 at, Vector3 forward, Vector3 side, float length, float width)
        {
            var normal = Vector3.Normalize(Vector3.Cross(side, forward));
            Vector3[] corners = [at, at + forward * (length * 0.4f) + side * (width / 2), at + forward * length, at + forward * (length * 0.4f) - side * (width / 2)];
            // U runs across the leaf; V is this leaf's number plus 0.01 + 0.97 of how far along it is, so the Leaves shader can give each leaf its own tone and flutter.
            var id = NextLeaf();
            Vector2[] uvs = [new(0.5f, LeafV(id, 0)), new(1, LeafV(id, 0.4f)), new(0.5f, LeafV(id, 1)), new(0, LeafV(id, 0.4f))];
            var indices = new int[4];
            for (var i = 0; i < 4; i++)
            {
                var radial = Maths.Normalize(corners[i] - _crownCentre);
                var n = Maths.Normalize(Vector3.Lerp(normal * (Vector3.Dot(normal, radial) < 0 ? -1 : 1), radial, SoftNormals));
                indices[i] = _leaves.AddVertex(corners[i], n, uvs[i]);
            }
            _leaves.AddTriangle(indices[0], indices[1], indices[2]);
            _leaves.AddTriangle(indices[0], indices[2], indices[3]);
        }

        /// <summary>Palm fronds: long ribs that leave the trunk's top at about forty degrees, arc over and droop, with a feather of narrow leaflets down each side.</summary>
        void Fronds(Vector3 top, int count, float length, RandomStream rnd, TreeSwayFrame carrier, float carrierShare, int id)
        {
            const int steps = 9;
            var pairs = _lod switch { 0 => 26, 1 => 14, _ => 8 };
            for (var k = 0; k < count; k++)
            {
                var azimuth = MathF.Tau * k * 0.381966f + rnd.Range(-0.2f, 0.2f);
                var frondId = NextLeaf();
                // A frond is a branch of its own: it turns about where it leaves the top of the trunk.
                var frond = carrier.Child(top, carrierShare, TreeSwayFrame.PhaseOf(id * 131 + k + 7));
                var outward = new Vector3(MathF.Cos(azimuth), 0, MathF.Sin(azimuth));
                var side = new Vector3(-outward.Z, 0, outward.X);
                // The youngest stand up in the middle; the older they are the lower they hang.
                var age = (k + 0.5f) / MathF.Max(count, 1);
                var d = Vector3.Normalize(outward * Maths.Lerp(0.95f, 0.35f, age) + Vector3.UnitY * (Maths.Lerp(0.3f, 1.05f, age) + rnd.Range(-0.12f, 0.12f)));
                var sag = Maths.Lerp(0.2f, 0.13f, age);
                var points = new Vector3[steps + 1];
                points[0] = top;
                for (var i = 1; i <= steps; i++)
                {
                    d = Vector3.Normalize(d - Vector3.UnitY * sag);
                    points[i] = points[i - 1] + d * (length * rnd.Range(0.95f, 1.05f) / steps);
                }
                (Vector3 At, Vector3 Along, Vector3 Up) Rib(float t)
                {
                    var f = Math.Clamp(t, 0, 1) * steps;
                    var i = Math.Min((int)f, steps - 1);
                    var along = Maths.Normalize(points[i + 1] - points[i]);
                    var up = Maths.Normalize(Vector3.Cross(side, along));
                    return (Vector3.Lerp(points[i], points[i + 1], f - i), along, up.Y < 0 ? -up : up);
                }
                int Vertex(Vector3 p, Vector3 normal, float u, float t) =>
                    _leaves.AddVertex(p, Maths.Normalize(Vector3.Lerp(normal, Maths.Normalize(p - _crownCentre), 0.4f)), new Vector2(u, LeafV(frondId, t)));
                // The rib: a strip, wide at the foot.
                var stride = 1 + _lod;
                var (left, right) = (-1, -1);
                for (var i = 0; i <= steps; i += stride)
                {
                    var t = (float)i / steps;
                    var (at, _, up) = Rib(t);
                    var half = length * 0.012f * (1 - 0.8f * t);
                    frond.At(t).Apply(_leaves);
                    var (l, r) = (Vertex(at - side * half, up, 0.45f, t), Vertex(at + side * half, up, 0.55f, t));
                    if (left >= 0) { _leaves.AddTriangle(left, right, r); _leaves.AddTriangle(left, r, l); }
                    (left, right) = (l, r);
                }
                // The leaflets: longest a third of the way out, lying forward along the rib, their tips hanging.
                var gap = length * 0.88f / pairs;
                for (var j = 0; j < pairs; j++)
                {
                    var t = 0.12f + 0.88f * (j + 0.5f) / pairs;
                    var (at, along, up) = Rib(t);
                    frond.At(t).Apply(_leaves);
                    var reach = length * 0.25f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(Math.Clamp((t - 0.06f) / 1.0f, 0, 1), 0.7f)), 0.6f) + length * 0.03f;
                    foreach (var way in (ReadOnlySpan<int>)[-1, 1])
                    {
                        var loose = _lod == 0 ? 0.12f : 0;
                        var h = Stream(id * 977 + k * 61 + (way > 0 ? 1 : 0), j + 5);
                        var out1 = Maths.Normalize(side * way + along * (0.55f + 0.5f * t + h.Range(-loose, loose)) + up * (0.28f + h.Range(-loose, loose)));
                        var middle = at + out1 * (reach * 0.45f);
                        var tip = middle + Maths.Normalize(out1 - Vector3.UnitY * (0.65f + h.Range(-loose, loose) * 2)) * (reach * 0.58f);
                        var wide = along * (gap * 0.36f);
                        var face = Maths.Normalize(Vector3.Cross(out1, along));
                        if (face.Y < 0) face = -face;
                        var (a, b, c, e) = (Vertex(at, face, 0.5f, t), Vertex(middle - wide, face, 0, t), Vertex(middle + wide, face, 1, t), Vertex(tip, face, 0.5f, MathF.Min(1, t + 0.05f)));
                        _leaves.AddTriangle(a, b, c);
                        _leaves.AddTriangle(b, e, c);
                    }
                }
                default(TreeSwayData).Apply(_leaves);
            }
        }
    }
}
