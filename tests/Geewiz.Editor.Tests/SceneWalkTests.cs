using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Guards for the scene walks every frame leans on: same order as a plain recursive walk, inactive subtrees skipped, deep trees safe, and (nearly) no garbage.</summary>
public class SceneWalkTests
{
    sealed class Marker : Component { }

    static Entity Add(Scene scene, string name, Entity? parent = null, bool marker = false)
    {
        var entity = new Entity { Name = name };
        if (marker) entity.Add(new Marker());
        scene.Attach(entity, parent);
        return entity;
    }

    static void Recurse(Entity entity, List<string> into)
    {
        into.Add(entity.Name);
        foreach (var child in entity.Children) Recurse(child, into);
    }

    [Fact]
    public void All_WalksDepthFirst_InTheSameOrderAsARecursiveWalk()
    {
        var scene = new Scene();
        var a = Add(scene, "a");
        var a1 = Add(scene, "a1", a);
        Add(scene, "a1x", a1);
        Add(scene, "a2", a);
        var b = Add(scene, "b");
        Add(scene, "b1", b);
        Add(scene, "c");

        var expected = new List<string>();
        foreach (var root in scene.Roots) Recurse(root, expected);
        Assert.Equal(expected, scene.All().Select(e => e.Name).ToList());
        Assert.Equal(7, expected.Count);
    }

    [Fact]
    public void Active_SkipsInactiveEntitiesAndEverythingBelowThem()
    {
        var scene = new Scene();
        var visible = Add(scene, "visible", marker: true);
        var hidden = Add(scene, "hidden", marker: true);
        Add(scene, "under hidden", hidden, marker: true);
        Add(scene, "under visible", visible, marker: true);
        hidden.Active = false;

        var found = scene.Active<Marker>().Select(m => m.Entity!.Name).ToList();
        Assert.Equal(["visible", "under visible"], found);
    }

    [Fact]
    public void Active_FindsComponentsByInterface()
    {
        var scene = new Scene();
        Add(scene, "one", marker: true);
        Add(scene, "two");
        Assert.Single(scene.Active<Component>().OfType<Marker>());
    }

    [Fact]
    public void DeepHierarchies_AreWalkedWithoutRecursion()
    {
        var scene = new Scene();
        var parent = Add(scene, "0");
        for (var i = 1; i < 5000; i++) parent = Add(scene, i.ToString(), parent, marker: i % 1000 == 0);

        Assert.Equal(5000, scene.All().Count());
        Assert.Equal(4, scene.Active<Marker>().Count());
        Assert.Equal(5000, scene.Roots[0].SelfAndDescendants().Count());
    }

    [Fact]
    public void WalkingABigScene_AllocatesAlmostNothing()
    {
        var scene = new Scene();
        for (var i = 0; i < 5000; i++) Add(scene, "e" + i, marker: i % 2 == 0);
        var walked = 0;
        foreach (var _ in scene.Active<Marker>()) walked++;                                       // warm up
        Assert.Equal(2500, walked);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var round = 0; round < 10; round++)
        {
            foreach (var _ in scene.Active<Marker>()) walked++;
            foreach (var _ in scene.All()) walked++;
        }
        var perWalk = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        // The walks keep one small stack each: nothing that grows with the 5,000 entities (that would be tens of kilobytes).
        Assert.True(perWalk < 2048, $"a walk allocated {perWalk} bytes");
    }
}
