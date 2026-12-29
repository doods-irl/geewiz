namespace Geewiz;

/// <summary>
/// The trees a scene can use: the editor's presets by name ("Pine", "Oak"...) and the project's <c>.tree</c> files by path (<c>Assets/Trees/Old Oak.tree</c>), read again
/// when the file changes. <see cref="Grow"/> makes (and remembers) the meshes for a definition and a seed.
/// </summary>
public static class Trees
{
    public const string Extension = ".tree";

    // ---------------------------------------------------------------- presets

    /// <summary>The names of the built-in trees, in the order the editor lists them.</summary>
    public static IReadOnlyList<string> BuiltInNames { get; } = ["Oak", "Pine", "Birch", "Palm", "Dead Tree", "Bush"];

    /// <summary>A fresh copy of a built-in tree by name (case doesn't matter), or null.</summary>
    public static TreeDefinition? BuiltIn(string name) => name.Trim().ToLowerInvariant() switch
    {
        "oak" => Oak(),
        "pine" => Pine(),
        "birch" => Birch(),
        "palm" => Palm(),
        "dead tree" => DeadTree(),
        "bush" => Bush(),
        _ => null,
    };

    static ShaderLayer Material(float r, float g, float b, params (string Name, float Value)[] more)
    {
        var layer = new ShaderLayer { Shader = "Foliage", Properties = new() { ["Color"] = [r, g, b, 1f] } };
        foreach (var (name, value) in more) layer.Properties[name] = [value];
        return layer;
    }

    /// <summary>Bark for the built-in Bark shader: a colour and whatever else a tree of this kind needs set.</summary>
    static ShaderLayer BarkMaterial(float r, float g, float b, params (string Name, float Value)[] more)
    {
        var layer = new ShaderLayer { Shader = "Bark", Properties = new() { ["Color"] = [r, g, b, 1f] } };
        foreach (var (name, value) in more) layer.Properties[name] = [value];
        return layer;
    }

    /// <summary>Leaves for the built-in Leaves shader: a colour and whatever else a tree of this kind needs set.</summary>
    static ShaderLayer LeafMaterial(float r, float g, float b, params (string Name, float Value)[] more)
    {
        var layer = new ShaderLayer { Shader = "Leaves", Properties = new() { ["Color"] = [r, g, b, 1f] } };
        foreach (var (name, value) in more) layer.Properties[name] = [value];
        return layer;
    }

    static TreeDefinition Oak() => new()
    {
        Name = "Oak", TrunkStiffness = 0.7f, BranchSway = 0.8f, LeafFlutter = 0.8f, Height = 9, TrunkRadius = 0.34f, TrunkTaper = 0.22f, TrunkBend = 5, Flare = 0.7f,
        Levels = 2, Crown = TreeCrown.Round, Branches = 9, BranchStart = 0.24f, BranchEnd = 0.96f, BranchLength = 0.5f, BranchAngle = 52, BranchAngleVariance = 14,
        BranchRadius = 0.42f, ChildBranches = 5, ChildLength = 0.55f, ChildAngle = 48, ChildRadius = 0.5f, Gravity = 0.12f, Upward = 0.15f, Twist = 30,
        Leaves = LeafKind.Cluster, LeafSize = 1.0f, LeavesPerBranch = 14,
        Method = TreeMethod.Growth, Apical = 0.1f, Reach = 0.62f, Vigour = 1.1f, Shedding = 0.35f, Competition = 0.6f, Phototropism = 0.8f, Foliage = 1700, GrowthCycles = 20,
        Bark = BarkMaterial(0.42f, 0.33f, 0.26f, ("Sway", 0.3f), ("Furrow", 0.85f), ("Ridges", 13), ("Moss", 0.35f)),
        Leaf = LeafMaterial(0.22f, 0.36f, 0.14f, ("Sway", 1.1f), ("Variation", 0.4f), ("CanopyShade", 0.6f), ("Translucency", 0.8f)),
    };

    static TreeDefinition Pine() => new()
    {
        Name = "Pine", TrunkStiffness = 0.6f, BranchSway = 0.7f, LeafFlutter = 0.5f, Height = 14, TrunkRadius = 0.3f, TrunkTaper = 0.06f, TrunkBend = 2.5f, Flare = 0.4f,
        Levels = 2, Crown = TreeCrown.Conical, Branches = 24, BranchStart = 0.16f, BranchEnd = 0.98f, BranchLength = 0.42f, BranchAngle = 78, BranchAngleVariance = 8,
        BranchRadius = 0.28f, ChildBranches = 4, ChildLength = 0.4f, ChildAngle = 55, ChildRadius = 0.5f, Gravity = 0.45f, Upward = 0.08f, Twist = 20,
        Leaves = LeafKind.Spray, LeafSize = 1.4f, LeavesPerBranch = 9, LodDistance1 = 70, LodDistance2 = 270,
        Method = TreeMethod.Growth, Apical = 0.9f, Reach = 0.3f, Vigour = 1.1f, Shedding = 0.4f, Competition = 0.9f, Phototropism = 0.4f, Foliage = 1000, GrowthCycles = 20,
        Bark = BarkMaterial(0.4f, 0.27f, 0.2f, ("Sway", 0.25f), ("Furrow", 1f), ("Ridges", 15), ("Moss", 0.15f)),
        Leaf = LeafMaterial(0.13f, 0.27f, 0.16f, ("Sway", 0.9f), ("Variation", 0.35f), ("CanopyShade", 0.5f), ("Translucency", 0.35f), ("Softness", 0.3f)),
    };

