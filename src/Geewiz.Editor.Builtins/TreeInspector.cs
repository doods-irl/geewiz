using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The Inspector for <see cref="Tree"/>: pick a preset or a <c>.tree</c> file, then shape the trunk, branches and leaves with sliders (the tree in the Scene view grows
/// as you drag), choose the seed, and save the result as a file to paint forests with.
/// </summary>
public static class TreeInspector
{
    [ComponentInspector(typeof(Tree))]
    public static void Draw(Gui gui, IEditorContext editor, Tree tree, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(TreeDefinition)).ToDictionary(m => m.Name);
        var own = ReflectionInspector.Members(typeof(Tree)).ToDictionary(m => m.Name);
        var def = tree.Definition;
        void Field(string name, string tip, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, def, all[name], min: min, max: max);
            gui.Tooltip(tip);
        }

        // ---- where it comes from
        var options = Trees.BuiltInNames.Concat(ProjectListing.Get(editor, "trees", () => Trees.ProjectTrees().ToList())).ToList();
        var labels = options.Select(o => o.Contains('/') ? Path.GetFileNameWithoutExtension(o) + "  (file)" : o).ToList();
        var from = tree.Source is null ? -1 : options.FindIndex(o => string.Equals(o, tree.Source, StringComparison.OrdinalIgnoreCase));
        if (from < 0) labels.Insert(0, "Custom");                    // made by hand (or from a file that has gone)
        var shown = from < 0 ? 0 : from;
        if (gui.Dropdown("Tree", ref shown, labels) && (from < 0 ? shown - 1 : shown) is var chosen && chosen >= 0) Use(editor, tree, options[chosen]);
        gui.Tooltip("Start from a built-in tree or a .tree file in the project: its values are copied here, so changing them below doesn't change the file");

        // ---- the seed and the size of it
        members.Draw(gui, editor, tree, own[nameof(Tree.Seed)]);
        gui.Tooltip("The same seed always grows the same tree; another seed grows another of the kind");
        members.Draw(gui, editor, tree, own[nameof(Tree.StickToGround)]);
        gui.Tooltip("Stands on the terrain: sculpting the land or moving the tree keeps it on the surface");
        FellableTreesInspector.Toggle(gui, editor, tree.Entity);
        if (gui.Button("New Seed##tree"))
        {
            var (old, next) = (tree.Seed, Random.Shared.Next(1, 1_000_000));
            editor.Undo.Execute("New Tree Seed", () => { tree.Seed = next; editor.Scenes.MarkDirty(); }, () => { tree.Seed = old; editor.Scenes.MarkDirty(); });
        }
        gui.Tooltip("Grows another tree of this kind");

        var triangles = tree.TrianglesByLevel;
        gui.Text($"{triangles[0]:N0} triangles · {triangles[1]:N0} and {triangles[2]:N0} from {def.LodDistance1:0} and {def.LodDistance2:0} m" + (def.BillboardDistance > 0 ? $" · a card from {Math.Max(def.BillboardDistance, def.LodDistance2 + 10):0} m" : ""), TextTone.Muted);
        var bounds = tree.Grown.Bounds;
        gui.Text($"{bounds.Size.Y:0.0} m tall · {MathF.Max(bounds.Size.X, bounds.Size.Z):0.0} m wide", TextTone.Muted);

        // ---- the shape
        if (gui.Section("Trunk"))
        {
            using var indent = gui.Indent();
            Field(nameof(TreeDefinition.Height), "How tall the trunk grows, in metres (the crown reaches higher)", 0.3f, 60);
            Field(nameof(TreeDefinition.TrunkRadius), "The trunk's thickness at the ground, in metres of radius", 0.01f, 3);
            Field(nameof(TreeDefinition.TrunkTaper), "How thick the top is, as a share of the foot", 0.02f, 1);
            Field(nameof(TreeDefinition.TrunkBend), "How far the trunk wanders, in degrees at each step", 0, 25);
            Field(nameof(TreeDefinition.TrunkLean), "How far the whole trunk leans, in degrees", 0, 45);
            Field(nameof(TreeDefinition.Flare), "How much wider the foot is (root flare)", 0, 3);
        }
        Field(nameof(TreeDefinition.Method), "Recipe: a set number of branches and twigs laid out by the numbers. Growth: the tree grows year by year from a seedling, its branches competing for light, so no two are alike");
        if (def.Method == TreeMethod.Growth)
        {
            if (gui.Section("Growth"))
            {
                using var indent = gui.Indent();
                Field(nameof(TreeDefinition.GrowthCycles), "How many years it grows: more is a finer, denser skeleton", 4, 40);
                Field(nameof(TreeDefinition.Vigour), "How much grows each year: more is a bushier tree", 0.3f, 3);
                Field(nameof(TreeDefinition.Apical), "How much the main shoot is favoured: high is one straight trunk with small branches (conifers), low is a spreading, forking crown (oaks)", 0, 1);
                Field(nameof(TreeDefinition.Crown), "The outline the crown fills");
                Field(nameof(TreeDefinition.Reach), "How wide the crown may spread, as a share of the height", 0.1f, 1.2f);
                Field(nameof(TreeDefinition.Competition), "How much the shade of other branches counts: high is open with a bare inside, low is dense", 0.1f, 3);
                Field(nameof(TreeDefinition.Phototropism), "How hard shoots reach for open light", 0, 2);
                Field(nameof(TreeDefinition.Shedding), "How readily branches in shade are dropped", 0, 1);
                Field(nameof(TreeDefinition.BranchStart), "How far up the trunk it is kept bare, as a share of the height", 0, 0.8f);
                Field(nameof(TreeDefinition.BranchAngle), "The angle main branches leave the trunk at (degrees)", 5, 120);
                Field(nameof(TreeDefinition.ChildAngle), "The angle smaller forks leave their parent branch at (degrees)", 5, 120);
                Field(nameof(TreeDefinition.BranchAngleVariance), "How much that varies", 0, 60);
                Field(nameof(TreeDefinition.Gravity), "How much branches sag towards their tips", 0, 1.5f);
                Field(nameof(TreeDefinition.Upward), "How much they reach for the light on their own", 0, 1);
                Field(nameof(TreeDefinition.Twist), "How far each branch's direction round its parent varies from an even spiral (degrees)", 0, 180);
                Field(nameof(TreeDefinition.Foliage), "About how many leaves (or cards) the whole tree carries", 20, 6000);
            }
        }
        else
        if (gui.Section("Branches"))
        {
            using var indent = gui.Indent();
            Field(nameof(TreeDefinition.Levels), "Generations of branches: 0 none (a palm), 1 branches, 2 twigs on them, 3 more", 0, 3);
            if (def.Levels > 0)
            {
                Field(nameof(TreeDefinition.Crown), "The outline: how long the branches are at each height");
                Field(nameof(TreeDefinition.Branches), "How many branches leave the trunk", 1, 60);
                Field(nameof(TreeDefinition.BranchStart), "Where on the trunk the first one leaves", 0, 1);
                Field(nameof(TreeDefinition.BranchEnd), "Where the last one does", 0, 1);
                Field(nameof(TreeDefinition.BranchLength), "How long they are, as a share of the tree's height", 0.05f, 1.5f);
                Field(nameof(TreeDefinition.BranchAngle), "The angle they leave the trunk at, from straight up (90 is level)", 5, 120);
                Field(nameof(TreeDefinition.BranchAngleVariance), "How much that varies", 0, 60);
                Field(nameof(TreeDefinition.BranchRadius), "How thick a branch is where it leaves, as a share of the trunk's", 0.05f, 1);
                if (def.Levels > 1)
                {
                    Field(nameof(TreeDefinition.ChildBranches), "How many twigs each branch grows", 1, 12);
                    Field(nameof(TreeDefinition.ChildLength), "Their length as a share of their parent's", 0.1f, 1.2f);
                    Field(nameof(TreeDefinition.ChildAngle), "Their angle from their parent", 5, 120);
                    Field(nameof(TreeDefinition.ChildRadius), "Their thickness as a share of their parent's", 0.1f, 1);
                }
                Field(nameof(TreeDefinition.Gravity), "How much branches sag towards their tips", 0, 1.5f);
                Field(nameof(TreeDefinition.Upward), "How much they reach for the light", 0, 1);
                Field(nameof(TreeDefinition.Twist), "How far each branch's direction round the trunk varies from the even spiral, in degrees", 0, 180);
            }
            Field(nameof(TreeDefinition.Sides), "How many sides the trunk's tube has (thinner branches have fewer)", 3, 16);
            Field(nameof(TreeDefinition.SegmentLength), "About how long each straight step of a branch is, in metres: shorter bends smoother and costs more triangles", 0.2f, 3);
        }
        if (gui.Section("Leaves"))
        {
            using var indent = gui.Indent();
            Field(nameof(TreeDefinition.Leaves), "Kite: single leaves. Tuft: crossed leaves, for needles and dense foliage. Frond: long arching strips at the top of the trunk, for palms");
            if (def.Leaves != LeafKind.None)
            {
                Field(nameof(TreeDefinition.LeafSize), "How long a leaf (or tuft, or frond) is, in metres", 0.05f, 6);
                if (def.Leaves != LeafKind.Frond)
                {
                    Field(nameof(TreeDefinition.LeafFacing), "How far leaves turn to the light: 1 lie level on top of the crown and tilt outwards at its sides, 0 point every way", 0, 1);
                    Field(nameof(TreeDefinition.LeafDroop), "How far leaves hang from their twig under their own weight: 0 held straight out, 1 straight down (a weeping willow)", 0, 1);
                }
                Field(nameof(TreeDefinition.LeavesPerBranch), "How many grow on each last-generation branch (fronds on a palm)", 1, 45);
            }
        }
        if (gui.Section("Wind"))
        {
            using var indent = gui.Indent();
            Field(nameof(TreeDefinition.TrunkStiffness), "How stiff the trunk is: 0 bends far over in the wind, 1 hardly moves. The branches and leaves ride on its bend", 0, 1);
            Field(nameof(TreeDefinition.BranchSway), "How far the branches swing about where they leave the trunk (and twigs about their branch), on top of the trunk's bend", 0, 2);
            if (def.Leaves != LeafKind.None)
                Field(nameof(TreeDefinition.LeafFlutter), "How much each leaf flutters about where it hangs, on top of its twig's motion", 0, 2);
        }
        if (gui.Section("Detail", defaultOpen: false))
        {
            using var indent = gui.Indent();
            Field(nameof(TreeDefinition.LodDistance1), "From this far from the camera a tree is drawn without its finest twigs, with fewer, bigger leaves", 5, 400);
            Field(nameof(TreeDefinition.LodDistance2), "From this far, simpler again", 10, 800);
            Field(nameof(TreeDefinition.BillboardDistance), "The middle of the hand-over from the tree's meshes to one card showing the tree itself (0: never, it stays meshes to the end)", 0, 5000);
            Field(nameof(TreeDefinition.BillboardFade), "How wide the hand-over is, in metres: across it the meshes fade out and the card fades in, pixel by pixel (0: they swap at once)", 0, 1000);
            members.Draw(gui, editor, tree, own[nameof(Tree.DrawDistance)], min: 0, max: 5000);
            gui.Tooltip("Beyond this distance the tree isn't drawn (0: always)");
            members.Draw(gui, editor, tree, own[nameof(Tree.CastShadows)]);
            members.Draw(gui, editor, tree, own[nameof(Tree.ReceiveShadows)]);
        }

        // ---- what it is made of
        if (gui.Section("Bark", defaultOpen: false))
        {
            using var indent = gui.Indent();
            MeshRendererInspector.DrawSettings(gui, editor, def.Bark, members, null);
        }
        if (gui.Section("Leaf material", defaultOpen: false))
        {
            using var indent = gui.Indent();
            MeshRendererInspector.DrawSettings(gui, editor, def.Leaf, members, null);
        }

        // ---- files and forests
        if (gui.Section("Save and paint"))
        {
            using var indent = gui.Indent();
            var name = def.Name;
            if (gui.TextField("Name", ref name)) def.Name = name;
            gui.Tooltip("What the saved file is called");
            if (gui.Button("Save Tree##tree"))
            {
                var path = $"Assets/Trees/{(string.IsNullOrWhiteSpace(def.Name) ? "Tree" : string.Concat(def.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))))}{Trees.Extension}";
                if ((editor.Project.Root ?? Textures.ProjectRoot) is not null)
                {
                    Trees.Save(def, path);
                    tree.Source = path;
                    editor.Scenes.MarkDirty();
                }
            }
            gui.Tooltip("Writes this tree to Assets/Trees as a .tree file, to paint forests with or share between scenes");
            if (tree.Source is { } source)
            {
                gui.SameLine();
                if (gui.Button("Reload##tree")) Use(editor, tree, source);
                gui.Tooltip($"Takes {source}'s values again, undoing the changes made here");
                gui.SameLine();
                if (gui.Button("Paint a Forest##tree")) PaintForest(editor, tree, source);
                gui.Tooltip("Makes a nature painter with this tree as its brush (four different seeds) and turns the Paint tool on");
            }
            else gui.Text("Save it, or pick a preset above, to paint a forest from it.", TextTone.Muted);
        }
    }

    static void Use(IEditorContext editor, Tree tree, string reference)
    {
        var before = (tree.Definition.ToJson(), tree.Source);
        editor.Undo.Execute("Use Tree",
            () => { tree.Use(reference); editor.Scenes.MarkDirty(); },
            () =>
            {
                tree.Definition.CopyFrom(TreeDefinition.FromJson(before.Item1, out _)!);
                tree.Definition.Name = TreeDefinition.FromJson(before.Item1, out _)!.Name;
                tree.Source = before.Source;
                editor.Scenes.MarkDirty();
            });
    }

    /// <summary>A nature painter with this tree as its only brush.</summary>
    public static Entity PaintForest(IEditorContext editor, Tree tree, string source)
    {
        var entity = SceneCommands.Create(editor, "Forest", e => e.Add(new PaintedInstances
        {
            Palette = [new ScatterBrush { Name = tree.Definition.Name, Tree = source, TreeVariants = 4, MinScale = 0.8f, MaxScale = 1.25f, Spacing = MathF.Max(2, tree.Definition.Height * 0.3f), Sink = 0.1f, MaxSlope = 35 }],
        }));
        NatureTools.Tool = NatureTool.Paint;
        NatureTools.WholePalette = false;
        NatureTools.Brush = 0;
        return entity;
    }
}
