namespace Geewiz.Editor.Tests;

public class WastelandRoadTests
{
    [Fact]
    public void GrassExclusionKeepsTheVergeAndFollowsAnEditedRoad()
    {
        var scene = new Scene();
        var entity = new Entity();
        scene.Attach(entity, null);
        entity.Add(new Spline { Points = [new(8, 0, -10), new(8, 0, 30)] });
        entity.Add(new Road { Width = 6, Shoulder = 1, Height = RoadHeight.Spline });
        var meadow = new Entity();
        scene.Attach(meadow, null);
        var grass = new Grass { OnTerrain = false, AvoidRoads = true, PatchStrength = 0, Density = 2 };
        meadow.Add(grass);
        grass.InstanceLayers();
        var kept = grass.MakeChunk(0, 0).Clumps;
        Assert.NotEmpty(kept);
        Assert.DoesNotContain(kept, m => Math.Abs(m.M41 - 8) < 3.9f);
        entity.Transform.Position = new(80, 0, 0);
        entity.Get<Road>()!.Rebuild();
        grass.Rebuild();
        grass.InstanceLayers();
        Assert.Contains(grass.MakeChunk(0, 0).Clumps, m => Math.Abs(m.M41 - 8) < 3);
    }

    [Fact]
    public void SavedNetworkHasConnectedTracksAndLevelJunctions()
    {
        var file = Path.Combine(ShowcaseSceneBuilder.ProjectFolder(), "Assets", "Scenes", "Wasteland.scene");
        var scene = SceneFile.Deserialize(File.ReadAllText(file));
        var graph = RoadGraph.Build(scene);
        var junctions = scene.Active<RoadJunction>().ToArray();
        Assert.Equal(4, junctions.Length);
        foreach (var junction in junctions)
        {
            Assert.True(junction.IsBuilt);
            Assert.Equal(3, junction.Arms.Count);
            Assert.Equal(RoadSurface.Asphalt, junction.MainRoad!.Surface);
            Assert.True(junction.ThroughTraffic);
            foreach (var arm in junction.Arms)
                Assert.InRange(Math.Abs(arm.Y - junction.SurfaceY), 0, .01f);
        }

        var tracks = graph.Edges.Where(e => e.Road.Surface == RoadSurface.Dirt).ToList();
        Assert.Equal(4, tracks.Count);
        foreach (var edge in tracks)
        {
            Assert.False(edge.Road.Markings);
            Assert.Equal(1, edge.Road.Lanes);
            Assert.NotNull(edge.Start.Junction);
            var properties = edge.Road.InstanceLayers().First().Settings.Properties;
            Assert.True(properties["StartBlend"][1] > 0);
            Assert.Equal((float)RoadSurface.Asphalt, properties["StartBlend"][2]);
        }

        var visited = new HashSet<RoadNode>();
        var queue = new Queue<RoadNode>();
        queue.Enqueue(graph.Nodes.First());
        while (queue.TryDequeue(out var node))
            if (visited.Add(node))
                foreach (var edge in node.Edges) queue.Enqueue(edge.Other(node));
        Assert.Equal(graph.Nodes.Count, visited.Count);
    }
}
