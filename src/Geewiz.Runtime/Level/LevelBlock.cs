using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A piece of a level built in the Scene view: a box, stairs, a room, or whatever they are pulled and cut into. The Mesh Renderer beside it draws it, a Mesh collider takes its shape, and its faces can be painted
/// with other materials (each a <see cref="LevelBlockSurface"/> under it). From a script, change <see cref="Shape"/> with its operations:
/// <code>
/// var block = Get&lt;LevelBlock&gt;();
/// block.Shape.Extrude([4], 1.5f);
/// </code>
/// </summary>
public sealed class LevelBlock : Component
{
    BlockMesh? _shape;
    BlockRecipe? _recipe;
    int _made, _version;        // the recipe's numbers when the shape was made from it, and the shape's version then

    /// <summary>Its points and faces.</summary>
    [JsonIgnore, Hide]
    public BlockMesh Shape
    {
        get
        {
            if (_shape is null || _recipe is { } recipe && recipe.Signature() != _made) Remake();
            return _shape!;
        }
        set => (_shape, _recipe) = (value, null);
    }

    /// <summary>What it is made from, until it is worked on by hand: then this is null. Change its numbers and the shape follows.</summary>
    [JsonIgnore, Hide]
    public BlockRecipe? Recipe
    {
        get => _recipe is null || _shape is { } shape && shape.Version != _version && _recipe.Signature() == _made ? null : _recipe;
        set { _recipe = value; if (value is not null) _shape = null; }
    }

    void Remake()
    {
        _recipe ??= new();
        (_shape, _made) = (_recipe.Make(), _recipe.Signature());
        _version = _shape.Version;
    }

    /// <summary>One or the other is saved: a recipe is short, and is all that is needed while it holds.</summary>
    [JsonInclude, JsonPropertyName("recipe"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    BlockRecipe? SavedRecipe { get => Recipe; set { if (value is not null) Recipe = value; } }

    [JsonInclude, JsonPropertyName("shape"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    BlockMesh? SavedShape { get => Recipe is null ? Shape : null; set { if (value is not null) Shape = value; } }

    /// <summary>How many metres one picture of a texture covers.</summary>
    [Range(0.1f, 20)] public float TextureSize { get; set; } = 2;

    /// <summary>A block made from a recipe.</summary>
    public static LevelBlock From(BlockRecipe recipe) => new() { Recipe = recipe };

    /// <summary>A block of a shape, at its usual size.</summary>
    public static LevelBlock Of(BlockShape shape) => From(BlockRecipe.For(shape));

    // ---------------------------------------------------------------- what is drawn

    sealed class Drawn { public BlockMesh? Shape; public int Version; public float TextureSize; public int Others; public Mesh? Mesh; public uint[] Indices = []; public Vector2[] UVs = []; }
    readonly Dictionary<int, Drawn> _drawn = [];
    const int All = -1;

    /// <summary>The surfaces under it that draw some of its faces.</summary>
    [JsonIgnore, Hide]
    public IEnumerable<LevelBlockSurface> Surfaces => Entity?.Children.Select(c => c.Get<LevelBlockSurface>()).OfType<LevelBlockSurface>() ?? [];

    /// <summary>The whole block as one mesh: what things bump into.</summary>
    [JsonIgnore, Hide] public Mesh Whole => MeshFor(All);

    /// <summary>What a renderer on this object draws, if it is a block or one of its surfaces.</summary>
    public static Mesh? MeshOf(Entity? entity)
    {
        if (entity is null) return null;
        if (entity.Get<LevelBlock>() is { Enabled: true } block) return block.MeshFor(0);
        return entity.Get<LevelBlockSurface>() is { Number: > 0 } surface && entity.Parent?.Get<LevelBlock>() is { Enabled: true } owner ? owner.MeshFor(surface.Number) : null;
    }

    internal Mesh MeshFor(int surface)
    {
        // The object's own renderer draws whatever no surface under it does, so a face is never left out.
        var others = 0;
        if (surface == 0 && Entity is { } entity)
            foreach (var child in entity.Children)
                if (child.Get<LevelBlockSurface>() is { } painted) others = HashCode.Combine(others, painted.Number);
        if (!_drawn.TryGetValue(surface, out var drawn)) _drawn[surface] = drawn = new();
        var shape = Shape;
        if (drawn.Mesh is { } known && drawn.Shape == shape && drawn.Version == shape.Version && drawn.TextureSize == TextureSize && drawn.Others == others) return known;
        (drawn.Shape, drawn.Version, drawn.TextureSize, drawn.Others) = (shape, shape.Version, TextureSize, others);

        var taken = surface == 0 ? Surfaces.Select(s => s.Number).ToHashSet() : [];
        var (positions, normals, uvs, indices) = shape.Build(TextureSize, surface switch { All => null, 0 => number => number == 0 || !taken.Contains(number), _ => number => number == surface });
        if (drawn.Mesh is { } mesh && positions.Length == drawn.UVs.Length && indices.AsSpan().SequenceEqual(drawn.Indices))
        {
            // Only pushed about: the copy the graphics card has needs new points, not replacing.
            var (into, turned) = mesh.Buffers;
            positions.CopyTo(into, 0);
            normals.CopyTo(turned, 0);
            uvs.CopyTo(drawn.UVs, 0);
            mesh.VerticesChanged();
            return mesh;
        }
        (drawn.Indices, drawn.UVs) = (indices, uvs);
        return drawn.Mesh = new Mesh("Level Block", positions, normals, indices, uvs);
    }
}

/// <summary>Another material on a <see cref="LevelBlock"/>: an object under it whose Mesh Renderer draws the faces painted with this one's number.</summary>
public sealed class LevelBlockSurface : Component
{
    /// <summary>The number its faces have.</summary>
    [Hide] public int Number { get; set; } = 1;
}
