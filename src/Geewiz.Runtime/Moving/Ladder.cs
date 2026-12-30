using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>
/// A ladder that characters with <see cref="CharacterMovement"/> climb: walk into its front, or off the edge at its top. The object stands at its foot and
/// faces whoever climbs it. A Mesh Renderer on the same object draws it.
/// </summary>
public sealed class Ladder : Component
{
    /// <summary>From its foot to the floor it leads to, in metres.</summary>
    [Min(.5f)] public float Height { get; set; } = 4;
    [Range(.25f, 3)] public float Width { get; set; } = .5f;

    /// <summary>Metres from one rung to the next.</summary>
    [Range(.15f, 1)] public float Rungs { get; set; } = .3f;

    /// <summary>How far its sides go on above the top, to hold on to.</summary>
    [Range(0, 2)] public float SidesAbove { get; set; } = .9f;

    /// <summary>How thick the wood or metal is.</summary>
    [Range(.01f, .2f)] public float Thickness { get; set; } = .05f;

    /// <summary>Whether it can be climbed now: turn it off for one that is broken or drawn up.</summary>
    public bool CanClimb { get; set; } = true;

    [JsonIgnore, Hide] public Vector3 Foot => Entity?.Transform.WorldPosition() ?? default;
    /// <summary>Along it, upwards.</summary>
    [JsonIgnore, Hide] public Vector3 Up => Way(Vector3.UnitY);
    /// <summary>Away from the wall, to where somebody climbs it.</summary>
    [JsonIgnore, Hide] public Vector3 Out => Way(-Vector3.UnitZ);
    [JsonIgnore, Hide] public Vector3 Side => Way(Vector3.UnitX);
    /// <summary>Its length in the world, the object's size included.</summary>
    [JsonIgnore, Hide] public float Length => Height * Stretch(Vector3.UnitY);
    [JsonIgnore, Hide] public float Breadth => Width * Stretch(Vector3.UnitX);

    Vector3 Way(Vector3 local) => Entity is null ? local : Vector3.Transform(local, Entity.Transform.WorldRotation());
    float Stretch(Vector3 local) => Entity is null ? 1 : Vector3.TransformNormal(local, Entity.Transform.WorldMatrix()).Length();

    Mesh? _mesh;
    (float, float, float, float, float) _made;

    /// <summary>Its two sides and its rungs.</summary>
    [JsonIgnore, Hide]
    public Mesh Mesh
    {
        get
        {
            var asked = (Height, Width, Rungs, SidesAbove, Thickness);
            if (_mesh is not null && asked == _made) return _mesh;
            _made = asked;
            var (height, width, thick) = (MathF.Max(Height, .1f), MathF.Max(Width, .1f), Math.Clamp(Thickness, .005f, .5f));
            var tall = height + MathF.Max(SidesAbove, 0);
            var build = new MeshBuilder();
            foreach (var side in (ReadOnlySpan<float>)[-1, 1]) build.AddBox(new(side * width / 2, tall / 2, 0), new(thick, tall, thick * 1.6f));
            var gap = MathF.Max(Rungs, .1f);
            var count = Math.Clamp((int)(height / gap), 1, 2000);
            for (var i = 1; i <= count; i++)
                if (i * gap <= height + .01f) build.AddBox(new(0, i * gap, 0), new(width, thick * .7f, thick * .7f));
            return _mesh = build.ToMesh("Ladder");
        }
    }
}
