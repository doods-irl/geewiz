namespace Geewiz.Editor.Builtins;

/// <summary>What an object is, at a glance: the small pictures at the end of its Hierarchy row.</summary>
public static class RowMarks
{
    /// <summary>The most a row shows.</summary>
    public const int Most = 4;

    /// <summary>Fills <paramref name="marks"/> with an object's, what matters most first. Plain shapes, colliders and prefab links have none: nearly everything has those.</summary>
    public static void Of(Entity entity, List<RowMark> marks)
    {
        marks.Clear();
        foreach (var component in entity.Components)
            if (Of(component) is { } mark && !marks.Contains(mark)) marks.Add(mark);
        marks.Sort();
        if (marks.Count > Most) marks.RemoveRange(Most, marks.Count - Most);
    }

    static RowMark? Of(Component component) => component switch
    {
        MissingScript => RowMark.Missing,
        Camera or CameraRig => RowMark.Camera,
        Light or SimpleLight or ReflectionProbe or LightProbeGrid => RowMark.Light,
        AudioSource or AudioListener or ReverbZone => RowMark.Sound,
        ParticleSystem or FogVolume or Decal or RibbonRenderer => RowMark.Effect,
        Volume or Weather => RowMark.Look,
        Animator or Timeline or IKRig or SpringBones or Cloth or Rope or Ragdoll => RowMark.Motion,
        Terrain => RowMark.Land,
        Water or River or ShallowWater or FlowingWater or WaterZone => RowMark.Water,
        Tree or Grass or GroundCover or PaintedInstances => RowMark.Plant,
        UIElement or Canvas or UIMenu => RowMark.Interface,
        Rigidbody or CharacterController or Joint or Car => RowMark.Body,
        Zone => RowMark.Zone,
        Script => RowMark.Script,
        _ => null,
    };

    public static string Name(RowMark mark) => mark switch
    {
        RowMark.Missing => "a missing script", RowMark.Look => "picture effects", RowMark.Body => "physics", RowMark.Interface => "game UI", RowMark.Motion => "animation",
        _ => mark.ToString().ToLowerInvariant(),
    };
}
