using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How long the trunk's branches are along its height: the outline of the crown.</summary>
public enum TreeCrown
{
    /// <summary>Long branches low down, short ones near the top (pines, firs).</summary>
    Conical,
    /// <summary>Longest in the middle (oaks, maples).</summary>
    Round,
    /// <summary>Short all the way up, hugging the trunk (poplars, cypress).</summary>
    Columnar,
    /// <summary>Longest at the top, spreading (acacia, umbrella pines).</summary>
    Umbrella,
    /// <summary>Uneven: each branch a different length (dead and windswept trees).</summary>
    Irregular,
}

/// <summary>How a tree's branches are made.</summary>
public enum TreeMethod
{
    /// <summary>From the recipe: a trunk, a set number of branches on it and twigs on them, laid out by the numbers below.</summary>
    Recipe,
    /// <summary>Grown: from a seedling, year by year, buds competing for light, the shaded branches dying off (see <see cref="TreeGrowth"/>). No two alike, and branches always fill the space the light allows.</summary>
    Growth,
}

/// <summary>What the leaves are made of.</summary>
public enum LeafKind
{
    None,
    /// <summary>Single leaves, each a flat diamond: broad-leaved trees.</summary>
    Kite,
    /// <summary>Tufts of three crossed diamonds: needles and dense foliage.</summary>
    Tuft,
    /// <summary>Long arching strips at the top of the trunk: palms.</summary>
    Frond,
    /// <summary>Cards, each a picture of a whole twig of leaves cut out against the sky (the Leaves shader discards the rest): dense, leafy crowns for few triangles.</summary>
    Cluster,
    /// <summary>Cards of needles: pines and firs, as dense as the clusters.</summary>
    Spray,
}

/// <summary>
/// A tree as a recipe: a trunk, generations of branches and the leaves on the last, with the shapes and angles that make one kind of tree look like itself, and what
/// the bark and leaves are made of. <see cref="TreeGenerator"/> grows a mesh from it and a seed (the same seed gives the same tree; another seed another tree of the
/// kind). Saved as a <c>.tree</c> file (plain JSON); the editor's presets are built in (<see cref="Trees"/>).
/// </summary>
public sealed class TreeDefinition
{
    public string Name { get; set; } = "Tree";

    // ---------------------------------------------------------------- trunk

    /// <summary>How tall the tree grows, in metres.</summary>
    public float Height { get; set; } = 8;

    /// <summary>The trunk's thickness at the ground, in metres of radius.</summary>
    public float TrunkRadius { get; set; } = 0.25f;

    /// <summary>The trunk's thickness at the top, as a share of its thickness at the ground.</summary>
    public float TrunkTaper { get; set; } = 0.15f;

    /// <summary>How far the trunk may wander, in degrees at each step up.</summary>
    public float TrunkBend { get; set; } = 5;

    /// <summary>How far the whole trunk leans, in degrees (the direction is random).</summary>
    public float TrunkLean { get; set; }

    /// <summary>How much wider the trunk is at its foot (root flare): 0 none, 1 about double.</summary>
    public float Flare { get; set; } = 0.5f;

    /// <summary>Displacement towards local +X in units of crown reach, applied above the clear trunk.</summary>
    public float CrownLean { get; set; }

    /// <summary>How many sides the trunk's cross-section has (branches get fewer).</summary>
    public int Sides { get; set; } = 8;

    /// <summary>About how long each straight step of a branch is, in metres: shorter bends smoother and costs more.</summary>
    public float SegmentLength { get; set; } = 0.9f;

    // ---------------------------------------------------------------- branches

    /// <summary>How many generations of branches grow from the trunk: 0 none (a palm), 1 branches, 2 twigs on them, 3 more.</summary>
    public int Levels { get; set; } = 2;

    /// <summary>The outline of the crown (how long the trunk's branches are at each height).</summary>
    public TreeCrown Crown { get; set; } = TreeCrown.Round;

    /// <summary>How many branches leave the trunk.</summary>
    public int Branches { get; set; } = 12;

    /// <summary>Where on the trunk they start and stop, as shares of its height.</summary>
    public float BranchStart { get; set; } = 0.3f;
    public float BranchEnd { get; set; } = 0.95f;