    static TreeDefinition Birch() => new()
    {
        Name = "Birch", TrunkStiffness = 0.35f, BranchSway = 1.3f, LeafFlutter = 1.6f, Height = 11, TrunkRadius = 0.13f, TrunkTaper = 0.2f, TrunkBend = 5.5f, TrunkLean = 3, Flare = 0.3f,
        Levels = 2, Crown = TreeCrown.Round, Branches = 13, BranchStart = 0.3f, BranchEnd = 0.97f, BranchLength = 0.34f, BranchAngle = 42, BranchAngleVariance = 14,
        BranchRadius = 0.4f, ChildBranches = 4, ChildLength = 0.55f, ChildAngle = 42, ChildRadius = 0.5f, Gravity = 0.35f, Upward = 0.1f, Twist = 35,
        Leaves = LeafKind.Cluster, LeafSize = 0.8f, LeavesPerBranch = 12,
        Method = TreeMethod.Growth, Apical = 0.3f, Reach = 0.34f, Vigour = 1.1f, Shedding = 0.6f, Competition = 0.9f, Phototropism = 0.6f, Foliage = 800,
        Bark = BarkMaterial(0.86f, 0.84f, 0.78f, ("Sway", 0.5f), ("Furrow", 0.12f), ("Ridges", 6), ("Marks", 0.9f), ("Moss", 0f), ("Shade", 0.1f), ("Smoothness", 0.15f)),
        Leaf = LeafMaterial(0.36f, 0.48f, 0.16f, ("Sway", 1.4f), ("Variation", 0.4f), ("CanopyShade", 0.4f), ("Translucency", 1f)),
    };

    static TreeDefinition Palm() => new()
    {
        Name = "Palm", TrunkStiffness = 0.3f, BranchSway = 1.2f, LeafFlutter = 1.1f, Height = 9, TrunkRadius = 0.2f, TrunkTaper = 0.6f, TrunkBend = 3, TrunkLean = 9, Flare = 0.9f, Sides = 8, SegmentLength = 1.1f,
        Levels = 0, Crown = TreeCrown.Umbrella, Leaves = LeafKind.Frond, LeafSize = 3.4f, LeavesPerBranch = 12, LodDistance1 = 60, LodDistance2 = 270,
        Bark = BarkMaterial(0.5f, 0.4f, 0.28f, ("Sway", 0.3f), ("Furrow", 0.35f), ("Ridges", 7), ("Rings", 0.9f), ("Moss", 0f)),
        Leaf = LeafMaterial(0.28f, 0.5f, 0.17f, ("Sway", 1.2f), ("Variation", 0.3f), ("CanopyShade", 0.25f), ("Translucency", 0.9f)),
    };

    static TreeDefinition DeadTree() => new()
    {
        Name = "Dead Tree", TrunkStiffness = 0.7f, BranchSway = 0.8f, LeafFlutter = 1f, Height = 7, TrunkRadius = 0.3f, TrunkTaper = 0.12f, TrunkBend = 8, TrunkLean = 6, Flare = 0.8f,
        Levels = 3, Crown = TreeCrown.Irregular, Branches = 7, BranchStart = 0.3f, BranchEnd = 0.95f, BranchLength = 0.42f, BranchAngle = 56, BranchAngleVariance = 22,
        BranchRadius = 0.4f, ChildBranches = 3, ChildLength = 0.55f, ChildAngle = 50, ChildRadius = 0.5f, Gravity = 0.05f, Upward = 0.1f, Twist = 50,
        Leaves = LeafKind.None,
        Bark = BarkMaterial(0.42f, 0.39f, 0.36f, ("Sway", 0.2f), ("Furrow", 1f), ("Ridges", 7), ("Moss", 0.1f)),
    };

