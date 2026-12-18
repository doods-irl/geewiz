using System.Numerics;

namespace Geewiz;

/// <summary>A model, animation and material set shared by one or more members.</summary>
public sealed record CrowdType(Model Model, AnimationClip Clip, Matrix4x4 Local, ShaderLayer[] Materials);

/// <summary>Partition mixed placements into compatible draws, preserving input
/// order within each group. Use one roster per spatial cell for pose LOD.</summary>
public static class CrowdRoster
{
    public static AnimatedCrowd[] Spawn(Scene scene, IReadOnlyList<CrowdType> types,
        IReadOnlyList<(int Type, Matrix4x4 World)> members, int phases=4,
        Terrain? ground=null, Action<AnimatedCrowd>? setup=null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(phases,1);
        foreach (var member in members)
            if ((uint)member.Type>=(uint)types.Count)
                throw new ArgumentOutOfRangeException(nameof(members));
        List<AnimatedCrowd> groups=[];
        foreach (var batch in members.GroupBy(m=>m.Type))
        {
            var type=types[batch.Key];
            var crowd=new AnimatedCrowd { Ground=ground, Variants=[..type.Materials] };
            setup?.Invoke(crowd);
            var worlds=batch.Select(m=>type.Local*m.World).ToArray();
            crowd.Configure(type.Model,type.Clip,worlds,phases);
            scene.Create(type.Model.Name+" crowd").Add(crowd);
            groups.Add(crowd);
        }
        return [..groups];
    }
}