    /// <summary>How long they are, as a share of the tree's height (before the crown's outline shapes it).</summary>
    public float BranchLength { get; set; } = 0.5f;

    /// <summary>The angle they leave the trunk at, in degrees from straight up (90: level), and how much that varies.</summary>
    public float BranchAngle { get; set; } = 55;
    public float BranchAngleVariance { get; set; } = 15;

    /// <summary>How thick a branch is where it leaves, as a share of the trunk's thickness there.</summary>
    public float BranchRadius { get; set; } = 0.45f;

    /// <summary>The next generations' branches: how many each branch grows, their length as a share of their parent's, their angle and their thickness.</summary>
    public int ChildBranches { get; set; } = 5;
    public float ChildLength { get; set; } = 0.55f;
    public float ChildAngle { get; set; } = 50;
    public float ChildRadius { get; set; } = 0.5f;

    /// <summary>How much branches sag under their weight (0 straight), and how much they reach for the light (0 not at all).</summary>
    public float Gravity { get; set; } = 0.2f;
    public float Upward { get; set; } = 0.12f;

    /// <summary>How far round the trunk each branch turns from the one below it, plus this much chance, in degrees (137.5 is how plants space leaves).</summary>
    public float Twist { get; set; } = 25;

    // ---------------------------------------------------------------- growth

    /// <summary>How the branches come about. Under Growth the settings that count are those below, the trunk's, the crown's outline, the branch angle, sagging, reaching and twist.</summary>
    public TreeMethod Method { get; set; } = TreeMethod.Recipe;

    /// <summary>How many years the tree grows: more is a finer, denser skeleton (and slower to grow).</summary>
    public int GrowthCycles { get; set; } = 18;

    /// <summary>How much each year's growth there is: more makes a bushier tree.</summary>
    public float Vigour { get; set; } = 1.1f;

    /// <summary>How much the main shoot is favoured over the side branches, 0 to 1: high makes a straight trunk with small branches (conifers), low makes a spreading crown that forks (oaks).</summary>
    public float Apical { get; set; } = 0.4f;

    /// <summary>How much the shade of the other branches counts: higher gives a more open tree with bare inside, lower a dense one.</summary>
    public float Competition { get; set; } = 1;

    /// <summary>How hard shoots reach towards open light, 0 to 2.</summary>
    public float Phototropism { get; set; } = 0.6f;

    /// <summary>How readily branches that sit in shade are dropped, 0 to 1.</summary>
    public float Shedding { get; set; } = 0.5f;

    /// <summary>How wide the crown may spread, as a share of the tree's height (the crown's outline is that wide at its widest).</summary>
    public float Reach { get; set; } = 0.38f;

    /// <summary>About how many leaves (or cards) the whole tree carries, spread over its twigs.</summary>
    public int Foliage { get; set; } = 700;

    // ---------------------------------------------------------------- leaves

    public LeafKind Leaves { get; set; } = LeafKind.Kite;

    /// <summary>How long a leaf (or tuft, or frond, or card of leaves) is, in metres.</summary>
    public float LeafSize { get; set; } = 0.5f;

    /// <summary>How far leaves turn to the light, as they do on a living tree: 1 lie level on top of the crown and tilt outwards at its sides, 0 point every way.</summary>
    public float LeafFacing { get; set; } = 0.85f;

    /// <summary>How far leaves hang down from their twig under their own weight: 0 held straight out, 1 straight down as on a weeping willow.</summary>
    public float LeafDroop { get; set; } = 0.12f;

    /// <summary>How many leaves (or cards) grow on each of the last generation's branches (or fronds, at the top of the trunk for a palm).</summary>
    public int LeavesPerBranch { get; set; } = 12;

    // ---------------------------------------------------------------- wind

    /// <summary>How stiff the trunk is, 0 to 1: 0 bends far over in the wind, 1 hardly moves. The branches ride on the trunk's bend whatever this is.</summary>
    public float TrunkStiffness { get; set; } = 0.55f;

    /// <summary>How far the branches swing about where they leave the trunk (and twigs about where they leave their branch), on top of the trunk's bend: 0 not at all, 1 usual, 2 a lot.</summary>
    public float BranchSway { get; set; } = 1;