    static TreeDefinition Bush() => new()
    {
        Name = "Bush", TrunkStiffness = 0.2f, BranchSway = 1.2f, LeafFlutter = 1.0f, Height = 1.5f, TrunkRadius = 0.04f, TrunkTaper = 0.5f, TrunkBend = 10, Flare = 0, Sides = 6, SegmentLength = 0.35f,
        Levels = 2, Crown = TreeCrown.Round, Branches = 9, BranchStart = 0.05f, BranchEnd = 0.7f, BranchLength = 0.85f, BranchAngle = 38, BranchAngleVariance = 14,
        BranchRadius = 0.6f, ChildBranches = 4, ChildLength = 0.55f, ChildAngle = 45, ChildRadius = 0.6f, Gravity = 0.15f, Upward = 0.1f, Twist = 40,
        Leaves = LeafKind.Cluster, LeafSize = 0.6f, LeavesPerBranch = 12, LodDistance1 = 30, LodDistance2 = 120, BillboardDistance = 150, BillboardFade = 50, BillboardViews = 6, BillboardPixels = 64,
        Method = TreeMethod.Growth, Apical = 0.1f, Reach = 0.6f, Vigour = 1.2f, Shedding = 0.2f, Competition = 0.7f, Phototropism = 0.5f, Foliage = 260, GrowthCycles = 14,
        Bark = BarkMaterial(0.32f, 0.24f, 0.17f, ("Sway", 0.5f), ("Furrow", 0.4f), ("Ridges", 5), ("Moss", 0f)),
        Leaf = LeafMaterial(0.2f, 0.34f, 0.15f, ("Sway", 1.0f), ("Variation", 0.5f), ("CanopyShade", 0.6f), ("Translucency", 0.7f)),
    };

    // ---------------------------------------------------------------- files

    sealed record CachedFile(TreeDefinition Definition, DateTime WrittenUtc, long CheckedAt);

    static readonly Dictionary<string, CachedFile> Files = new(StringComparer.Ordinal);

    static string? Full(string path) => Textures.ProjectRoot is { } root && !Path.IsPathRooted(path) ? Path.Combine(root, path) : path;

    /// <summary>
    /// A tree by reference: a built-in name, or a <c>.tree</c> file's project path. Null when there's no such tree or the file can't be read (the reason is logged once
    /// each time the file changes). Each call gives a definition you may change: edits never reach the cache.
    /// </summary>
    public static TreeDefinition? Find(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        if (!reference.Contains('/') && !reference.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return BuiltIn(reference);
        if (Full(reference) is not { } path || !File.Exists(path)) return null;
        var now = Environment.TickCount64;
        lock (Files)
        {
            if (Files.TryGetValue(reference, out var cached) && now - cached.CheckedAt < 500) return cached.Definition.Clone();
            var written = File.GetLastWriteTimeUtc(path);
            if (cached is not null && cached.WrittenUtc == written)
            {
                Files[reference] = cached with { CheckedAt = now };
                return cached.Definition.Clone();
            }
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            if (TreeDefinition.FromJson(text, out var problem) is not { } definition)
            {
                Core.Log.Warning($"{reference} isn't a tree: {problem}");
                Files[reference] = new CachedFile(new TreeDefinition { Name = Path.GetFileNameWithoutExtension(path) }, written, now);
                return null;
            }
            if (string.IsNullOrWhiteSpace(definition.Name) || definition.Name == "Tree") definition.Name = Path.GetFileNameWithoutExtension(path);
            Files[reference] = new CachedFile(definition, written, now);
            return definition.Clone();
        }
    }

    /// <summary>The project's <c>.tree</c> files, as project paths.</summary>
    public static IEnumerable<string> ProjectTrees()
    {
        if (Textures.ProjectRoot is not { } root || !Directory.Exists(Path.Combine(root, "Assets"))) yield break;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            yield return Path.GetRelativePath(root, file).Replace('\\', '/');
    }

    /// <summary>Writes a definition to a project path (making the folder).</summary>
    public static void Save(TreeDefinition definition, string projectPath)
    {
        var path = Full(projectPath) ?? projectPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, definition.ToJson() + "\n");
        lock (Files) Files.Remove(projectPath);
    }

    // ---------------------------------------------------------------- growing

    static readonly Dictionary<(int Signature, int Seed), Lazy<GeneratedTree>> Grown = [];
    static readonly Queue<(int, int)> Order = new();
    const int GrownLimit = 160;

    /// <summary>The tree this definition grows with this seed (made once and kept: the same seed is the same tree).</summary>
    public static GeneratedTree Grow(TreeDefinition definition, int seed) => Grow(definition, definition.Signature(), seed);

    /// <summary>Like <see cref="Grow(TreeDefinition, int)"/> when the definition's <see cref="TreeDefinition.Signature"/> is already known.</summary>
    public static GeneratedTree Grow(TreeDefinition definition, int signature, int seed)
    {
        // The lock only finds or adds the entry: trees grow outside it, so different ones grow side by side on several threads, and two
        // asking for the same one share a single growing.
        Lazy<GeneratedTree> entry;
        lock (Grown)
        {
            if (!Grown.TryGetValue((signature, seed), out entry!))
            {
                entry = new Lazy<GeneratedTree>(() => TreeGenerator.Generate(definition, seed), LazyThreadSafetyMode.ExecutionAndPublication);
                Grown[(signature, seed)] = entry;
                Order.Enqueue((signature, seed));
                while (Order.Count > GrownLimit && Order.TryDequeue(out var oldest)) Grown.Remove(oldest);
            }
        }
        try { return entry.Value; }
        catch
        {
            lock (Grown) if (Grown.TryGetValue((signature, seed), out var same) && same == entry) Grown.Remove((signature, seed)); // try again next time
            throw;
        }
    }
}