    /// <summary>How much each leaf (or card, or frond's edge) flutters about where it hangs on its twig, on top of the twig's motion: 0 not at all, 1 usual, 2 a lot.</summary>
    public float LeafFlutter { get; set; } = 1;

    // ---------------------------------------------------------------- levels of detail

    /// <summary>How far from the camera, in metres, a tree switches to its simpler versions (each drops a generation of branches and has bigger, fewer leaves).</summary>
    public float LodDistance1 { get; set; } = 60;
    public float LodDistance2 { get; set; } = 270;

    /// <summary>How far from the camera, in metres, the tree is drawn as one card showing the tree itself (0: never; it is then drawn as meshes to the end).</summary>
    public float BillboardDistance { get; set; } = 320;

    /// <summary>How wide the hand-over from the meshes to the billboard is, in metres, centred on the billboard distance: across it the meshes fade out and the cards fade in, pixel by pixel (0: they swap at once).</summary>
    public float BillboardFade { get; set; } = 100;

    /// <summary>
    /// How many pictures each way of the tree, seen from all round and above, its far card has
    /// (<see cref="TreeImpostor"/>), lit as its leaves are. 8 suits a big tree, 6 a bush. Takes this times <see cref="BillboardPixels"/>, squared, of video memory for each shape of tree.
    /// </summary>
    public int BillboardViews
    {
        get => _billboardViews;
        set => _billboardViews = value < 2 ? 8 : value;   // (0 once meant crossed cards with the light painted on)
    }
    int _billboardViews = 8;

    /// <summary>With <see cref="BillboardViews"/>, how many pixels wide each picture is: about as tall as the tree is on the screen where it takes over.</summary>
    public int BillboardPixels { get; set; } = 96;

    // ---------------------------------------------------------------- what it is made of

    /// <summary>The bark and the leaves: a shader and its settings each (the built-in Bark shader draws the trunk and branches and the Leaves shader the leaves, both swaying in the wind; their Height is filled in from the tree's, and the leaves' Crown from where the leaves grew).</summary>
    public ShaderLayer Bark { get; set; } = new()
    {
        Shader = "Bark",
        Properties = new() { ["Color"] = [0.36f, 0.27f, 0.2f, 1f], ["Sway"] = [0.35f], ["Furrow"] = [0.8f], ["Moss"] = [0.3f] },
    };

    public ShaderLayer Leaf { get; set; } = new()
    {
        Shader = "Leaves",
        Properties = new() { ["Color"] = [0.3f, 0.52f, 0.22f, 1f], ["Sway"] = [1.1f], ["Flutter"] = [0.4f], ["Variation"] = [0.4f], ["CanopyShade"] = [0.55f], ["Translucency"] = [0.8f] },
    };

    public bool CastShadows { get; set; } = true;

    // ---------------------------------------------------------------- files

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a <c>.tree</c> file's text. Anything it leaves out keeps the default; a file that can't be read gives null with the reason.</summary>
    public static TreeDefinition? FromJson(string text, out string? problem)
    {
        problem = null;
        try { return JsonSerializer.Deserialize<TreeDefinition>(text, Json) ?? throw new JsonException("The file is empty."); }
        catch (JsonException e)
        {
            problem = e.Message;
            return null;
        }
    }

    public TreeDefinition Clone() => FromJson(ToJson(), out _)!;

    /// <summary>A number that changes whenever anything that shapes the tree does (for caching what was grown from it).</summary>
    public int Signature() => ToJson().GetHashCode();

    /// <summary>Puts the values of another definition into this one (a preset picked, a file loaded), keeping this one's name unless it is a default.</summary>
    public void CopyFrom(TreeDefinition other)
    {
        var json = JsonSerializer.SerializeToNode(other, Json)!.AsObject();
        foreach (var property in typeof(TreeDefinition).GetProperties().Where(p => p.CanWrite && p.Name != nameof(Name)))
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if (!json.TryGetPropertyValue(name, out var node)) continue;
            property.SetValue(this, node.Deserialize(property.PropertyType, Json));
        }
    }
}
